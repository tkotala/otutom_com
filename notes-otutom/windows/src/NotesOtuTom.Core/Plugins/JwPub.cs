using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NotesOtuTom.Core.Plugins;

/// <summary>
/// Údaje o publikaci ze souboru .jwpub pro doplňky s oprávněním „jwpub“ (od 0.9.38, notes.jwpub.pick).
/// Čte se jen manifest.json, obsah publikace se zahodí: {ok, symbol, nazev, rok, cislo, typ, jazyk} nebo {ok: false, chyba}.
/// Totéž JwPub.java, společné případy windows/vectors/jwpub.json.
/// </summary>
public static class JwPub
{
    public const int MaxManifest = 1_000_000;

    public static string Read(Stream file)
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
            return Manifest(b.ToArray());
        }
        catch (Exception e) when (e is IOException or InvalidDataException or JsonException or ArgumentException or NotSupportedException)
        {
            return Bad();
        }
    }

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
        string t = Regex.Replace(Regex.Replace(v.GetString()!, "<[^>]*>", ""), "[ \\t\\r\\n\u00a0]+", " ").Trim(' ');
        return t.Length > max ? t[..max] : t;
    }

    private static long Number(JsonElement m, string key)
    {
        double d = m.TryGetProperty(key, out JsonElement v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
        return d > 0 && d < 1e9 ? (long)d : 0;
    }
}
