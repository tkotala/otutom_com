using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NotesOtuTom.Core.Plugins;

public sealed record InstalledPlugin(PluginPackage Package, bool Enabled, string SpaceId);

/// <summary>
/// Nainstalované doplňky (vzor: PluginStore.java). Balíček se nerozbaluje, zůstává jako jeden ověřený soubor;
/// vedle něj je stav (zapnuto, prostor dat). Stav přežije odinstalaci bez smazání dat,
/// aby se data po nové instalaci znovu našla.
/// </summary>
public sealed class PluginStore
{
    private readonly string _dir, _appVersion, _platform;
    private readonly object _lock = new();
    internal const int MaxLocal = 1_000_000;

    public PluginStore(string dir, string appVersion, string platform)
        => (_dir, _appVersion, _platform) = (dir, appVersion, platform);

    /// <summary>Ověří balíček i to, zda ho lze nainstalovat; nic neukládá (podklad pro dialog).</summary>
    public PluginPackage Inspect(byte[] zip)
    {
        PluginPackage p = PluginPackage.Read(zip);
        if (p.Language != null) throw new IOException(Lang.T("Jazykový balíček otevřete samostatně"));
        if (!p.Platforms.Contains(_platform)) throw new IOException(Lang.T("Doplněk není pro toto zařízení"));
        if (PluginPackage.CompareVersions(_appVersion, p.MinApp) < 0)
            throw new IOException(Lang.T("Doplněk potřebuje Notes OtuTom {0} nebo novější", p.MinApp));
        InstalledPlugin? old = Get(p.Id);
        if (old != null && PluginPackage.CompareVersions(p.Version, old.Package.Version) < 0)
            throw new IOException(Lang.T("Je nainstalovaná novější verze {0}", old.Package.Version));
        return p;
    }

    /// <summary>Nainstaluje nebo aktualizuje. Nový doplněk je zapnutý, aktualizace stav nemění.</summary>
    public InstalledPlugin Install(byte[] zip)
    {
        lock (_lock)
        {
            PluginPackage p = Inspect(zip);
            bool update = File.Exists(PackageFile(p.Id));
            (bool on, string? space) = State(p.Id);
            bool enabled = !update || on;
            space ??= Convert.ToHexString(Crypto.Random(16)).ToLowerInvariant();
            SaveState(p.Id, enabled, space);
            Write(PackageFile(p.Id), zip);
            return new InstalledPlugin(p, enabled, space);
        }
    }

    /// <summary>Nainstalovaný doplněk, null = není nebo je balíček poškozený.</summary>
    public InstalledPlugin? Get(string id)
    {
        lock (_lock)
        {
            if (!PluginPackage.ValidId(id) || !File.Exists(PackageFile(id))) return null;
            try
            {
                PluginPackage p = PluginPackage.Read(File.ReadAllBytes(PackageFile(id)));
                (bool on, string? space) = State(id);
                return p.Id != id || space == null ? null : new InstalledPlugin(p, on, space);
            }
            catch (IOException)
            {
                return null;
            }
        }
    }

    /// <summary>Balíček nainstalovaného doplňku tak, jak přišel (i s podpisem autora).</summary>
    public byte[] PackageBytes(string id)
    {
        lock (_lock)
        {
            if (!PluginPackage.ValidId(id)) throw new IOException(Lang.T("Neplatný doplněk"));
            return File.ReadAllBytes(PackageFile(id));
        }
    }

    public List<InstalledPlugin> List()
    {
        lock (_lock)
        {
            if (!Directory.Exists(_dir)) return new List<InstalledPlugin>();
            return Directory.GetFiles(_dir, "p-*.notesplugin")
                .Select(f => Path.GetFileName(f)[2..^12]).OrderBy(x => x, StringComparer.Ordinal)
                .Select(Get).OfType<InstalledPlugin>().ToList();
        }
    }

    public void SetEnabled(string id, bool enabled)
    {
        lock (_lock) SaveState(id, enabled, Require(id).SpaceId);
    }

