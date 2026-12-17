using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace NotesOtuTom.Core;

/// <summary>Jeden záznam tabulky doplňku (PluginRecord.java).</summary>
public sealed class PluginRecord
{
    public string SpaceId { get; }
    public string PluginId { get; }
    public string Collection { get; }
    public string Key { get; }
    public string Json { get; }
    public long Updated { get; }
    public bool Deleted { get; }
    public string AuthorId { get; }
    public string AuthorName { get; }

    public PluginRecord(string spaceId, string pluginId, string collection, string key, string? json,
        long updated, bool deleted, string authorId, string? authorName)
    {
        SpaceId = spaceId;
        PluginId = pluginId;
        Collection = collection;
        Key = key;
        // Smazaný záznam obsah nikdy nenese.
        Json = deleted ? "" : json ?? "";
        Updated = updated;
        Deleted = deleted;
        AuthorId = authorId;
        AuthorName = authorName ?? "";
    }

    /// <summary>Pořadí záznamů v úsecích synchronizace (jen ASCII, porovnávat ordinálně).</summary>
    public string Position => Collection + "/" + Key;
}

/// <summary>Dekódovaný záznam doplňku s podpisem.</summary>
public sealed record PluginData(PluginRecord Record, byte[] Signature);

/// <summary>Známá verze záznamu v žádosti o synchronizaci.</summary>
public sealed record PluginKnown(string Position, long Updated, byte[] Digest);

/// <summary>Známé verze v úseku (After, Until]; prázdné = od začátku / do konce.</summary>
public sealed record PluginSync(string SpaceId, string PluginId, string After, string Until, IReadOnlyList<PluginKnown> Known)
{
    public bool Covers(string position) => string.CompareOrdinal(position, After) > 0
        && (Until.Length == 0 || string.CompareOrdinal(position, Until) <= 0);
}

/// <summary>Kódování dat doplňků, bajtově shodné s PluginCodec.java.</summary>
public static class PluginCodec
{
    private const string Domain = "vatra/plugin/1";
    public const int DigestLen = 8;

    private static readonly Regex PluginRe = new(@"\A[a-z0-9][a-z0-9.-]{0,63}\z", RegexOptions.CultureInvariant);
    private static readonly Regex CollectionRe = new(@"\A[a-z0-9_]{1,32}\z", RegexOptions.CultureInvariant);
    private static readonly Regex KeyRe = new(@"\A[A-Za-z0-9_.:-]{1,100}\z", RegexOptions.CultureInvariant);

    public static bool ValidPlugin(string? s) => s is not null && PluginRe.IsMatch(s);
    public static bool ValidCollection(string? s) => s is not null && CollectionRe.IsMatch(s);
    public static bool ValidKey(string? s) => s is not null && KeyRe.IsMatch(s);

    public static byte[] Encode(PluginRecord r, ECDsa priv) => EncodePayload(r, Crypto.Sign(priv, Canonical(r)));

    public static byte[] EncodePayload(PluginRecord r, byte[] signature)
    {
        Check(r);
        return CodecUtil.DropType(Fields(new BufOut(0).U8(1), r).Bytes(signature).Finish());
    }

    public static PluginData Decode(byte[] payload)
    {
        var input = new BufIn(payload);
        if (input.U8() != 1) throw new IOException("plugin version");
        string space = input.Str(64);
        string plugin = input.Str(Protocol.MaxPluginId);
        string collection = input.Str(Protocol.MaxPluginCollection);
        string key = input.Str(Protocol.MaxPluginKey);
        string json = input.LStr(Protocol.MaxPluginJson);
        long updated = input.I64();
        int deleted = input.U8();
        if (deleted > 1 || (deleted == 1 && json.Length != 0)) throw new IOException("plugin deleted");
        string authorId = input.Str(64);
        string authorName = input.Str(Protocol.MaxName);
        byte[] sig = input.Bytes(200);
        input.RequireEnd();
        var r = new PluginRecord(space, plugin, collection, key, json, updated, deleted == 1, authorId, authorName);
        Check(r);
        return new PluginData(r, sig);
    }

    public static bool Verify(PluginData d, ECDsa authorPub)
    {
        try
        {
            return Crypto.Verify(authorPub, Canonical(d.Record), d.Signature);
        }
        catch
        {
            return false;
        }
    }

    public static byte[] Canonical(PluginRecord r)
    {
        Check(r);
        return Fields(new BufOut(0).Str(Domain, 64).U8(1), r).Finish();
    }

