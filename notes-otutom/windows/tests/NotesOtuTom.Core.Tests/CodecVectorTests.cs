using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using NotesOtuTom.Core;
using NotesOtuTom.Core.Engine;
using Xunit;

namespace NotesOtuTom.Core.Tests;

/// <summary>
/// Bajtová kompatibilita Codec / Payloads / Invite / DiscoveryPacket s Javou.
/// Java bajty vznikají v vectors/GenCodecVectors.java (codec-vectors.json).
/// C# rámce jdou do vectors/cs-codec.txt, kde je ověří vectors/VerifyCodec.java (gen.sh --verify-cs).
/// </summary>
public class CodecVectorTests
{
    private static string SrcFile([CallerFilePath] string p = "") => p;
    private static readonly JsonElement Root = Load();
    private static readonly object Gate = new();
    private static readonly string? EmitPath = InitEmit();

    private static JsonElement Load() =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "codec-vectors.json"))).RootElement;

    private static string? InitEmit()
    {
        string dir = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(SrcFile())!, "..", "..", "vectors"));
        if (!Directory.Exists(dir)) return null;
        string f = Path.Combine(dir, "cs-codec.txt");
        File.WriteAllText(f, "");
        return f;
    }

    /// <summary>Zapíše C# rámec pro ověření v Javě.</summary>
    private static void Emit(string kind, byte[] payload, string? signer)
    {
        if (EmitPath is null) return;
        string pub = signer is null ? "-" : Hx(Pub(signer));
        lock (Gate) File.AppendAllText(EmitPath, $"{kind} {Hx(payload)} {pub}\n");
    }

    private static void EmitText(string kind, string text)
    {
        if (EmitPath is null) return;
        lock (Gate) File.AppendAllText(EmitPath, $"{kind} {text} -\n");
    }

    // ---------- JSON pomocníci ----------
    private static string? S(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.String => e.GetString(),
        _ => new string(e.GetProperty("u").EnumerateArray().Select(x => (char)x.GetInt32()).ToArray()),
    };
    private static string Sx(JsonElement e) => S(e)!;
    private static byte[]? B(JsonElement e) => e.ValueKind == JsonValueKind.Null ? null : Convert.FromHexString(e.GetString()!);
    private static byte[] Bx(JsonElement e) => B(e)!;
    private static string Hx(byte[] b) => Convert.ToHexString(b).ToLowerInvariant();
    private static long L(JsonElement e) => e.GetInt64();
    private static int I(JsonElement e) => e.GetInt32();
    private static List<string> SL(JsonElement e) => e.EnumerateArray().Select(Sx).ToList();
    private static byte[] Pub(string k) => Bx(Root.GetProperty("keys").GetProperty(k).GetProperty("pub"));
    private static ECDsa Priv(string k) => Crypto.ImportPrivate(Bx(Root.GetProperty("keys").GetProperty(k).GetProperty("pkcs8")));
    private static ECDsa PubKey(string k) => Crypto.DecodePublic(Pub(k));

    private static void Eq(byte[]? expected, byte[]? actual, string what = "")
        => Assert.True(expected is null ? actual is null : actual is not null && expected.AsSpan().SequenceEqual(actual),
            $"{what}: očekáváno {(expected is null ? "null" : Hx(expected))[..Math.Min(120, expected is null ? 4 : expected.Length * 2)]} ... dostáno {(actual is null ? "null" : Hx(actual))[..Math.Min(120, actual is null ? 4 : actual.Length * 2)]} (délky {expected?.Length}/{actual?.Length})");

    /// <summary>Odstraní podpis (int32 délka + bajty) a nahradí značkou, aby šly porovnat rámce s různými podpisy.</summary>
    private static byte[] Strip(byte[] p, byte[] sig)
    {
        byte[] pat = new byte[4 + sig.Length];
        pat[0] = (byte)(sig.Length >> 24); pat[1] = (byte)(sig.Length >> 16); pat[2] = (byte)(sig.Length >> 8); pat[3] = (byte)sig.Length;
        sig.CopyTo(pat, 4);
        int i = p.AsSpan().IndexOf(pat);
        Assert.True(i >= 0, "podpis nenalezen v rámci");
        return p[..i].Concat(new byte[] { 0xAA, 0xBB, 0xCC }).Concat(p[(i + pat.Length)..]).ToArray();
    }

    private static Message MsgIn(JsonElement e) => new(Sx(e.GetProperty("id")), true, S(e.GetProperty("peerId")),
        S(e.GetProperty("groupId")), S(e.GetProperty("authorId")), S(e.GetProperty("authorName")), S(e.GetProperty("text")),
        S(e.GetProperty("attachmentId")), S(e.GetProperty("attachmentName")), L(e.GetProperty("attachmentSize")),
        S(e.GetProperty("attachmentMime")), null, L(e.GetProperty("timestamp")), S(e.GetProperty("replyTo")), null, 0, false);

    private static Group GroupIn(JsonElement e) => new(Sx(e.GetProperty("id")), S(e.GetProperty("name")), Bx(e.GetProperty("key")),
        S(e.GetProperty("creatorId")), S(e.GetProperty("creatorName")), 1, null, 0, 0, I(e.GetProperty("memberCount")),
        L(e.GetProperty("membersUpdated")), I(e.GetProperty("kind")));

    private static Member MemberIn(JsonElement e) => new(Sx(e.GetProperty("groupId")), Sx(e.GetProperty("peerId")), S(e.GetProperty("name")),
        Bx(e.GetProperty("pub")), I(e.GetProperty("status")), L(e.GetProperty("joined")));

    private static List<Member> MembersIn(JsonElement e) => e.EnumerateArray().Select(MemberIn).ToList();

    private static void AssertMembers(JsonElement expected, IReadOnlyList<Member> actual)
    {
        var exp = expected.EnumerateArray().ToList();
        Assert.Equal(exp.Count, actual.Count);
        for (int i = 0; i < exp.Count; i++)
        {
            Assert.Equal(S(exp[i].GetProperty("groupId")), actual[i].GroupId);
            Assert.Equal(S(exp[i].GetProperty("peerId")), actual[i].PeerId);
            Assert.Equal(S(exp[i].GetProperty("name")) ?? "", actual[i].Name ?? "");
            Eq(Bx(exp[i].GetProperty("pub")), actual[i].Pub, "member pub");
            Assert.Equal(I(exp[i].GetProperty("status")), actual[i].Status);
            Assert.Equal(L(exp[i].GetProperty("joined")), actual[i].Joined);
        }
    }

    private static void AssertGroup(JsonElement exp, Group g)
    {
        Assert.Equal(S(exp.GetProperty("id")), g.Id);
        Assert.Equal(S(exp.GetProperty("name")), g.Name);
        Eq(Bx(exp.GetProperty("key")), g.Key, "group key");
        Assert.Equal(S(exp.GetProperty("creatorId")), g.CreatorId);
        Assert.Equal(S(exp.GetProperty("creatorName")), g.CreatorName);
        Assert.Equal(L(exp.GetProperty("membersUpdated")), g.MembersUpdated);
        Assert.Equal(I(exp.GetProperty("kind")), g.Kind);
        Assert.Equal(I(exp.GetProperty("memberCount")), g.MemberCount);
    }

    private static T[] Items<T>(string name, Func<JsonElement, T> f) => Root.GetProperty(name).EnumerateArray().Select(f).ToArray();

    // ---------- Protocol ----------
    [Fact]
    public void Protocol_Constants_MatchJava()
    {
        var fields = typeof(Protocol).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.FieldType == typeof(int) || f.FieldType == typeof(long))
            .GroupBy(f => f.Name.Replace("_", "").ToLowerInvariant())
            .ToDictionary(g => g.Key, g => Convert.ToInt64(g.First().IsLiteral ? g.First().GetRawConstantValue()! : g.First().GetValue(null)!));
        var missing = new List<string>();
        foreach (var p in Root.GetProperty("protocol").EnumerateObject())
        {
            string key = p.Name.Replace("_", "").ToLowerInvariant();
            if (!fields.TryGetValue(key, out long v)) missing.Add(p.Name);
            else Assert.True(v == p.Value.GetInt64(), $"{p.Name}: Java {p.Value.GetInt64()} / C# {v}");
        }
        Assert.True(missing.Count == 0, "chybí v C# Protocol: " + string.Join(", ", missing));
    }

    // ---------- příspěvky ----------
    [Fact]
    public void Posts()
    {
        foreach (var c in Root.GetProperty("posts").EnumerateArray())
        {
            Message m = MsgIn(c.GetProperty("in"));
            byte[] canonical = Bx(c.GetProperty("canonical")), javaPayload = Bx(c.GetProperty("payload")), javaSig = Bx(c.GetProperty("sig"));
            Eq(canonical, Codec.CanonicalPost(m), "canonicalPost");
            // stejné bajty se stejným podpisem
            Eq(javaPayload, Codec.EncodePostPayload(m, javaSig), "encodePostPayload(sig)");
            Eq(Bx(c.GetProperty("raw")), Codec.EncodePostPayload(m, javaSig).Prepend((byte)Protocol.GroupPost).ToArray(), "raw");
            // C# podpis => stejný rámec s výjimkou podpisu, Java ho ověří
            using var priv = Priv("A");
            byte[] cs = Codec.EncodePostPayload(m, priv);
            byte[] raw = Codec.EncodePost(m, priv);
            Assert.Equal((byte)Protocol.GroupPost, raw[0]);
            Eq(Strip(javaPayload, javaSig), Strip(cs, Codec.DecodePost(cs).Signature!), "post bez podpisu");
            Emit("post", cs, "A");
            // dekódování Java bajtů
            Message d = Codec.DecodePost(javaPayload);
            var dec = c.GetProperty("dec");
            Assert.Equal(S(dec.GetProperty("id")), d.Id);
            Assert.Equal(S(dec.GetProperty("groupId")), d.GroupId);
            Assert.Equal(S(dec.GetProperty("authorId")), d.AuthorId);
            Assert.Equal(S(dec.GetProperty("authorName")), d.AuthorName);
            Assert.Equal(S(dec.GetProperty("text")), d.Text);
            Assert.Equal(S(dec.GetProperty("replyTo")), d.ReplyTo);
            Assert.Equal(S(dec.GetProperty("attachmentId")), d.AttachmentId);
            Assert.Equal(S(dec.GetProperty("attachmentName")), d.AttachmentName);
            Assert.Equal(L(dec.GetProperty("attachmentSize")), d.AttachmentSize);
            Assert.Equal(S(dec.GetProperty("attachmentMime")), d.AttachmentMime);
            Assert.Equal(L(dec.GetProperty("timestamp")), d.Timestamp);
            Assert.Equal(I(dec.GetProperty("state")), d.State);
            Assert.True(d.Incoming && d.Group);
            using var pub = PubKey("A");
            Assert.True(Codec.VerifyPost(d, pub), "Java podpis příspěvku");
            Assert.True(Codec.VerifyPost(Codec.DecodePost(cs), pub), "C# podpis příspěvku");
        }
    }

    // ---------- pozvánky / členové ----------
    [Fact]
    public void GroupInvites()
    {
        foreach (var c in Root.GetProperty("invites").EnumerateArray())
        {
            Group g = GroupIn(c.GetProperty("group"));
            var ms = MembersIn(c.GetProperty("members"));
            string? intro = S(c.GetProperty("intro"));
            byte[] jp = Bx(c.GetProperty("payload")), js = Bx(c.GetProperty("sig"));
            using var priv = Priv("A");
            byte[] cs = Codec.EncodeInvite(g, ms, intro, priv);
            InviteData csd = Codec.DecodeInvite(cs);
            Eq(Strip(jp, js), Strip(cs, csd.Signature), "invite bez podpisu");
            Emit("invite", cs, "A");
            using var pub = PubKey("A");
            Assert.True(Codec.VerifyInvite(csd, pub));
            InviteData d = Codec.DecodeInvite(jp);
            Assert.True(Codec.VerifyInvite(d, pub), "Java podpis pozvánky");
            Eq(Bx(c.GetProperty("canonical")), Codec.InviteCanonical(d.Group, d.Members, d.Intro), "inviteCanonical");
            var dec = c.GetProperty("dec");
            AssertGroup(dec.GetProperty("group"), d.Group);
            AssertMembers(dec.GetProperty("members"), d.Members);
            Assert.Equal(S(dec.GetProperty("intro")), d.Intro);
            Assert.Equal(L(dec.GetProperty("updated")), d.Updated);
            Eq(Bx(dec.GetProperty("sig")), d.Signature, "sig");
        }
    }

    [Fact]
    public void MembersLists()
    {
        foreach (var c in Root.GetProperty("members").EnumerateArray())
        {
            Group g = GroupIn(c.GetProperty("group"));
            var ms = MembersIn(c.GetProperty("members"));
            byte[] jp = Bx(c.GetProperty("payload")), js = Bx(c.GetProperty("sig"));
            using var priv = Priv("B");
            byte[] cs = Codec.EncodeMembers(g, ms, priv);
            MembersData csd = Codec.DecodeMembers(cs);
            Eq(Strip(jp, js), Strip(cs, csd.Signature), "members bez podpisu");
            Emit("members", cs, "B");
            using var pub = PubKey("B");
            Assert.True(Codec.VerifyMembers(csd, pub));
            MembersData d = Codec.DecodeMembers(jp);
            Assert.True(Codec.VerifyMembers(d, pub), "Java podpis členů");
            Eq(Bx(c.GetProperty("canonical")), Codec.MembersCanonical(g, ms), "membersCanonical");
            var dec = c.GetProperty("dec");
            Assert.Equal(S(dec.GetProperty("groupId")), d.GroupId);
            Assert.Equal(L(dec.GetProperty("updated")), d.Updated);
            AssertMembers(dec.GetProperty("members"), d.Members);
            Assert.Equal(I(dec.GetProperty("kind")), d.Kind);
            Assert.Equal(S(dec.GetProperty("name")), d.Name);
        }
    }

    [Fact]
    public void Accepts()
    {
        foreach (var c in Root.GetProperty("accepts").EnumerateArray())
        {
            Member me = MemberIn(c.GetProperty("member"));
            Group g = new(Sx(c.GetProperty("groupId")), "x", new byte[32], "", "", 0, null, 0, 0, 0, 1);
            using var priv = Priv("A");
            byte[] cs = Codec.EncodeAccept(g, me, priv);
            byte[] jp = Bx(c.GetProperty("payload"));
            AcceptData csd = Codec.DecodeAccept(cs);
            Eq(Strip(jp, Bx(c.GetProperty("sig"))), Strip(cs, csd.Signature), "accept bez podpisu");
            Eq(Bx(c.GetProperty("canonical")), Codec.AcceptCanonical(g.Id, me), "acceptCanonical");
            Emit("accept", cs, "A");
            AcceptData d = Codec.DecodeAccept(jp);
            Assert.True(Codec.VerifyAccept(d), "Java podpis accept");
            Assert.True(Codec.VerifyAccept(csd));
            var dec = c.GetProperty("dec");
            Assert.Equal(S(dec.GetProperty("groupId")), d.GroupId);
            var mj = dec.GetProperty("member");
            Assert.Equal(S(mj.GetProperty("name")), d.Member.Name);
            Assert.Equal(L(mj.GetProperty("joined")), d.Member.Joined);
            Assert.Equal(I(mj.GetProperty("status")), d.Member.Status);
        }
    }

    [Fact]
    public void Leaves()
    {
        foreach (var c in Root.GetProperty("leaves").EnumerateArray())
        {
            string g = Sx(c.GetProperty("groupId")), p = Sx(c.GetProperty("peerId"));
            long ts = L(c.GetProperty("ts"));
            using var priv = Priv("A");
            byte[] cs = Codec.EncodeLeave(g, p, ts, priv);
            Eq(Strip(Bx(c.GetProperty("payload")), Bx(c.GetProperty("sig"))), Strip(cs, Codec.DecodeLeave(cs).Signature), "leave");
            Eq(Bx(c.GetProperty("canonical")), Codec.LeaveCanonical(g, p, ts), "leaveCanonical");
            Emit("leave", cs, "A");
            LeaveData d = Codec.DecodeLeave(Bx(c.GetProperty("payload")));
            using var pub = PubKey("A");
            Assert.True(Codec.VerifyLeave(d, pub));
            Assert.Equal(S(c.GetProperty("dec").GetProperty("peerId")), d.PeerId);
            Assert.Equal(ts, d.Timestamp);
        }
    }

    [Fact]
    public void Kicks()
    {
        foreach (var c in Root.GetProperty("kicks").EnumerateArray())
        {
            string g = Sx(c.GetProperty("groupId")), t = Sx(c.GetProperty("targetId")), a = Sx(c.GetProperty("actorId"));
            long ts = L(c.GetProperty("ts"));
            using var priv = Priv("A");
            byte[] cs = Codec.EncodeKick(g, t, a, ts, priv);
            Eq(Strip(Bx(c.GetProperty("payload")), Bx(c.GetProperty("sig"))), Strip(cs, Codec.DecodeKick(cs).Signature), "kick");
            Eq(Bx(c.GetProperty("canonical")), Codec.KickCanonical(g, t, a, ts), "kickCanonical");
            Emit("kick", cs, "A");
            KickData d = Codec.DecodeKick(Bx(c.GetProperty("payload")));
            using var pub = PubKey("A");
            Assert.True(Codec.VerifyKick(d, pub));
            Assert.Equal(t, d.TargetId);
            Assert.Equal(a, d.ActorId);
        }
    }

    [Fact]
    public void Deletes()
    {
        foreach (var c in Root.GetProperty("deletes").EnumerateArray())
        {
            bool grp = c.GetProperty("group").GetBoolean();
            string conv = Sx(c.GetProperty("convId")), mid = Sx(c.GetProperty("messageId")), a = Sx(c.GetProperty("actorId"));
            long ts = L(c.GetProperty("ts"));
            using var priv = Priv("A");
            byte[] cs = Codec.EncodeDelete(grp, conv, mid, a, ts, priv);
            Eq(Strip(Bx(c.GetProperty("payload")), Bx(c.GetProperty("sig"))), Strip(cs, Codec.DecodeDelete(cs).Signature), "delete");
            Eq(Bx(c.GetProperty("canonical")), Codec.DeleteCanonical(grp, conv, mid, a, ts), "deleteCanonical");
            Emit("delete", cs, "A");
            DeleteData d = Codec.DecodeDelete(Bx(c.GetProperty("payload")));
            using var pub = PubKey("A");
            Assert.True(Codec.VerifyDelete(d, pub));
            Assert.Equal(grp, d.Group);
            Assert.Equal(conv, d.ConvId);
        }
    }

    [Fact]
    public void HistoryMarkers()
    {
        foreach (var c in Root.GetProperty("history").EnumerateArray())
        {
            string g = Sx(c.GetProperty("groupId"));
            int n = I(c.GetProperty("count"));
            byte[] cs = Codec.EncodeHistoryMarker(g, n);
            Eq(Bx(c.GetProperty("payload")), cs, "history");
            Emit("history", cs, null);
            HistoryData d = Codec.DecodeHistoryMarker(Bx(c.GetProperty("payload")));
            Assert.Equal(g, d.GroupId);
            Assert.Equal(n, d.Count);
        }
    }

    [Fact]
    public void SyncRequests()
    {
        foreach (var c in Root.GetProperty("syncs").EnumerateArray())
        {
            var groups = c.GetProperty("groupIds").EnumerateArray().Select(Sx).ToList();
            var known = c.GetProperty("known").EnumerateArray()
                .Select(k => (IEnumerable<string>)k.EnumerateArray().Select(x => S(x)!).ToList()).ToList();
            byte[] cs = Codec.EncodeSyncRequest(groups, known);
            Eq(Bx(c.GetProperty("payload")), cs, "sync");
            Emit("sync", cs, null);
            var dec = Codec.DecodeSyncRequest(Bx(c.GetProperty("payload")));
            var exp = c.GetProperty("dec").EnumerateArray().ToList();
            Assert.Equal(exp.Count, dec.Count);
            for (int i = 0; i < exp.Count; i++)
            {
                Assert.Equal(S(exp[i].GetProperty("groupId")), dec[i].GroupId);
                Assert.Equal(SL(exp[i].GetProperty("knownIds")), dec[i].KnownIds);
            }
        }
    }

    private static Note NoteIn(JsonElement e) => new(Sx(e.GetProperty("id")), Sx(e.GetProperty("notebookId")),
        S(e.GetProperty("title")), S(e.GetProperty("content")), S(e.GetProperty("authorId")), S(e.GetProperty("authorName")),
        L(e.GetProperty("created")), L(e.GetProperty("updated")), e.GetProperty("deleted").GetBoolean());

    [Fact]
    public void Notes()
    {
        foreach (var c in Root.GetProperty("notes").EnumerateArray())
        {
            Note n = NoteIn(c.GetProperty("in"));
            Eq(Bx(c.GetProperty("canonical")), Codec.NoteCanonical(n), "noteCanonical");
            Eq(Bx(c.GetProperty("payloadFixedSig")), Codec.EncodeNotePayload(n, Bx(c.GetProperty("fixedSig"))), "encodeNotePayload");
            Eq(Bx(c.GetProperty("payload")), Codec.EncodeNotePayload(n, Bx(c.GetProperty("sig"))), "encodeNotePayload(javaSig)");
            using var priv = Priv("A");
            byte[] cs = Codec.EncodeNote(n, priv);
            Eq(Strip(Bx(c.GetProperty("payload")), Bx(c.GetProperty("sig"))), Strip(cs, Codec.DecodeNote(cs).Signature), "note");
            Emit("note", cs, "A");
            using var pub = PubKey("A");
            NoteData d = Codec.DecodeNote(Bx(c.GetProperty("payload")));
            Assert.True(Codec.VerifyNote(d, pub), "Java podpis poznámky");
            Assert.True(Codec.VerifyNote(Codec.DecodeNote(cs), pub));
            var dec = c.GetProperty("dec");
            Assert.Equal(S(dec.GetProperty("id")), d.Note.Id);
            Assert.Equal(S(dec.GetProperty("notebookId")), d.Note.NotebookId);
            Assert.Equal(S(dec.GetProperty("title")), d.Note.Title);
            Assert.Equal(S(dec.GetProperty("content")), d.Note.Content);
            Assert.Equal(S(dec.GetProperty("authorId")), d.Note.AuthorId);
            Assert.Equal(S(dec.GetProperty("authorName")), d.Note.AuthorName);
            Assert.Equal(L(dec.GetProperty("created")), d.Note.Created);
            Assert.Equal(L(dec.GetProperty("updated")), d.Note.Updated);
            Assert.Equal(dec.GetProperty("deleted").GetBoolean(), d.Note.Deleted);
        }
    }

    [Fact]
    public void PluginRecords()
    {
        using var priv = Priv("A");
        using var pub = PubKey("A");
        using var cizi = PubKey("B");
        var verze = new List<(long Updated, byte[] Digest)>();
        foreach (var c in Root.GetProperty("pluginRecords").EnumerateArray())
        {
            var r = new PluginRecord(Sx(c.GetProperty("space")), Sx(c.GetProperty("plugin")), Sx(c.GetProperty("collection")),
                Sx(c.GetProperty("key")), S(c.GetProperty("json")), L(c.GetProperty("updated")),
                c.GetProperty("deleted").GetBoolean(), Sx(c.GetProperty("authorId")), S(c.GetProperty("authorName")));
            byte[] java = Bx(c.GetProperty("payload"));
            Eq(Bx(c.GetProperty("canonical")), PluginCodec.Canonical(r), "plugin canonical");
            Eq(Bx(c.GetProperty("digest")), PluginCodec.Digest(r), "plugin digest");
            Eq(java, PluginCodec.EncodePayload(r, Bx(c.GetProperty("sig"))), "plugin payload");
            byte[] cs = PluginCodec.Encode(r, priv);
            Emit("plugin", cs, "A");
            Assert.True(PluginCodec.Verify(PluginCodec.Decode(cs), pub));
            PluginData d = PluginCodec.Decode(java);
            Assert.True(PluginCodec.Verify(d, pub), "Java podpis záznamu");
            Assert.False(PluginCodec.Verify(d, cizi), "cizí klíč");
            Assert.Equal(r.Position, d.Record.Position);
            Assert.Equal(r.Json, d.Record.Json);
            Assert.Equal(r.Updated, d.Record.Updated);
            Assert.Equal(r.Deleted, d.Record.Deleted);
            Assert.Equal(S(c.GetProperty("decAuthorName")), d.Record.AuthorName);
            verze.Add((r.Updated, PluginCodec.Digest(r)));
        }
        // Stejný čas, jiný obsah: pořadí je pevné a opačné při záměně stran.
        int p = PluginCodec.Compare(verze[0].Updated, verze[0].Digest, verze[1].Updated, verze[1].Digest);
        Assert.NotEqual(0, p);
        Assert.Equal(-p, PluginCodec.Compare(verze[1].Updated, verze[1].Digest, verze[0].Updated, verze[0].Digest));
        Assert.Equal(-1, PluginCodec.Compare(verze[0].Updated, verze[0].Digest, verze[2].Updated, verze[2].Digest));
    }

    [Fact]
    public void PluginSyncRequests()
    {
        foreach (var c in Root.GetProperty("pluginSyncs").EnumerateArray())
        {
            var known = c.GetProperty("known").EnumerateArray().Select(k => new PluginKnown(Sx(k.GetProperty("position")),
                L(k.GetProperty("updated")), Bx(k.GetProperty("digest")))).ToList();
            byte[] java = Bx(c.GetProperty("payload"));
            byte[] cs = PluginCodec.EncodeSync(new PluginSync(Sx(c.GetProperty("space")), Sx(c.GetProperty("plugin")),
                Sx(c.GetProperty("after")), Sx(c.GetProperty("until")), known));
            Eq(java, cs, "plugin sync");
            Emit("pluginsync", cs, null);
            Eq(java, PluginCodec.EncodeSync(PluginCodec.DecodeSync(java)), "plugin sync tam a zpět");
        }
    }

    [Fact]
    public void PluginBadFrames()
    {
        foreach (var c in Root.GetProperty("pluginBad").EnumerateArray())
        {
            byte[] p = Bx(c.GetProperty("payload"));
            if (S(c.GetProperty("kind")) == "data") Assert.ThrowsAny<IOException>(() => PluginCodec.Decode(p));
            else Assert.ThrowsAny<IOException>(() => PluginCodec.DecodeSync(p));
        }
    }

    [Fact]
    public void NoteSyncRequests()
    {
        foreach (var c in Root.GetProperty("noteSyncs").EnumerateArray())
        {
            var list = c.GetProperty("in").EnumerateArray().Select(s => new NoteSync(Sx(s.GetProperty("notebookId")),
                SL(s.GetProperty("ids")), s.GetProperty("updated").EnumerateArray().Select(L).ToList())).ToList();
            byte[] cs = Codec.EncodeNoteSyncRequest(list);
            Eq(Bx(c.GetProperty("payload")), cs, "noteSync");
            Emit("notesync", cs, null);
            var dec = Codec.DecodeNoteSyncRequest(Bx(c.GetProperty("payload")));
            var exp = c.GetProperty("dec").EnumerateArray().ToList();
            Assert.Equal(exp.Count, dec.Count);
            for (int i = 0; i < exp.Count; i++)
            {
                Assert.Equal(S(exp[i].GetProperty("notebookId")), dec[i].NotebookId);
                Assert.Equal(SL(exp[i].GetProperty("ids")), dec[i].Ids);
                Assert.Equal(exp[i].GetProperty("updated").EnumerateArray().Select(L).ToList(), dec[i].Updated);
            }
        }
    }

    // ---------- payloady z Engine.java ----------
    [Fact]
    public void Texts()
    {
        foreach (var c in Root.GetProperty("texts").EnumerateArray())
        {
            Message m = MsgIn(c.GetProperty("in"));
            Eq(Bx(c.GetProperty("payload")), Payloads.EncodeText(m), "text");
            var d = Payloads.DecodeText(Bx(c.GetProperty("payload")));
            var dec = c.GetProperty("dec");
            Assert.Equal(S(dec.GetProperty("id")), d.Id);
            Assert.Equal(S(dec.GetProperty("text")), d.Text);
            Assert.Equal(S(dec.GetProperty("attId")), d.AttachmentId);
            Assert.Equal(S(dec.GetProperty("attName")), d.AttachmentName);
            Assert.Equal(L(dec.GetProperty("attSize")), d.AttachmentSize);
            Assert.Equal(S(dec.GetProperty("attMime")), d.AttachmentMime);
            Assert.Equal(L(dec.GetProperty("ts")), d.Timestamp);
            Assert.Equal(S(dec.GetProperty("reply")), d.ReplyTo);
        }
    }

    [Fact]
    public void Receipts()
    {
        foreach (var c in Root.GetProperty("receipts").EnumerateArray())
        {
            string id = Sx(c.GetProperty("id"));
            string? t = S(c.GetProperty("transport"));
            byte[] jp = Bx(c.GetProperty("payload"));
            if (t != "legacy") Eq(jp, Payloads.EncodeReceipt(id, t), "receipt " + t);
            var d = Payloads.DecodeReceipt(jp);
            Assert.Equal(id, d.Id);
            Assert.Equal(I(c.GetProperty("flag")), d.Flag);
        }
    }

    [Fact]
    public void Contacts()
    {
        foreach (var c in Root.GetProperty("contacts").EnumerateArray())
        {
            byte[]? token = B(c.GetProperty("token"));
            string name = Sx(c.GetProperty("name"));
            int port = I(c.GetProperty("port"));
            var addrs = SL(c.GetProperty("addresses"));
            Eq(Bx(c.GetProperty("requestPayload")), Payloads.EncodeContactRequest(token, name, port, addrs), "contactRequest");
            Eq(Bx(c.GetProperty("acceptPayload")), Payloads.EncodeContactAccept(name, port, addrs), "contactAccept");
            var d = Payloads.DecodeContactRequest(Bx(c.GetProperty("requestPayload")));
            var dec = c.GetProperty("dec");
            Eq(Bx(dec.GetProperty("token")), d.Token, "token");
            Assert.Equal(S(dec.GetProperty("name")), d.Name);
            Assert.Equal(I(dec.GetProperty("port")), d.Port);
            Assert.Equal(SL(dec.GetProperty("addresses")), d.Addresses);
            var a = Payloads.DecodeContactAccept(Bx(c.GetProperty("acceptPayload")));
            Assert.Equal(S(dec.GetProperty("name")), a.Name);
            Assert.Equal(I(dec.GetProperty("port")), a.Port);
            Assert.Equal(SL(dec.GetProperty("addresses")), a.Addresses);
        }
        foreach (var c in Root.GetProperty("profiles").EnumerateArray())
        {
            Eq(Bx(c.GetProperty("payload")), Payloads.EncodeProfile(Sx(c.GetProperty("name"))), "profile");
            Assert.Equal(S(c.GetProperty("dec")), Payloads.DecodeProfile(Bx(c.GetProperty("payload"))));
        }
        Eq(new byte[] { 1 }, Payloads.EncodeContactDecline());
        Eq(new byte[] { 1 }, Payloads.EncodeContactRemoved());
    }

    [Fact]
    public void AppInfos()
    {
        foreach (var c in Root.GetProperty("appInfos").EnumerateArray())
        {
            Eq(Bx(c.GetProperty("payload")), Payloads.EncodeAppInfo(Sx(c.GetProperty("version")), I(c.GetProperty("code"))), "appInfo");
            var d = Payloads.DecodeAppInfo(Bx(c.GetProperty("payload")))!;
            Assert.Equal(S(c.GetProperty("dec").GetProperty("version")), d.VersionName);
            Assert.Equal(I(c.GetProperty("dec").GetProperty("code")), d.VersionCode);
        }
    }

    [Fact]
    public void Files()
    {
        foreach (var c in Root.GetProperty("files").EnumerateArray())
        {
            byte[] jp = Bx(c.GetProperty("payload"));
            string kind = Sx(c.GetProperty("kind"));
            switch (kind)
            {
                case "fileRequest":
                    {
                        string mid = Sx(c.GetProperty("messageId")); string? att = S(c.GetProperty("attachmentId"));
                        Eq(jp, Payloads.EncodeFileRequest(mid, att), kind);
                        var d = Payloads.DecodeFileRequest(jp);
                        Assert.Equal(mid, d.MessageId); Assert.Equal(att ?? "", d.AttachmentId);
                        break;
                    }
                case "fileChunk":
                    {
                        Eq(jp, Payloads.EncodeFileChunk(Sx(c.GetProperty("id")), I(c.GetProperty("seq")), Bx(c.GetProperty("chunk"))), kind);
                        var d = Payloads.DecodeFileChunk(jp);
                        Assert.Equal(I(c.GetProperty("seq")), d.Seq); Eq(Bx(c.GetProperty("chunk")), d.Chunk, "chunk");
                        break;
                    }
                case "fileEnd":
                    Eq(jp, Payloads.EncodeFileEnd(Sx(c.GetProperty("id")), Sx(c.GetProperty("hash"))), kind);
                    Assert.Equal(Sx(c.GetProperty("hash")), Payloads.DecodeFileEnd(jp).Hash);
                    break;
                case "fileError":
                    {
                        Eq(jp, Payloads.EncodeFileError(S(c.GetProperty("id")), Sx(c.GetProperty("reason"))), kind);
                        var d = Payloads.DecodeFileError(jp);
                        Assert.Equal(S(c.GetProperty("id")) ?? "", d.MessageId);
                        string rs = Sx(c.GetProperty("reason"));
                        Assert.StartsWith(d.Reason, rs, StringComparison.Ordinal);
                        Assert.True(System.Text.Encoding.UTF8.GetByteCount(d.Reason) <= 128 && d.Reason.Length > 0);
                        break;
                    }
                case "noteFileRequest":
                    Eq(jp, Payloads.EncodeNoteFileRequest(Sx(c.GetProperty("id"))), kind);
                    Assert.Equal(Sx(c.GetProperty("id")), Payloads.DecodeNoteFileRequest(jp).AttachmentId);
                    break;
                case "noteFileChunk":
                    {
                        Eq(jp, Payloads.EncodeNoteFileChunk(Sx(c.GetProperty("id")), I(c.GetProperty("seq")), Bx(c.GetProperty("chunk"))), kind);
                        var d = Payloads.DecodeNoteFileChunk(jp);
                        Assert.Equal(I(c.GetProperty("seq")), d.Seq); Eq(Bx(c.GetProperty("chunk")), d.Chunk, "chunk");
                        break;
                    }
                case "noteFileEnd":
                    Eq(jp, Payloads.EncodeNoteFileEnd(Sx(c.GetProperty("id")), Sx(c.GetProperty("hash"))), kind);
                    Assert.Equal(Sx(c.GetProperty("hash")), Payloads.DecodeNoteFileEnd(jp).Hash);
                    break;
                case "noteFileError":
                    {
                        Eq(jp, Payloads.EncodeNoteFileError(S(c.GetProperty("id")), Sx(c.GetProperty("reason"))), kind);
                        var d = Payloads.DecodeNoteFileError(jp);
                        Assert.Equal(S(c.GetProperty("id")) ?? "", d.AttachmentId);
                        Assert.Equal(Sx(c.GetProperty("reason")), d.Reason);
                        break;
                    }
                default: throw new InvalidOperationException(kind);
            }
        }
    }

    [Fact]
    public void Pairing_Commit_Codes_Payloads()
    {
        var all = Root.GetProperty("pairing").EnumerateArray().ToList();
        foreach (var c in all.Where(x => x.TryGetProperty("codeI", out _)))
        {
            byte[] pubI = Bx(c.GetProperty("pubI")), pubR = Bx(c.GetProperty("pubR")), nI = Bx(c.GetProperty("nI")), nR = Bx(c.GetProperty("nR"));
            Eq(Bx(c.GetProperty("commit")), PairCodes.Commit(pubI, nI), "commit");
            Assert.True(PairCodes.VerifyCommit(pubI, nI, Bx(c.GetProperty("commit"))));
            Assert.False(PairCodes.VerifyCommit(pubR, nI, Bx(c.GetProperty("commit"))));
            byte[] h = PairCodes.CodeHash(pubI, pubR, nI, nR);
            Eq(Bx(c.GetProperty("hash")), h, "hash");
            Assert.Equal(S(c.GetProperty("codeI")), PairCodes.SixDigits(h, 0));
            Assert.Equal(S(c.GetProperty("codeR")), PairCodes.SixDigits(h, 4));
            var r = PairCodes.Compute(pubI, pubR, nI, nR, true);
            Assert.Equal(S(c.GetProperty("codeI")), r.MyCode);
            Assert.Equal(S(c.GetProperty("codeR")), r.PeerCode);
            var r2 = PairCodes.Compute(pubI, pubR, nI, nR, false);
            Assert.Equal(S(c.GetProperty("codeR")), r2.MyCode);
        }
        Assert.Contains(all, x => x.TryGetProperty("codeI", out var ci) && ci.GetString()!.StartsWith("0"));
        var pay = all.First(x => x.TryGetProperty("payloads", out _));
        foreach (var p in pay.GetProperty("payloads").EnumerateArray())
        {
            byte[] commit = Bx(p.GetProperty("commit")), nonce = Bx(p.GetProperty("nonce"));
            var addrs = SL(p.GetProperty("addresses"));
            bool broken = p.TryGetProperty("broken", out _);
            if (!broken)
            {
                Eq(Bx(p.GetProperty("commitPayload")), Payloads.EncodePairCommit(commit, addrs), "pairCommit");
                Eq(Bx(p.GetProperty("noncePayload")), Payloads.EncodePairNonce(nonce, addrs), "pairNonce");
            }
            var dc = Payloads.DecodePairCommit(Bx(p.GetProperty("commitPayload")));
            Eq(commit, dc.Commit, "commit dec");
            Assert.Equal(SL(p.GetProperty("decAddresses")), dc.Addresses);
            if (!broken)
            {
                var dn = Payloads.DecodePairNonce(Bx(p.GetProperty("noncePayload")));
                Eq(nonce, dn.Nonce, "nonce dec");
                Assert.Equal(SL(p.GetProperty("decAddresses2")), dn.Addresses);
            }
        }
        Eq(Bx(pay.GetProperty("reveal")), Payloads.EncodePairReveal(Bx(all[0].GetProperty("nI"))), "pairReveal");
        Eq(Bx(pay.GetProperty("single")), Payloads.EncodePairCancel(), "pairCancel");
        Eq(Bx(pay.GetProperty("single")), Payloads.EncodePairConfirm(), "pairConfirm");
        Eq(Bx(all[0].GetProperty("nI")), Payloads.DecodePairReveal(Bx(pay.GetProperty("reveal"))).Nonce, "reveal dec");
    }

    [Fact]
    public void QrCheckCode_Vectors()
    {
        foreach (var c in Root.GetProperty("qrCheckCode").EnumerateArray())
        {
            byte[]? inviter = B(c.GetProperty("inviterPub"));
            byte[]? scanner = B(c.GetProperty("scannerPub"));
            string? expected = S(c.GetProperty("code"));
            Assert.Equal(expected, NotesOtuTom.Core.Engine.Engine.QrCheckCode(inviter, scanner));
        }
        Assert.Null(NotesOtuTom.Core.Engine.Engine.QrCheckCode(null, new byte[65]));
        Assert.Null(NotesOtuTom.Core.Engine.Engine.QrCheckCode(new byte[65], null));
    }

    // ---------- pozvánka (odkaz) ----------
    private static void AssertInvite(JsonElement dec, Invite p)
    {
        Assert.Equal(S(dec.GetProperty("name")), p.Name);
        Assert.Equal(I(dec.GetProperty("port")), p.Port);
        Assert.Equal(L(dec.GetProperty("created")), p.Created);
        Eq(Bx(dec.GetProperty("token")), p.Token, "token");
        Assert.Equal(SL(dec.GetProperty("addresses")), p.Addresses);
        Eq(B(dec.GetProperty("replyToken")), p.ReplyToken, "replyToken");
    }

    [Fact]
    public void InviteLinks()
    {
        foreach (var c in Root.GetProperty("inviteLinks").EnumerateArray())
        {
            byte[] pub = Pub("A");
            var inv = new Invite(Crypto.PeerId(pub), pub, S(c.GetProperty("name")), I(c.GetProperty("port")),
                SL(c.GetProperty("addresses")), B(c.GetProperty("token")), L(c.GetProperty("created")), B(c.GetProperty("replyToken")));
            string text = Sx(c.GetProperty("text"));
            Assert.Equal(text, inv.Encode());
            Assert.Equal(c.GetProperty("isResponse").GetBoolean(), inv.IsResponse());
            var p = Invite.Parse(text);
            var dec = c.GetProperty("dec");
            Assert.Equal(S(dec.GetProperty("peerId")), p.PeerId);
            Eq(Bx(dec.GetProperty("pub")), p.Pub, "pub");
            AssertInvite(dec, p);
            Assert.Equal(text, p.Encode());
            EmitText("invitelink", inv.Encode());
        }
    }

    [Fact]
    public void InviteCreate_Normalizes()
    {
        foreach (var c in Root.GetProperty("inviteCreate").EnumerateArray())
        {
            byte[]? rt = c.TryGetProperty("replyToken", out var r) ? B(r) : null;
            var raw = c.GetProperty("addresses").EnumerateArray().Select(S).ToList();
            var inv = Invite.Create(Pub("A"), S(c.GetProperty("name")), 47821, raw!, null, rt);
            var dec = c.GetProperty("dec");
            Assert.Equal(S(dec.GetProperty("name")), inv.Name);
            Assert.Equal(SL(dec.GetProperty("addresses")), inv.Addresses);
            Assert.Equal(S(dec.GetProperty("peerId")), inv.PeerId);
        }
    }

    [Fact]
    public void InviteBad_And_Lenient()
    {
        foreach (var c in Root.GetProperty("inviteBad").EnumerateArray())
        {
            string text = Sx(c.GetProperty("text")), label = Sx(c.GetProperty("label"));
            var dec = c.GetProperty("dec");
            // bod mimo křivku: JDK ho přijme, C# (záměrně přísnější, Crypto.DecodePublic) ne
            if (dec.ValueKind == JsonValueKind.Null || label == "bod mimo křivku")
                Assert.True(Throws(() => Invite.Parse(text)), "má selhat: " + label);
            else
            {
                var p = Invite.Parse(text);
                AssertInvite(dec, p);
            }
        }
        static bool Throws(Action a)
        {
            try { a(); return false; } catch (Exception) { return true; }
        }
    }

    // ---------- discovery ----------
    private static void AssertDisc(JsonElement dec, DiscoveryPacket? p)
    {
        if (dec.ValueKind == JsonValueKind.Null) { Assert.Null(p); return; }
        Assert.NotNull(p);
        Assert.Equal(S(dec.GetProperty("id")), p!.PeerId);
        Assert.Equal(S(dec.GetProperty("name")), p.Name);
        Assert.Equal(I(dec.GetProperty("port")), p.Port);
        Assert.Equal(L(dec.GetProperty("ts")), p.Timestamp);
        Assert.Equal(SL(dec.GetProperty("addresses")), p.Addresses);
    }

    [Fact]
    public void Discovery_Packets()
    {
        foreach (var c in Root.GetProperty("discovery").EnumerateArray())
        {
            byte[] jp = Bx(c.GetProperty("packet"));
            var addrs = SL(c.GetProperty("addresses"));
            Eq(jp, DiscoveryPacket.Encode(Sx(c.GetProperty("id")), S(c.GetProperty("name")), I(c.GetProperty("port")),
                L(c.GetProperty("ts")), addrs), "discovery");
            AssertDisc(c.GetProperty("dec"), DiscoveryPacket.Decode(jp));
        }
        foreach (var c in Root.GetProperty("discoveryDecode").EnumerateArray())
            AssertDisc(c.GetProperty("dec"), DiscoveryPacket.Decode(Bx(c.GetProperty("packet"))));
    }

    // ---------- mutace a limity: přijmout / odmítnout stejně jako Java ----------
    private static readonly Dictionary<string, Action<byte[]>> Decoders = new()
    {
        ["post"] = p => Codec.DecodePost(p),
        ["invite"] = p => Codec.DecodeInvite(p),
        ["members"] = p => Codec.DecodeMembers(p),
        ["accept"] = p => Codec.DecodeAccept(p),
        ["leave"] = p => Codec.DecodeLeave(p),
        ["kick"] = p => Codec.DecodeKick(p),
        ["delete"] = p => Codec.DecodeDelete(p),
        ["history"] = p => Codec.DecodeHistoryMarker(p),
        ["sync"] = p => Codec.DecodeSyncRequest(p),
        ["note"] = p => Codec.DecodeNote(p),
        ["notesync"] = p => Codec.DecodeNoteSyncRequest(p),
        ["text"] = p => Payloads.DecodeText(p),
        ["receipt"] = p => Payloads.DecodeReceipt(p),
        ["contactreq"] = p => Payloads.DecodeContactRequest(p),
        ["contactacc"] = p => Payloads.DecodeContactAccept(p),
        ["profile"] = p => Payloads.DecodeProfile(p),
        ["appinfo"] = p => { if (Payloads.DecodeAppInfo(p) is null) throw new IOException("ignored"); },
        ["filereq"] = p => Payloads.DecodeFileRequest(p),
        ["filechunk"] = p => Payloads.DecodeFileChunk(p),
        ["fileend"] = p => Payloads.DecodeFileEnd(p),
        ["fileerror"] = p => Payloads.DecodeFileError(p),
        ["notefilereq"] = p => Payloads.DecodeNoteFileRequest(p),
        ["notefilechunk"] = p => Payloads.DecodeNoteFileChunk(p),
        ["notefileend"] = p => Payloads.DecodeNoteFileEnd(p),
        ["notefileerror"] = p => Payloads.DecodeNoteFileError(p),
        ["paircommit"] = p => Payloads.DecodePairCommit(p),
        ["pairnonce"] = p => Payloads.DecodePairNonce(p),
        ["pairreveal"] = p => Payloads.DecodePairReveal(p),
        ["discovery"] = p => { if (DiscoveryPacket.Decode(p) is null) throw new IOException("null"); },
        ["invitelink"] = p => Invite.Parse(System.Text.Encoding.UTF8.GetString(p)),
    };

    private static bool Accepted(string kind, byte[] payload)
    {
        try { Decoders[kind](payload); return true; }
        catch (Exception) { return false; }
    }

    /// <summary>Stejná posloupnost mutací jako GenCodecVectors.mutants.</summary>
    private static IEnumerable<byte[]> Mutants(byte[] b)
    {
        int n = b.Length;
        for (int len = 0; len < n; len++)
        {
            if (len > 200 && len < n - 8) continue;
            yield return b[..len];
        }
        for (int off = 0; off < Math.Min(n, 150); off++)
            foreach (int mask in new[] { 0xFF, 0x01, 0x80 })
            {
                byte[] x = (byte[])b.Clone();
                x[off] ^= (byte)mask;
                yield return x;
            }
        foreach (int k in new[] { 1, 2, 5 })
        {
            byte[] x = new byte[n + k];
            b.CopyTo(x, 0);
            yield return x;
        }
        byte[] ff = new byte[n + 1];
        b.CopyTo(ff, 0);
        ff[n] = 0xFF;
        yield return ff;
    }

    /// <summary>JDK (na rozdíl od Androidu a C#) nekontroluje, že bod leží na křivce; takové mutace C# právem odmítá.</summary>
    private static bool PubOffCurve(byte[] link)
    {
        try
        {
            string s = System.Text.Encoding.UTF8.GetString(link).Trim();
            byte[] raw = Crypto.Unb64(s[Invite.PREFIX.Length..].Trim());
            using var k = Crypto.DecodePublic(raw[1..(1 + Crypto.PubLen)]);
            return false;
        }
        catch (Exception) { return true; }
    }

    [Fact]
    public void Mutations_Accept_Reject_LikeJava()
    {
        var problems = new List<string>();
        int total = 0;
        foreach (var c in Root.GetProperty("fuzz").EnumerateArray())
        {
            string kind = Sx(c.GetProperty("kind"));
            byte[] baseBytes = Bx(c.GetProperty("base"));
            string bits = Sx(c.GetProperty("bits"));
            int i = 0;
            foreach (byte[] mu in Mutants(baseBytes))
            {
                bool expected = bits[i] == '1';
                bool actual = Accepted(kind, mu);
                if (actual != expected && !(kind == "invitelink" && expected && PubOffCurve(mu)) && problems.Count < 40)
                    problems.Add($"{kind} mutace #{i} (délka {mu.Length}): Java {(expected ? "přijal" : "odmítl")}, C# opak; {Hx(mu)[..Math.Min(80, mu.Length * 2)]}");
                i++;
                total++;
            }
            Assert.Equal(bits.Length, i);
        }
        Assert.True(problems.Count == 0, $"z {total}:\n" + string.Join("\n", problems));
    }

    [Fact]
    public void Limits_Accept_Reject_LikeJava()
    {
        var problems = new List<string>();
        foreach (var c in Root.GetProperty("limits").EnumerateArray())
        {
            string kind = Sx(c.GetProperty("kind"));
            byte[] p = Bx(c.GetProperty("payload"));
            bool expected = c.GetProperty("accepted").GetBoolean();
            if (Accepted(kind, p) != expected)
                problems.Add($"{kind} (délka {p.Length}): Java {(expected ? "přijal" : "odmítl")}, C# opak; {Hx(p)[..Math.Min(60, p.Length * 2)]}");
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }
}
