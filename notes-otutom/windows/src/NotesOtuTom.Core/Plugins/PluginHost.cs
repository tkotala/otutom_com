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
    /// <summary>Jméno tohoto zařízení.</summary>
    string Device();
    /// <summary>Společné štítky u záznamů kolekce (od 0.9.37): klíč → štítky.</summary>
    IReadOnlyDictionary<string, List<string>> Tags(string collection);
    IReadOnlyList<TagList.Entry> TagEntries(string collection);
    /// <summary>false = některý záznam má štítků už nejvyšší počet.</summary>
    bool SetTag(string collection, IReadOnlyList<string> keys, string tag, bool on);
    /// <summary>Přejmenuje v celé aplikaci (existující cíl = sloučení).</summary>
    void RenameTag(string from, string to);
    void AdoptTags(string collection, IReadOnlyDictionary<string, List<string>> tags, IReadOnlyList<string> names);
}

/// <summary>Podklad vestavěného přehledu Doplňky (od 0.9.40): čte záznamy zapnutých doplňků.</summary>
public interface IPluginOverview
{
    IReadOnlyList<InstalledPlugin> Plugins();
    IPluginData Data(InstalledPlugin p);
    /// <summary>Změní se s každou změnou záznamů a štítků.</summary>
    string Revision();
}

/// <summary>Jediné, co doplněk od aplikace dostane: záznamy vlastních kolekcí (PluginHost.java).</summary>
public sealed class PluginHost
{
    private readonly PluginPackage _pkg;
    private readonly IPluginData _data;

    private readonly IPluginOverview? _overview;

    /// <summary>overview smí dostat jen přehled, který je součástí aplikace.</summary>
    public PluginHost(PluginPackage pkg, IPluginData data, IPluginOverview? overview = null) => (_pkg, _data, _overview) = (pkg, data, overview);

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

    internal static bool HasCollection(PluginPackage pkg, string collection) => pkg.Collections.Any(x => x.Id == collection);

    /// <summary>Server publikací (od 0.9.60, JwServer): nastavení jen v tomto zařízení, sdílený je jen záznam, kdo a jak daleko je.</summary>
    private object? Server(string op, JsonElement r)
    {
        JwServer.Allowed(_pkg);
        JwServer.Config? old = JwServer.Parse(_data.Local(JwServer.LocalKey));
        if (op == "server_cti")
        {
            string? state = old == null ? null : _data.Local(JwServer.StateKey);
            return new Dictionary<string, object?> { ["nastaveni"] = Element(old?.Json()), ["stav"] = Element(state) };
        }
        if (op != "server_uloz") throw new IOException(Lang.T("Neznámé volání {0}", op));
        string? json = r.GetArrayLength() > 1 && r[1].ValueKind == JsonValueKind.String ? r[1].GetString() : null;
        if (json == null)
        {
            _data.SetLocal(JwServer.LocalKey, null);
            _data.SetLocal(JwServer.StateKey, null);
            if (old != null && JwServer.Parse(_data.Get(old.Collection, JwServer.KeyServer))?.Id == old.Id) _data.Put(old.Collection, JwServer.KeyServer, null);
            return null;
        }
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        JwServer.Config c = JwServer.Normalize(_pkg, json, old, Crypto.Hex(Crypto.Random(8)), now);
        _data.Put(c.Collection, JwServer.KeyServer, JwServer.Record(c, _data.Device(), 0, 0, "ceka", now));
        _data.SetLocal(JwServer.LocalKey, c.Json());
        return null;
    }

