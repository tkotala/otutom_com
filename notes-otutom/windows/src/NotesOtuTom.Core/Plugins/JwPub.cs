using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace NotesOtuTom.Core.Plugins;

/// <summary>
/// Údaje o publikaci ze souboru .jwpub pro doplňky s oprávněním „jwpub“ (od 0.9.38, notes.jwpub.pick).
/// Z manifest.json {ok, symbol, nazev, rok, cislo, typ, jazyk} nebo {ok: false, chyba}, od 0.9.59 i clanky z databáze
/// publikace: [{i: číslo článku, n: název, d: nadřazený řádek, v: 1 = obálka, tiráž nebo obsah}]. Text publikace se zahodí.
/// Totéž JwPub.java a JwPubArticles.java, společné případy windows/vectors/jwpub.json.
/// </summary>
public static class JwPub
{
    public const int MaxManifest = 1_000_000, MaxArticles = 10_000;
    private const long MaxContents = 600_000_000, MaxDb = 300_000_000;

    public static string Read(Stream file) => Read(file, null);

    /// <summary>S db místo článků uloží databázi publikace; když v souboru není nebo je moc velká, soubor db nevznikne.</summary>
    internal static string Read(Stream file, string? db)
    {
        try
        {
            using var zip = new ZipArchive(file, ZipArchiveMode.Read);
            ZipArchiveEntry? e = zip.GetEntry("manifest.json");
            if (e == null) return Bad();
            using Stream s = e.Open();
            var b = new MemoryStream();
            byte[] buf = new byte[8192];
            for (int n; (n = s.Read(buf)) > 0;)
            {
                b.Write(buf, 0, n);
                if (b.Length > MaxManifest) return Bad();
            }
            string r = Manifest(b.ToArray());
            if (!r.StartsWith("{\"ok\":true", StringComparison.Ordinal)) return r;
            if (db == null) return WithArticles(r, Articles(zip.GetEntry("contents")));
            if (!Database(zip.GetEntry("contents"), db + ".zip", db)) File.Delete(db);
            return r;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or JsonException or ArgumentException or NotSupportedException)
        {
            return Bad();
        }
    }

