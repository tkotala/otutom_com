using System.Text.RegularExpressions;

namespace NotesOtuTom.Core.Net;

/// <summary>Rozpoznání protistrany v údajích, které o Bluetooth LE dávají Windows.</summary>
public static class BleId
{
    private static readonly Regex MacRegex = new(
        "(?:[0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// Adresa druhého zařízení z ID relace „BluetoothLE#BluetoothLE{náš adaptér}-{druhé zařízení}“.
    /// Je vždy poslední: podle první by měla všechna zařízení stejný klíč a rušila by si spojení.
    /// </summary>
    public static string RemoteMac(string? sessionId)
    {
        MatchCollection found = MacRegex.Matches(sessionId ?? "");
        return found.Count == 0 ? "" : found[^1].Value.Replace('-', ':').ToUpperInvariant();
    }
}
