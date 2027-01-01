using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using NotesOtuTom.Core.Engine;

namespace NotesOtuTom.Core.Plugins;

/// <summary>
/// Práce serveru publikací (od 0.9.60): katalog a pak jeden soubor po druhém, na disku je jen po dobu čtení. Co je hotové,
/// pamatuje jwserver.db (názvy článků a otisky, žádné texty), takže přerušení nic nevrací. Do kolekce doplňku jdou jen
/// změněné záznamy. Stejný postup: JwServerWork.java.
/// </summary>
public sealed class JwServerWork
{
    private const long SliceMs = 8 * 60_000L + 30_000, ShareMs = 10 * 60_000L, StateMs = 15_000, RetryMs = 15 * 60_000L, HourMs = 3_600_000L,
        DayMs = 86_400_000L, MaxCatalog = 1_000_000_000L, CatalogSpace = 500_000_000L, FileSpace = 150_000_000L, MaxFile = 700_000_000L;
    private const int PauseMs = 1500, ReadTimeoutMs = 60_000;

    public sealed record Target(InstalledPlugin Plugin, JwServer.Config Config);

    /// <summary>Zapnutý doplněk, pro který je tohle zařízení serverem; null = není.</summary>
    public static Target? Find(Engine.Engine engine)
    {
        foreach (InstalledPlugin p in engine.Plugins.List())
        {
            if (!p.Enabled) continue;
            if (JwServer.Parse(engine.Plugins.GetLocal(p.Package.Id, JwServer.LocalKey)) is not { } c || !PluginHost.HasCollection(p.Package, c.Collection)) continue;
            try { JwServer.Allowed(p.Package); }
            catch (IOException) { continue; }
            return new Target(p, c);
        }
        return null;
    }

