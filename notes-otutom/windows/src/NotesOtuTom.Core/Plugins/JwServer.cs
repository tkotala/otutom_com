using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NotesOtuTom.Core.Plugins;

/// <summary>
/// Server publikací (od 0.9.60, notes.jwpub.server): jedno zařízení si samo stáhne veřejný katalog a po jednom soubory .jwpub,
/// vezme z nich názvy a čísla článků a otisk textu a výsledek uloží do kolekce doplňku, odkud se synchronizuje ostatním.
/// Tady je jen výpočet bez sítě a databáze. Text se nikam neukládá a obsah se nedešifruje: otisk je z vyhledávacího rejstříku.
/// Totéž JwServer.java, společné případy windows/vectors/jwserver.json.
/// </summary>
public static class JwServer
{
    /// <summary>Místní hodnoty doplňku; „#“ doplněk v notes.local použít nesmí.</summary>
    public const string LocalKey = "#server", StateKey = "#server-stav";
    /// <summary>Klíče záznamů v kolekci. Články jsou pod "c." + soubor.</summary>
    public const string KeyServer = "server", KeyCatalog = "katalog", KeyRanges = "rozsahy";
    public const string ManifestUrl = "https://app.jw-cdn.org/catalogs/publications/v4/manifest.json";
    public const int Language = 53, MinPublications = 1500, MaxLost = 20, Bible = 1;
    /// <summary>Způsob výpočtu otisku; po změně se otisky přepočtou bez hlášení změn.</summary>
    public const int PrintVersion = 1;
    /// <summary>Nejvíc znaků jednoho záznamu, s rezervou pod Protocol.MaxPluginJson.</summary>
    public const int MaxRecord = 150_000;

    private static readonly (int Type, string Name)[] Categories =
    [
        (1, "Bible"), (2, "Knihy"), (4, "Brožury"), (10, "Letáky a pozvánky"), (22, "Série článků"), (14, "Strážná věž"), (13, "Probuďte se!"),
        (30, "Pracovní sešity"), (7, "Služba Království"), (31, "Programy"), (6, "Studijní nástroje"), (17, "Manuály a pokyny")
    ];

    // ---------------------------------------------------------------- nastavení

    public sealed class Config
    {
        public TimeOnly Time { get; set; } = new(3, 0);
        public bool Wifi { get; set; } = true;
        public bool Charging { get; set; } = true;
        /// <summary>Kolekce pro výsledek a kolekce se stavem čtení (klíč publikace → stav), prázdná = bez přednosti.</summary>
        public string Collection { get; set; } = "";
        public string States { get; set; } = "";
        /// <summary>Náhodné označení tohoto serveru a kdy byl zapnutý.</summary>
        public string Id { get; set; } = "";
        public long Since { get; set; }

        public string Json() => "{\"cas\":" + Quote(Time.ToString("HH:mm", CultureInfo.InvariantCulture)) + ",\"wifi\":" + Bool(Wifi) + ",\"nabijecka\":" + Bool(Charging)
            + ",\"kolekce\":" + Quote(Collection) + ",\"stavy\":" + Quote(States) + ",\"id\":" + Quote(Id) + ",\"od\":" + Num(Since) + "}";

        private static string Bool(bool b) => b ? "true" : "false";

        /// <summary>Nejbližší denní kontrola ostře po t.</summary>
        public DateTime NextAfter(DateTime t)
        {
            DateTime d = t.Date + Time.ToTimeSpan();
            return d > t ? d : d.AddDays(1);
        }
    }

    /// <summary>Uložené nastavení; null = vypnuto nebo nečitelné.</summary>
    public static Config? Parse(string? json)
    {
        if (json == null) return null;
        try
        {
            Config c = From(json);
            return c.Id.Length == 0 || c.Since <= 0 ? null : c;
        }
        catch (Exception e) when (e is IOException or JsonException) { return null; }
    }

