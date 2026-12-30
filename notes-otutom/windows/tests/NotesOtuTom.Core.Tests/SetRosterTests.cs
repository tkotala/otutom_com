using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using NotesOtuTom.Core.Engine;
using Xunit;
using Item = NotesOtuTom.Core.Engine.SetRoster.Item;

namespace NotesOtuTom.Core.Tests;

/// <summary>Sestava sady potvrzená všemi; stejné případy jako tests/SetRosterTest.java.</summary>
public class SetRosterTests
{
    private const string Named = "0123456789abcdef0123456789abcdef";

    private static string[] Words(JsonElement c, string name) =>
        c.TryGetProperty(name, out JsonElement e) ? e.GetString()!.Split(' ', StringSplitOptions.RemoveEmptyEntries) : Array.Empty<string>();

    private static Item Read(JsonElement z, string set)
    {
        string kind = z[0].GetString()!, id = z[1].GetString()!;
        return kind switch
        {
            "d" => new Item
            {
                Type = SetRoster.Doc, Set = set, Hash = id, Rev = z[2].GetInt64(), Base = z[3].GetInt64(), Signer = z[4].GetString()!,
                Members = z[5].GetString()!.Split(' ').Select(m => new SetRoster.Device(m.TrimEnd('+'), m, Array.Empty<byte>(), m.EndsWith('+'))).ToList(),
            },
            "o" => new Item { Type = SetRoster.Out, Set = set, Target = id, Rev = z[2].GetInt64(), Signer = z[3].GetString()! },
            _ => new Item { Type = kind == "y" ? SetRoster.Yes : SetRoster.No, Set = set, Hash = id, Signer = z[2].GetString()! },
        };
    }

    [Fact]
    public void VectorsMatchJava()
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(PluginStoreTests.VectorFile("set-roster.json")));
        foreach (JsonElement c in doc.RootElement.EnumerateArray())
        {
            string what = c.GetProperty("co").GetString()!, self = c.GetProperty("ja").GetString()!, set = c.TryGetProperty("sada", out JsonElement m) ? m.GetString()! : Named;
            List<Item> items = c.GetProperty("z").EnumerateArray().Select(z => Read(z, set)).ToList();
            // Na pořadí záznamů nesmí záležet a zahození překonaných nesmí výsledek změnit.
            foreach (List<Item> way in new[] { items, Enumerable.Reverse(items).ToList(), SetRoster.Prune(items) })
            {
                SetRoster.State s = SetRoster.Evaluate(way);
                void Same(string name, string got) => Assert.True(string.Join(" ", Words(c, name)) == got, what + ", " + name + ": " + got);
                Same("plati", string.Join(" ", s.Members));
                Same("navrh", string.Join(" ", s.Proposed));
                Same("ztraceno", string.Join(" ", SetRoster.Lost(way, s, self) ?? new()));
                if (c.TryGetProperty("spojit", out _)) Same("spojit", string.Join(" ", SetRoster.Union(way, s, self, Words(c, "moje")) ?? new()));
                Assert.True(s.Declined == (c.GetProperty("odmitnuto").GetInt32() == 1), what + ": odmítnuto");
                Assert.True(SetRoster.AutoYes(way, s, self, Words(c, "znam")) == (c.GetProperty("sam").GetInt32() == 1), what + ": souhlas bez dotazu");
                Assert.True(s.Ended == c.TryGetProperty("konec", out _), what + ": konec");
            }
        }
    }

    /// <summary>Záznamy podepsané v Javě (tests/SetRosterTest.java gen).</summary>
    [Fact]
    public void Signed_In_Java_Verify_Here()
    {
        List<Item> items = SetRoster.Decode(Crypto.Unb64(File.ReadAllText(PluginStoreTests.VectorFile("set-roster-signed.txt")).Trim())).Items!;
        Assert.Equal(new[] { SetRoster.Doc, SetRoster.Yes, SetRoster.Out, SetRoster.Info }, items.Select(i => i.Type));
        Assert.All(items, i => Assert.True(SetRoster.Verify(i)));
        Assert.All(items, i => Assert.Equal(i.Body, SetRoster.Signed(new Item
        {
            Type = i.Type, Set = i.Set, Rev = i.Rev, Base = i.Base, At = i.At, Name = i.Name, Signer = i.Signer, Pub = i.Pub, Hash = i.Hash, Target = i.Target,
            Members = i.Members, Owners = i.Owners, Shares = i.Shares,
        }, d => Array.Empty<byte>()).Body));
        Assert.Equal("Žlutý tablet 🎉", items[0].Members[1].Name);
    }

    [Fact]
    public void Forged_Items_Are_Refused()
    {
        using ECDsa a = Crypto.GenerateKeyPair(), b = Crypto.GenerateKeyPair();
        byte[] pubA = Crypto.EncodePublic(a), pubB = Crypto.EncodePublic(b);
        string idA = Crypto.PeerId(pubA), idB = Crypto.PeerId(pubB);
        Item Doc(string signer, byte[] pub, string second, List<string> owners) => new()
        {
            Type = SetRoster.Doc, Set = Named, Rev = 1, Name = "Rodina", At = 5, Signer = signer, Pub = pub, Owners = owners,
            Members = new() { new(idA, "A", pubA, true), new(second, "B", pubB, true) },
        };
        Item good = SetRoster.Signed(Doc(idA, pubA, idB, new() { idA }), d => Crypto.Sign(a, d));
        Assert.True(SetRoster.Verify(good));
        Item back = SetRoster.Decode(SetRoster.EncodeItems(new[] { good })).Items!.Single();
        Assert.True(SetRoster.Verify(back));
        Assert.Equal((good.Hash, "Rodina", 5L, 2), (back.Hash, back.Name, back.At, back.Members.Count));
        // Cizí klíč, cizí ID u klíče, autor mezi vlastníky chybí, změněné tělo.
        Assert.False(SetRoster.Verify(SetRoster.Signed(Doc(idA, pubA, idB, new() { idA }), d => Crypto.Sign(b, d))));
        Assert.False(SetRoster.Verify(SetRoster.Signed(Doc(idA, pubA, new string('0', 32), new() { idA }), d => Crypto.Sign(a, d))));
        Assert.False(SetRoster.Verify(SetRoster.Signed(Doc(idA, pubA, idB, new() { idB }), d => Crypto.Sign(a, d))));
        byte[] body = (byte[])good.Body.Clone();
        body[^1] ^= 1;
        Assert.False(SetRoster.Verify(SetRoster.DecodeItem(body, good.Sig)));
        Item yes = SetRoster.Signed(new Item { Type = SetRoster.Yes, Set = Named, Rev = 1, Hash = good.Hash, Signer = idB, Pub = pubA }, d => Crypto.Sign(a, d));
        Assert.False(SetRoster.Verify(yes));
        foreach (int cut in new[] { 1, 5, 40 }) Assert.ThrowsAny<IOException>(() => SetRoster.DecodeItem(good.Body[..^cut], good.Sig));
    }
}
