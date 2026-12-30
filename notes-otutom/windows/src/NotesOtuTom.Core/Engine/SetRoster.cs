using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace NotesOtuTom.Core.Engine;

/// <summary>
/// Sestava sady zařízení, kterou potvrzují všichni její členové (0.9.55). Podepsané záznamy jen přibývají a členové si je přeposílají;
/// co platí, se z nich vždy spočítá stejně. Sestava nikoho nevynechává mlčky, odebrání je vždy záznam Out.
/// Stejně core/SetRoster.java, společné případy vectors/set-roster.json, popis spec/09-sady-zarizeni.md.
/// </summary>
public static class SetRoster
{
    /// <summary>Návrh sestavy, souhlas a odmítnutí jejího člena, odebrání zařízení, název a obsah sady pro cizí členy.</summary>
    public const int Doc = 1, Yes = 2, No = 3, Out = 4, Info = 5;
    /// <summary>Cíl Out: sada skončila celá.</summary>
    public const string Everyone = "*";
    public const int MaxMembers = 100, MaxItems = 1000, MaxShares = 200;
    private const int SumFrame = 0, ItemsFrame = 1;
    private static readonly byte[] Domain = Encoding.UTF8.GetBytes("notes-set-roster-1\0");

    /// <summary>Člen sestavy. Added = návrh ho nově přidává (proti tomu, co platilo tomu, kdo ho podal).</summary>
    public sealed record Device(string Id, string Name, byte[] Pub, bool Added);

    /// <summary>
    /// Jeden podepsaný záznam. Hash = otisk sestavy (u Doc vlastní, u Yes a No té, na kterou odpovídá).
    /// Rev = pořadí sestavy; u Out poslední, pro kterou odebrání platí; u Info čas.
    /// </summary>
    public sealed class Item
    {
        public int Type { get; init; }
        public string Set { get; init; } = "";
        public long Rev { get; init; }
        public string Signer { get; init; } = "";
        public byte[] Pub { get; init; } = Array.Empty<byte>();
        public string Hash { get; set; } = "";
        public string Name { get; init; } = "";
        public long At { get; init; }
        /// <summary>Pořadí sestavy, která platila tomu, kdo návrh podal (0 = žádná).</summary>
        public long Base { get; init; }
        public List<Device> Members { get; init; } = new();
        /// <summary>Kdo smí sadu měnit; u Moje zařízení prázdné = všichni členové.</summary>
        public List<string> Owners { get; init; } = new();
        public string Target { get; init; } = "";
        public List<string> Shares { get; init; } = new();
        public byte[] Body { get; set; } = Array.Empty<byte>();
        public byte[] Sig { get; set; } = Array.Empty<byte>();

        public bool Has(string id) => Members.Any(m => m.Id == id);

        public bool Owns(string id) => Set == DeviceSets.Mine ? Has(id) : Owners.Contains(id);

        /// <summary>Na jednom místě je vždy jen jeden záznam.</summary>
        public string Pos() => Type switch
        {
            Doc => "d:" + Set + ":" + Hash,
            Yes or No => "a:" + Set + ":" + Hash + ":" + Signer,
            Out => "o:" + Set + ":" + Target + ":" + Signer,
            _ => "i:" + Set,
        };
    }

    /// <summary>Co ze záznamů jedné sady vychází.</summary>
    public sealed class State
    {
        /// <summary>Platná sestava a kdo z ní zbývá po odebráních.</summary>
        public Item? Valid;
        public SortedSet<string> Members = new(StringComparer.Ordinal);
        /// <summary>Návrh, který přidává někoho nového a ještě ho nepotvrdili všichni.</summary>
        public Item? Pending;
        public SortedSet<string> Proposed = new(StringComparer.Ordinal);
        /// <summary>Odpovědi na návrh: ID → souhlasí.</summary>
        public Dictionary<string, bool> Answers = new(StringComparer.Ordinal);
        public bool Declined => Answers.Any(a => !a.Value && Proposed.Contains(a.Key));
        /// <summary>Sada skončila a nikdo ji neobnovil.</summary>
        public bool Ended;
        /// <summary>Nejvyšší pořadí, které se dosud objevilo.</summary>
        public long Top;
    }

    // ---------------- vyhodnocení ----------------

    public static int Compare(Item a, Item b) => a.Rev != b.Rev ? a.Rev.CompareTo(b.Rev) : string.CompareOrdinal(a.Hash, b.Hash);

