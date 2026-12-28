using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace NotesOtuTom.Core.Plugins;

/// <summary>
/// Vlastní ikona sekce doplňku (od 0.9.27, manifest sekce.svg): jednobarevné SVG s viewBox a prvky path d, aplikace ji obarví.
/// Shodně se SvgIcon.java; vykresluje WPF (Geometry.Parse).
/// </summary>
public sealed class SvgIcon
{
    public const int MaxBytes = 32 * 1024, MaxPaths = 20;
    private static readonly Regex ViewBox = new(@"<svg\b[^>]*?\sviewBox\s*=\s*[""']([^""']*)[""']", RegexOptions.CultureInvariant);
    private static readonly Regex PathD = new(@"<path\b[^>]*?\sd\s*=\s*[""']([^""']*)[""']", RegexOptions.CultureInvariant);
    private static readonly Regex EvenOddRule = new(@"fill-rule\s*[=:]\s*[""']?evenodd", RegexOptions.CultureInvariant);
    private static readonly Regex Data = new(@"\A[MmZzLlHhVvCcSsQqTtAaEe0-9.,+\- \t\r\n]+\z", RegexOptions.CultureInvariant);

    public float X { get; }
    public float Y { get; }
    public float Width { get; }
    public float Height { get; }
    public IReadOnlyList<string> Paths { get; }

    /// <summary>fill-rule="evenodd" kdekoli v souboru = vyplňovat sudý–lichý (jinak nonzero jako SVG).</summary>
    public bool EvenOdd { get; }

    private SvgIcon(float[] box, List<string> paths, bool evenOdd)
    {
        EvenOdd = evenOdd;
        (X, Y, Width, Height) = (box[0], box[1], box[2], box[3]);
        Paths = paths;
    }

    public static SvgIcon Read(byte[]? svg)
    {
        if (svg == null) throw new IOException(Lang.T("V balíčku chybí ikona sekce"));
        if (svg.Length > MaxBytes) throw new IOException(Lang.T("Ikona sekce je větší než 32 kB"));
        string s = Encoding.UTF8.GetString(svg);
        Match v = ViewBox.Match(s);
        if (!v.Success) throw new IOException(Lang.T("Ikona sekce nemá viewBox"));
        string[] p = Regex.Split(v.Groups[1].Value.Trim(), @"[\s,]+");
        var box = new float[4];
        if (p.Length != 4) throw new IOException(Lang.T("Ikona sekce má neplatný viewBox"));
        for (int i = 0; i < 4; i++)
            if (!float.TryParse(p[i], NumberStyles.Float, CultureInfo.InvariantCulture, out box[i])) throw new IOException(Lang.T("Ikona sekce má neplatný viewBox"));
        if (!(box[2] > 0 && box[3] > 0) || float.IsInfinity(box[2]) || float.IsInfinity(box[3])) throw new IOException(Lang.T("Ikona sekce má neplatný viewBox"));
        var paths = new List<string>();
        foreach (Match m in PathD.Matches(s))
        {
            string d = m.Groups[1].Value.Trim();
            if (d.Length == 0 || !Data.IsMatch(d)) throw new IOException(Lang.T("Ikona sekce má neplatnou cestu"));
            paths.Add(d);
        }
        if (paths.Count == 0 || paths.Count > MaxPaths) throw new IOException(Lang.T("Ikona sekce musí mít 1–20 cest"));
        return new SvgIcon(box, paths, EvenOddRule.IsMatch(s));
    }
}
