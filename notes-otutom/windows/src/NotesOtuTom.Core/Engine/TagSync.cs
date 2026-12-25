using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace NotesOtuTom.Core.Engine;

/// <summary>
/// Společné štítky všech mých zařízení (0.9.33): stav štítků, slučování a rámce. Platí novější změna.
/// Smazaný (přejmenovaný) štítek platí i pro starší přiřazení, která dorazí až po něm.
/// Totéž v Javě (core/TagSync.java), společné případy windows/vectors/tag-sync.json, popis windows/spec/07-stitky.md.
/// </summary>
public static class TagSync
{
    /// <summary>Přiřazení ke zprávě, k poznámce, k záznamu doplňku (od 0.9.37, id prostor/doplněk/kolekce/klíč) a samotný název v seznamu.</summary>
    public const char Message = 'm', Note = 'n', Plugin = 'd', Name = 't';
    /// <summary>Čas štítků z doby před synchronizací: při prvním spojení se jen sloučí.</summary>
    public const long Legacy = 1;
    public const int Buckets = 256, DataRows = 40, MaxKnown = 2000;
    public const long MaxAhead = 24L * 3600 * 1000;

    /// <summary>Druhy rámce TAG_STATE.</summary>
    public const int Sum = 0, Sums = 1, KnownList = 2, Want = 3;

    public sealed class Row
    {
        public char Kind { get; }
        public string Id { get; }
        public string Tag { get; }
        public string Key { get; }
        /// <summary>Jen u smazaného názvu: na co se přejmenoval.</summary>
        public string To { get; }
        public long Updated { get; }
        public bool Deleted { get; }

        public Row(char kind, string id, string tag, string? to, long updated, bool deleted)
        {
            Kind = kind;
            Id = kind == Name ? "" : id;
            Tag = tag;
            Key = TagSync.Key(tag);
            To = kind == Name && deleted && to != null ? to : "";
            Updated = updated;
            Deleted = deleted;
        }

        public string Pos() => TagSync.Pos(Kind, Id, Key);

        public long Hash() => BinaryPrimitives.ReadInt64BigEndian(
            Sha(Kind + "\0" + Id + "\0" + Tag + "\0" + To + "\0" + Updated.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + "\0" + (Deleted ? "1" : "0")));
    }

    /// <summary>Uložený stav; Put zároveň promítne změnu do zobrazovaných štítků.</summary>
    public interface IStore
    {
        Row? Get(string pos);
        void Put(Row r);
        /// <summary>Platná přiřazení štítku (bez názvu samotného).</summary>
        List<Row> Assigned(string key);
    }

    /// <summary>Štítek bez ohledu na velikost písmen; po znacích, aby vyšel stejně v Javě i v C#.</summary>
    public static string Key(string tag) => string.Create(tag.Length, tag, static (c, t) =>
    {
        for (int i = 0; i < c.Length; i++) c[i] = t[i] == '\u0130' ? 'i' : char.ToLowerInvariant(t[i]);
    });

    public static string Pos(char kind, string id, string key) =>
        Convert.ToHexString(Sha(kind + "\0" + id + "\0" + key), 0, 16).ToLowerInvariant();

    /// <summary>Která verze platí: novější, při shodě smazaná, pak podle textu.</summary>
    public static int Compare(Row a, Row b)
    {
        if (a.Updated != b.Updated) return a.Updated < b.Updated ? -1 : 1;
        if (a.Deleted != b.Deleted) return a.Deleted ? 1 : -1;
        int c = string.CompareOrdinal(a.Tag, b.Tag);
        return c != 0 ? c : string.CompareOrdinal(a.To, b.To);
    }

    public static bool Valid(Row r, long now) =>
        (r.Kind == Name || r.Kind is Message or Note or Plugin && r.Id.Length > 0 && r.Id.Length <= IdMax(r.Kind))
        && r.Tag.Trim().Length > 0 && r.Tag.Length <= TagList.MaxLength && r.To.Length <= TagList.MaxLength
        && r.Updated > 0 && r.Updated <= now + MaxAhead;

