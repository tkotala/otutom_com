using System.Text;

namespace NotesOtuTom.Core.Engine;

/// <summary>
/// Seznam štítků v okně štítků (0.9.32): hledání bez diakritiky a velikosti, řazení, filtr.
/// Totéž v Javě (core/TagList.java), společné případy windows/vectors/tag-list.json.
/// </summary>
public static class TagList
{
    /// <summary>Ve filtru „Bez štítku“; s ostatními štítky se nekombinuje.</summary>
    public const string None = "\0bez";
    public const int MaxLength = 64;

    public sealed record Entry(string Name, int Count);

    /// <summary>Tvar pro hledání: malá písmena, bez diakritiky, mezer a teček.</summary>
    public static string Norm(string? s)
    {
        var b = new StringBuilder();
        foreach (char c in (s ?? "").ToLowerInvariant().Normalize(NormalizationForm.FormD))
            if (!(c is >= '\u0300' and <= '\u036f' || Space(c) || c == '.')) b.Append(c);
        return b.ToString();
    }

    private static bool Space(char c) => c <= ' ' || c == '\u00a0';

    /// <summary>Název nového štítku: bez # na začátku, jednoduché mezery, velké první písmeno; null = nic použitelného.</summary>
    public static string? Clean(string? s)
    {
        string t = Squeeze(s);
        if (t.StartsWith('#')) t = Squeeze(t[1..]);
        if (t.Length > MaxLength)
            t = Squeeze(t[..(char.IsHighSurrogate(t[MaxLength - 1]) ? MaxLength - 1 : MaxLength)]);
        if (Norm(t).Length == 0) return null;
        return char.ToUpperInvariant(t[0]) + t[1..];
    }

    private static string Squeeze(string? s)
    {
        var b = new StringBuilder();
        bool gap = false;
        foreach (char c in s ?? "")
        {
            if (Space(c))
            {
                gap = b.Length > 0;
                continue;
            }
            if (gap) b.Append(' ');
            gap = false;
            b.Append(c);
        }
        return b.ToString();
    }

    /// <summary>Hledaný text v tvaru pro porovnání (úvodní # se nepočítá).</summary>
    public static string Query(string? s)
    {
        string t = Squeeze(s);
        return Norm(t.StartsWith('#') ? t[1..] : t);
    }

    /// <summary>Sloučí varianty lišící se jen velikostí písmen (název té nejčastější) a seřadí podle abecedy.</summary>
    public static List<Entry> Merge(IEnumerable<Entry> raw)
    {
        var best = new Dictionary<string, Entry>(StringComparer.Ordinal);
        var sum = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (Entry e in raw)
        {
            string k = e.Name.ToLowerInvariant();
            if (!best.TryGetValue(k, out Entry? b) || e.Count > b.Count
                || e.Count == b.Count && string.CompareOrdinal(e.Name, b.Name) < 0) best[k] = e;
            sum[k] = sum.GetValueOrDefault(k) + e.Count;
        }
        return best.Select(e => new Entry(e.Value.Name, sum[e.Key]))
            .OrderBy(e => Norm(e.Name), StringComparer.Ordinal).ThenBy(e => e.Name, StringComparer.Ordinal).ToList();
    }

    /// <summary>Názvy podle abecedy stejně jako v okně štítků.</summary>
    public static List<string> Sorted(IEnumerable<string> names) =>
        names.OrderBy(Norm, StringComparer.Ordinal).ThenBy(x => x, StringComparer.Ordinal).ToList();

    /// <summary>Stejný štítek i s jinou velikostí písmen, mezerami nebo bez diakritiky; přesný název má přednost.</summary>
    public static Entry? Find(IReadOnlyList<Entry> all, string name, string? except = null)
    {
        string n = Norm(name);
        var rest = all.Where(e => except == null || !Same(e.Name, except)).ToList();
        return rest.FirstOrDefault(e => Same(e.Name, name)) ?? rest.FirstOrDefault(e => Norm(e.Name) == n);
    }

    /// <summary>
    /// Řádky okna: bez hledání vybrané při otevření (top) a pak ostatní; při hledání přesná shoda, začátek, uvnitř.
    /// only = po založení jen tento štítek (null = podle hledání).
    /// </summary>
    public static List<Entry> Show(IEnumerable<Entry> all, string? search, IReadOnlyCollection<string> top, string? only)
    {
        string q = Query(search);
        string? o = only == null ? null : Norm(only);
        var parts = new[] { new List<Entry>(), new List<Entry>(), new List<Entry>() };
        foreach (Entry e in all)
        {
            string n = Norm(e.Name);
            if (o != null ? n != o : !n.Contains(q, StringComparison.Ordinal)) continue;
            parts[q.Length == 0 ? (Has(top, e.Name) ? 0 : 1) : n == q ? 0 : n.StartsWith(q, StringComparison.Ordinal) ? 1 : 2].Add(e);
        }
        return parts.SelectMany(p => p).ToList();
    }

    public static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    public static bool Has(IEnumerable<string>? tags, string name) => tags != null && tags.Any(t => Same(t, name));

    /// <summary>Filtr: všechny vybrané štítky, nebo „Bez štítku“.</summary>
    public static bool Matches(IReadOnlyCollection<string>? tags, IReadOnlyCollection<string>? filter)
    {
        if (filter == null || filter.Count == 0) return true;
        if (filter.Contains(None)) return tags == null || tags.Count == 0;
        return filter.All(f => Has(tags, f));
    }

    /// <summary>Zapne nebo vypne štítek ve výběru; „Bez štítku“ a ostatní se navzájem ruší.</summary>
    public static void Toggle(List<string> chosen, string name, bool on)
    {
        chosen.RemoveAll(x => Same(x, name) || on && (name == None || x == None));
        if (on) chosen.Add(name);
    }

    /// <summary>Náhled v okně štítků: ukotvený nadpis (první řádek s 📖, jinak prázdný) a text pod ním.</summary>
    public static (string Head, string Text) Preview(string text)
    {
        string t = text.Trim();
        int i = t.IndexOf('\n');
        return t.StartsWith("📖", StringComparison.Ordinal) && i > 0 ? (t[..i].Trim(), t[i..].Trim()) : ("", t);
    }

    /// <summary>„1 zpráva“, „3 zprávy“, „5 zpráv“.</summary>
    public static string Count(int n, string one, string few, string many) =>
        n + " " + (n == 1 ? one : n is >= 2 and <= 4 ? few : many);
}
