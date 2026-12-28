using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using NotesOtuTom.Core;

namespace NotesOtuTom.Core.Engine;

/// <summary>
/// Nastavení aplikace (obdoba Prefs.java). Místo SharedPreferences se ukládá
/// do JSON souboru v datové složce. Všechny instance nad stejným souborem
/// sdílejí jednu mapu a přístup je chráněný zámkem, takže je vláknově bezpečný.
/// </summary>
public sealed class Prefs
{
    private const string FileName = "prefs.json";

    private const string KName = "name";
    private const string KId = "identity_id";
    private const string KPub = "identity_pub";
    private const string KPriv = "identity_priv";
    private const string KOnboarded = "onboarded";
    private const string KLan = "lan_enabled";
    private const string KBt = "bt_enabled";
    private const string KEco = "eco";
    private const string KService = "service_enabled";
    private const string KTailscale = "tailscale_host";
    private const string KCustomAddresses = "custom_addresses";
    private const string KCustomMigrated = "custom_addresses_migrated";
    private const string KLogRoot = "log_root";
    private const string KDiagnostics = "diagnostics_enabled";
    private const string KPlain = "identity_plain";
    private const string KStart = "start_screen";
    private const string KLastTab = "last_tab";
    private const string KMenuOrder = "menu_poradi";
    private const string KMenuHidden = "menu_skryte";
    private const string KStartKey = "uvod";
    private const string KLastKey = "posledni_sekce";
    private const string KFont = "font_percent";
    private const string KTheme = "theme";
    private const string KLang = "lang", KLangOffer = "lang_offer";
    private const string KLimitImage = "attachment_limit_image";
    private const string KLimitFile = "attachment_limit_file";
    private const string KNoteFont = "note_font_sp";
    private const string KNoteHeadingStep = "note_heading_step";
    private const string KNoteHeadingSpace = "note_heading_space";
    private const string KNoteBlockSpace = "note_block_space";
    private const string KNotesAlpha = "notes_alphabetical";
    private const string KNotesGrid = "notes_grid";
    private const string KLastNotebook = "last_notebook";

    public const int DefaultNoteFont = 16;
    public const int DefaultNoteHeadingStep = 4;
    public const int DefaultNoteHeadingSpace = 12;
    public const int DefaultNoteBlockSpace = 8;

    public const string ThemeLight = "light";
    public const string ThemeDark = "dark";
    public const string ThemeSystem = "system";

    private const int MaxCustomAddresses = 20;

    /// <summary>Výchozí složka pro export logů; samotné logy jsou v datové složce.</summary>
    /// <summary>Ruční strop příloh lze nastavit od 10 kB do technického maxima protokolu.</summary>
    public const int MinAttachmentLimit = 10_000;
    public const int MaxAttachmentLimit = Protocol.MaxAttachmentSetting;
    public const int DefaultImageLimit = Protocol.DefaultAttachmentLimit;
    public const int DefaultFileLimit = Protocol.DefaultAttachmentLimit;

    private static readonly object Gate = new();
    private static readonly Dictionary<string, Dictionary<string, JsonElement>> Stores =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly Dictionary<string, JsonElement> _values;
    private readonly string _path;

    public Prefs(string? dataDir = null)
    {
        string dir = string.IsNullOrWhiteSpace(dataDir) ? AppInfo.DataDir : dataDir!;
        Directory.CreateDirectory(dir);
        _path = Path.GetFullPath(Path.Combine(dir, FileName));

        lock (Gate)
        {
            if (!Stores.TryGetValue(_path, out Dictionary<string, JsonElement>? values))
            {
                values = LoadFile(_path);
                Stores[_path] = values;
            }
            _values = values;
        }
    }

    /// <summary>Cesta k JSON souboru (pro testy a diagnostiku).</summary>
    public string FilePath => _path;

    /// <summary>Snímek všech uložených hodnot (jen pro čtení).</summary>
    public IReadOnlyDictionary<string, JsonElement> Raw()
    {
        lock (Gate)
            return new Dictionary<string, JsonElement>(_values);
    }

    // ------------------------------------------------------------------ obecné