    /// <summary>Otisk obsahu: rozhoduje při shodném čase a pozná rozdílné verze.</summary>
    public static byte[] Digest(PluginRecord r) => Crypto.Sha256(Canonical(r))[..DigestLen];

    /// <summary>Pořadí verzí: čas, pak otisk (bez znaménka). Na všech zařízeních vyjde stejně.</summary>
    public static int Compare(long updatedA, byte[] digestA, long updatedB, byte[] digestB)
        => updatedA != updatedB
            ? (updatedA < updatedB ? -1 : 1)
            : Math.Sign(digestA.AsSpan(0, DigestLen).SequenceCompareTo(digestB.AsSpan(0, DigestLen)));

    private static BufOut Fields(BufOut b, PluginRecord r) => b
        .Str(r.SpaceId, 64).Str(r.PluginId, Protocol.MaxPluginId)
        .Str(r.Collection, Protocol.MaxPluginCollection).Str(r.Key, Protocol.MaxPluginKey)
        .LStr(r.Json, Protocol.MaxPluginJson)
        .I64(r.Updated).U8(r.Deleted ? 1 : 0)
        .Str(r.AuthorId, 64).Str(r.AuthorName, Protocol.MaxName);

    /// <summary>Nic se tiše nezkracuje: oříznutý JSON nebo klíč by poškodil data.</summary>
    private static void Check(PluginRecord r)
    {
        if (!CodecUtil.IsHex32(r.SpaceId) || !CodecUtil.IsHex32(r.AuthorId)) throw new IOException("plugin ids");
        if (!ValidPlugin(r.PluginId)) throw new IOException("plugin id");
        if (!ValidCollection(r.Collection)) throw new IOException("plugin collection");
        if (!ValidKey(r.Key)) throw new IOException("plugin key");
        if (r.Json.Length > Protocol.MaxPluginJson) throw new IOException("plugin json size");
        if (r.Updated <= 0) throw new IOException("plugin time");
    }

    // ---------------- synchronizace ----------------

    public static byte[] EncodeSync(PluginSync s)
    {
        CheckSync(s);
        var b = new BufOut(0).U8(1).Str(s.SpaceId, 64).Str(s.PluginId, Protocol.MaxPluginId)
            .Str(s.After, 255).Str(s.Until, 255).U16(s.Known.Count);
        foreach (var k in s.Known) b.Str(k.Position, 255).I64(k.Updated).Raw(k.Digest);
        return CodecUtil.DropType(b.Finish());
    }

    public static PluginSync DecodeSync(byte[] payload)
    {
        var input = new BufIn(payload);
        if (input.U8() != 1) throw new IOException("plugin sync version");
        string space = input.Str(64);
        string plugin = input.Str(Protocol.MaxPluginId);
        string after = input.Str(255);
        string until = input.Str(255);
        int n = input.U16();
        if (n > Protocol.MaxPluginSync) throw new IOException("too many plugin records");
        var known = new List<PluginKnown>(n);
        for (int i = 0; i < n; i++)
        {
            string position = input.Str(255);
            long updated = input.I64();
            known.Add(new PluginKnown(position, updated, input.Fixed(DigestLen)));
        }
        input.RequireEnd();
        var s = new PluginSync(space, plugin, after, until, known);
        CheckSync(s);
        return s;
    }

    private static void CheckSync(PluginSync s)
    {
        if (!CodecUtil.IsHex32(s.SpaceId)) throw new IOException("plugin space");
        if (!ValidPlugin(s.PluginId)) throw new IOException("plugin id");
        if (s.Known.Count > Protocol.MaxPluginSync) throw new IOException("too many plugin records");
        if (s.After.Length != 0 && !ValidPosition(s.After)) throw new IOException("plugin range");
        if (s.Until.Length != 0 && (!ValidPosition(s.Until) || string.CompareOrdinal(s.Until, s.After) <= 0))
            throw new IOException("plugin range");
        string last = s.After;
        foreach (var k in s.Known)
        {
            // Vzestupně a bez opakování, vždy uvnitř úseku.
            if (!ValidPosition(k.Position) || !s.Covers(k.Position) || string.CompareOrdinal(k.Position, last) <= 0
                || k.Digest.Length != DigestLen) throw new IOException("plugin position");
            last = k.Position;
        }
    }

    private static bool ValidPosition(string p)
    {
        int i = p.IndexOf('/');
        return i > 0 && ValidCollection(p[..i]) && ValidKey(p[(i + 1)..]);
    }
}