    private static List<Item> Docs(IEnumerable<Item> items)
    {
        List<Item> docs = items.Where(i => i.Type == Doc).ToList();
        docs.Sort(Compare);
        return docs;
    }

    /// <summary>
    /// Členové sestavy bez těch, které někdo odebral nebo odešli. Platí i odebrání, o kterém návrh podaný současně nevěděl
    /// (Rev aspoň Base), pokud návrh to zařízení sám znovu nepřidává.
    /// </summary>
    public static SortedSet<string> Left(IEnumerable<Item> items, Item doc)
    {
        List<Item> outs = items.Where(i => i.Type == Out && i.Rev >= doc.Base).ToList();
        return new SortedSet<string>(doc.Members.Where(m => !outs.Any(o => o.Target == m.Id && (o.Rev >= doc.Rev || !m.Added)
            || o.Target == Everyone && o.Rev >= doc.Rev)).Select(m => m.Id), StringComparer.Ordinal);
    }

    private static bool? Answer(IEnumerable<Item> items, Item doc, string id)
    {
        bool? answer = null;
        foreach (Item i in items)
            if (i.Type is Yes or No && i.Hash == doc.Hash && i.Signer == id) answer = i.Type == Yes && answer != false;
        return answer;
    }

    /// <summary>items = záznamy jedné sady. Platí nejvyšší sestava, kterou potvrdili všichni zbývající a která nikoho neztrácí.</summary>
    public static State Evaluate(IReadOnlyCollection<Item> items)
    {
        var s = new State();
        foreach (Item i in items) if (i.Type is Doc or Out) s.Top = Math.Max(s.Top, i.Rev);
        s.Ended = items.Any(i => i.Type == Out && i.Target == Everyone && i.Rev == s.Top);
        List<Item> docs = Docs(items);
        foreach (Item d in docs)
        {
            SortedSet<string> left = Left(items, d);
            if (left.Count == 0 || !left.All(m => Answer(items, d, m) == true) || !left.IsSupersetOf(s.Members)) continue;
            s.Valid = d;
            s.Members = left;
        }
        if (docs.Count == 0 || s.Valid != null && Compare(docs[^1], s.Valid) <= 0) return s;
        SortedSet<string> last = Left(items, docs[^1]);
        if (last.Count == 0 || last.IsSubsetOf(s.Members) || !last.IsSupersetOf(s.Members)) return s;
        s.Pending = docs[^1];
        s.Proposed = last;
        foreach (string m in last) if (Answer(items, docs[^1], m) is { } a) s.Answers[m] = a;
        return s;
    }

    /// <summary>
    /// Smí self na návrh odpovědět ano bez dotazu? Jen když v něm není nikdo, koho by tu uživatel ještě neschválil.
    /// known = další schválená zařízení (u Moje zařízení ta, která tu označil sám).
    /// </summary>
    public static bool AutoYes(IReadOnlyCollection<Item> items, State s, string self, IEnumerable<string> known)
    {
        if (s.Pending == null || s.Declined || !s.Proposed.Contains(self) || s.Answers.ContainsKey(self)) return false;
        var approved = new HashSet<string>(known, StringComparer.Ordinal);
        if (s.Members.Contains(self)) approved.UnionWith(s.Members);
        // Odkud toto zařízení mezitím odešlo nebo ho odebrali, tam se před návratem ptá znovu.
        foreach (Item d in Docs(items)) if (Answer(items, d, self) == true && Left(items, d) is var left && left.Contains(self)) approved.UnionWith(left);
        return s.Proposed.All(m => m == self || approved.Contains(m));
    }

    /// <summary>
    /// Kdo má být v Moje zařízení: platná sestava, neodmítnuté návrhy a zařízení označená navzájem (mutual), která nikdo neodmítl.
    /// null = není co navrhnout. Tak se spojí i dvě skupiny mých zařízení, které o sobě dosud nevěděly.
    /// </summary>
    public static SortedSet<string>? Union(IReadOnlyCollection<Item> items, State s, string self, IEnumerable<string> mutual)
    {
        SortedSet<string> valid = s.Members.Contains(self) ? s.Members : new(StringComparer.Ordinal) { self };
        var want = new SortedSet<string>(valid, StringComparer.Ordinal);
        var refused = new HashSet<string>(StringComparer.Ordinal);
        foreach (Item d in Docs(items))
        {
            if (s.Valid != null && Compare(d, s.Valid) <= 0) continue;
            SortedSet<string> left = Left(items, d);
            if (left.Any(m => Answer(items, d, m) == false)) refused.UnionWith(left);
            else if (left.Contains(self)) want.UnionWith(left);
        }
        want.UnionWith(mutual.Where(m => !refused.Contains(m)));
        SortedSet<string> now = s.Pending != null && !s.Declined && s.Proposed.Contains(self) ? s.Proposed : valid;
        return want.IsSubsetOf(now) ? null : want;
    }