    public string Name() => GetString(KName, "") ?? "";
    public void SetName(string? name) => SetString(KName, name ?? "");

    public bool Onboarded()
    {
        lock (Gate)
            return GetBool(KOnboarded, false) && GetIdentityId() is not null;
    }

    public void SetOnboarded(bool value) => SetBool(KOnboarded, value);

    public bool LanEnabled() => GetBool(KLan, true);
    public void SetLanEnabled(bool value) => SetBool(KLan, value);

    public bool BtEnabled() => GetBool(KBt, true);
    public void SetBtEnabled(bool value) => SetBool(KBt, value);

    public bool Eco() => GetBool(KEco, true);
    public void SetEco(bool value) => SetBool(KEco, value);

    public bool ServiceEnabled() => GetBool(KService, true);
    public void SetServiceEnabled(bool value) => SetBool(KService, value);

    /// <summary>Zda už uživatel Běh na pozadí někdy nastavil (jinak platí volba z instalátoru).</summary>
    public bool HasServiceSetting()
    {
        lock (Gate) return _values.ContainsKey(KService);
    }

    /// <summary>
    /// Vlastní adresy tohoto zařízení (Tailscale hostname, IP, případně host:port).
    /// Posílají se v pozvánkách a při spojení se zkoušejí přednostně.
    /// </summary>
    public List<string> CustomAddresses()
    {
        lock (Gate)
        {
            var result = new List<string>();

            string? raw = null;
            if (_values.TryGetValue(KCustomAddresses, out JsonElement element)
                && element.ValueKind == JsonValueKind.String)
            {
                raw = element.GetString();
            }

            if (raw is null)
            {
                // Migrace původního jednoho pole.
                string legacy = GetString(KTailscale, "") ?? "";
                if (legacy.Trim().Length != 0)
                    result.Add(legacy.Trim());
                return result;
            }

            foreach (string line in raw.Split('\n'))
            {
                string address = line.Trim();
                if (address.Length != 0 && !ContainsIgnoreCase(result, address))
                    result.Add(address);
            }
            return result;
        }
    }

    public string? LastNotebook() => GetString(KLastNotebook, null);
    public void SetLastNotebook(string? id) => SetString(KLastNotebook, id);

