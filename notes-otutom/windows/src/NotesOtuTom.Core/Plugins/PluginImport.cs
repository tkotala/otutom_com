using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NotesOtuTom.Core.Plugins;

public sealed record PluginImportRow(string Collection, string Key, string Json);

/// <summary>Soubor s daty doplňku (PluginImport.java, notes-plugin-data/1). Celý se ověří dřív, než se cokoli uloží.</summary>
public static class PluginImport
{
    public const string Format = "notes-plugin-data/1";
    public const int MaxFile = 20_000_000;
    public const int MaxRecords = 20_000;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static List<PluginImportRow> Read(byte[] file, PluginPackage pkg)
    {
        if (file.Length > MaxFile) throw new IOException("Soubor s daty je příliš velký");
        if (!pkg.Permissions.Contains("data")) throw new IOException("Doplněk nemá oprávnění k datům");
        try
        {
            using JsonDocument d = JsonDocument.Parse(Utf8.GetString(file));
            return Read(d.RootElement, pkg);
        }
        // InvalidOperationException = osamocená polovina znaku v textu.
        catch (Exception e) when (e is JsonException or DecoderFallbackException or InvalidOperationException)
        {
            throw new IOException("Soubor neobsahuje data doplňku", e);
        }
    }

    private static List<PluginImportRow> Read(JsonElement m, PluginPackage pkg)
    {
        if (m.ValueKind != JsonValueKind.Object || Text(m, "format") != Format)
            throw new IOException("Soubor neobsahuje data doplňku");
        if (Text(m, "plugin") != pkg.Id) throw new IOException("Data patří jinému doplňku");
        if (!m.TryGetProperty("records", out JsonElement list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() == 0)
            throw new IOException("V souboru nejsou žádné záznamy");
        if (list.GetArrayLength() > MaxRecords) throw new IOException("Soubor má příliš mnoho záznamů");
        var collections = pkg.Collections.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var rows = new List<PluginImportRow>();
        foreach (JsonElement o in list.EnumerateArray())
        {
            int no = rows.Count + 1;
            if (o.ValueKind != JsonValueKind.Object) throw Bad(no, "není objekt");
            string? c = Text(o, "collection"), k = Text(o, "key"), j = Text(o, "json");
            if (c == null || !collections.Contains(c)) throw Bad(no, "neznámá kolekce");
            if (k == null || !Regex.IsMatch(k, @"\A[A-Za-z0-9_.:-]{1,100}\z")) throw Bad(no, "neplatný klíč");
            if (j == null) throw Bad(no, "chybí hodnota");
            if (j.Length > Protocol.MaxPluginJson) throw Bad(no, "příliš velká hodnota");
            try
            {
                using JsonDocument v = JsonDocument.Parse(j);
                CheckText(v.RootElement);
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException)
            {
                throw Bad(no, "neplatná hodnota");
            }
            if (!seen.Add(c + "/" + k)) throw Bad(no, "opakovaný klíč");
            rows.Add(new PluginImportRow(c, k, j));
        }
        return rows;
    }

    /// <summary>Osamocenou polovinu znaku (\ud800) čtečka odhalí až při čtení textu; Java ji odmítne hned.</summary>
    private static void CheckText(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.String) e.GetString();
        else if (e.ValueKind == JsonValueKind.Array) foreach (JsonElement x in e.EnumerateArray()) CheckText(x);
        else if (e.ValueKind == JsonValueKind.Object)
            foreach (JsonProperty p in e.EnumerateObject())
            {
                _ = p.Name;
                CheckText(p.Value);
            }
    }

    private static string? Text(JsonElement m, string key)
        => m.TryGetProperty(key, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static IOException Bad(int no, string why) => new($"Záznam {no}: {why}");
}