    /// <summary>Můj návrh, který přebil jiný a který by přidal ještě někoho; jde poslat znovu.</summary>
    public static SortedSet<string>? Lost(IReadOnlyCollection<Item> items, State s, string self)
    {
        foreach (Item d in Enumerable.Reverse(Docs(items)))
        {
            if (d.Signer != self || d == s.Valid || d == s.Pending) continue;
            SortedSet<string> left = Left(items, d);
            if (left.Any(m => Answer(items, d, m) == false)) return null;
            left.ExceptWith(s.Members);
            left.ExceptWith(s.Proposed);
            return left.Count == 0 ? null : left;
        }
        return null;
    }

    /// <summary>Co platná sestava překonala, už není potřeba (souběžný návrh se stejným pořadím ano, viz Lost); odpovědi na neznámé sestavy se nedrží.</summary>
    public static List<Item> Prune(IReadOnlyCollection<Item> items)
    {
        State s = Evaluate(items);
        HashSet<string> keep = Docs(items).Where(d => s.Valid == null || d.Rev >= s.Valid.Rev).Select(d => d.Hash).ToHashSet(StringComparer.Ordinal);
        return items.Where(i => i.Type switch
        {
            Doc or Yes or No => keep.Contains(i.Hash),
            Out => s.Valid == null || i.Rev >= s.Valid.Base,
            _ => true,
        }).ToList();
    }

    /// <summary>Nahradí nový záznam ten na stejném místě? Odmítnutí má přednost před souhlasem, jinak novější.</summary>
    public static bool Beats(Item fresh, Item old) => fresh.Type switch
    {
        Doc => false,
        Yes or No => fresh.Type == No && old.Type == Yes,
        _ => fresh.Rev != old.Rev ? fresh.Rev > old.Rev : fresh.Type == Info && fresh.Body.AsSpan().SequenceCompareTo(old.Body) > 0,
    };

    /// <summary>Záznamy sady, které se týkají zařízení: sestavy, kde je členem nebo vlastníkem, a co k nim patří.</summary>
    public static List<Item> For(IReadOnlyCollection<Item> items, string peer)
    {
        HashSet<string> docs = items.Where(i => i.Type == Doc && (i.Has(peer) || i.Owns(peer))).Select(d => d.Hash).ToHashSet(StringComparer.Ordinal);
        return docs.Count == 0 ? new() : items.Where(i => i.Type is Out or Info || docs.Contains(i.Hash)).ToList();
    }

    public static long Sum(IEnumerable<Item> items) => items.Aggregate(0L, (t, i) => t ^ TagHash(i));

    private static long TagHash(Item i) => System.Buffers.Binary.BinaryPrimitives.ReadInt64BigEndian(SHA256.HashData(i.Body));

    // ---------------- záznamy ----------------

    /// <summary>Doplní tělo, otisk a podpis.</summary>
    public static Item Signed(Item i, Func<byte[], byte[]> sign)
    {
        i.Body = EncodeBody(i);
        if (i.Type == Doc) i.Hash = Crypto.Hex(SHA256.HashData(i.Body));
        i.Sig = sign(Wire.Concat(Domain, i.Body));
        return i;
    }

    private static byte[] EncodeBody(Item i)
    {
        BufOut b = new BufOut(0).U8(i.Type).Str(i.Set, 32).I64(i.Rev).Str(i.Signer, 64).Bytes(i.Pub);
        if (i.Type == Doc)
        {
            b.Str(i.Name, DeviceSets.MaxName).I64(i.At).I64(i.Base).U16(i.Members.Count);
            foreach (Device d in i.Members) b.Str(d.Id, 64).Str(d.Name, DeviceSets.MaxName).Bytes(d.Pub).U8(d.Added ? 1 : 0);
            b.U16(i.Owners.Count);
            foreach (string o in i.Owners) b.Str(o, 64);
        }
        else if (i.Type is Yes or No) b.Str(i.Hash, 64);
        else if (i.Type == Out) b.Str(i.Target, 64);
        else
        {
            b.Str(i.Name, DeviceSets.MaxName).U16(i.Shares.Count);
            foreach (string s in i.Shares) b.Str(s, 80);
        }
        return CodecUtil.DropType(b.Finish());
    }