    private static object? Element(string? json)
    {
        if (json == null) return null;
        using JsonDocument d = JsonDocument.Parse(json);
        return d.RootElement.Clone();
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
            if (!_pkg.Permissions.Contains("upozorneni")) throw new IOException(Lang.T("Doplněk nemá oprávnění k upozorněním"));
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
        if (op!.StartsWith("server_", StringComparison.Ordinal)) return Server(op, r);
        if (op.StartsWith("prehled_", StringComparison.Ordinal)) return Overview(op, r);
        if (!_pkg.Permissions.Contains("data")) throw new IOException(Lang.T("Doplněk nemá oprávnění k datům"));
        string? c = r[1].GetString();
        if (c == null || _pkg.Collections.All(x => x.Id != c)) throw new IOException(Lang.T("Doplněk nemá kolekci {0}", c));
        if (op.StartsWith("stitky_", StringComparison.Ordinal) && !_pkg.Permissions.Contains("stitky"))
            throw new IOException(Lang.T("Doplněk nemá oprávnění ke štítkům"));
        switch (op)
        {
            case "stitky_seznam":
                return _data.TagEntries(c).Select(e => new object[] { e.Name, e.Count }).ToList();
            case "stitky_vse":
                return _data.Tags(c);
            case "stitky_nastav":
                return _data.SetTag(c, Enumerable.Range(0, r[2].GetArrayLength()).Select(i => Key(r[2], i)).ToList(),
                    TagList.Clean(r[3].GetString()) ?? throw new IOException(Lang.T("Neplatný štítek")), r[4].GetBoolean());
            case "stitky_prejmenuj":
                _data.RenameTag(r[2].GetString()!, TagList.Clean(r[3].GetString()) ?? throw new IOException(Lang.T("Neplatný štítek")));
                return null;
            case "stitky_prevezmi":
                _data.AdoptTags(c, r[2].EnumerateObject().ToDictionary(p => Key(p.Name), p => Strings(p.Value), StringComparer.Ordinal), Strings(r[3]));
                return null;
            case "vse":
                return Rows(_data, c);
            case "cti":
                return _data.Get(c, Key(r, 2));
            case "uloz":
                string json = (r.GetArrayLength() > 3 ? r[3].GetString() : null) ?? throw new IOException(Lang.T("Chybí hodnota záznamu"));
                JsonDocument.Parse(json).Dispose();
                _data.Put(c, Key(r, 2), json);
                return null;
            case "smaz":
                _data.Put(c, Key(r, 2), null);
                return null;
            default:
                throw new IOException(Lang.T("Neznámé volání {0}", op));
        }
    }

    private static object Rows(IPluginData data, string c) => data.All(c).Select(x => new Dictionary<string, object>
        { ["klic"] = x.Key, ["json"] = x.Json, ["zmeneno"] = x.Updated, ["autor"] = x.Author }).ToList();

    /// <summary>Volání přehledu Doplňky; záznamy a štítky jen ze zapnutého doplňku, který je sám uvádí ve svém popisu.</summary>
    private object? Overview(string op, JsonElement r)
    {
        if (_overview == null) throw new IOException(Lang.T("Doplněk nemá oprávnění k přehledu"));
        IReadOnlyList<InstalledPlugin> all = _overview.Plugins();
        if (op == "prehled_doplnky")
            return all.Select(p => new Dictionary<string, object>
            {
                ["id"] = p.Package.Id, ["nazev"] = p.Package.Title, ["sekce"] = p.Package.SectionTitle ?? "", ["verze"] = p.Package.Version,
                ["autor"] = p.Package.Author, ["cizi"] = !p.Package.ByAuthor, ["zapnuto"] = p.Enabled,
                ["manifest"] = System.Text.Encoding.UTF8.GetString(p.Package.File(PluginPackage.Manifest)!)
            }).ToList();
        if (op == "prehled_revize")
            return _overview.Revision() + string.Concat(all.Select(p => $" {p.Package.Id} {p.Package.Version} {p.Enabled} {p.SpaceId}"));
        string? c = r[1].GetString();
        string id = Key(r, 2);
        InstalledPlugin? x = all.FirstOrDefault(p => p.Package.Id == id && p.Enabled && p.Package.Permissions.Contains("data")
            && p.Package.Collections.Any(k => k.Id == c));
        if (x != null && op == "prehled_zaznamy") return Rows(_overview.Data(x), c!);
        if (x != null && op == "prehled_stitky")
            return CanTag(x.Package, c!) ? _overview.Data(x).Tags(c!) : new Dictionary<string, List<string>>();
        throw new IOException(Lang.T("Neznámé volání {0}", op));
    }

    private static List<string> Strings(JsonElement l) => l.EnumerateArray().Select(x => x.GetString() ?? "").ToList();

    /// <summary>Smí doplněk otevřít okno štítků nad touto kolekcí?</summary>
    public static bool CanTag(PluginPackage pkg, string collection) => pkg.Permissions.Contains("data")
        && pkg.Permissions.Contains("stitky") && pkg.Collections.Any(x => x.Id == collection);

    private static string Key(JsonElement r, int i) => Key(r.GetArrayLength() > i && r[i].ValueKind == JsonValueKind.String ? r[i].GetString() : null);

    private static string Key(string? k)
    {
        return k != null && Regex.IsMatch(k, @"\A[A-Za-z0-9_.:-]{1,100}\z") ? k : throw new IOException(Lang.T("Neplatný klíč záznamu"));
    }
}
