using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace NotesOtuTom.Core.Plugins;

/// <summary>
/// Rozbor kanálu RSS 2.0 / Atom pro doplňky s oprávněním „rss“ (RssFeed.java, od 0.9.26, notes.rss.fetch).
/// JSON {ok, nazev, polozky: [{guid, titulek, odkaz, souhrn, autor, obrazek, publikovano}]} nebo {ok: false, chyba}.
/// Společné případy windows/vectors/rss/*.xml + rss.json.
/// </summary>
public static class RssFeed
{
    public const int MaxBytes = 5 * 1024 * 1024, MaxItems = 300, MaxSummary = 600;
    private static readonly string[] Months = { "jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec" };
    private static readonly Regex Rfc822 = new(
        @"\A(?:[A-Za-z]{3},[ \t\n\v\f\r]*)?([0-9]{1,2})[ \t\n\v\f\r]+([A-Za-z]{3})[A-Za-z]*[ \t\n\v\f\r]+([0-9]{2,4})[ \t\n\v\f\r]+([0-9]{1,2}):([0-9]{2})(?::([0-9]{2}))?[ \t\n\v\f\r]*([+-][0-9]{4}|[A-Za-z]{1,5})?",
        RegexOptions.CultureInvariant);
    private static readonly Regex Img = new(@"<img[^>]*?[ \t\n\v\f\r]src[ \t\n\v\f\r]*=[ \t\n\v\f\r]*[""']([^""']+)[""']", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Space = new(@"[ \t\n\v\f\r]+", RegexOptions.CultureInvariant);

    public static string Error(string message) => JsonSerializer.Serialize(new { ok = false, chyba = message });

    public static string Parse(byte[] xml)
    {
        XElement root;
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersFromEntities = 1024 };
            using var r = XmlReader.Create(new MemoryStream(xml), settings);
            root = XDocument.Load(r).Root ?? throw new XmlException();
        }
        catch (Exception e) when (e is XmlException or InvalidOperationException)
        {
            return Error(Lang.T("Kanál není platné RSS ani Atom."));
        }
        string kind = root.Name.LocalName;
        bool atom = kind == "feed";
        if (!atom && kind != "rss" && kind != "RDF") return Error(Lang.T("Kanál není platné RSS ani Atom."));
        XElement? channel = atom ? root : Child(root, "channel");
        if (channel == null) return Error(Lang.T("Kanál nemá channel."));
        var o = new StringBuilder("{\"ok\":true,\"nazev\":").Append(Quote(Text(Child(channel, "title")))).Append(",\"polozky\":[");
        int n = 0;
        foreach (XElement it in (atom || kind == "RDF" ? root : channel).Elements())
        {
            if (n >= MaxItems) break;
            if (it.Name.LocalName != (atom ? "entry" : "item")) continue;
            string link = atom ? AtomLink(it) : Text(Child(it, "link"));
            string guid = Text(Child(it, atom ? "id" : "guid"));
            if (guid.Length == 0) guid = link;
            string title = Clean(Text(Child(it, "title")), 500);
            if (guid.Length == 0) guid = title;
            if (guid.Length == 0) continue;
            string html = atom ? First(Text(Child(it, "summary")), Text(Child(it, "content"))) : First(Text(Child(it, "description")), Text(Child(it, "encoded")));
            string author = atom ? Text(Child(Child(it, "author"), "name")) : First(Text(Child(it, "creator")), Text(Child(it, "author")));
            string date = atom ? First(Text(Child(it, "published")), Text(Child(it, "updated"))) : First(Text(Child(it, "pubDate")), Text(Child(it, "date")));
            o.Append(n++ == 0 ? "" : ",").Append("{\"guid\":").Append(Quote(Cut(guid, 500)))
                .Append(",\"titulek\":").Append(Quote(title))
                .Append(",\"odkaz\":").Append(Quote(link.StartsWith("https://", StringComparison.Ordinal) || link.StartsWith("http://", StringComparison.Ordinal) ? Cut(link, 2000) : ""))
                .Append(",\"souhrn\":").Append(Quote(Clean(html, MaxSummary)))
                .Append(",\"autor\":").Append(Quote(Clean(author, 200)))
                .Append(",\"obrazek\":").Append(Quote(Image(it, html)))
                .Append(",\"publikovano\":").Append(Time(date).ToString(CultureInfo.InvariantCulture)).Append('}');
        }
        return o.Append("]}").ToString();
    }

    private static string Quote(string s) => JsonSerializer.Serialize(s);

    private static XElement? Child(XElement? e, string local) => e?.Elements().FirstOrDefault(c => c.Name.LocalName == local);

    private static string Text(XElement? e) => e == null ? "" : e.Value.Trim();

    private static string First(string a, string b) => a.Length == 0 ? b : a;

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max];

    private static string Attr(XElement e, string name) => (string?)e.Attribute(name) ?? "";

    private static string AtomLink(XElement it)
    {
        string any = "";
        foreach (XElement l in it.Elements().Where(c => c.Name.LocalName == "link"))
        {
            string rel = Attr(l, "rel"), href = Attr(l, "href").Trim();
            if (rel.Length == 0 || rel == "alternate") return href;
            if (any.Length == 0) any = href;
        }
        return any;
    }

    private static string Image(XElement it, string html)
    {
        foreach (XElement e in it.Elements())
        {
            string n = e.Name.LocalName, url = Attr(e, "url").Trim();
            if ((n == "enclosure" && Attr(e, "type").StartsWith("image/", StringComparison.Ordinal) || n == "thumbnail" || n == "content" && e.Attribute("url") != null)
                && url.StartsWith("https://", StringComparison.Ordinal)) return Cut(url, 2000);
        }
        Match m = Img.Match(html);
        return m.Success && m.Groups[1].Value.StartsWith("https://", StringComparison.Ordinal) ? Cut(m.Groups[1].Value, 2000) : "";
    }

    /// <summary>Text bez značek HTML, se základními entitami a jednou mezerou mezi slovy.</summary>
    internal static string Clean(string html, int max)
    {
        string s = Regex.Replace(html, @"<(script|style)[^>]*>.*?</\1>", " ", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        s = Regex.Replace(s, "<[^>]*>", " ")
            .Replace("&nbsp;", " ").Replace("&lt;", "<").Replace("&gt;", ">").Replace("&quot;", "\"").Replace("&#39;", "'")
            .Replace("&apos;", "'").Replace("&amp;", "&");
        s = Regex.Replace(Space.Replace(s, " "), " ([.,;:!?])", "$1").Trim();
        if (s.Length <= max) return s;
        int cut = s.LastIndexOf(' ', max - 1);
        return s[..(cut > max / 2 ? cut : max - 1)] + "…";
    }

    /// <summary>RFC 822 (RSS) nebo ISO 8601 (Atom) → ms od 1970, 0 = nelze přečíst.</summary>
    internal static long Time(string s)
    {
        s = s.Trim();
        if (s.Length == 0) return 0;
        // Jako OffsetDateTime.parse: ISO jen s časovou zónou.
        if (Regex.IsMatch(s, @"\A[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9:.]+(Z|[+-][0-9]{2}:[0-9]{2})\z", RegexOptions.CultureInvariant)
            && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset iso))
            return iso.ToUnixTimeMilliseconds();
        Match m = Rfc822.Match(s);
        if (!m.Success) return 0;
        int mon = Array.IndexOf(Months, m.Groups[2].Value.ToLowerInvariant()) + 1;
        if (mon == 0) return 0;
        try
        {
            int N(int g) => int.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture);
            int y = N(3);
            if (y < 100) y += y < 70 ? 2000 : 1900;
            var t = new DateTime(y, mon, N(1), N(4), N(5), m.Groups[6].Success ? N(6) : 0);
            string z = m.Groups[7].Success ? m.Groups[7].Value.ToUpperInvariant() : "";
            int off = 0;
            if (z.StartsWith('+') || z.StartsWith('-'))
                off = (int.Parse(z.Substring(1, 2), CultureInfo.InvariantCulture) * 60 + int.Parse(z.Substring(3, 2), CultureInfo.InvariantCulture)) * (z[0] == '-' ? -1 : 1);
            else if (z.Length == 3 && z[0] != 'G' && z[0] != 'U')
            {
                int b = "ECMP".IndexOf(z[0]);
                if (b >= 0) off = (-5 - b + (z[1] == 'D' ? 1 : 0)) * 60;
            }
            return new DateTimeOffset(t, TimeSpan.FromMinutes(off)).ToUnixTimeMilliseconds();
        }
        catch (ArgumentException)
        {
            return 0;
        }
    }
}
