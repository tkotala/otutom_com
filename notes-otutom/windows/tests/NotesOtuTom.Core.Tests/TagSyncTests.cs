using System.Text.Json;
using NotesOtuTom.Core.Engine;
using Xunit;

namespace NotesOtuTom.Core.Tests;

/// <summary>Společné štítky: slučování ve všech pořadích, rámce a okno štítků; stejné případy jako tests/TagSyncTest.java.</summary>
public sealed class TagSyncTests
{
    private sealed class Mem : TagSync.IStore
    {
        private readonly SortedDictionary<string, TagSync.Row> _rows = new(StringComparer.Ordinal);

        public TagSync.Row? Get(string pos) => _rows.GetValueOrDefault(pos);

        public void Put(TagSync.Row r) => _rows[r.Pos()] = r;

        public List<TagSync.Row> Assigned(string key) =>
            _rows.Values.Where(r => r.Kind != TagSync.Name && !r.Deleted && r.Key == key).ToList();

        public List<string> Valid() => _rows.Values.Where(r => !r.Deleted).Select(r =>
        {
            TagSync.Row? n = Get(TagSync.Pos(TagSync.Name, "", r.Key));
            return (r.Kind == TagSync.Name ? "t" : r.Id) + ":" + (n is { Deleted: false } ? n.Tag : r.Tag);
        }).OrderBy(x => x, StringComparer.Ordinal).ToList();

        public List<long> Times() => _rows.Values.Select(r => r.Updated).OrderBy(x => x).ToList();

        public string State() => string.Concat(_rows.Values.Select(r => r.Pos() + r.Hash() + ";"));
    }

    private static readonly TagSync.Row Fixed = new('m', "0a1b", "Čtení", "", 1766600000000L, false);

    [Fact]
    public void Key_And_Hash_Match_Java()
    {
        using JsonDocument doc = Read("tag-sync.json");
        foreach (JsonElement c in doc.RootElement.GetProperty("key").EnumerateArray())
            Assert.Equal(c[1].GetString(), TagSync.Key(c[0].GetString()!));
        Assert.Equal(File.ReadAllText(PluginStoreTests.VectorFile("tag-hash.txt")).Trim(), Fixed.Pos() + " " + Fixed.Hash());
    }

    [Fact]
    public void Merge_Gives_Same_State_In_Any_Order()
    {
        using JsonDocument doc = Read("tag-sync.json");
        foreach (JsonElement c in doc.RootElement.GetProperty("slouceni").EnumerateArray())
        {
            string co = c.GetProperty("co").GetString()!;
            List<TagSync.Row> rows = c.GetProperty("radky").EnumerateArray().Select(r => new TagSync.Row(r[0].GetString()![0],
                r[1].GetString()!, r[2].GetString()!, r[3].GetString(), r[4].GetInt64(), r[5].GetInt32() != 0)).ToList();
            Assert.Equal(rows.Select(r => r.Hash()), TagSync.DecodeRows(TagSync.EncodeRows(rows)).Select(r => r.Hash()));
            bool any = !(c.TryGetProperty("poradi", out JsonElement p) && p.ValueKind == JsonValueKind.False);
            string? state = null;
            foreach (List<TagSync.Row> order in any ? Permute(rows) : new[] { rows })
            {
                var m = new Mem();
                foreach (TagSync.Row r in order) TagSync.Apply(m, r, new List<TagSync.Row>());
                Assert.True(Strings(c.GetProperty("platne")).SequenceEqual(m.Valid()), co + " → " + string.Join(", ", m.Valid()));
                state ??= m.State();
                Assert.True(state == m.State(), co + " – stejný stav");
            }
        }
    }