    private static int IdMax(char kind) => kind == Plugin ? 255 : 64;

    /// <summary>Zapíše změnu, pokud je novější; do changed přidá vše, co se tím změnilo.</summary>
    public static void Apply(IStore s, Row r, List<Row> changed)
    {
        Row? old = s.Get(r.Pos());
        if (old != null && Compare(r, old) <= 0) return;
        if (r.Kind != Name && !r.Deleted)
        {
            Row? name = s.Get(Pos(Name, "", r.Key));
            if (name is { Deleted: true } && name.Updated > r.Updated)
            {
                Apply(s, new Row(r.Kind, r.Id, r.Tag, "", name.Updated, true), changed);
                if (name.To.Length > 0) Apply(s, new Row(r.Kind, r.Id, name.To, "", name.Updated, false), changed);
                return;
            }
        }
        s.Put(r);
        changed.Add(r);
        if (r.Kind != Name || !r.Deleted) return;
        foreach (Row x in s.Assigned(r.Key))
        {
            if (x.Updated >= r.Updated) continue;
            Apply(s, new Row(x.Kind, x.Id, x.Tag, "", r.Updated, true), changed);
            if (r.To.Length > 0) Apply(s, new Row(x.Kind, x.Id, r.To, "", r.Updated, false), changed);
        }
    }

    // ---------------- místní změny ----------------

    /// <summary>Založí název, když v seznamu není; vrátí jeho platnou podobu.</summary>
    public static string EnsureName(IStore s, string tag, long at, List<Row> changed)
    {
        Row? n = s.Get(Pos(Name, "", Key(tag)));
        if (n is { Deleted: false }) return n.Tag;
        Apply(s, new Row(Name, "", tag, "", at, false), changed);
        return tag;
    }

    public static void Set(IStore s, char kind, string id, string tag, bool on, long at, List<Row> changed)
    {
        if (on) tag = EnsureName(s, tag, at, changed);
        Row? old = s.Get(Pos(kind, id, Key(tag)));
        if (old == null ? !on : old.Deleted == !on) return;
        Apply(s, new Row(kind, id, tag, "", at, !on), changed);
    }

    /// <summary>
    /// Převezme štítek, který si doplněk dosud vedl sám. Opakování nic nezmění a štítek, o kterém se už rozhodlo, nechá být.
    /// Čas Legacy: dvě zařízení převedená zvlášť skončí stejně. Přejmenovaný název se převezme pod novým, dřív smazaný se obnoví, aby se štítek neztratil.
    /// </summary>
    public static void Adopt(IStore s, char kind, string id, string tag, long at, List<Row> changed)
    {
        if (s.Get(Pos(kind, id, Key(tag))) != null) return;
        Row? n = s.Get(Pos(Name, "", Key(tag)));
        bool renamed = n is { Deleted: true, To.Length: > 0 };
        long when = n is { Deleted: true } && !renamed ? at : Legacy;
        if (!renamed) EnsureName(s, tag, when, changed);
        Apply(s, new Row(kind, id, tag, "", when, false), changed);
    }

    /// <summary>Přejmenuje všude (existující cíl = sloučení); to = null štítek smaže.</summary>
    public static void Replace(IStore s, string tag, string? to, long at, List<Row> changed)
    {
        if (to != null && Key(to) == Key(tag))
        {
            Apply(s, new Row(Name, "", to, "", at, false), changed);
            return;
        }
        string target = to == null ? "" : EnsureName(s, to, at, changed);
        Apply(s, new Row(Name, "", tag, target, at, true), changed);
    }

    // ---------------- rámce ----------------

    public sealed record Known(string Pos, long Updated, long Hash);