    /// <summary>Ověří zadání doplňku. Dřívější server v tomto zařízení (old) si nechá označení i datum zapnutí.</summary>
    public static Config Normalize(PluginPackage pkg, string json, Config? old, string newId, long now)
    {
        Allowed(pkg);
        Config c = From(json);
        if (!PluginHost.HasCollection(pkg, c.Collection)) throw new IOException(Lang.T("Doplněk nemá kolekci {0}", c.Collection));
        if (c.States.Length > 0 && !PluginHost.HasCollection(pkg, c.States)) throw new IOException(Lang.T("Doplněk nemá kolekci {0}", c.States));
        bool same = old != null && old.Collection == c.Collection;
        c.Id = same ? old!.Id : newId;
        c.Since = same ? old!.Since : now;
        return c;
    }

    public static void Allowed(PluginPackage pkg)
    {
        if (!pkg.Permissions.Contains("jwpub") || !pkg.Permissions.Contains("json") || !pkg.Permissions.Contains("data"))
            throw new IOException(Lang.T("Doplněk nemá oprávnění ke zpracování publikací"));
    }

    private static Config From(string json)
    {
        using JsonDocument d = JsonDocument.Parse(json);
        JsonElement m = d.RootElement;
        if (m.ValueKind != JsonValueKind.Object) throw new IOException(Lang.T("Nastavení serveru musí být objekt"));
        var c = new Config();
        if (m.TryGetProperty("cas", out JsonElement t) && t.ValueKind != JsonValueKind.Null)
        {
            if (t.ValueKind != JsonValueKind.String || !Regex.IsMatch(t.GetString()!, @"\A([01]?[0-9]|2[0-3]):[0-5][0-9]\z")) throw new IOException(Lang.T("Čas kontroly musí být HH:MM"));
            string[] hm = t.GetString()!.Split(':');
            c.Time = new TimeOnly(int.Parse(hm[0], CultureInfo.InvariantCulture), int.Parse(hm[1], CultureInfo.InvariantCulture));
        }
        c.Wifi = !(m.TryGetProperty("wifi", out JsonElement w) && w.ValueKind == JsonValueKind.False);
        c.Charging = !(m.TryGetProperty("nabijecka", out JsonElement n) && n.ValueKind == JsonValueKind.False);
        c.Collection = Str(m, "kolekce");
        c.States = Str(m, "stavy");
        c.Id = Str(m, "id");
        c.Since = m.TryGetProperty("od", out JsonElement o) && o.ValueKind == JsonValueKind.Number && o.GetDouble() is > 0 and < 1e15 ? (long)o.GetDouble() : 0;
        return c;
    }

    /// <summary>Převzalo zpracování jiné zařízení? record = synchronizovaný záznam KeyServer, platí novější zapnutí.</summary>
    public static bool Replaced(Config mine, string? record)
    {
        if (Parse(record) is not { } other || other.Id == mine.Id) return false;
        return other.Since > mine.Since || other.Since == mine.Since && string.CompareOrdinal(other.Id, mine.Id) > 0;
    }

    /// <summary>Synchronizovaný záznam KeyServer: nastavení, jméno zařízení a jak daleko je.</summary>
    public static string Record(Config c, string device, int done, int total, string state, long when) =>
        c.Json()[..^1] + ",\"zarizeni\":" + Quote(device) + "," + Progress(done, total, state, when) + "}";

    /// <summary>Místní StateKey; state: bezi, ceka, hotovo, chyba; what = co právě dělá, problem = misto, sit, katalog nebo prázdné.</summary>
    public static string State(int done, int total, string state, string what, string problem, long when) =>
        "{" + Progress(done, total, state, when) + ",\"co\":" + Quote(what) + ",\"potiz\":" + Quote(problem) + "}";

    private static string Progress(int done, int total, string state, long when) =>
        "\"hotovo\":" + Num(done) + ",\"celkem\":" + Num(total) + ",\"stav\":" + Quote(state) + ",\"kdy\":" + Num(when);

    /// <summary>Za jak dlouho (ms) zkusit publikaci znovu po n-tém neúspěchu: 1 h, 6 h, pak po týdnu.</summary>
    public static long Retry(int n) => n <= 1 ? 3_600_000L : n == 2 ? 6 * 3_600_000L : 7 * 86_400_000L;

    // ---------------------------------------------------------------- otisk textu

