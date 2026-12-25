using System.Text.Json;
using System.Text.RegularExpressions;
using NotesOtuTom.Core.Engine;

namespace NotesOtuTom.Core.Plugins;

public sealed record PluginEntry(string Key, string Json, long Updated, string Author);

/// <summary>Úložiště jednoho doplňku v jeho prostoru.</summary>
public interface IPluginData
{
    IEnumerable<PluginEntry> All(string collection);
    /// <summary>null = záznam není nebo je smazaný.</summary>
    string? Get(string collection, string key);
    /// <summary>json null = smazat.</summary>
    void Put(string collection, string key, string? json);
    /// <summary>Místní hodnota mimo sdílená data, null = není.</summary>
    string? Local(string key);
    /// <summary>json null = smazat.</summary>
    void SetLocal(string key, string? json);
    /// <summary>Společné štítky u záznamů kolekce (od 0.9.37): klíč → štítky.</summary>
    IReadOnlyDictionary<string, List<string>> Tags(string collection);
    IReadOnlyList<TagList.Entry> TagEntries(string collection);
    /// <summary>false = některý záznam má štítků už nejvyšší počet.</summary>
    bool SetTag(string collection, IReadOnlyList<string> keys, string tag, bool on);
    /// <summary>Přejmenuje v celé aplikaci (existující cíl = sloučení).</summary>
    void RenameTag(string from, string to);
    void AdoptTags(string collection, IReadOnlyDictionary<string, List<string>> tags, IReadOnlyList<string> names);
}

/// <summary>Jediné, co doplněk od aplikace dostane: záznamy vlastních kolekcí (PluginHost.java).</summary>
public sealed class PluginHost
{
    private readonly PluginPackage _pkg;
    private readonly IPluginData _data;

    public PluginHost(PluginPackage pkg, IPluginData data) => (_pkg, _data) = (pkg, data);

    public string Call(string request)
    {
        try
        {
            using JsonDocument d = JsonDocument.Parse(request);
            return JsonSerializer.Serialize(new Dictionary<string, object?> { ["v"] = Run(d.RootElement) });
        }
        catch (Exception e)
        {
            return JsonSerializer.Serialize(new Dictionary<string, object?> { ["chyba"] = e.Message });
        }
    }

    private object? Run(JsonElement r)
    {
        string? op = r[0].GetString();
        if (op == "nahodne") return Crypto.Hex(Crypto.Random(16));
        if (op == "mistni_cti") return _data.Local(Key(r, 1));
        if (op == "mistni_uloz")
        {
            string? value = r.GetArrayLength() > 2 ? r[2].GetString() : null;
            if (value != null) JsonDocument.Parse(value).Dispose();
            _data.SetLocal(Key(r, 1), value);
            return null;
        }
        // Denní upozornění (od 0.9.29, PluginReminder): nastavení jen v tomto zařízení.
        if (op == "upozorneni_cti")
        {
            if (!_pkg.Permissions.Contains("upozorneni")) throw new IOException("Doplněk nemá oprávnění k upozorněním");
            string? j = _data.Local(PluginReminder.LocalKey);
            if (j == null || PluginReminder.Parse(j) == null) return null;
            using JsonDocument d = JsonDocument.Parse(j);
            return d.RootElement.Clone();
        }
        if (op == "upozorneni_uloz")
        {
            string? value = r.GetArrayLength() > 1 && r[1].ValueKind == JsonValueKind.String ? r[1].GetString() : null;
            _data.SetLocal(PluginReminder.LocalKey, PluginReminder.Normalize(_pkg, value));
            return null;
        }
        if (!_pkg.Permissions.Contains("data")) throw new IOException("Doplněk nemá oprávnění k datům");
        string? c = r[1].GetString();
        if (c == null || _pkg.Collections.All(x => x.Id != c)) throw new IOException("Doplněk nemá kolekci " + c);
        if (op!.StartsWith("stitky_", StringComparison.Ordinal) && !_pkg.Permissions.Contains("stitky"))
            throw new IOException("Doplněk nemá oprávnění ke štítkům");
        switch (op)
        {
            case "stitky_seznam":
                return _data.TagEntries(c).Select(e => new object[] { e.Name, e.Count }).ToList();
            case "stitky_vse":
                return _data.Tags(c);
            case "stitky_nastav":
                return _data.SetTag(c, Enumerable.Range(0, r[2].GetArrayLength()).Select(i => Key(r[2], i)).ToList(),
                    TagList.Clean(r[3].GetString()) ?? throw new IOException("Neplatný štítek"), r[4].GetBoolean());
            case "stitky_prejmenuj":
                _data.RenameTag(r[2].GetString()!, TagList.Clean(r[3].GetString()) ?? throw new IOException("Neplatný štítek"));
                return null;
            case "stitky_prevezmi":
                _data.AdoptTags(c, r[2].EnumerateObject().ToDictionary(p => Key(p.Name), p => Strings(p.Value), StringComparer.Ordinal), Strings(r[3]));
                return null;
            case "vse":
                return _data.All(c).Select(x => new Dictionary<string, object>
                    { ["klic"] = x.Key, ["json"] = x.Json, ["zmeneno"] = x.Updated, ["autor"] = x.Author }).ToList();
            case "cti":
                return _data.Get(c, Key(r, 2));
            case "uloz":
                string json = (r.GetArrayLength() > 3 ? r[3].GetString() : null) ?? throw new IOException("Chybí hodnota záznamu");
                JsonDocument.Parse(json).Dispose();
                _data.Put(c, Key(r, 2), json);
                return null;
            case "smaz":
                _data.Put(c, Key(r, 2), null);
                return null;
            default:
                throw new IOException("Neznámé volání " + op);
        }
    }

    private static List<string> Strings(JsonElement l) => l.EnumerateArray().Select(x => x.GetString() ?? "").ToList();

    /// <summary>Smí doplněk otevřít okno štítků nad touto kolekcí?</summary>
    public static bool CanTag(PluginPackage pkg, string collection) => pkg.Permissions.Contains("data")
        && pkg.Permissions.Contains("stitky") && pkg.Collections.Any(x => x.Id == collection);

    private static string Key(JsonElement r, int i) => Key(r.GetArrayLength() > i && r[i].ValueKind == JsonValueKind.String ? r[i].GetString() : null);

    private static string Key(string? k)
    {
        return k != null && Regex.IsMatch(k, @"\A[A-Za-z0-9_.:-]{1,100}\z") ? k : throw new IOException("Neplatný klíč záznamu");
    }
}