    /// <summary>Server odpověděl chybou.</summary>
    private sealed class StatusException(int code) : IOException("HTTP " + code)
    {
        public int Code { get; } = code;
    }

    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 5 })
    {
        Timeout = TimeSpan.FromSeconds(60)
    };
    private static readonly object Gate = new();

    private readonly Engine.Engine _engine;
    private readonly Func<bool> _stop;
    private readonly Target _t;
    private readonly SqliteConnection _db;
    private readonly string _tmp;
    private long _stateAt;

    private JwServerWork(Engine.Engine engine, Func<bool> stop, Target t, SqliteConnection db, string tmp) =>
        (_engine, _stop, _t, _db, _tmp) = (engine, stop, t, db, tmp);

    /// <summary>Jeden kousek práce. Vrací, za kolik ms pokračovat; záporné = server tu už není.</summary>
    public static long Run(Engine.Engine engine, string dir, Func<bool> stop)
    {
        lock (Gate)
        {
            if (Find(engine) is not { } t) return -1;
            string tmp = Path.Combine(dir, "jwserver");
            Directory.CreateDirectory(tmp);
            Clear(tmp);
            try
            {
                using SqliteConnection db = Open(Path.Combine(dir, "jwserver.db"));
                return new JwServerWork(engine, stop, t, db, tmp).Work();
            }
            finally
            {
                Clear(tmp);
            }
        }
    }

    private static void Clear(string dir)
    {
        foreach (string f in Directory.GetFiles(dir)) Remove(f);
    }

    private static void Remove(string file)
    {
        try { File.Delete(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // smaže se při dalším spuštění
    }

    private static SqliteConnection Open(string file)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString());
        try
        {
            db.Open();
            Exec(db, "CREATE TABLE IF NOT EXISTS pub(klic TEXT PRIMARY KEY, sym TEXT NOT NULL, cislo INTEGER NOT NULL, typ INTEGER NOT NULL, rok INTEGER NOT NULL, "
                + "nazev TEXT NOT NULL, obalka TEXT NOT NULL, rada TEXT NOT NULL, podpis TEXT NOT NULL, velikost INTEGER NOT NULL, schema INTEGER NOT NULL, soubor TEXT NOT NULL, "
                + "hotovo TEXT NOT NULL DEFAULT '', verze INTEGER NOT NULL DEFAULT 0, zmena TEXT NOT NULL DEFAULT '', clanku INTEGER NOT NULL DEFAULT 0, "
                + "pokusy INTEGER NOT NULL DEFAULT 0, dalsi INTEGER NOT NULL DEFAULT 0, chyba TEXT NOT NULL DEFAULT '')");
            Exec(db, "CREATE TABLE IF NOT EXISTS clanek(pub TEXT NOT NULL, poradi INTEGER NOT NULL, id INTEGER NOT NULL, nazev TEXT NOT NULL, nad TEXT NOT NULL, "
                + "otisk TEXT NOT NULL, zmena TEXT NOT NULL, novy INTEGER NOT NULL, PRIMARY KEY(pub, id)) WITHOUT ROWID");
            Exec(db, "CREATE TABLE IF NOT EXISTS soubor(jmeno TEXT PRIMARY KEY)"); // změněné, ještě nezapsané do kolekce
            Exec(db, "CREATE TABLE IF NOT EXISTS hodnota(klic TEXT PRIMARY KEY, h TEXT NOT NULL)");
            return db;
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    private long Work()
    {
        long start = Now();
        if (Replaced()) return -1;
        try
        {
            long last = Number(Value("kontrola"));
            bool ready = Value("katalog").Length > 0;
            if (!ready || _t.Config.NextAfter(Time(last)) <= Time(start) || last > start)
            {
                if (!ready) State("bezi", "katalog", "", true);
                long wait = Catalog();
                if (wait > 0) return wait;
                Share(false, "bezi");
            }
            Flush("");
            string file = "";
            foreach (JwServer.Publication p in Waiting())
            {
                if (_stop() || Now() - start > SliceMs)
                {
                    Flush("");
                    State(_stop() ? "ceka" : "bezi", "", "", true);
                    return 0;
                }
                if (file != p.File()) Flush("");
                file = p.File();
                if (Replaced()) return -1;
                long free = Free();
                if (free < FileSpace) return Problem("misto", 6 * HourMs);
                if (free < FileSpace + 3 * p.Size) continue; // soubor, jeho obsah a databáze
                State("bezi", p.Title, "", false);
                long again = Process(p);
                if (again > 0)
                {
                    Flush("");
                    return _stop() ? Problem("", 0) : Problem("sit", again);
                }
                if (Now() - Number(Value("sdileno")) > ShareMs) Share(true, "bezi");
            }
            Flush("");
            (int done, int total) = Counts();
            Share(true, done == total ? "hotovo" : "ceka");
            long now = Now(), next = Millis(_t.Config.NextAfter(Time(now)));
            if (Scalar("SELECT min(dalsi) FROM pub WHERE dalsi > $0 AND " + WaitingSql, now) is long retry) next = Math.Min(next, retry);
            State(done == total ? "hotovo" : "ceka", "", "", true);
            LogStore.Log("Publikace", "hotovo " + done + " z " + total);
            return Math.Max(60_000, next - now);
        }
        catch (StatusException e)
        {
            LogStore.Log("Publikace", "katalog " + e.Message);
            return Problem("sit", HourMs);
        }
        catch (Exception e) when (e is IOException or HttpRequestException or InvalidDataException)
        {
            LogStore.Log("Publikace", "katalog " + e.Message);
            return _stop() ? Problem("", 0) : Problem("sit", RetryMs);
        }
    }

    private long Problem(string problem, long wait)
    {
        State("ceka", "", problem, true);
        return wait;
    }

    /// <summary>Vypnuto tady, nebo převzalo jiné zařízení (pak se vypne i tady).</summary>
    private bool Replaced()
    {
        if (Find(_engine) is not { } now || now.Config.Id != _t.Config.Id) return true;
        if (!JwServer.Replaced(_t.Config, Record(JwServer.KeyServer))) return false;
        LogStore.Log("Publikace", "zpracování převzalo jiné zařízení");
        _engine.Plugins.SetLocal(Plugin, JwServer.LocalKey, null);
        _engine.Plugins.SetLocal(Plugin, JwServer.StateKey, null);
        Bus.Post(Bus.REFRESH, null);
        return true;
    }

    // ---------------------------------------------------------------- katalog

    /// <summary>0 = máme ho, jinak za kolik ms to zkusit znovu.</summary>
    private long Catalog()
    {
        string? url = JwServer.CatalogUrl(Text(JwServer.ManifestUrl, 100_000));
        if (url == null)
        {
            LogStore.Log("Publikace", "manifest katalogu má jinou podobu");
            return Problem("katalog", DayMs);
        }
        if (url != Value("katalog"))
        {
            if (Free() < CatalogSpace) return Problem("misto", 6 * HourMs);
            string f = Path.Combine(_tmp, "katalog.db");
            List<JwServer.Publication> all;
            try
            {
                using (HttpResponseMessage r = Get(url))
                using (var gz = new GZipStream(new Net(r.Content.ReadAsStream(), _stop), CompressionMode.Decompress))
                    Save(gz, f, MaxCatalog);
                all = ReadCatalog(f);
            }
            catch (Exception e) when (e is SqliteException or InvalidCastException or FormatException or OverflowException)
            {
                LogStore.Warn("Publikace", "katalog má jinou podobu", e);
                return Problem("katalog", DayMs);
            }
            finally
            {
                Remove(f);
            }
            Dictionary<string, JwServer.Publication> before = Publications().ToDictionary(p => p.Key(), StringComparer.Ordinal);
            if (!JwServer.Complete(all.Count, before.Count))
            {
                LogStore.Log("Publikace", "katalog je neúplný: " + all.Count + " místo " + before.Count);
                return Problem("katalog", DayMs);
            }
            if (before.Count == 0) LogStore.Log("Publikace", "první katalog: " + all.Count + " publikací");
            Merge(all, before);
            Value("katalog", url);
        }
        Value("kontrola", Now().ToString(CultureInfo.InvariantCulture));
        return 0;
    }

    private static List<JwServer.Publication> ReadCatalog(string file)
    {
        var all = new List<JwServer.Publication>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        using SqliteConnection k = ReadOnly(file);
        using SqliteCommand q = Command(k, "SELECT p.KeySymbol, p.IssueTagNumber, p.PublicationTypeId, p.Title, p.IssueTitle, p.CoverTitle, p.UndatedTitle, p.Year, a.Signature, a.Size, a.SchemaVersion "
            + "FROM Publication p JOIN PublicationAsset a ON a.PublicationId = p.Id WHERE p.MepsLanguageId = " + JwServer.Language
            + " AND a.MimeType = 'application/x-jwpub' ORDER BY p.Id, a.Id");
        using SqliteDataReader c = q.ExecuteReader();
        while (c.Read())
        {
            JwServer.Publication? p = JwServer.ReadPublication(Str(c, 0), Int(c, 1), Int(c, 2), Str(c, 3), Str(c, 4), Str(c, 5), Str(c, 6), Int(c, 7));
            if (p == null || string.IsNullOrEmpty(Str(c, 8)) || !keys.Add(p.Key())) continue;
            p.Signature = Str(c, 8)!;
            p.Size = c.IsDBNull(9) ? 0 : Math.Max(0, c.GetInt64(9));
            p.Schema = Int(c, 10);
            all.Add(p);
        }
        return all;
    }

    private void Merge(List<JwServer.Publication> all, Dictionary<string, JwServer.Publication> before)
    {
        using SqliteTransaction tx = _db.BeginTransaction();
        foreach (JwServer.Publication p in all)
        {
            before.Remove(p.Key(), out JwServer.Publication? old);
            Exec("INSERT INTO pub(klic, sym, cislo, typ, rok, nazev, obalka, rada, podpis, velikost, schema, soubor) VALUES($0, $1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11) "
                + "ON CONFLICT(klic) DO UPDATE SET sym = $1, cislo = $2, typ = $3, rok = $4, nazev = $5, obalka = $6, rada = $7, podpis = $8, velikost = $9, schema = $10, soubor = $11",
                p.Key(), p.Symbol, p.Issue, p.Type, p.Year, p.Title, p.Cover, p.Series, p.Signature, p.Size, p.Schema, p.File());
            if (old != null && old.Signature != p.Signature) Exec("UPDATE pub SET pokusy = 0, dalsi = 0, chyba = '' WHERE klic = $0", p.Key());
        }
        foreach (JwServer.Publication p in before.Values) // z katalogu zmizela
        {
            Exec("DELETE FROM pub WHERE klic = $0", p.Key());
            Exec("DELETE FROM clanek WHERE pub = $0", p.Key());
            Dirty(p.File());
        }
        tx.Commit();
    }

    // ---------------------------------------------------------------- publikace

    private static readonly string WaitingSql = "typ <> " + JwServer.Bible + " AND (hotovo <> podpis OR verze <> schema + " + JwServer.PrintVersion * 1000 + ")";

    private List<JwServer.Publication> Waiting()
    {
        List<JwServer.Publication> l = Rows("SELECT " + Columns + " FROM pub WHERE dalsi <= $0 AND " + WaitingSql, Row, Now());
        var reading = new HashSet<string>(StringComparer.Ordinal);
        if (_t.Config.States.Length > 0 && PluginHost.HasCollection(_t.Plugin.Package, _t.Config.States))
            foreach (PluginEntry e in _engine.PluginData(_t.Plugin).All(_t.Config.States)) if (JwServer.Reading(e.Json)) reading.Add(e.Key);
        return JwServer.Order(l, reading);
    }

    /// <summary>0 = vyřízeno (i s chybou, ta počká na další pokus), jinak za kolik ms zkusit síť znovu.</summary>
    private long Process(JwServer.Publication p)
    {
        string? url;
        try
        {
            for (int i = 0; i < PauseMs; i += 100) // šetrně k serveru
            {
                if (_stop()) return 1000;
                Thread.Sleep(100);
            }
            url = JwServer.FileUrl(Text(JwServer.LinkUrl(p.Symbol, p.Issue), 2_000_000));
        }
        catch (StatusException e)
        {
            if (e.Code is 429 or 503) return HourMs;
            if (e.Code != 404)
            {
                Failed(p, e.Message);
                return 0;
            }
            url = null;
        }
        catch (Exception e) when (e is IOException or HttpRequestException)
        {
            LogStore.Log("Publikace", p.Key() + " odkaz " + e.Message);
            return RetryMs;
        }
        var now = new List<JwServer.Article>(); // bez odkazu = není ke stažení, nemá ani články
        if (url != null)
        {
            string f = Path.Combine(_tmp, "pub.jwpub"), db = Path.Combine(_tmp, "pub.db");
            try
            {
                using (HttpResponseMessage r = Get(url)) Save(new Net(r.Content.ReadAsStream(), _stop), f, MaxFile);
                using (FileStream s = File.OpenRead(f))
                    if (!JwPub.Read(s, db).StartsWith("{\"ok\":true", StringComparison.Ordinal) || !File.Exists(db)) throw new InvalidDataException("soubor nejde přečíst");
                Remove(f);
                now = Articles(db);
            }
            catch (Exception e) when (e is IOException or HttpRequestException or InvalidDataException or SqliteException or InvalidCastException
                or InvalidOperationException or UnauthorizedAccessException or FormatException or OverflowException)
            {
                if (_stop()) return 1000;
                Failed(p, e.Message);
                return 0;
            }
            finally
            {
                Remove(f);
                Remove(db);
            }
        }
        Save(p, now);
        return 0;
    }

    private void Failed(JwServer.Publication p, string why)
    {
        int n = (int)((Scalar("SELECT pokusy FROM pub WHERE klic = $0", p.Key()) as long? ?? 0) + 1);
        Exec("UPDATE pub SET pokusy = $0, dalsi = $1, chyba = $2 WHERE klic = $3", n, Now() + JwServer.Retry(n), why, p.Key());
        LogStore.Log("Publikace", p.Key() + " " + n + ". pokus: " + why);
    }

    internal static List<JwServer.Article> Articles(string file)
    {
        var all = new List<JwServer.Article>();
        using SqliteConnection k = ReadOnly(file);
        HashSet<string> tables = Names(k, "SELECT name FROM sqlite_master WHERE type = 'table'", 0), has = Names(k, "PRAGMA table_info(Document)", 1);
        var units = new Dictionary<int, int>();
        var prints = new JwServer.Prints();
        if (tables.Contains("TextUnit") && tables.Contains("SearchIndexDocument") && tables.Contains("Word"))
        {
            using (SqliteCommand q = Command(k, "SELECT Id, TextUnitId FROM TextUnit WHERE Type = 'Document'"))
            using (SqliteDataReader c = q.ExecuteReader()) while (c.Read()) units[Int(c, 0)] = Int(c, 1);
            using (SqliteCommand q = Command(k, "SELECT w.Word, s.TextUnitIndices, s.PositionalListIndex, s.PositionalList FROM SearchIndexDocument s JOIN Word w ON w.WordId = s.WordId"))
            using (SqliteDataReader c = q.ExecuteReader()) while (c.Read()) prints.Word(Str(c, 0) ?? "", Blob(c, 1), Blob(c, 2), Blob(c, 3));
        }
        string sql = "SELECT DocumentId, MepsDocumentId, Title" + string.Concat(new[] { "TocTitle", "ContextTitle", "Class" }.Select(x => has.Contains(x) ? ", " + x : ", ''"))
            + " FROM Document ORDER BY DocumentId LIMIT " + JwPub.MaxArticles; // starší soubory některé sloupce nemají
        var ids = new HashSet<long>();
        using SqliteCommand d = Command(k, sql);
        using SqliteDataReader r = d.ExecuteReader();
        while (r.Read())
        {
            string? print = units.TryGetValue(Int(r, 0), out int u) ? prints.Of(u) : null;
            JwServer.Article? a = JwServer.ReadArticle(r.IsDBNull(1) ? 0 : r.GetInt64(1), Str(r, 2), Str(r, 3), Str(r, 4), Str(r, 5), print);
            if (a == null || !ids.Add(a.Id)) continue;
            if (print == null)
            {
                using SqliteCommand q = Command(k, "SELECT Content FROM Document WHERE DocumentId = $0", Int(r, 0));
                a.Print = JwServer.ContentPrint(q.ExecuteScalar() as byte[] ?? []); // náhradní otisk článku bez rejstříku
            }
            all.Add(a);
        }
        return all;
    }

    private void Save(JwServer.Publication p, List<JwServer.Article> now)
    {
        var row = Rows("SELECT hotovo, verze, zmena FROM pub WHERE klic = $0", c => (Done: c.GetString(0), Version: Int(c, 1), Changed: c.GetString(2)), p.Key());
        if (row.Count == 0) return;
        bool track = row[0].Done.Length > 0 && row[0].Version == p.Version(), first = false;
        string changed = row[0].Changed, today = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        List<JwServer.Article> old = Load(p.Key());
        if (old.Count == 0 && !track) // první zpracování tady: dny změn od dřívějšího serveru zůstanou
        {
            first = true;
            old = Shared(p);
        }
        if (JwServer.Merge(old, now, track, today)) changed = today;
        if (first) foreach (JwServer.Article a in now) if (string.CompareOrdinal(a.Changed, changed) > 0) changed = a.Changed;
        using SqliteTransaction tx = _db.BeginTransaction();
        Exec("DELETE FROM clanek WHERE pub = $0", p.Key());
        int i = 0;
        foreach (JwServer.Article a in now)
            Exec("INSERT INTO clanek VALUES($0, $1, $2, $3, $4, $5, $6, $7)", p.Key(), i++, a.Id, a.Title, a.Above, a.Print, a.Changed, a.Added ? 1 : 0);
        Exec("UPDATE pub SET hotovo = podpis, verze = $0, zmena = $1, clanku = $2, pokusy = 0, dalsi = 0, chyba = '' WHERE klic = $3 AND podpis = $4",
            p.Version(), changed, now.Count, p.Key(), p.Signature);
        Dirty(p.File());
        tx.Commit();
    }

    private List<JwServer.Article> Load(string pub) => Rows("SELECT id, nazev, nad, otisk, zmena, novy FROM clanek WHERE pub = $0 ORDER BY poradi", c => new JwServer.Article
    {
        Id = c.GetInt64(0), Title = c.GetString(1), Above = c.GetString(2), Print = c.GetString(3), Changed = c.GetString(4), Added = Int(c, 5) == 1
    }, pub);

    private List<JwServer.Article> Shared(JwServer.Publication p)
    {
        var l = new List<JwServer.Article>();
        int parts = 0;
        for (int i = 0; i <= parts && i < 100; i++)
        {
            if (Record("c." + p.File() + (i > 0 ? "." + i : "")) is not { } json) break;
            try
            {
                using JsonDocument d = JsonDocument.Parse(json);
                if (i == 0 && d.RootElement.TryGetProperty("dal", out JsonElement more)) parts = more.GetInt32();
                if (!d.RootElement.GetProperty("d").TryGetProperty(p.Key(), out JsonElement part)) continue;
                foreach (JsonElement x in part.EnumerateArray())
                    if (x.TryGetProperty("z", out JsonElement z) && z.ValueKind == JsonValueKind.String)
                        l.Add(new JwServer.Article { Id = x.GetProperty("i").GetInt64(), Changed = z.GetString()!, Added = x.TryGetProperty("j", out _) });
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
            {
                break; // záznam v jiném tvaru
            }
        }
        return l;
    }

    // ---------------------------------------------------------------- výsledek do kolekce doplňku

    private void Dirty(string file) => Exec("INSERT OR IGNORE INTO soubor VALUES($0)", file);

    /// <summary>Zapíše záznamy změněných souborů.</summary>
    private void Flush(string except)
    {
        foreach (string f in Rows("SELECT jmeno FROM soubor WHERE jmeno <> $0", c => c.GetString(0), except))
        {
            List<KeyValuePair<string, List<JwServer.Article>>> pubs = Rows("SELECT klic FROM pub WHERE soubor = $0 AND clanku > 1 ORDER BY cislo", c => c.GetString(0), f)
                .Select(k => KeyValuePair.Create(k, Load(k))).ToList();
            var records = JwServer.ArticleRecords(f, pubs);
            Write(records);
            for (int i = 0; i < 100; i++) // díly, které už nejsou
            {
                string k = "c." + f + (i > 0 ? "." + i : "");
                if (records.Any(x => x.Key == k)) continue;
                if (Record(k) == null) break;
                Delete(k);
            }
            Exec("DELETE FROM soubor WHERE jmeno = $0", f);
        }
    }

    /// <summary>Seznam publikací (ranges = i kde který článek je) a průběh pro ostatní zařízení.</summary>
    private void Share(bool ranges, string state)
    {
        List<string> before = Parts();
        var records = JwServer.CatalogRecords(Publications()).ToList();
        if (ranges)
        {
            var where = new SortedDictionary<long, string>();
            foreach ((long id, string place) in Rows("SELECT c.id, p.soubor, p.klic, p.clanku FROM clanek c JOIN pub p ON p.klic = c.pub ORDER BY p.rok, p.klic",
                c => (c.GetInt64(0), Int(c, 3) > 1 ? c.GetString(1) : "=" + c.GetString(2)))) where[id] = place;
            records.Add(KeyValuePair.Create(JwServer.KeyRanges, JwServer.Ranges(where)));
        }
        (int done, int total) = Counts();
        long now = Now();
        records.Add(KeyValuePair.Create(JwServer.KeyServer, JwServer.Record(_t.Config, _engine.Prefs.Name(), done, total, state, now)));
        Write(records);
        foreach (string k in before) if (records.All(x => x.Key != k)) Delete(k);
        Value("sdileno", now.ToString(CultureInfo.InvariantCulture));
    }

    private List<string> Parts()
    {
        if (Record(JwServer.KeyCatalog) is not { } json) return [];
        try
        {
            using JsonDocument d = JsonDocument.Parse(json);
            return d.RootElement.GetProperty("dily").EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.StartsWith("k.", StringComparison.Ordinal)).ToList();
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return [];
        }
    }

    private string Plugin => _t.Plugin.Package.Id;

    private string? Record(string key) => _engine.PluginData(_t.Plugin).Get(_t.Config.Collection, key);

    private void Write(IEnumerable<KeyValuePair<string, string>> records) => // shodné vynechá
        _engine.ImportPluginRecords(_t.Plugin.SpaceId, Plugin, records.Select(x => new PluginImportRow(_t.Config.Collection, x.Key, x.Value)).ToList());

    private void Delete(string key) => _engine.SavePluginRecord(_t.Plugin.SpaceId, Plugin, _t.Config.Collection, key, null, true);

    // ---------------------------------------------------------------- databáze

    private const string Columns = "sym, cislo, typ, rok, nazev, obalka, rada, podpis, velikost, schema, zmena, clanku";

    private static JwServer.Publication Row(SqliteDataReader c) => new()
    {
        Symbol = c.GetString(0), Issue = Int(c, 1), Type = Int(c, 2), Year = Int(c, 3), Title = c.GetString(4), Cover = c.GetString(5), Series = c.GetString(6),
        Signature = c.GetString(7), Size = c.GetInt64(8), Schema = Int(c, 9), Changed = c.GetString(10), Articles = Int(c, 11)
    };

    private List<JwServer.Publication> Publications() => Rows("SELECT " + Columns + " FROM pub ORDER BY sym, cislo", Row);

    private (int Done, int Total) Counts() => Rows("SELECT count(*), coalesce(sum(CASE WHEN " + WaitingSql + " THEN 1 ELSE 0 END), 0) FROM pub WHERE typ <> " + JwServer.Bible,
        c => (Int(c, 0) - Int(c, 1), Int(c, 0)))[0];

    private void State(string state, string what, string problem, bool now)
    {
        long t0 = Now();
        if (!now && t0 - _stateAt < StateMs) return;
        _stateAt = t0;
        (int done, int total) = Counts();
        if (Find(_engine) == null) return; // mezitím vypnuto
        try
        {
            _engine.Plugins.SetLocal(Plugin, JwServer.StateKey, JwServer.State(done, total, state, what, problem, t0));
            Bus.Post(Bus.REFRESH, null);
        }
        catch (IOException e)
        {
            LogStore.Log("Publikace", "průběh " + e.Message);
        }
    }

    private string Value(string key) => Scalar("SELECT h FROM hodnota WHERE klic = $0", key) as string ?? "";

    private void Value(string key, string h) => Exec("INSERT OR REPLACE INTO hodnota VALUES($0, $1)", key, h);

    private void Exec(string sql, params object[] args) => Exec(_db, sql, args);

    private static void Exec(SqliteConnection db, string sql, params object[] args)
    {
        using SqliteCommand c = Command(db, sql, args);
        c.ExecuteNonQuery();
    }

    private object? Scalar(string sql, params object[] args)
    {
        using SqliteCommand c = Command(_db, sql, args);
        return c.ExecuteScalar();
    }

    private List<T> Rows<T>(string sql, Func<SqliteDataReader, T> row, params object[] args)
    {
        var l = new List<T>();
        using SqliteCommand c = Command(_db, sql, args);
        using SqliteDataReader r = c.ExecuteReader();
        while (r.Read()) l.Add(row(r));
        return l;
    }

    /// <summary>Hodnoty args jsou v dotazu $0, $1, …</summary>
    private static SqliteCommand Command(SqliteConnection db, string sql, params object[] args)
    {
        SqliteCommand c = db.CreateCommand(); // otevřenou transakci spojení převezme sám
        c.CommandText = sql;
        for (int i = 0; i < args.Length; i++) c.Parameters.AddWithValue("$" + i, args[i]);
        return c;
    }

    private static SqliteConnection ReadOnly(string file)
    {
        var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        try { c.Open(); }
        catch { c.Dispose(); throw; }
        return c;
    }

    private static HashSet<string> Names(SqliteConnection k, string sql, int column)
    {
        var l = new HashSet<string>(StringComparer.Ordinal);
        using SqliteCommand q = Command(k, sql);
        using SqliteDataReader c = q.ExecuteReader();
        while (c.Read()) l.Add(c.GetString(column));
        return l;
    }

    private static string? Str(SqliteDataReader c, int i) => c.IsDBNull(i) ? null : c.GetString(i);
    private static int Int(SqliteDataReader c, int i) => c.IsDBNull(i) ? 0 : unchecked((int)c.GetInt64(i));
    private static byte[] Blob(SqliteDataReader c, int i) => c.IsDBNull(i) ? [] : c.GetFieldValue<byte[]>(i);

    // ---------------------------------------------------------------- pomocné

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private static long Number(string s) => s.Length == 0 ? 0 : long.Parse(s, CultureInfo.InvariantCulture);
    private static DateTime Time(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;
    private static long Millis(DateTime t) => new DateTimeOffset(DateTime.SpecifyKind(t, DateTimeKind.Local)).ToUnixTimeMilliseconds();
    private long Free() => new DriveInfo(Path.GetFullPath(_tmp)).AvailableFreeSpace;

    private static HttpResponseMessage Get(string url)
    {
        if (!JwServer.SafeUrl(url)) throw new IOException("adresa mimo jw.org");
        var q = new HttpRequestMessage(HttpMethod.Get, url);
        q.Headers.TryAddWithoutValidation("User-Agent", "NotesOtuTom/" + AppInfo.VersionName);
        HttpResponseMessage r;
        try { r = Http.Send(q, HttpCompletionOption.ResponseHeadersRead); }
        catch (OperationCanceledException) { throw new IOException("server neodpověděl včas"); }
        try
        {
            if (!JwServer.SafeUrl(r.RequestMessage?.RequestUri?.AbsoluteUri ?? "")) throw new IOException("přesměrováno mimo jw.org");
            if (r.StatusCode != HttpStatusCode.OK) throw new StatusException((int)r.StatusCode);
            return r;
        }
        catch
        {
            r.Dispose();
            throw;
        }
    }

    /// <summary>
    /// notes.jwpub.articles (od 0.9.61, JwPubFetch.java): články jedné publikace hned na vyžádání, přímo z jw.org a na kterémkoli zařízení.
    /// Soubor je v zařízení jen po dobu čtení.
    /// </summary>
    public static string FetchArticles(PluginPackage pkg, string symbol, int issue)
    {
        try { JwServer.Allowed(pkg); }
        catch (IOException e) { return RssFeed.Error(e.Message); }
        if (!JwServer.Symbol(symbol) || issue < 0) return RssFeed.Error(Lang.T("Soubor nelze přečíst."));
        const string missing = "{\"ok\":false,\"neni\":true}"; // jw.org k publikaci žádný soubor nemá
        string? f = null;
        try
        {
            string? url = JwServer.FileUrl(Text(JwServer.LinkUrl(symbol, issue), 2_000_000, () => false));
            if (url == null) return missing;
            f = Path.Combine(Path.GetTempPath(), "jwpub-" + Guid.NewGuid().ToString("N") + ".jwpub");
            using (HttpResponseMessage r = Get(url)) Save(new Net(r.Content.ReadAsStream(), () => false), f, MaxFile);
            using FileStream s = File.OpenRead(f);
            return JwPub.Read(s);
        }
        catch (StatusException e) when (e.Code is 404 or 400) { return missing; } // 400 = zkratku jw.org nezná
        catch (Exception e) when (e is IOException or HttpRequestException or UnauthorizedAccessException)
        {
            LogStore.Log("Doplněk", pkg.Id + ": články " + symbol + " " + issue + " " + e.Message);
            return RssFeed.Error(Lang.T("{0} se nepodařilo stáhnout.", Lang.T("Soubor")));
        }
        finally
        {
            if (f != null) Remove(f);
        }
    }

    private string Text(string url, int max) => Text(url, max, _stop);

    private static string Text(string url, int max, Func<bool> stop)
    {
        using HttpResponseMessage r = Get(url);
        using var s = new Net(r.Content.ReadAsStream(), stop);
        var b = new MemoryStream();
        Copy(s, b, max);
        return Encoding.UTF8.GetString(b.GetBuffer(), 0, (int)b.Length);
    }

    private static void Save(Stream s, string file, long max)
    {
        using FileStream f = File.Create(file);
        Copy(s, f, max);
    }

    private static void Copy(Stream from, Stream to, long max)
    {
        byte[] b = new byte[65536];
        long sum = 0;
        for (int n; (n = from.Read(b, 0, b.Length)) > 0;)
        {
            if ((sum += n) > max) throw new IOException("odpověď je moc velká");
            to.Write(b, 0, n);
        }
    }

    /// <summary>Čtení ze sítě, které se dá zastavit a nečeká donekonečna (HttpClient.Timeout hlídá jen hlavičky).</summary>
    private sealed class Net(Stream s, Func<bool> stop) : Stream
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (stop()) throw new IOException("zastaveno");
            using var time = new CancellationTokenSource(ReadTimeoutMs);
            try { return s.ReadAsync(buffer.AsMemory(offset, count), time.Token).AsTask().GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { throw new IOException("server přestal posílat"); }
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) s.Dispose();
            base.Dispose(disposing);
        }
    }
}