    /// <summary>Otisk článků z vyhledávacího rejstříku: součet přes (slovo, pozice), takže nezáleží na pořadí řádků ani číslování slov.</summary>
    public sealed class Prints
    {
        private readonly Dictionary<int, (ulong Sum, ulong Count)> _sums = new();

        /// <summary>Jeden řádek SearchIndexDocument: přírůstky čísel článků, počty výskytů v nich a pozice za sebou.</summary>
        public void Word(string word, byte[]? units, byte[]? counts, byte[]? positions)
        {
            unchecked
            {
                ulong w = 0xcbf29ce484222325UL;
                foreach (byte b in Encoding.UTF8.GetBytes(word)) w = (w ^ b) * 0x100000001b3UL;
                int[] u = Numbers(units), n = Numbers(counts), p = Numbers(positions);
                if (u.Length != n.Length) throw new FormatException("rejstřík");
                int unit = 0, k = 0;
                for (int i = 0; i < u.Length; i++)
                {
                    unit += u[i];
                    (ulong sum, ulong count) = _sums.GetValueOrDefault(unit);
                    if (n[i] > p.Length - k) throw new FormatException("rejstřík");
                    for (int j = 0; j < n[i]; j++)
                    {
                        sum += Mix(w + (ulong)(long)p[k++] * 0x9e3779b97f4a7c15UL);
                        count++;
                    }
                    _sums[unit] = (sum, count);
                }
                if (k != p.Length) throw new FormatException("rejstřík");
            }
        }

        /// <summary>null = článek v rejstříku není.</summary>
        public string? Of(int unit) => _sums.TryGetValue(unit, out var s)
            ? "r" + s.Sum.ToString("x16", CultureInfo.InvariantCulture) + s.Count.ToString("x", CultureInfo.InvariantCulture) : null;
    }

    private static ulong Mix(ulong z)
    {
        unchecked
        {
            z = (z ^ (z >> 30)) * 0xbf58476d1ce4e5b9UL;
            z = (z ^ (z >> 27)) * 0x94d049bb133111ebUL;
            return z ^ (z >> 31);
        }
    }

    /// <summary>Čísla po 7 bitech od nejnižších, poslední bajt čísla má nejvyšší bit.</summary>
    internal static int[] Numbers(byte[]? b)
    {
        if (b == null) return [];
        int x = 0, shift = 0, n = 0;
        int[] all = new int[b.Count(c => c > 127)];
        foreach (byte c in b)
        {
            if (shift > 28) throw new FormatException("rejstřík");
            x |= (c & 127) << shift;
            shift += 7;
            if (c <= 127) continue;
            all[n++] = x;
            x = shift = 0;
        }
        return shift == 0 ? all : throw new FormatException("rejstřík");
    }

    /// <summary>Náhradní otisk ze zašifrovaného obsahu, když soubor nemá rejstřík.</summary>
    public static string ContentPrint(byte[]? content) =>
        "o" + BinaryPrimitives.ReadUInt64BigEndian(SHA256.HashData(content ?? [])).ToString("x16", CultureInfo.InvariantCulture);

    // ---------------------------------------------------------------- články

    public sealed class Article
    {
        public long Id { get; set; }
        public string Title { get; set; } = "";
        public string Above { get; set; } = "";
        public string Print { get; set; } = "";
        public string Changed { get; set; } = "";
        public bool Added { get; set; }
    }

    /// <summary>null = obálka, tiráž, obsah nebo řádek bez názvu.</summary>
    public static Article? ReadArticle(long id, string? title, string? toc, string? context, string? cls, string? print)
    {
        if (cls is "39" or "18" or "68") return null;
        string t = JwPub.Clean(toc, 300);
        if (t.Length == 0) t = JwPub.Clean(title, 300);
        return id <= 0 || id >= 1_000_000_000_000L || t.Length == 0 ? null : new Article { Id = id, Title = t, Above = JwPub.Clean(context, 200), Print = print ?? "" };
    }

