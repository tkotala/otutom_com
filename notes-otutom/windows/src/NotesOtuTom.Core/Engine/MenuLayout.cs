namespace NotesOtuTom.Core.Engine;

/// <summary>
/// Pořadí a skrytí položek menu a úvodní obrazovka (0.9.30); totéž v MenuLayout.java,
/// společné případy vectors/menu-layout.json. Klíče: zarizeni, skupiny, poznamky, ukoly,
/// doplnky (přehled, od 0.9.40), doplnek:&lt;id&gt;, cara, pismo, nastaveni.
/// </summary>
public static class MenuLayout
{
    public const string Devices = "zarizeni";
    public const string Groups = "skupiny";
    public const string Notes = "poznamky";
    public const string Tasks = "ukoly";
    public const string Plugins = "doplnky";
    public const string Line = "cara";
    public const string Font = "pismo";
    public const string Settings = "nastaveni";
    public const string Plugin = "doplnek:";
    public const string Last = "posledni";

    private static readonly string[] Top = { Devices, Groups, Notes, Tasks, Plugins };
    private static readonly string[] Bottom = { Line, Font, Settings };

    public sealed record Entry(string Key, bool Hidden)
    {
        public bool IsPlugin => Key.StartsWith(Plugin, StringComparison.Ordinal);
        public string? PluginId => IsPlugin ? Key[Plugin.Length..] : null;
        public bool IsScreen => MenuLayout.IsScreen(Key);
    }

    /// <summary>Doplněk, který položka otevře (overview = id přehledu Doplňky), null = sekce hlavní obrazovky.</summary>
    public static string? PluginOf(string key, string overview)
        => key == Plugins ? overview : key.StartsWith(Plugin, StringComparison.Ordinal) ? key[Plugin.Length..] : null;

    /// <summary>Klíč položky menu pro otevřený doplněk.</summary>
    public static string KeyOfPlugin(string? id, string overview) => id == overview ? Plugins : Plugin + id;

    public static bool IsScreen(string key) => key != Line && key != Font;

    /// <summary>Nastavení a čára zůstávají vždy viditelné.</summary>
    public static bool CanHide(string key) => key != Settings && key != Line;

    public static List<string> Defaults(IEnumerable<string> plugins)
        => Top.Concat(plugins.Select(p => Plugin + p)).Concat(Bottom).ToList();

    public static List<Entry> Resolve(string? order, string? hidden, IEnumerable<string> plugins)
    {
        List<string> def = Defaults(plugins);
        var known = new HashSet<string>(def);
        var output = new List<string>();
        foreach (string k in Split(order))
            if (known.Contains(k) && !output.Contains(k)) output.Add(k);
        for (int i = 0; i < def.Count; i++)
        {
            string k = def[i];
            if (output.Contains(k)) continue;
            int at = 0;
            for (int j = i - 1; j >= 0; j--)
            {
                int p = output.IndexOf(def[j]);
                if (p >= 0) { at = p + 1; break; }
            }
            output.Insert(at, k);
        }
        var h = new HashSet<string>(Split(hidden));
        return output.Select(k => new Entry(k, CanHide(k) && h.Contains(k))).ToList();
    }

    public static string Order(IEnumerable<Entry> entries) => string.Join(",", entries.Select(e => e.Key));

    public static string Move(IReadOnlyList<Entry> entries, string key, int delta)
    {
        var l = entries.ToList();
        int i = l.FindIndex(e => e.Key == key);
        int j = i + delta;
        if (i >= 0 && j >= 0 && j < l.Count)
        {
            Entry e = l[i];
            l.RemoveAt(i);
            l.Insert(j, e);
        }
        return Order(l);
    }

    public static string SetHidden(string? hidden, string key, bool hide)
    {
        List<string> h = Split(hidden);
        h.Remove(key);
        if (hide && CanHide(key)) h.Add(key);
        return string.Join(",", h);
    }

    public static string Start(IReadOnlyList<Entry> entries, string? start, string? last)
    {
        string? want = start == Last ? last : start;
        Entry? e = entries.FirstOrDefault(x => x.Key == want);
        if (e is { Hidden: false, IsScreen: true }) return e.Key;
        return entries.FirstOrDefault(x => !x.Hidden && x.IsScreen)?.Key ?? Settings;
    }

    public static List<Entry> Visible(IEnumerable<Entry> entries, bool below)
    {
        var r = new List<Entry>();
        bool under = false;
        foreach (Entry e in entries)
        {
            if (e.Key == Line) { under = true; continue; }
            if (under == below && !e.Hidden) r.Add(e);
        }
        return r;
    }

    private static List<string> Split(string? s)
        => (s ?? "").Split(',').Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
}