/// <summary>Kdy server publikací pracuje (JwServerJob.java): časovač aplikace volá Check, práce běží ve vlastním vlákně s nízkou prioritou.</summary>
public sealed class JwServerJob(Engine.Engine engine, string dir, Func<JwServer.Config, bool> ready)
{
    private readonly object _lock = new();
    private object? _worker;
    private DateTime _next = DateTime.MinValue;
    private volatile bool _closed;

    /// <summary>Nastavení se změnilo: začít hned s novými podmínkami, nebo přestat.</summary>
    public void Changed()
    {
        lock (_lock)
        {
            _worker = null; // rozdělaný soubor se zahodí
            _next = DateTime.MinValue;
        }
        Check();
    }

    public void Close()
    {
        _closed = true;
        lock (_lock) _worker = null;
    }

    public void Check()
    {
        lock (_lock)
        {
            bool may = !_closed && JwServerWork.Find(engine) is { } t && ready(t.Config);
            if (!may)
            {
                _worker = null; // podmínky přestaly platit
                return;
            }
            DateTime now = DateTime.UtcNow;
            if (_worker != null || now < _next) return;
            var me = new object();
            _worker = me;
            new Thread(() => Work(me)) { IsBackground = true, Priority = ThreadPriority.Lowest, Name = "publikace" }.Start();
        }
    }

    private void Work(object me)
    {
        long delay;
        try
        {
            delay = JwServerWork.Run(engine, dir, () => Volatile.Read(ref _worker) != me);
        }
        catch (Exception e)
        {
            LogStore.Warn("Publikace", "zpracování", e);
            delay = 30 * 60_000L;
        }
        lock (_lock)
        {
            if (_worker != me) return; // mezitím zastaveno nebo změna nastavení
            _worker = null;
            _next = DateTime.UtcNow.AddMilliseconds(Math.Max(0, delay));
        }
    }
}
