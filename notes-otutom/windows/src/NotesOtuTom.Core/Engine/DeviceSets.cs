using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using NotesOtuTom.Core.Net;

namespace NotesOtuTom.Core.Engine;

/// <summary>
/// Sady zařízení (0.9.45): komu se co sdílí najednou. Stav se synchronizuje jen mezi mými zařízeními, platí novější změna.
/// Sada Mine = moje zařízení (označená oboustranně), její zařízení se neukládají. Stejně core/DeviceSets.java,
/// společné případy vectors/device-sets.json, popis spec/09-sady-zarizeni.md.
/// </summary>
public static class DeviceSets
{
    /// <summary>Sada, její zařízení, co sdílí, ruční odebrání (id = skupina/zařízení), které sada nevrátí, a přímý přístup vedle sady (0.9.54).</summary>
    public const char Set = 's', Device = 'd', Share = 'g', Except = 'x', Direct = 'p';
    public const string Mine = "mine";
    public const int DataRows = 40, MaxRows = 2000, MaxName = 64;
    private const int SumFrame = 0, RowsFrame = 1;

    /// <summary>SetId je u Except a Direct prázdné; Id = zařízení, skupina, u Except a Direct skupina/zařízení, u Set prázdné.</summary>
    public sealed record Row(char Kind, string SetId, string Id, string Name, long Updated, bool Deleted)
    {
        public string Pos() => Kind + ":" + SetId + ":" + Id;