    /// <summary>
    /// Doplní do nových článků den změny a příznak nového článku podle dřívějších. track = publikace už byla zpracovaná stejným
    /// způsobem, jinak se nic nehlásí. Vrací, zda se publikace změnila.
    /// </summary>
    public static bool Merge(IEnumerable<Article> old, List<Article> now, bool track, string day)
    {
        var was = new Dictionary<long, Article>();
        foreach (Article a in old) was[a.Id] = a;
        bool any = false;
        foreach (Article a in now)
        {
            if (was.Remove(a.Id, out Article? o)) (a.Changed, a.Added) = (o.Changed, o.Added);
            if (!track || o != null && o.Print == a.Print) continue;
            a.Changed = day;
            a.Added = o == null;
            any = true;
        }
        return any || track && was.Count > 0;
    }

    /// <summary>Soubor záznamů: časopisy po ročnících, ostatní každá publikace zvlášť.</summary>
    public static string File(string symbol, int issue) => issue > 0 ? symbol + "-" + Num(issue / 10000) : symbol;

    public static string PubKey(string symbol, int issue) => issue > 0 ? symbol + "_" + Num(issue) : symbol;

    public static bool ValidSymbol(string? s) => s != null && Regex.IsMatch(s, @"\A[A-Za-z0-9-]{1,40}\z");

    /// <summary>
    /// Záznamy jednoho souboru: {d: {klíč publikace: [články]}, dal: počet pokračování}. Jediný článek = publikace sama, vynechá se.
    /// Prázdný výsledek = soubor žádný seznam nemá.
    /// </summary>
    public static List<KeyValuePair<string, string>> ArticleRecords(string file, IEnumerable<KeyValuePair<string, List<Article>>> pubs)
    {
        var parts = new List<string>();
        var b = new StringBuilder();
        foreach ((string key, List<Article> articles) in pubs.OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            if (articles.Count < 2) continue;
            bool open = false;
            foreach (Article a in articles)
            {
                string x = Json(a);
                if (b.Length > 0 && b.Length + x.Length > MaxRecord)
                {
                    if (open) b.Append(']');
                    parts.Add(b.ToString());
                    b.Clear();
                    open = false;
                }
                if (open) b.Append(',').Append(x);
                else b.Append(b.Length > 0 ? "," : "").Append(Quote(key)).Append(":[").Append(x);
                open = true;
            }
            b.Append(']');
        }
        if (b.Length > 0) parts.Add(b.ToString());
        return parts.Select((p, i) => KeyValuePair.Create("c." + file + (i == 0 ? "" : "." + Num(i)),
            "{\"d\":{" + p + "}" + (i == 0 && parts.Count > 1 ? ",\"dal\":" + Num(parts.Count - 1) : "") + "}")).ToList();
    }

    private static string Json(Article a) => "{\"i\":" + Num(a.Id) + ",\"n\":" + Quote(a.Title) + (a.Above.Length == 0 ? "" : ",\"d\":" + Quote(a.Above))
        + (a.Changed.Length == 0 ? "" : ",\"z\":" + Quote(a.Changed)) + (a.Added ? ",\"j\":1" : "") + "}";

    /// <summary>
    /// Číslo článku → soubor se seznamem, zkráceně po rozsazích: {s: "názvy oddělené mezerou", t: "přírůstek.pořadí názvu …"} v soustavě 36.
    /// Hodnota „=klíč publikace“ znamená publikaci s jediným článkem, která seznam nemá.
    /// </summary>
    public static string Ranges(SortedDictionary<long, string> where)
    {
        List<string> used = where.Values.Distinct().Order(StringComparer.Ordinal).ToList();
        Dictionary<string, int> index = used.Select((s, i) => (s, i)).ToDictionary(x => x.s, x => x.i, StringComparer.Ordinal);
        var b = new StringBuilder();
        string? last = null;
        long from = 0;
        foreach ((long id, string name) in where)
        {
            if (name == last) continue;
            last = name;
            b.Append(b.Length > 0 ? " " : "").Append(Base36(id - from)).Append('.').Append(Base36(index[name]));
            from = id;
        }
        return "{\"s\":" + Quote(string.Join(' ', used)) + ",\"t\":" + Quote(b.ToString()) + "}";
    }