    [Fact]
    public void Adopt_Keeps_Every_Tag_And_Can_Repeat()
    {
        using JsonDocument doc = Read("tag-sync.json");
        foreach (JsonElement c in doc.RootElement.GetProperty("prevzeti").EnumerateArray())
        {
            var m = new Mem();
            foreach (JsonElement r in c.GetProperty("pred").EnumerateArray())
                TagSync.Apply(m, new TagSync.Row(r[0].GetString()![0], r[1].GetString()!, r[2].GetString()!, r[3].GetString(),
                    r[4].GetInt64(), r[5].GetInt32() != 0), new List<TagSync.Row>());
            foreach (string t in Strings(c.GetProperty("stitky"))) TagSync.Adopt(m, TagSync.Plugin, "k", t, 50, new List<TagSync.Row>());
            string co = c.GetProperty("co").GetString()!;
            Assert.True(Strings(c.GetProperty("platne")).SequenceEqual(m.Valid()), co + " → " + string.Join(", ", m.Valid()));
            Assert.Equal(c.GetProperty("casy").EnumerateArray().Select(x => x.GetInt64()), m.Times());
        }
        string path = new string('a', 32) + "/" + new string('b', 64) + "/" + new string('c', 32) + "/" + new string('d', 100);
        var plugin = new TagSync.Row(TagSync.Plugin, path, "Víra", "", 5, false);
        Assert.True(TagSync.Valid(plugin, 5));
        Assert.Equal(plugin.Hash(), Assert.Single(TagSync.DecodeRows(TagSync.EncodeRows(new[] { plugin }))).Hash());
        Assert.False(TagSync.Valid(new TagSync.Row(TagSync.Message, path, "Víra", "", 5, false), 5));
    }

    [Fact]
    public void State_Frames_RoundTrip()
    {
        var sums = new long[TagSync.Buckets];
        sums[7] = -5;
        Assert.Equal(sums, TagSync.DecodeState(TagSync.EncodeSums(sums)).SumValues);
        string pos = Fixed.Pos();
        var known = new TagSync.Known(pos, 3, -9);
        Assert.Equal(known, Assert.Single(TagSync.DecodeState(TagSync.EncodeKnown(TagSync.BucketOf(pos), new[] { known })).KnownRows));
        Assert.Equal(pos, Assert.Single(TagSync.DecodeState(TagSync.EncodeWant(new[] { pos })).WantRows));
    }

    private sealed class Log : TagEdit.ITarget
    {
        public readonly List<string> Lines = new();
        public void Create(string name) => Lines.Add("n" + name);
        public void Set(string name, bool on) => Lines.Add((on ? "+" : "-") + name);
        public void Replace(string name, string? to) => Lines.Add("=" + name + ">" + to);
    }

    [Fact]
    public void Edit_Window_Writes_Only_On_Save()
    {
        using JsonDocument doc = Read("tag-edit.json");
        JsonElement v = doc.RootElement;
        foreach (JsonElement c in v.GetProperty("pripady").EnumerateArray())
        {
            string co = c.GetProperty("co").GetString()!;
            List<List<string>> items = c.GetProperty("polozky").EnumerateArray().Select(Strings).ToList();
            bool filter = c.TryGetProperty("filtr", out JsonElement f) && f.GetBoolean();
            bool wantFits = !c.TryGetProperty("vejde", out JsonElement w) || w.GetBoolean();
            var e = new TagEdit(Entries(v.GetProperty("seznam")), items, filter, v.GetProperty("max").GetInt32());
            bool fits = true;
            foreach (JsonElement a in c.GetProperty("akce").EnumerateArray())
            {
                string op = a[0].GetString()!, name = a[1].GetString()!;
                if (op == "n") e.Create(name);
                else if (op == "=") e.Replace(name, a[2].GetString());
                else fits &= e.Set(name, op == "+");
            }
            Assert.True(wantFits == fits, co + " – vejde");
            Assert.True(c.GetProperty("zmena").GetBoolean() == e.Changed(), co + " – změna");
            for (int i = 0; i < items.Count; i++) Assert.Equal(Strings(c.GetProperty("vysledek")[i]), e.Item(i));
            Assert.Equal(Entries(c.GetProperty("seznam")), e.All);
            var log = new Log();
            e.Save(log);
            Assert.Equal(Strings(c.GetProperty("zapis")), log.Lines);
        }
    }

    private static IEnumerable<List<TagSync.Row>> Permute(List<TagSync.Row> l)
    {
        if (l.Count <= 1) return new[] { l };
        return l.SelectMany((x, i) => Permute(l.Where((_, j) => j != i).ToList()).Select(rest => rest.Prepend(x).ToList()));
    }

    private static JsonDocument Read(string name) => JsonDocument.Parse(File.ReadAllText(PluginStoreTests.VectorFile(name)));

    private static List<TagList.Entry> Entries(JsonElement e) =>
        e.EnumerateArray().Select(x => new TagList.Entry(x[0].GetString()!, x[1].GetInt32())).ToList();

    private static List<string> Strings(JsonElement e) => e.EnumerateArray().Select(x => x.GetString()!).ToList();
}