        internal long Hash() => BinaryPrimitives.ReadInt64BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes(
            Pos() + "\0" + Name + "\0" + Updated.ToString(CultureInfo.InvariantCulture) + "\0" + (Deleted ? "1" : "0"))));
    }

    /// <summary>Zařízení Peer a skupina Group.</summary>
    public sealed record Pair(string Group, string Peer);

    /// <summary>Přijatý rámec: buď součet, nebo řádky (null = součet).</summary>
    public sealed record Frame(long Sum, List<Row>? Rows);

    /// <summary>Která verze platí: novější, při shodě smazaná, pak podle názvu.</summary>
    public static int Compare(Row a, Row b)
    {
        if (a.Updated != b.Updated) return a.Updated < b.Updated ? -1 : 1;
        if (a.Deleted != b.Deleted) return a.Deleted ? 1 : -1;
        return string.CompareOrdinal(a.Name, b.Name);
    }

    public static bool Valid(Row r, long now)
    {
        if (r.Updated <= 0 || r.Updated > now + TagSync.MaxAhead || r.Name.Length > 255) return false;
        if (r.Kind is Except or Direct) return r.SetId.Length == 0 && Regex.IsMatch(r.Id, @"\A[0-9a-f]{32}/[^/]{1,64}\z");
        if (r.Kind == Share) return IsSet(r.SetId) && Regex.IsMatch(r.Id, @"\A[0-9a-f]{32}\z");
        if (r.SetId == Mine || !IsSet(r.SetId)) return false;
        if (r.Kind == Set) return r.Id.Length == 0 && r.Name.Trim().Length > 0 && r.Name.Length <= MaxName;
        return r.Kind == Device && Regex.IsMatch(r.Id, @"\A[^/]{1,64}\z");
    }

    private static bool IsSet(string s) => s == Mine || Regex.IsMatch(s, @"\A[0-9a-f]{32}\z");

    public static long Sum(IEnumerable<Row> rows) => rows.Aggregate(0L, (t, r) => t ^ r.Hash());

    /// <summary>Platné sady (bez smazaných) a jejich platné řádky druhu kind: sada → id → řádek.</summary>
    private static SortedDictionary<string, SortedDictionary<string, Row>> Live(IReadOnlyCollection<Row> rows, char kind)
    {
        var all = new SortedDictionary<string, SortedDictionary<string, Row>>(StringComparer.Ordinal) { [Mine] = new(StringComparer.Ordinal) };
        foreach (Row r in rows) if (r.Kind == Set && !r.Deleted) all[r.SetId] = new(StringComparer.Ordinal);
        foreach (Row r in rows)
        {
            if (r.Kind != kind || r.Deleted || !all.TryGetValue(r.SetId, out var set)) continue;
            if (!set.TryGetValue(r.Id, out Row? old) || old.Updated < r.Updated) set[r.Id] = r;
        }
        return all;
    }

    /// <summary>Zařízení sady a čas, od kdy v ní jsou. mine = moje zařízení → odkdy.</summary>
    public static SortedDictionary<string, long> Devices(IReadOnlyCollection<Row> rows, string set, IReadOnlyDictionary<string, long> mine)
    {
        var result = new SortedDictionary<string, long>(StringComparer.Ordinal);
        if (set == Mine) foreach (var m in mine) result[m.Key] = m.Value;
        else if (Live(rows, Device).TryGetValue(set, out var d)) foreach (Row r in d.Values) result[r.Id] = r.Updated;
        return result;
    }

    /// <summary>Skupiny, které sada sdílí.</summary>
    public static SortedSet<string> Shares(IReadOnlyCollection<Row> rows, string set) =>
        new(Live(rows, Share).TryGetValue(set, out var s) ? s.Keys : Enumerable.Empty<string>(), StringComparer.Ordinal);

    /// <summary>Dostává zařízení skupinu z nějaké sady?</summary>
    public static bool Covers(IReadOnlyCollection<Row> rows, IReadOnlyDictionary<string, long> mine, string group, string peer) =>
        Live(rows, Share).Any(s => s.Value.ContainsKey(group) && Devices(rows, s.Key, mine).ContainsKey(peer));

    /// <summary>
    /// Koho pozvat. members = skupiny, kde jsem členem → jejich členové a pozvaní. Kdo byl odebrán ručně nebo odešel (Except)
    /// později, než se sada s položkou či zařízením naposledy změnila, se nezve. confirmed = sady se sestavou, kterou potvrdili všichni,
    /// a jejich zařízení; jiná sada nikoho nezve (null = nezkoumat).
    /// </summary>
    public static List<Pair> Invites(IReadOnlyCollection<Row> rows, IReadOnlyDictionary<string, long> mine, string self,
        IReadOnlyDictionary<string, HashSet<string>> members, IReadOnlyDictionary<string, SortedSet<string>>? confirmed = null)
    {
        var except = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (Row r in rows) if (r.Kind == Except && !r.Deleted) except[r.Id] = Math.Max(except.GetValueOrDefault(r.Id), r.Updated);
        var result = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var s in Live(rows, Share))
        {
            SortedDictionary<string, long> devices = Devices(rows, s.Key, mine);
            SortedSet<string>? agreed = null;
            if (confirmed != null && !confirmed.TryGetValue(s.Key, out agreed)) continue;
            foreach (Row g in s.Value.Values)
            {
                if (!members.TryGetValue(g.Id, out HashSet<string>? inside)) continue;
                foreach ((string peer, long since) in devices)
                {
                    string key = g.Id + "/" + peer;
                    if (peer == self || inside.Contains(peer) || agreed != null && !agreed.Contains(peer)) continue;
                    if (!except.TryGetValue(key, out long not) || not < Math.Max(g.Updated, since)) result.Add(key);
                }
            }
        }
        return Pairs(result);
    }

    /// <summary>Platné záznamy skupina/zařízení druhu Except nebo Direct.</summary>
    public static HashSet<string> Marks(IEnumerable<Row> rows, char kind) =>
        rows.Where(r => r.Kind == kind && !r.Deleted).Select(r => r.Id).ToHashSet(StringComparer.Ordinal);

    /// <summary>Řádky, kterým druhé zařízení rozumí: přímý přístup zná až od 0.9.54, jinak by jim nikdy neseděl součet.</summary>
    public static List<Row> Known(IEnumerable<Row> rows, bool direct) => rows.Where(r => direct || r.Kind != Direct).ToList();

    /// <summary>Kdo má skupinu dosud jen přímo a změnou sad (before → after) ji dostane i ze sady. Zapíše se (Direct), aby o ni odebráním ze sady nepřišel.</summary>
    public static List<Pair> Directs(IReadOnlyCollection<Row> before, IReadOnlyDictionary<string, long> mineBefore, IReadOnlyCollection<Row> after,
        IReadOnlyDictionary<string, long> mineAfter, string self, IReadOnlyDictionary<string, HashSet<string>> members)
    {
        var result = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var s in Live(after, Share))
            foreach (string peer in Devices(after, s.Key, mineAfter).Keys.Where(p => p != self))
                foreach (string group in s.Value.Keys)
                    if (members.TryGetValue(group, out HashSet<string>? inside) && inside.Contains(peer) && !Covers(before, mineBefore, group, peer))
                        result.Add(group + "/" + peer);
        return Pairs(result);
    }

    /// <summary>Kdo změnou sad (before → after) ztratí přístup, který nemá přímo a nedává mu ho jiná sada.</summary>
    public static List<Pair> Losses(IReadOnlyCollection<Row> before, IReadOnlyDictionary<string, long> mineBefore, IReadOnlyCollection<Row> after,
        IReadOnlyDictionary<string, long> mineAfter, string self, IReadOnlyDictionary<string, HashSet<string>> members)
    {
        var result = new SortedSet<string>(StringComparer.Ordinal);
        HashSet<string> direct = Marks(after, Direct);
        foreach (var s in Live(before, Share))
            foreach (string peer in Devices(before, s.Key, mineBefore).Keys.Where(p => p != self))
                foreach (string group in s.Value.Keys)
                    if (members.TryGetValue(group, out HashSet<string>? inside) && inside.Contains(peer) && !direct.Contains(group + "/" + peer)
                        && !Covers(after, mineAfter, group, peer))
                        result.Add(group + "/" + peer);
        return Pairs(result);
    }

    private static List<Pair> Pairs(IEnumerable<string> keys) => keys.Select(k => k.Split('/', 2)).Select(k => new Pair(k[0], k[1])).ToList();

    // ---------------- rámec DEVICE_SETS ----------------

    public static byte[] EncodeSum(long sum) => CodecUtil.DropType(new BufOut(0).U8(1).U8(SumFrame).I64(sum).Finish());

    public static byte[] EncodeRows(IReadOnlyCollection<Row> rows)
    {
        BufOut b = new BufOut(0).U8(1).U8(RowsFrame).U16(rows.Count);
        foreach (Row r in rows) b.U8(r.Kind).Str(r.SetId, 32).Str(r.Id, 255).Str(r.Name, 255).I64(r.Updated).U8(r.Deleted ? 1 : 0);
        return CodecUtil.DropType(b.Finish());
    }

    public static Frame Decode(byte[] payload)
    {
        var r = new BufIn(payload);
        if (r.U8() != 1) throw new IOException("device sets version");
        int what = r.U8();
        Frame f;
        if (what == SumFrame) f = new Frame(r.I64(), null);
        else if (what == RowsFrame)
        {
            int n = r.U16();
            if (n > MaxRows) throw new IOException("too many set rows");
            var rows = new List<Row>(n);
            for (int i = 0; i < n; i++) rows.Add(new Row((char)r.U8(), r.Str(32), r.Str(255), r.Str(255), r.I64(), r.U8() != 0));
            f = new Frame(0, rows);
        }
        else throw new IOException("device sets kind");
        r.RequireEnd();
        return f;
    }
}