    private static string Base36(long n)
    {
        if (n == 0) return "0";
        var b = new StringBuilder();
        for (; n > 0; n /= 36) b.Insert(0, "0123456789abcdefghijklmnopqrstuvwxyz"[(int)(n % 36)]);
        return b.ToString();
    }

    // ---------------------------------------------------------------- katalog

    public sealed class Publication
    {
        public string Symbol { get; set; } = "";
        public string Title { get; set; } = "";
        public string Cover { get; set; } = "";
        public string Series { get; set; } = "";
        public string Signature { get; set; } = "";
        public string Changed { get; set; } = "";
        public int Issue { get; set; }
        public int Type { get; set; }
        public int Year { get; set; }
        public int Schema { get; set; }
        public int Articles { get; set; }
        public long Size { get; set; }

        public string Key() => PubKey(Symbol, Issue);
        public string File() => JwServer.File(Symbol, Issue);
        /// <summary>Otisky jsou srovnatelné jen mezi soubory stejného provedení.</summary>
        public int Version() => PrintVersion * 1000 + Schema;
    }

    /// <summary>Řádek tabulky Publication; null = nepoužitelný.</summary>
    public static Publication? ReadPublication(string? symbol, int issue, int type, string? title, string? issueTitle, string? coverTitle, string? undated, int year)
    {
        if (!ValidSymbol(symbol) || issue < 0) return null;
        var p = new Publication { Symbol = symbol!, Issue = issue, Type = type, Year = issue > 0 ? issue / 10000 : Math.Max(0, year) };
        if (issue > 0) p.Title = JwPub.Clean(issueTitle, 300);
        if (p.Title.Length == 0) p.Title = JwPub.Clean(title, 300);
        if (issue > 0)
        {
            p.Series = JwPub.Clean(undated, 300);
            p.Cover = JwPub.Clean(coverTitle, 300);
            if (p.Cover == p.Title) p.Cover = "";
        }
        return p.Title.Length == 0 ? null : p;
    }

    /// <summary>Je nový katalog úplný? before = počet publikací v minulém, 0 = žádný.</summary>
    public static bool Complete(int count, int before) => count >= MinPublications && count >= before - MaxLost;

    /// <summary>Seznam publikací po dílech (druh a desetiletí, aby se při změně posílal jen malý kus) a hlavní záznam KeyCatalog.</summary>
    public static List<KeyValuePair<string, string>> CatalogRecords(IEnumerable<Publication> all)
    {
        List<Publication> l = all.OrderBy(p => p.Type).ThenBy(p => p.Symbol, StringComparer.Ordinal).ThenBy(p => p.Issue).ToList();
        List<(int Type, string Name)> names = [.. Categories];
        var series = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var parts = new List<(string Key, List<StringBuilder> Parts)>();
        foreach (Publication p in l)
        {
            if (names.All(x => x.Type != p.Type)) names.Add((p.Type, "Ostatní (" + Num(p.Type) + ")"));
            if (p.Issue > 0) series[p.Symbol] = "[" + Num(p.Type) + "," + Quote(p.Series) + "]";
            string k = "k." + Num(p.Type) + (p.Issue > 0 ? "." + Num(p.Year / 10 * 10) : ""), x = Json(p);
            List<StringBuilder>? b = parts.Find(y => y.Key == k).Parts;
            if (b == null) parts.Add((k, b = [new StringBuilder()]));
            StringBuilder s = b[^1];
            if (s.Length > 0 && s.Length + x.Length > MaxRecord) b.Add(s = new StringBuilder());
            s.Append(s.Length > 0 ? "," : "").Append(x);
        }
        List<KeyValuePair<string, string>> records = parts.SelectMany(e => e.Parts.Select((s, i) =>
            KeyValuePair.Create(e.Key + (i == 0 ? "" : "-" + Num(i)), "{\"p\":[" + s + "]}"))).ToList();
        records.Add(KeyValuePair.Create(KeyCatalog, "{\"dily\":[" + string.Join(',', records.Select(r => Quote(r.Key))) + "],\"kategorie\":["
            + string.Join(',', names.Select(n => "[" + Num(n.Type) + "," + Quote(n.Name) + "]")) + "],\"rady\":{"
            + string.Join(',', series.Select(r => Quote(r.Key) + ":" + r.Value)) + "},\"pocet\":" + Num(l.Count) + "}"));
        return records;
    }

