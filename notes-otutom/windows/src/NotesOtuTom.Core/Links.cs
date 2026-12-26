using System.Text.RegularExpressions;

namespace NotesOtuTom.Core;

/// <summary>Adresy http(s) v běžném textu; shodně s Javou Links.java (windows/vectors/links.json). Tečka či závorka za adresou do ní nepatří.</summary>
public static class Links
{
    private static readonly Regex Url = new("(?<![A-Za-z0-9])[Hh][Tt][Tt][Pp][Ss]?://[^\\s\\u00a0\\u2000-\\u200b\\u3000<>\"„“”«»]+", RegexOptions.CultureInvariant);

    public static List<(int Start, int End)> Find(string? text)
    {
        var found = new List<(int, int)>();
        if (text == null || !text.Contains("://", StringComparison.Ordinal)) return found;
        foreach (Match m in Url.Matches(text))
        {
            int body = text.IndexOf("://", m.Index, StringComparison.Ordinal) + 3, end = m.Index + m.Length, open = 0;
            for (int i = body; i < end; i++) open += text[i] == '(' ? 1 : text[i] == ')' ? -1 : 0;
            for (; end > body; end--)
            {
                char c = text[end - 1];
                // Závorka patří k adrese, jen když v ní má svou druhou.
                if (c == '(') open--;
                else if (c == ')' && open < 0) open++;
                else if (!".,;:!?'…]}".Contains(c)) break;
            }
            if (end > body) found.Add((m.Index, end));
        }
        return found;
    }
}
