using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace NotesOtuTom.Core.Engine;

/// <summary>
/// Základní informace o Windows aplikaci (obdoba App.java).
/// Verze je stejná jako u Android buildu, jen s příponou -win.
/// </summary>
public static class AppInfo
{
    /// <summary>Verze zobrazená v UI; přípona -win se při porovnání ignoruje.</summary>
    public const string VersionName = "0.9.13-win";

    /// <summary>Číslo verze pro porovnání aktualizací.</summary>
    public const int VersionCode = 43;

    private static readonly Lazy<string> LazyDataDir =
        new(CreateDataDir, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Datová složka aplikace: %LOCALAPPDATA%\Notes OtuTom (vytvoří se při prvním použití).</summary>
    public static string DataDir => LazyDataDir.Value;

    /// <summary>„Notes OtuTom 0.9.0-win“ pro Nastavení, patičku menu i logy.</summary>
    public static string VersionLabel => "Notes OtuTom " + VersionName;

    private static string CreateDataDir()
    {
        string? local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (string.IsNullOrWhiteSpace(local))
            local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(local))
        {
            local = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "AppData", "Local");
        }

        string dir = Path.Combine(local!, "Notes OtuTom");
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>
    /// Porovná verze typu 0.7.0. Neznámá verze je „starší“, aby se instalace
    /// poslala i kontaktům, které se ještě neozvaly (App.versionOlder).
    /// </summary>
    public static bool VersionOlder(string? other, string? current)
    {
        if (string.IsNullOrWhiteSpace(other))
            return true;

        int[] a = ParseVersion(other);
        int[] b = ParseVersion(current);
        int count = Math.Max(a.Length, b.Length);
        for (int i = 0; i < count; i++)
        {
            int av = i < a.Length ? a[i] : 0;
            int bv = i < b.Length ? b[i] : 0;
            if (av != bv)
                return av < bv;
        }
        return false;
    }

    /// <summary>Rozdělí verzi na čísla; část za první pomlčkou (např. -win) se zahodí.</summary>
    private static int[] ParseVersion(string? version)
    {
        string clean = (version ?? "").Trim();
        int dash = clean.IndexOf('-');
        if (dash > 0)
            clean = clean[..dash];

        string[] parts = clean.Split('.');
        int[] result = new int[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            var digits = new StringBuilder(parts[i].Length);
            foreach (char c in parts[i])
            {
                if (c >= '0' && c <= '9')
                    digits.Append(c);
            }
            result[i] = int.TryParse(
                digits.ToString(),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out int value)
                ? value
                : 0;
        }
        return result;
    }
}