    public static Item DecodeItem(byte[] body, byte[] sig)
    {
        var r = new BufIn(body);
        int type = r.U8();
        if (type is < Doc or > Info) throw new IOException("roster item type");
        string set = r.Str(32), hash = "", name = "", target = "";
        long rev = r.I64(), at = 0, from = 0;
        string signer = r.Str(64);
        byte[] pub = r.Bytes(Crypto.PubLen);
        var members = new List<Device>();
        var owners = new List<string>();
        var shares = new List<string>();
        if (type == Doc)
        {
            name = r.Str(255);
            at = r.I64();
            from = r.I64();
            for (int n = Count(r.U16(), MaxMembers); n > 0; n--) members.Add(new Device(r.Str(64), r.Str(255), r.Bytes(Crypto.PubLen), r.U8() != 0));
            for (int n = Count(r.U16(), MaxMembers); n > 0; n--) owners.Add(r.Str(64));
            hash = Crypto.Hex(SHA256.HashData(body));
        }
        else if (type is Yes or No) hash = r.Str(64);
        else if (type == Out) target = r.Str(64);
        else
        {
            name = r.Str(255);
            for (int n = Count(r.U16(), MaxShares); n > 0; n--) shares.Add(r.Str(255));
        }
        r.RequireEnd();
        return new Item
        {
            Type = type, Set = set, Rev = rev, Signer = signer, Pub = pub, Hash = hash, Name = name, At = at, Base = from, Members = members, Owners = owners,
            Target = target, Shares = shares, Body = body, Sig = sig,
        };
    }

    private static int Count(int n, int max) => n <= max ? n : throw new IOException("roster count " + n);

    /// <summary>Sedí podpis, ID ke klíčům a tvar? (Kdo záznam smí vydat, řeší Engine.)</summary>
    public static bool Verify(Item i)
    {
        try
        {
            if (i.Set != DeviceSets.Mine && !Regex.IsMatch(i.Set, @"\A[0-9a-f]{32}\z") || i.Rev <= 0 || Crypto.PeerId(i.Pub) != i.Signer) return false;
            if (i.Type == Doc && (i.Members.Count == 0 || i.Base < 0 || i.Base >= i.Rev || i.Members.Select(m => m.Id).Distinct().Count() != i.Members.Count || !i.Owns(i.Signer)
                || i.Members.Any(m => Crypto.PeerId(m.Pub) != m.Id))) return false;
            using ECDsa key = Crypto.DecodePublic(i.Pub);
            return Crypto.Verify(key, Wire.Concat(Domain, i.Body), i.Sig);
        }
        catch (Exception)
        {
            return false;
        }
    }

    // ---------------- rámec SET_ROSTER ----------------

    public static byte[] EncodeSum(long sum) => CodecUtil.DropType(new BufOut(0).U8(1).U8(SumFrame).I64(sum).Finish());

    public static byte[] EncodeItems(IReadOnlyCollection<Item> items)
    {
        BufOut b = new BufOut(0).U8(1).U8(ItemsFrame).U16(items.Count);
        foreach (Item i in items) b.Bytes(i.Body).Bytes(i.Sig);
        return CodecUtil.DropType(b.Finish());
    }

    /// <summary>Součet, nebo záznamy (null = součet).</summary>
    public static (long Sum, List<Item>? Items) Decode(byte[] payload)
    {
        var r = new BufIn(payload);
        if (r.U8() != 1) throw new IOException("roster version");
        int what = r.U8();
        long sum = 0;
        List<Item>? items = null;
        if (what == SumFrame) sum = r.I64();
        else if (what == ItemsFrame)
        {
            items = new();
            for (int n = Count(r.U16(), MaxItems); n > 0; n--) items.Add(DecodeItem(r.Bytes(64 * 1024), r.Bytes(256)));
        }
        else throw new IOException("roster kind");
        r.RequireEnd();
        return (sum, items);
    }
}