    private static string Json(Publication p) => "{\"s\":" + Quote(p.Symbol) + ",\"t\":" + Num(p.Type) + ",\"r\":" + Num(p.Year) + ",\"n\":" + Quote(p.Title)
        + (p.Issue > 0 ? ",\"c\":" + Num(p.Issue) : "") + (p.Cover.Length == 0 ? "" : ",\"o\":" + Quote(p.Cover))
        + (p.Articles > 1 ? ",\"a\":" + Num(p.Articles) : "") + (p.Changed.Length == 0 ? "" : ",\"z\":" + Quote(p.Changed)) + "}";

    /// <summary>Pořadí práce po souborech: napřed ty s rozečtenou publikací, pak od nejnovějších. Bible se nezpracovává.</summary>
    public static List<Publication> Order(IEnumerable<Publication> waiting, IReadOnlySet<string> reading)
    {
        List<Publication> l = waiting.Where(p => p.Type != Bible).ToList();
        HashSet<string> first = l.Where(p => reading.Contains(p.Key())).Select(p => p.File()).ToHashSet(StringComparer.Ordinal);
        return l.OrderByDescending(p => first.Contains(p.File())).ThenByDescending(p => p.Year).ThenBy(p => p.File(), StringComparer.Ordinal).ThenByDescending(p => p.Issue).ToList();
    }

    /// <summary>Je publikace podle záznamu ve stavech rozečtená?</summary>
    public static bool Reading(string? json) => Read(json, m => Str(m, "stav") == "rozecteno");

    // ---------------------------------------------------------------- odkazy

    /// <summary>Adresa katalogu z manifestu; null = nečekaná odpověď.</summary>
    public static string? CatalogUrl(string? manifest) => Read(manifest, m => Str(m, "current") is var c && Regex.IsMatch(c, @"\A[A-Za-z0-9-]{8,80}\z")
        ? ManifestUrl.Replace("manifest.json", c + "/catalog.db.gz", StringComparison.Ordinal) : null);

    public static string LinkUrl(string symbol, int issue) =>
        "https://b.jw-cdn.org/apis/pub-media/GETPUBMEDIALINKS?pub=" + symbol + "&langwritten=B&fileformat=JWPUB&output=json" + (issue > 0 ? "&issue=" + Num(issue) : "");

    /// <summary>Adresa souboru z odpovědi; null = publikace soubor ke stažení nemá. Jiný server než jw.org se nepoužije.</summary>
    public static string? FileUrl(string? response) => Read(response, m =>
        Str(m.GetProperty("files").GetProperty("B").GetProperty("JWPUB")[0].GetProperty("file"), "url") is var u && SafeUrl(u) ? u : null);

    public static bool Symbol(string s) => Regex.IsMatch(s, @"\A[A-Za-z0-9_-]{1,60}\z");

    public static bool SafeUrl(string u) => Regex.IsMatch(u, @"\Ahttps://([a-z0-9-]+\.)*(jw-cdn\.org|jw\.org)/[^\s]*\z");

    /// <summary>Nečitelný nebo jiný tvar = default.</summary>
    private static T? Read<T>(string? json, Func<JsonElement, T> get)
    {
        if (json == null) return default;
        try
        {
            using JsonDocument d = JsonDocument.Parse(json);
            return d.RootElement.ValueKind == JsonValueKind.Object ? get(d.RootElement) : default;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException) { return default; }
    }

    private static string Str(JsonElement m, string name) => m.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    /// <summary>Jako Json.quote v Javě: jen nutné znaky, aby záznamy z Windows a Androidu byly stejné.</summary>
    internal static string Quote(string v)
    {
        var b = new StringBuilder("\"");
        foreach (char c in v)
        {
            if (c is '"' or '\\') b.Append('\\').Append(c);
            else if (c < 0x20) b.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
            else b.Append(c);
        }
        return b.Append('"').ToString();
    }

    private static string Num(long n) => n.ToString(CultureInfo.InvariantCulture);
}