    /// <summary>Přepne doplněk na jiný prostor dat (například sdílený někým jiným).</summary>
    public void SetSpace(string id, string spaceId)
    {
        if (!ValidSpace(spaceId)) throw new IOException(Lang.T("Neplatný prostor doplňku"));
        lock (_lock) SaveState(id, Require(id).Enabled, spaceId);
    }

    /// <summary>Odebere balíček; forgetData zapomene i prostor (záznamy v databázi maže volající).</summary>
    public void Uninstall(string id, bool forgetData)
    {
        if (!PluginPackage.ValidId(id)) throw new IOException(Lang.T("Neplatné id doplňku"));
        lock (_lock)
        {
            if (!Directory.Exists(_dir)) return;
            File.Delete(PackageFile(id));
            if (!forgetData) return;
            File.Delete(StateFile(id));
            File.Delete(LocalFile(id));
        }
    }

    /// <summary>Místní hodnota doplňku (JSON), null = není. Nesdílí se.</summary>
    public string? GetLocal(string id, string key)
    {
        lock (_lock) return LocalValues(id).GetValueOrDefault(key);
    }

    /// <summary>json null = smazat.</summary>
    public void SetLocal(string id, string key, string? json)
    {
        if (!PluginPackage.ValidId(id)) throw new IOException(Lang.T("Neplatné id doplňku"));
        lock (_lock)
        {
            SortedDictionary<string, string> m = LocalValues(id);
            if (json == null) m.Remove(key);
            else m[key] = json;
            byte[] data = JsonSerializer.SerializeToUtf8Bytes(m);
            if (data.Length > MaxLocal) throw new IOException(Lang.T("Místní úložiště doplňku je plné"));
            Write(LocalFile(id), data);
        }
    }

    /// <summary>Jen pomocné hodnoty: nečitelný soubor se bere jako prázdný.</summary>
    private SortedDictionary<string, string> LocalValues(string id)
    {
        var empty = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (!PluginPackage.ValidId(id) || !File.Exists(LocalFile(id))) return empty;
        try
        {
            return new SortedDictionary<string, string>(
                JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllBytes(LocalFile(id))) ?? new(), StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return empty;
        }
    }

    private InstalledPlugin Require(string id) => Get(id) ?? throw new IOException(Lang.T("Doplněk není nainstalovaný"));

    private static bool ValidSpace(string? s) => s != null && Regex.IsMatch(s, @"\A[0-9a-f]{32}\z");

    // Předpona kvůli názvům, které si Windows vyhrazuje (con, nul…).
    private string PackageFile(string id) => Path.Combine(_dir, "p-" + id + ".notesplugin");
    private string StateFile(string id) => Path.Combine(_dir, "p-" + id + ".json");
    private string LocalFile(string id) => Path.Combine(_dir, "p-" + id + ".mistni");

    /// <summary>Bez souboru (false, null). Poškozený stav je chyba, aby se data neztratila z dohledu.</summary>
    private (bool, string?) State(string id)
    {
        if (!File.Exists(StateFile(id))) return (false, null);
        try
        {
            using JsonDocument d = JsonDocument.Parse(File.ReadAllBytes(StateFile(id)));
            JsonElement on = d.RootElement.GetProperty("zapnuto");
            string? space = d.RootElement.GetProperty("prostor").GetString();
            if (ValidSpace(space)) return (on.GetBoolean(), space);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new IOException(Lang.T("Poškozený stav doplňku {0}", id), e);
        }
        throw new IOException(Lang.T("Poškozený stav doplňku {0}", id));
    }

    private void SaveState(string id, bool enabled, string space)
        => Write(StateFile(id), Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
            new Dictionary<string, object> { ["zapnuto"] = enabled, ["prostor"] = space })));

    private void Write(string target, byte[] data)
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllBytes(target + ".tmp", data);
        File.Move(target + ".tmp", target, true);
    }
}