    /// <summary>Otevřený projekt úkolů, "" = Agenda.</summary>
    public string TasksProject() => GetString("tasks_project", "") ?? "";
    public void SetTasksProject(string space) => SetString("tasks_project", space);
    /// <summary>Projekt v pilulce vedle Agendy.</summary>
    public string TasksLastProject() => GetString("tasks_last_project", null) ?? TasksProject();
    public void SetTasksLastProject(string space) => SetString("tasks_last_project", space);
    public HashSet<string> TasksFolded() => new((GetString("tasks_folded", "") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries));
    public void SetTasksFolded(IEnumerable<string> ids) => SetString("tasks_folded", string.Join(' ', ids));
    /// <summary>Do kdy už se na úkoly upozornilo (místní čas).</summary>
    public DateTime? TaskReminded() => DateTime.TryParseExact(GetString("task_reminded", ""), "s", System.Globalization.CultureInfo.InvariantCulture,
        System.Globalization.DateTimeStyles.None, out DateTime d) ? d : null;
    public void SetTaskReminded(DateTime at) => SetString("task_reminded", at.ToString("s", System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>Noční klid (QuietHours): pravidla „dny HH:MM-HH:MM“ oddělená „;“.</summary>
    public string QuietHours() => GetString("quiet_hours", "") ?? "";
    public void SetQuietHours(string v) => SetString("quiet_hours", v);

    /// <summary>Tlačítka po přejetí úkolu (TaskSwipe): jména akcí oddělená mezerou.</summary>
    public string TaskSwipe(string key, string def) => GetString("task_swipe_" + key, def) ?? def;
    public void SetTaskSwipe(string key, string v) => SetString("task_swipe_" + key, v);

    /// <summary>Doplněk při posledním běhu nabídl vlastní nastavení (notes.settings, od 0.9.25).</summary>
    public bool PluginHasSettings(string id) => GetBool("plugin_settings_" + id, false);
    public void SetPluginHasSettings(string id, bool has) => SetBool("plugin_settings_" + id, has);

    private readonly object _debtLock = new();
    /// <summary>Členové („skupina:zařízení“), kterým je po importu zpráv ještě potřeba dodat historii skupiny.</summary>
    public HashSet<string> HistoryDebts()
        => new((GetString("history_debts", "") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
    public void SetHistoryDebt(string key, bool owed)
    {
        lock (_debtLock)
        {
            HashSet<string> s = HistoryDebts();
            if (owed ? s.Add(key) : s.Remove(key)) SetString("history_debts", string.Join(' ', s));
        }
    }

    /// <summary>Jednorázové příznaky (migrace, úklidy).</summary>
    public bool Flag(string key) => GetBool("flag_" + (key ?? ""), false);
    public void SetFlag(string key) => SetBool("flag_" + (key ?? ""), true);

    public bool CustomAddressesMigrated() => GetBool(KCustomMigrated, false);
    public void SetCustomAddressesMigrated() => SetBool(KCustomMigrated, true);

    public bool AddCustomAddress(string? address)
    {
        if (address is null)
            return false;
        string value = address.Trim();
        if (value.Length == 0)
            return false;

        lock (Gate)
        {
            List<string> list = CustomAddresses();
            if (ContainsIgnoreCase(list, value) || list.Count >= MaxCustomAddresses)
                return false;
            list.Add(value);
            SaveCustomAddressesLocked(list);
            return true;
        }
    }

    public void RemoveCustomAddress(string? address)
    {
        if (address is null)
            return;
        string value = address.Trim();

        lock (Gate)
        {
            List<string> list = CustomAddresses();
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (string.Equals(list[i], value, StringComparison.OrdinalIgnoreCase))
                    list.RemoveAt(i);
            }
            SaveCustomAddressesLocked(list);
        }
    }

    public void SetCustomAddresses(IEnumerable<string?>? addresses)
    {
        var list = new List<string>();
        if (addresses is not null)
        {
            foreach (string? address in addresses)
            {
                if (address is null)
                    continue;
                string value = address.Trim();
                if (value.Length != 0 && !ContainsIgnoreCase(list, value))
                    list.Add(value);
                if (list.Count >= MaxCustomAddresses)
                    break;
            }
        }

        lock (Gate)
            SaveCustomAddressesLocked(list);
    }

    private void SaveCustomAddressesLocked(List<string> list)
    {
        _values[KCustomAddresses] = JsonSerializer.SerializeToElement(string.Join("\n", list));
        _values.Remove(KTailscale);
        SaveLocked();
    }

    private static bool ContainsIgnoreCase(List<string> list, string value)
    {
        foreach (string item in list)
        {
            if (string.Equals(item, value, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>Kompatibilita se starším nastavením – první vlastní adresa.</summary>
    public string TailscaleHost()
    {
        List<string> list = CustomAddresses();
        return list.Count == 0 ? "" : list[0];
    }

    public void SetTailscaleHost(string? host)
    {
        var list = new List<string>();
        if (host is not null && host.Trim().Length != 0)
            list.Add(host.Trim());
        SetCustomAddresses(list);
    }

    /// <summary>Hlavní složka logů, úplná cesta (od 0.9.42); prázdné = výchozí. Podsložku aplikace přidává LogStore.</summary>
    public string LogRoot() => GetString(KLogRoot, "") ?? "";
    public void SetLogRoot(string value) => SetString(KLogRoot, value);

    /// <summary>Kolik dnů provozu nechat.</summary>
    public int LogDays() => Clamp(GetInt("log_days", LogBook.Days), 1, 365);
    public void SetLogDays(int value) => SetInt("log_days", Clamp(value, 1, 365));

    /// <summary>Ukládat logy (výchozí zapnuto).</summary>
    public bool DiagnosticsEnabled() => GetBool(KDiagnostics, true);
    public void SetDiagnosticsEnabled(bool value) => SetBool(KDiagnostics, value);

    /// <summary>Pořadí položek menu (MenuLayout), prázdné = výchozí.</summary>
    public string MenuOrder() => GetString(KMenuOrder, "") ?? "";
    public void SetMenuOrder(string value) => SetString(KMenuOrder, value);
    public string MenuHidden() => GetString(KMenuHidden, "") ?? "";
    public void SetMenuHidden(string value) => SetString(KMenuHidden, value);

    /// <summary>Úvodní obrazovka: klíč MenuLayout nebo „posledni“; ze starého čísla 0/1/2 se převede.</summary>
    public string StartKey()
    {
        if (GetString(KStartKey, null) is { } v) return v;
        return GetInt(KStart, 0) switch { 1 => MenuLayout.Groups, 2 => MenuLayout.Last, _ => MenuLayout.Devices };
    }
    public void SetStartKey(string value) => SetString(KStartKey, value);

    /// <summary>Naposledy otevřená obrazovka (klíč MenuLayout).</summary>
    public string LastKey() => GetString(KLastKey, null) ?? (GetInt(KLastTab, 0) == 1 ? MenuLayout.Groups : MenuLayout.Devices);
    public void SetLastKey(string value)
    {
        if (GetString(KLastKey, null) != value) SetString(KLastKey, value);
    }

    /// <summary>Velikost písma v procentech, po krocích 10 od 80 do 200.</summary>
    public int FontPercent()
    {
        int value = GetInt(KFont, 100);
        if (value < 80)
            value = 80;
        if (value > 200)
            value = 200;
        return (value / 10) * 10;
    }

    public void SetFontPercent(int percent)
    {
        int value = Math.Max(80, Math.Min(200, (percent / 10) * 10));
        SetInt(KFont, value);
    }

    /// <summary>Jazyk: "" = podle systému. Kdo aplikaci používal před volbou jazyka (0.9.49), tomu zůstane čeština.</summary>
    public string Language()
    {
        if (GetString(KLang, null) is { } v) return v;
        SetLanguage(Onboarded() ? "cs" : "");
        return GetString(KLang, "") ?? "";
    }

    public void SetLanguage(string code) => SetString(KLang, code);

    /// <summary>true = balíček tohoto jazyka se ještě nenabízel.</summary>
    public bool OfferLanguage(string code)
    {
        if (GetString(KLangOffer, null) == code) return false;
        SetString(KLangOffer, code);
        return true;
    }

    /// <summary>Volba vzhledu: light / dark / system (podle systému).</summary>
    public string Theme()
    {
        string value = GetString(KTheme, ThemeSystem) ?? ThemeSystem;
        if (value == ThemeLight || value == ThemeDark)
            return value;
        return ThemeSystem;
    }

    public void SetTheme(string? theme)
    {
        string value = theme == ThemeDark
            ? ThemeDark
            : theme == ThemeLight ? ThemeLight : ThemeSystem;
        SetString(KTheme, value);
    }

    /// <summary>
    /// Strop pro odesílané obrázky v bajtech. Větší obrázky se automaticky
    /// zmenší (JPEG) tak, aby se do stropu vešly.
    /// </summary>
    public int ImageLimit() => ClampLimit(GetInt(KLimitImage, DefaultImageLimit));
    public void SetImageLimit(int bytes) => SetInt(KLimitImage, ClampLimit(bytes));

    /// <summary>Strop pro ostatní odesílané přílohy v bajtech.</summary>
    public int FileLimit() => ClampLimit(GetInt(KLimitFile, DefaultFileLimit));
    public void SetFileLimit(int bytes) => SetInt(KLimitFile, ClampLimit(bytes));

    public bool NotesAlphabetical() => GetBool(KNotesAlpha, false);
    public void SetNotesAlphabetical(bool value) => SetBool(KNotesAlpha, value);

    public bool NotesGrid() => GetBool(KNotesGrid, false);
    public void SetNotesGrid(bool value) => SetBool(KNotesGrid, value);

    public int NoteFontSp() => Clamp(GetInt(KNoteFont, DefaultNoteFont), 10, 32);
    public void SetNoteFontSp(int value) => SetInt(KNoteFont, Clamp(value, 10, 32));

    public int NoteHeadingStep() => Clamp(GetInt(KNoteHeadingStep, DefaultNoteHeadingStep), 1, 16);
    public void SetNoteHeadingStep(int value) => SetInt(KNoteHeadingStep, Clamp(value, 1, 16));

    public int NoteHeadingSpace() => Clamp(GetInt(KNoteHeadingSpace, DefaultNoteHeadingSpace), 0, 50);
    public void SetNoteHeadingSpace(int value) => SetInt(KNoteHeadingSpace, Clamp(value, 0, 50));

    public int NoteBlockSpace() => Clamp(GetInt(KNoteBlockSpace, DefaultNoteBlockSpace), 0, 50);
    public void SetNoteBlockSpace(int value) => SetInt(KNoteBlockSpace, Clamp(value, 0, 50));

    private static int Clamp(int value, int min, int max) => Math.Max(min, Math.Min(max, value));

    public void ResetAttachmentLimits()
    {
        lock (Gate)
        {
            _values.Remove(KLimitImage);
            _values.Remove(KLimitFile);
            SaveLocked();
        }
    }

    private static int ClampLimit(int bytes) =>
        Math.Max(MinAttachmentLimit, Math.Min(MaxAttachmentLimit, bytes));

    /// <summary>
    /// Zpracuje ručně zadaný strop: číslo s volitelnou jednotkou
    /// (B, kB, MB). Bez jednotky se bere MB, např. „1,5“ = 1,5 MB.
    /// Vrací -1, když zadání nelze přečíst.
    /// </summary>
    public static long ParseAttachmentLimit(string? raw)
    {
        if (raw is null)
            return -1;

        string value = raw.Trim().ToLowerInvariant().Replace(',', '.');
        if (value.Length == 0)
            return -1;

        double factor = 1_000_000d;
        if (value.EndsWith("mb", StringComparison.Ordinal))
        {
            factor = 1_000_000d;
            value = value[..^2].Trim();
        }
        else if (value.EndsWith("kb", StringComparison.Ordinal))
        {
            factor = 1_000d;
            value = value[..^2].Trim();
        }
        else if (value.EndsWith("b", StringComparison.Ordinal))
        {
            factor = 1d;
            value = value[..^1].Trim();
        }

        value = value.Replace(" ", "");
        if (value.Length == 0)
            return -1;
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
            return -1;
        if (double.IsNaN(number))
            return -1;

        double bytes = number * factor;
        if (bytes <= 0)
            return -1;
        if (bytes >= long.MaxValue)
            return long.MaxValue;

        // Java Math.round = floor(x + 0,5) pro kladná čísla.
        return (long)Math.Floor(bytes + 0.5);
    }

    /// <summary>Lidsky čitelný strop, např. „1,0 MB“ nebo „800 kB“.</summary>
    public static string FormatAttachmentLimit(int bytes)
    {
        if (bytes >= 1_000_000)
            return (bytes / 1_000_000d).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
        if (bytes >= 1_000)
            return (bytes / 1_000d).ToString("0", CultureInfo.InvariantCulture) + " kB";
        return bytes.ToString(CultureInfo.InvariantCulture) + " B";
    }

    /// <summary>
    /// Systémové téma (Windows) zjišťuje UI vrstva; Core vrací jen explicitní
    /// volbu dark. Při volbě system vrací false (světlé).
    /// </summary>
    public bool IsDarkTheme() => Theme() == ThemeDark;

    /// <summary>Statické čtení pro UI ještě před vytvořením hlavního okna.</summary>
    public static bool Dark(Prefs? prefs = null) => (prefs ?? new Prefs()).IsDarkTheme();

    /// <summary>Statické čtení velikosti písma pro UI.</summary>
    public static int FontPercent(Prefs prefs)
    {
        ArgumentNullException.ThrowIfNull(prefs);
        return prefs.FontPercent();
    }

    // ------------------------------------------------------------------ identita

    public string? GetIdentityId() => GetString(KId, null);

    public byte[]? GetIdentityPub()
    {
        string? value = GetString(KPub, null);
        if (value is null)
            return null;
        try
        {
            return Crypto.Unb64(value);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public string? GetIdentityPriv() => GetString(KPriv, null);
    public bool IdentityPlain() => GetBool(KPlain, false);

    public void SaveIdentity(string id, byte[] pub, string? priv, bool plain)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(pub);

        lock (Gate)
        {
            _values[KId] = JsonSerializer.SerializeToElement(id);
            _values[KPub] = JsonSerializer.SerializeToElement(Crypto.B64(pub));
            if (priv is null)
                _values.Remove(KPriv);
            else
                _values[KPriv] = JsonSerializer.SerializeToElement(priv);
            _values[KPlain] = JsonSerializer.SerializeToElement(plain);

            // Identita se musí zapsat hned, ne až někdy na pozadí.
            SaveLocked();
        }
    }

    /// <summary>Schová starou identitu (pro případné ruční obnovení) před založením nové.</summary>
    public void BackupIdentity()
    {
        lock (Gate)
        {
            string suffix = "_backup_"
                + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
            CopyKeyLocked(KId + suffix, KId);
            CopyKeyLocked(KPub + suffix, KPub);
            CopyKeyLocked(KPriv + suffix, KPriv);
            CopyKeyLocked(KPlain + suffix, KPlain);
            SaveLocked();
        }
    }

    private void CopyKeyLocked(string target, string source)
    {
        if (_values.TryGetValue(source, out JsonElement value))
            _values[target] = value.Clone();
    }

    public void Reset()
    {
        lock (Gate)
        {
            _values.Clear();
            SaveLocked();
        }
    }

    // ------------------------------------------------------------------ interní

    private static Dictionary<string, JsonElement> LoadFile(string path)
    {
        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        try
        {
            if (!File.Exists(path))
                return values;

            string json = File.ReadAllText(path, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(json))
                return values;

            Dictionary<string, JsonElement>? loaded =
                JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json);
            if (loaded is not null)
            {
                foreach (KeyValuePair<string, JsonElement> item in loaded)
                    values[item.Key] = item.Value.Clone();
            }
        }
        catch (Exception e)
        {
            Debug.WriteLine("Prefs: načtení " + path + ": " + e.Message);
        }
        return values;
    }

    private void SaveLocked()
    {
        string temp = _path + ".tmp";
        try
        {
            string? dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            string json = JsonSerializer.Serialize(_values, JsonOptions);
            File.WriteAllText(temp, json, new UTF8Encoding(false));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception e)
        {
            Debug.WriteLine("Prefs: uložení " + _path + ": " + e.Message);
            try
            {
                if (File.Exists(temp))
                    File.Delete(temp);
            }
            catch
            {
                // Úklid dočasného souboru nesmí shodit aplikaci.
            }
        }
    }

    private string? GetString(string key, string? fallback)
    {
        lock (Gate)
        {
            if (_values.TryGetValue(key, out JsonElement value)
                && value.ValueKind == JsonValueKind.String)
            {
                return value.GetString();
            }
            return fallback;
        }
    }

    private bool GetBool(string key, bool fallback)
    {
        lock (Gate)
        {
            if (!_values.TryGetValue(key, out JsonElement value))
                return fallback;
            if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                return value.GetBoolean();
            if (value.ValueKind == JsonValueKind.String
                && bool.TryParse(value.GetString(), out bool parsed))
            {
                return parsed;
            }
            return fallback;
        }
    }

    private int GetInt(string key, int fallback)
    {
        lock (Gate)
        {
            if (!_values.TryGetValue(key, out JsonElement value))
                return fallback;
            if (value.ValueKind == JsonValueKind.Number)
            {
                if (value.TryGetInt32(out int number))
                    return number;
            }
            if (value.ValueKind == JsonValueKind.String
                && int.TryParse(value.GetString(), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out int parsed))
            {
                return parsed;
            }
            return fallback;
        }
    }

    private void SetString(string key, string? value)
    {
        lock (Gate)
        {
            if (value is null)
                _values.Remove(key);
            else
                _values[key] = JsonSerializer.SerializeToElement(value);
            SaveLocked();
        }
    }

    private void SetBool(string key, bool value)
    {
        lock (Gate)
        {
            _values[key] = JsonSerializer.SerializeToElement(value);
            SaveLocked();
        }
    }

    private void SetInt(string key, int value)
    {
        lock (Gate)
        {
            _values[key] = JsonSerializer.SerializeToElement(value);
            SaveLocked();
        }
    }
}