    /// <summary>Rámec TAG_STATE; podle What je vyplněno jen to, co k němu patří.</summary>
    public sealed class State
    {
        public int What;
        public long[] SumValues = Array.Empty<long>();
        public int Bucket;
        public List<Known> KnownRows = new();
        public List<string> WantRows = new();
    }

    public static int BucketOf(string pos) => Convert.ToInt32(pos[..2], 16);

    public static byte[] EncodeSums(long[] sums)
    {
        BufOut b = new BufOut(0).U8(1).U8(sums.Length == 1 ? Sum : Sums);
        foreach (long x in sums) b.I64(x);
        return CodecUtil.DropType(b.Finish());
    }

    public static byte[] EncodeKnown(int bucket, IReadOnlyList<Known> known)
    {
        int n = Math.Min(known.Count, MaxKnown);
        BufOut b = new BufOut(0).U8(1).U8(KnownList).U8(bucket).U16(n);
        foreach (Known k in known.Take(n)) b.Raw(Convert.FromHexString(k.Pos)).I64(k.Updated).I64(k.Hash);
        return CodecUtil.DropType(b.Finish());
    }

    public static byte[] EncodeWant(IReadOnlyList<string> want)
    {
        BufOut b = new BufOut(0).U8(1).U8(Want).U16(want.Count);
        foreach (string p in want) b.Raw(Convert.FromHexString(p));
        return CodecUtil.DropType(b.Finish());
    }

    public static State DecodeState(byte[] payload)
    {
        var r = new BufIn(payload);
        if (r.U8() != 1) throw new IOException("tag state version");
        var s = new State { What = r.U8() };
        if (s.What is Sum or Sums)
        {
            s.SumValues = new long[s.What == Sum ? 1 : Buckets];
            for (int i = 0; i < s.SumValues.Length; i++) s.SumValues[i] = r.I64();
        }
        else if (s.What == KnownList)
        {
            s.Bucket = r.U8();
            int n = r.U16();
            if (n > MaxKnown) throw new IOException("too many tags");
            for (int i = 0; i < n; i++)
            {
                var k = new Known(Hex(r.Fixed(16)), r.I64(), r.I64());
                if (BucketOf(k.Pos) != s.Bucket) throw new IOException("tag bucket");
                s.KnownRows.Add(k);
            }
        }
        else if (s.What == Want)
        {
            int n = r.U16();
            if (n > MaxKnown) throw new IOException("too many tags");
            for (int i = 0; i < n; i++) s.WantRows.Add(Hex(r.Fixed(16)));
        }
        else
        {
            throw new IOException("tag state kind");
        }
        r.RequireEnd();
        return s;
    }

    /// <summary>Nejvýš DataRows řádků – malé rámce projdou i přes Bluetooth mezi zprávami.</summary>
    public static byte[] EncodeRows(IReadOnlyCollection<Row> rows)
    {
        BufOut b = new BufOut(0).U8(1).U16(rows.Count);
        foreach (Row r in rows)
            b.U8(r.Kind).Str(r.Id, IdMax(r.Kind)).Str(r.Tag, 255).Str(r.To, 255).I64(r.Updated).U8(r.Deleted ? 1 : 0);
        return CodecUtil.DropType(b.Finish());
    }

    public static List<Row> DecodeRows(byte[] payload)
    {
        var r = new BufIn(payload);
        if (r.U8() != 1) throw new IOException("tag data version");
        int n = r.U16();
        if (n > MaxKnown) throw new IOException("too many tags");
        var rows = new List<Row>();
        for (int i = 0; i < n; i++)
        {
            char kind = (char)r.U8();
            rows.Add(new Row(kind, r.Str(IdMax(kind)), r.Str(255), r.Str(255), r.I64(), r.U8() != 0));
        }
        r.RequireEnd();
        return rows;
    }

    private static string Hex(byte[] b) => Convert.ToHexString(b).ToLowerInvariant();

    private static byte[] Sha(string s) => SHA256.HashData(Encoding.UTF8.GetBytes(s));
}
