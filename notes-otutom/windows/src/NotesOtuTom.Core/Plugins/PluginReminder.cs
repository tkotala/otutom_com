using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NotesOtuTom.Core.Plugins;

/// <summary>
/// Denní upozornění doplňku (od 0.9.29, oprávnění „upozorneni“; PluginReminder.java): každý den v daný čas, pokud kolekce
/// ještě nemá záznam s dnešním polem „datum“ (RRRR-MM-DD). Aplikace to pozná sama, doplněk se ke kontrole nespouští.
/// Nastavení je jen v tomto zařízení (místní hodnota doplňku pod LocalKey, kterou doplněk přes notes.local nevidí).
/// </summary>
public sealed record PluginReminder(TimeOnly Time, string Title, string Text, string Collection)
{
    /// <summary>Klíč místní hodnoty; „#“ doplněk v notes.local použít nesmí.</summary>
    public const string LocalKey = "#upozorneni";
    public const int MaxText = 200;

    /// <summary>Uložené nastavení; null = vypnuto nebo nečitelné.</summary>
    public static PluginReminder? Parse(string? json)
    {
        if (json == null) return null;
        try
        {
            using JsonDocument d = JsonDocument.Parse(json);
            return d.RootElement.ValueKind == JsonValueKind.Object ? From(d.RootElement, null) : null;
        }
        catch (Exception) { return null; }
    }

    /// <summary>Ověří zadání doplňku a vrátí JSON k uložení; null = vypnout.</summary>
    public static string? Normalize(PluginPackage pkg, string? json)
    {
        if (!pkg.Permissions.Contains("upozorneni")) throw new IOException(Lang.T("Doplněk nemá oprávnění k upozorněním"));
        if (json == null) return null;
        using JsonDocument d = JsonDocument.Parse(json);
        if (d.RootElement.ValueKind == JsonValueKind.Null) return null;
        if (d.RootElement.ValueKind != JsonValueKind.Object) throw new IOException(Lang.T("Upozornění musí být objekt"));
        PluginReminder r = From(d.RootElement, pkg);
        return JsonSerializer.Serialize(new Dictionary<string, string>
            { ["cas"] = r.TimeText, ["nazev"] = r.Title, ["text"] = r.Text, ["kolekce"] = r.Collection });
    }

    private static PluginReminder From(JsonElement m, PluginPackage? pkg)
    {
        string? cas = Str(m, "cas"), kolekce = Str(m, "kolekce");
        if (cas == null || !Regex.IsMatch(cas, @"\A([01]?\d|2[0-3]):[0-5]\d\z")) throw new IOException(Lang.T("Čas upozornění musí být HH:MM"));
        if (kolekce == null) throw new IOException(Lang.T("Upozornění nemá kolekci"));
        if (pkg != null && pkg.Collections.All(x => x.Id != kolekce)) throw new IOException(Lang.T("Doplněk nemá kolekci {0}", kolekce));
        string title = Clip(Str(m, "nazev")), body = Clip(Str(m, "text"));
        if (title.Length == 0) title = pkg?.Name ?? "";
        string[] hm = cas.Split(':');
        return new PluginReminder(new TimeOnly(int.Parse(hm[0], CultureInfo.InvariantCulture), int.Parse(hm[1], CultureInfo.InvariantCulture)), title, body, kolekce);
    }

    private static string? Str(JsonElement m, string name)
        => m.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string Clip(string? s)
    {
        s = (s ?? "").Trim();
        return s.Length > MaxText ? s[..MaxText] : s;
    }

    public string TimeText => Time.ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>Nejbližší čas upozornění ostře po t.</summary>
    public DateTime NextAfter(DateTime t)
    {
        DateTime d = t.Date + Time.ToTimeSpan();
        return d > t ? d : d.AddDays(1);
    }

    /// <summary>Má kolekce záznam s polem „datum“ rovným dni? (Záznamy jako JSON text, smazané už vynechané.)</summary>
    public static bool DoneOn(IEnumerable<string> records, DateOnly day)
    {
        string d = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        foreach (string j in records)
        {
            if (j == null || !j.Contains(d, StringComparison.Ordinal)) continue;
            try
            {
                using JsonDocument doc = JsonDocument.Parse(j);
                if (doc.RootElement.ValueKind == JsonValueKind.Object && Str(doc.RootElement, "datum") == d) return true;
            }
            catch (Exception) { /* poškozený záznam se nepočítá */ }
        }
        return false;
    }

    /// <summary>Dnešní čas upozornění, pokud nastal po last a nejpozději now; jinak null (včerejší se ráno neukazuje).</summary>
    public DateTime? DueBetween(DateTime last, DateTime now)
    {
        DateTime today = now.Date + Time.ToTimeSpan();
        return today <= now && today > last ? today : null;
    }
}
