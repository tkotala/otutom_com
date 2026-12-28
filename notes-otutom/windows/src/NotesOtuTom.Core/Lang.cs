using System.Globalization;
using System.Text;
using System.Text.Json;

namespace NotesOtuTom;

/// <summary>
/// Texty aplikace. Zdrojem je čeština přímo v kódu: Lang.T("Smazat „{0}“?", jméno); jazykový balíček k ní dodá překlad.
/// Chybí-li překlad, použije se angličtina, a když není ani ta, čeština. Nic tu nesmí skončit chybou.
/// Do logů a do porovnávání textů se Lang.T nepoužívá.
/// </summary>
public static class Lang
{
    private static volatile Dictionary<string, string>? _map, _fallback;
    private static volatile Dictionary<string, string>? _back;
    private static volatile string _plural = "cs";

    /// <summary>Kód jazyka, „cs“ bez balíčku.</summary>
    public static string Code { get; private set; } = "cs";

    /// <summary>Nastaví jazyk. Balíček: {"kod":"en","mnozne":"en","texty":{"český text":"překlad"}}; null = čeština.</summary>
    public static void Load(string? pack, string? fallback = null)
    {
        (string code, string plural, Dictionary<string, string>? map) = Read(pack);
        _fallback = map == null ? null : Read(fallback).map;
        _plural = plural;
        _back = null;
        _map = map;
        Code = code;
    }

    private static (string code, string plural, Dictionary<string, string>? map) Read(string? pack)
    {
        if (string.IsNullOrEmpty(pack)) return ("cs", "cs", null);
        using JsonDocument d = JsonDocument.Parse(pack);
        string code = d.RootElement.GetProperty("kod").GetString() ?? "cs";
        string plural = d.RootElement.TryGetProperty("mnozne", out JsonElement m) ? m.GetString() ?? code : code;
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (JsonProperty p in d.RootElement.GetProperty("texty").EnumerateObject())
            if (p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is { Length: > 0 } s) map[p.Name] = s;
        return (code, plural, map);
    }

    private static string? Find(string cs)
    {
        Dictionary<string, string>? map = _map;
        if (map == null) return null;
        return map.TryGetValue(cs, out string? s) || _fallback is { } f && f.TryGetValue(cs, out s) ? s : null;
    }

    public static string T(string cs) => Find(cs) ?? cs;

    public static string T(string cs, params object?[] args) => Fill(Find(cs) ?? cs, args);

    /// <summary>Počet s podstatným jménem: „3 zprávy“. Překlad má tvary oddělené |, klíč je „one|few|many“.</summary>
    public static string N(int n, string one, string few, string many)
    {
        string? s = _map == null ? null : Find(one + "|" + few + "|" + many);
        if (s == null) return n + " " + (n == 1 ? one : n >= 2 && n <= 4 ? few : many);
        string[] forms = s.Split('|');
        return n + " " + forms[Math.Min(Form(_plural, n), forms.Length - 1)];
    }

    /// <summary>Pořadí tvaru podle pravidel jazyka (stejně v Lang.java).</summary>
    public static int Form(string rule, int n)
    {
        int d = n % 10, h = n % 100;
        switch (rule)
        {
            case "cs": return n == 1 ? 0 : n >= 2 && n <= 4 ? 1 : 2;
            case "pl": return n == 1 ? 0 : d >= 2 && d <= 4 && (h < 12 || h > 14) ? 1 : 2;
            case "ru": return d == 1 && h != 11 ? 0 : d >= 2 && d <= 4 && (h < 12 || h > 14) ? 1 : 2;
            case "lt": return d == 1 && (h < 11 || h > 19) ? 0 : d >= 2 && (h < 11 || h > 19) ? 1 : 2;
            case "lv": return d == 1 && h != 11 ? 0 : 1;
            case "ro": return n == 1 ? 0 : n == 0 || h >= 1 && h <= 19 ? 1 : 2;
            case "sl": return h == 1 ? 0 : h == 2 ? 1 : h == 3 || h == 4 ? 2 : 3;
            case "ar": return n == 0 ? 0 : n == 1 ? 1 : n == 2 ? 2 : h >= 3 && h <= 10 ? 3 : h >= 11 ? 4 : 5;
            case "fr": return n <= 1 ? 0 : 1;
            case "ja": return 0;
            default: return n == 1 ? 0 : 1;
        }
    }

    /// <summary>Český zdroj zobrazeného textu, když se podle něj rozhoduje (nebezpečná tlačítka).</summary>
    public static string Source(string shown)
    {
        Dictionary<string, string>? map = _map;
        if (map == null) return shown;
        Dictionary<string, string>? back = _back;
        if (back == null)
        {
            back = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var p in map) back.TryAdd(p.Value, p.Key);
            _back = back;
        }
        return back.TryGetValue(shown, out string? cs) ? cs : shown;
    }

    /// <summary>Přeloží texty ve vlastním skriptu nebo stránce aplikace: tr('…') a prvky s data-t.</summary>
    public static string Asset(string name, string src)
    {
        bool html = name.EndsWith(".html", StringComparison.Ordinal);
        if (_map == null || !html && !name.EndsWith(".js", StringComparison.Ordinal)) return src;
        if (!html)
            return System.Text.RegularExpressions.Regex.Replace(src, @"\btr\('((?:[^'\\]|\\.)*)'",
                m => "tr('" + T(m.Groups[1].Value).Replace("\\", "\\\\").Replace("'", "\\'").Replace("\n", "\\n") + "'");
        return System.Text.RegularExpressions.Regex.Replace(src.Replace("<html lang=\"cs\">", "<html lang=\"" + Code + "\">"), " data-t>([^<]*)<",
            m => " data-t>" + T(m.Groups[1].Value).Replace("&", "&amp;").Replace("<", "&lt;") + "<");
    }

    /// <summary>Ověří balíček a vrátí jeho kód.</summary>
    public static string Check(string pack) => Read(pack) is { map: not null } p ? p.code : "";

    /// <summary>Doplní {0}, {1}… Neznámou značku nechá být; {{ a }} jsou závorky.</summary>
    public static string Fill(string s, object?[] args)
    {
        var b = new StringBuilder(s.Length + 16);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if ((c == '{' || c == '}') && i + 1 < s.Length && s[i + 1] == c) { b.Append(c); i++; continue; }
            if (c == '{')
            {
                int e = i + 1, n = 0;
                while (e < s.Length && s[e] >= '0' && s[e] <= '9' && e < i + 3) n = n * 10 + s[e++] - '0';
                if (e > i + 1 && e < s.Length && s[e] == '}' && n < args.Length)
                {
                    b.Append(Convert.ToString(args[n], CultureInfo.CurrentCulture));
                    i = e;
                    continue;
                }
            }
            b.Append(c);
        }
        return b.ToString();
    }
}