    /// <summary>Databáze je jen po dobu čtení v dočasné složce. Když ji přečíst nejde, zůstanou údaje o publikaci bez článků.</summary>
    private static List<string> Articles(ZipArchiveEntry? contents)
    {
        var list = new List<string>();
        string dir = Path.Combine(Path.GetTempPath(), "notes-jwpub-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            string db = Path.Combine(dir, "p.db");
            if (Database(contents, Path.Combine(dir, "contents"), db)) ReadArticles(db, list);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or SqliteException or InvalidOperationException or UnauthorizedAccessException
            or NotSupportedException or InvalidCastException)
        {
            list.Clear();
        }
        finally
        {
            try { Directory.Delete(dir, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return list;
    }

    /// <summary>inner = pomocný soubor pro vnitřní zip.</summary>
    private static bool Database(ZipArchiveEntry? contents, string inner, string db)
    {
        if (contents == null || contents.Length > MaxContents) return false;
        try
        {
            if (!Extract(contents, inner, MaxContents)) return false;
            using ZipArchive z = ZipFile.OpenRead(inner);
            ZipArchiveEntry? e = z.Entries.FirstOrDefault(x => x.FullName.EndsWith(".db", StringComparison.Ordinal));
            return e != null && Extract(e, db, MaxDb);
        }
        finally
        {
            File.Delete(inner);
        }
    }

    private static bool Extract(ZipArchiveEntry e, string path, long max)
    {
        using Stream s = e.Open();
        using FileStream f = File.Create(path);
        byte[] buf = new byte[65536];
        long sum = 0;
        for (int n; (n = s.Read(buf)) > 0;)
        {
            if ((sum += n) > max) return false;
            f.Write(buf, 0, n);
        }
        return true;
    }

    private static void ReadArticles(string path, List<string> list)
    {
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        c.Open();
        var has = new HashSet<string>();
        using SqliteCommand q = c.CreateCommand();
        q.CommandText = "PRAGMA table_info(Document)";
        using (SqliteDataReader r = q.ExecuteReader()) while (r.Read()) has.Add(r.GetString(1));
        q.CommandText = "SELECT MepsDocumentId, Title" + string.Concat(new[] { "TocTitle", "ContextTitle", "Class" }.Select(x => has.Contains(x) ? ", " + x : ", ''"))
            + " FROM Document ORDER BY DocumentId LIMIT " + MaxArticles; // starší soubory některé sloupce nemají
        var ids = new HashSet<long>();
        using SqliteDataReader d = q.ExecuteReader();
        string Col(int i) => d.IsDBNull(i) ? "" : d.GetString(i);
        while (d.Read())
        {
            if (d.IsDBNull(0)) continue;
            long id = d.GetInt64(0);
            string a = Article(id, Col(1), Col(2), Col(3), Col(4));
            if (a.Length > 0 && ids.Add(id)) list.Add(a);
        }
    }

    /// <summary>Řádek tabulky Document jako prvek clanky, bez názvu nebo čísla prázdný text.</summary>
    public static string Article(long id, string? title, string? toc, string? context, string? cls)
    {
        string n = Clean(toc, 300), d = Clean(context, 200);
        if (n.Length == 0) n = Clean(title, 300);
        if (id <= 0 || id >= 1_000_000_000_000 || n.Length == 0) return "";
        return "{\"i\":" + id + ",\"n\":" + JsonSerializer.Serialize(n) + (d.Length == 0 ? "" : ",\"d\":" + JsonSerializer.Serialize(d))
            + (cls is "39" or "18" or "68" ? ",\"v\":1" : "") + "}";
    }

    private static string WithArticles(string manifest, List<string> articles) =>
        articles.Count == 0 ? manifest : manifest[..^1] + ",\"clanky\":[" + string.Join(",", articles) + "]}";

    internal static string Clean(string? s, int max) => s == null ? "" : Tidy(Entity.Replace(s, m =>
    {
        if (m.Groups[3].Success) return m.Groups[3].Value switch { "amp" => "&", "lt" => "<", "gt" => ">", "quot" => "\"", "apos" => "'", _ => " " };
        int x = m.Groups[1].Success ? int.Parse(m.Groups[1].Value) : Convert.ToInt32(m.Groups[2].Value, 16);
        return x < 32 || x > 0x10FFFF || x is >= 0xD800 and < 0xE000 ? " " : char.ConvertFromUtf32(x);
    }), max);

    private static readonly Regex Entity = new("&(?:#([0-9]{1,7})|#[xX]([0-9a-fA-F]{1,6})|(amp|lt|gt|quot|apos|nbsp));");

    private static string Bad() => RssFeed.Error(Lang.T("Soubor není publikace .jwpub."));

    private static string Manifest(byte[] json)
    {
        string t = new UTF8Encoding(false, true).GetString(json);
        using JsonDocument d = JsonDocument.Parse(t.StartsWith('\uFEFF') ? t[1..] : t);
        if (d.RootElement.ValueKind != JsonValueKind.Object || !d.RootElement.TryGetProperty("publication", out JsonElement p)
            || p.ValueKind != JsonValueKind.Object) return Bad();
        long issue = Number(p, "issueId");
        string symbol = Text(p, "symbol", 40), title = "";
        if (issue > 0)
        {
            // Starší čísla časopisů mají ve zkratce i rok (w97), katalog ho nemá (w).
            string undated = Text(p, "undatedSymbol", 40);
            symbol = Regex.Replace(undated.Length == 0 ? symbol : undated, "[0-9]+$", "");
            if (p.TryGetProperty("issueProperties", out JsonElement props) && props.ValueKind == JsonValueKind.Object) title = Text(props, "title", 300);
        }
        if (title.Length == 0) title = Text(p, "title", 300);
        if (symbol.Length == 0 || title.Length == 0) return Bad();
        return JsonSerializer.Serialize(new
        {
            ok = true, symbol, nazev = title, rok = Number(p, "year"), cislo = issue, typ = Text(p, "publicationType", 60), jazyk = Number(p, "language")
        });
    }

    private static string Text(JsonElement m, string key, int max)
    {
        if (!m.TryGetProperty(key, out JsonElement v) || v.ValueKind != JsonValueKind.String) return "";
        return Tidy(v.GetString()!, max);
    }

    private static string Tidy(string v, int max)
    {
        string t = Regex.Replace(Regex.Replace(v, "<[^>]*>", ""), "[ \\t\\r\\n\u00a0]+", " ").Trim(' ');
        return t.Length > max ? t[..max] : t;
    }

    private static long Number(JsonElement m, string key)
    {
        double d = m.TryGetProperty(key, out JsonElement v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
        return d > 0 && d < 1e9 ? (long)d : 0;
    }
}
