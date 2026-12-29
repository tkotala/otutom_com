using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NotesOtuTom.Core.Plugins;

/// <summary>Kolekce dat; Requires = kolekce, bez kterých ji nelze sdílet.</summary>
public sealed record PluginCollection(string Id, string Name, IReadOnlyList<string> Requires);

/// <summary>
/// Balíček doplňku (.notesplugin = zip s doplnek.json). Celý se ověří dřív, než se cokoli uloží.
/// Vzor: PluginPackage.java. Každá chyba balíčku je IOException s textem pro uživatele.
/// </summary>
public sealed class PluginPackage
{
    public const string Manifest = "doplnek.json";
    /// <summary>Podpis autora aplikace. Balíček bez něj je cizí.</summary>
    public const string Signature = "podpis";
    /// <summary>Tato id smí mít jen doplňky podepsané autorem, cizí je proto nemůže nahradit.</summary>
    public const string AuthorPrefix = "otutom.";
    internal const string AuthorKey = "0421a9b382a8b2d7dcaa7254ab34a48b0a243b22dff6acc2a1455b302e7688537d"
        + "3b583218b379d22ef30325f360f94bf05cb74a118c1a98c21395c58c8f358514";
    public const string Extension = ".notesplugin";
    public const int MaxPackage = 5_000_000;
    public const int MaxUnpacked = 10_000_000;
    public const int MaxFiles = 200;
    private static readonly string[] KnownPermissions = { "data", "odkazy", "rss", "upozorneni", "stitky", "json", "jwpub" };
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public string Id { get; }
    public string Name { get; }
    public string Version { get; }
    public string Author { get; }
    public string Description { get; }
    public string MinApp { get; }
    public string Entry { get; }
    /// <summary>Kód jazyka, null = obyčejný doplněk (LangStore).</summary>
    public string? Language { get; }
    /// <summary>Název sekce v menu, null = doplněk sekci nemá.</summary>
    public string? Section { get; }
    /// <summary>Ikona sekce (kniha, ruce, usmev, kalendar, film), "" = obecná.</summary>
    public string SectionIcon { get; } = "";

    /// <summary>Vlastní ikona sekce ze souboru balíčku (sekce.svg, od 0.9.27); null = podle SectionIcon.</summary>
    public SvgIcon? SectionSvg { get; }
    public IReadOnlyList<string> Platforms { get; }
    public IReadOnlyList<string> Permissions { get; }
    public IReadOnlyList<PluginCollection> Collections { get; }
    /// <summary>true = podepsal autor aplikace, false = cizí doplněk.</summary>
    public bool ByAuthor { get; }
    private readonly Dictionary<string, byte[]> _files;
    /// <summary>Překlady údajů pro zobrazení (od 0.9.53): kód jazyka → název, popis, název sekce; "" = není.</summary>
    private readonly Dictionary<string, string[]> _translations = new(StringComparer.Ordinal);

    private PluginPackage(JsonElement m, Dictionary<string, byte[]> files, bool byAuthor)
    {
        _files = files;
        ByAuthor = byAuthor;
        Id = Text(m, "id", Protocol.MaxPluginId, true);
        if (!ValidId(Id)) throw Bad("id");
        if (Id.StartsWith(AuthorPrefix, StringComparison.Ordinal) != byAuthor)
            throw new IOException(byAuthor ? Lang.T("Id doplňku autora musí začínat {0}", AuthorPrefix)
                : Lang.T("Doplněk se vydává za doplněk autora aplikace"));
        Name = Text(m, "nazev", 60, true);
        Version = VersionOf(m, "verze");
        Author = Text(m, "autor", 100, true);
        Description = Text(m, "popis", 500, false);
        MinApp = VersionOf(m, "minAplikace");
        Platforms = Strings(m, "platformy", true);
        Permissions = Strings(m, "opravneni", false);
        foreach (string p in Permissions)
            if (!KnownPermissions.Contains(p)) throw new IOException(Lang.T("Doplněk chce neznámé oprávnění: {0}", p));
        Entry = Text(m, "vstup", 100, true);
        if (!files.ContainsKey(Entry)) throw new IOException(Lang.T("V balíčku chybí {0}", Entry));
        string lang = Text(m, "jazyk", 12, false);
        Language = lang.Length == 0 ? null : lang;
        if (Language != null && (!LangStore.ValidCode(Language) || !byAuthor || Id != AuthorPrefix + "jazyk." + Language)) throw Bad("jazyk");
        if (Field(m, "sekce") is { } sec)
        {
            Section = sec.ValueKind == JsonValueKind.Object ? Text(sec, "nazev", 60, true) : throw Bad("sekce");
            SectionIcon = Text(sec, "ikona", 30, false);
            string svg = Text(sec, "svg", 100, false);
            if (svg.Length > 0) SectionSvg = SvgIcon.Read(files.TryGetValue(svg, out byte[]? b) ? b : null);
        }
        Collections = ReadCollections(Field(m, "kolekce"));
        if (Field(m, "preklady") is { } tr)
        {
            if (tr.ValueKind != JsonValueKind.Object) throw Bad("preklady");
            foreach (JsonProperty t in tr.EnumerateObject())
            {
                if (!LangStore.ValidCode(t.Name) || t.Value.ValueKind != JsonValueKind.Object) throw Bad("preklady");
                _translations[t.Name] = new[] { Text(t.Value, "nazev", 60, false), Text(t.Value, "popis", 500, false), Text(t.Value, "sekce", 60, false) };
            }
        }
    }

    /// <summary>Název v jazyce aplikace. Porovnávat a posílat jiným zařízením se smí jen <see cref="Name"/>.</summary>
    public string Title => Shown(0, Name);

    /// <summary>Název sekce v jazyce aplikace, null = doplněk sekci nemá.</summary>
    public string? SectionTitle => Section == null ? null : Shown(2, Section);

    /// <summary>Bez překladu do jazyka aplikace platí angličtina, bez ní původní text.</summary>
    private string Shown(int i, string source)
    {
        if (Lang.Code == "cs") return source;
        string[]? t = _translations.GetValueOrDefault(Lang.Code);
        if (t == null || t[i].Length == 0) t = _translations.GetValueOrDefault("en");
        return t == null || t[i].Length == 0 ? source : t[i];
    }

    /// <summary>Doplněk, který je součástí aplikace (přehled Doplňky); podpis nepotřebuje.</summary>
    internal static PluginPackage BuiltIn(byte[] manifest, string entry, byte[] code)
    {
        using JsonDocument doc = JsonDocument.Parse(manifest);
        return new PluginPackage(doc.RootElement, new Dictionary<string, byte[]>(StringComparer.Ordinal) { [Manifest] = manifest, [entry] = code }, true);
    }

    /// <summary>Co autor podepisuje: otisky všech souborů kromě podpisu, seřazené podle názvu.</summary>
    internal static byte[] SignedData(Dictionary<string, byte[]> files)
    {
        var b = new StringBuilder("vatra/plugin-package/1\n");
        foreach (string n in files.Keys.Where(n => n != Signature).OrderBy(n => n, StringComparer.Ordinal))
            b.Append(n).Append(':').Append(Crypto.Hex(Crypto.Sha256(files[n]))).Append('\n');
        return Crypto.Utf8(b.ToString());
    }

    /// <summary>Vadný podpis není totéž co žádný: balíček někdo změnil, proto se odmítne.</summary>
    private static bool Signed(Dictionary<string, byte[]> files, string key)
    {
        if (!files.TryGetValue(Signature, out byte[]? sig)) return false;
        using var pub = Crypto.DecodePublic(Crypto.Unhex(key));
        return Crypto.Verify(pub, SignedData(files), sig) ? true
            : throw new IOException(Lang.T("Podpis doplňku nesouhlasí, balíček je poškozený nebo upravený"));
    }

    public static PluginPackage Read(byte[] zip) => Read(zip, AuthorKey);

    internal static PluginPackage Read(byte[] zip, string authorKey)
    {
        if (zip.Length > MaxPackage) throw new IOException(Lang.T("Balíček doplňku je příliš velký"));
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        try
        {
            using var archive = new ZipArchive(new MemoryStream(zip, false), ZipArchiveMode.Read);
            int total = 0;
            var buf = new byte[8192];
            foreach (ZipArchiveEntry e in archive.Entries)
            {
                string n = e.FullName;
                if (!ValidPath(n.EndsWith('/') ? n[..^1] : n))
                    throw new IOException(Lang.T("Nepovolený název souboru v balíčku"));
                if (n.EndsWith('/')) continue;
                using Stream s = e.Open();
                var o = new MemoryStream();
                int r;
                while ((r = s.Read(buf, 0, buf.Length)) > 0)
                {
                    total += r;
                    if (total > MaxUnpacked) throw new IOException(Lang.T("Balíček doplňku je příliš velký"));
                    o.Write(buf, 0, r);
                }
                if (!files.TryAdd(n, o.ToArray())) throw new IOException(Lang.T("Soubor je v balíčku dvakrát"));
                if (files.Count > MaxFiles) throw new IOException(Lang.T("Balíček má příliš mnoho souborů"));
            }
        }
        catch (InvalidDataException e)
        {
            throw new IOException(Lang.T("Soubor není doplněk (chybí {0})", Manifest), e);
        }
        if (!files.TryGetValue(Manifest, out byte[]? manifest))
            throw new IOException(Lang.T("Soubor není doplněk (chybí {0})", Manifest));
        try
        {
            using JsonDocument doc = JsonDocument.Parse(Utf8.GetString(manifest));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new IOException(Lang.T("Neplatný {0}", Manifest));
            return new PluginPackage(doc.RootElement, files, Signed(files, authorKey));
        }
        // InvalidOperationException = osamocená polovina znaku v textu.
        catch (Exception e) when (e is JsonException or DecoderFallbackException or InvalidOperationException)
        {
            throw new IOException(Lang.T("Neplatný {0}", Manifest), e);
        }
    }

    /// <summary>Obsah souboru z balíčku, null = není v něm.</summary>
    public byte[]? File(string path) => _files.TryGetValue(path, out byte[]? b) ? (byte[])b.Clone() : null;

    /// <summary>Porovná verze po číslech; přípona za pomlčkou se nepočítá.</summary>
    public static int CompareVersions(string a, string b)
    {
        string[] x = a.Split('-')[0].Split('.'), y = b.Split('-')[0].Split('.');
        for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            int c = (i < x.Length ? int.Parse(x[i]) : 0).CompareTo(i < y.Length ? int.Parse(y[i]) : 0);
            if (c != 0) return c;
        }
        return 0;
    }

    internal static bool ValidId(string? id) => id != null && Regex.IsMatch(id, @"\A[a-z0-9][a-z0-9.-]{0,63}\z");

    /// <summary>Jen malá písmena: Windows velikost nerozlišuje, Android ano.</summary>
    private static bool ValidPath(string p)
        => p.Length <= 100 && Regex.IsMatch(p, @"\A[a-z0-9_-][a-z0-9_.-]*(/[a-z0-9_-][a-z0-9_.-]*)*\z");

    private static IOException Bad(string field) => new(Lang.T("Neplatný údaj „{0}“ v {1}", field, Manifest));

    private static JsonElement? Field(JsonElement m, string key)
        => m.TryGetProperty(key, out JsonElement v) && v.ValueKind != JsonValueKind.Null ? v : null;

    private static string Text(JsonElement m, string key, int max, bool required)
    {
        JsonElement? v = Field(m, key);
        if (v == null && !required) return "";
        if (v is not { ValueKind: JsonValueKind.String }) throw Bad(key);
        string s = v.Value.GetString()!;
        if (s.Length > max || (required && s.Length == 0) || s.Any(char.IsControl)
            || s.StartsWith(' ') || s.EndsWith(' ')) throw Bad(key);
        return s;
    }

    private static string VersionOf(JsonElement m, string key)
    {
        string v = Text(m, key, 30, true);
        return Regex.IsMatch(v, @"\A[0-9]{1,5}(\.[0-9]{1,5}){0,3}\z") ? v : throw Bad(key);
    }

    private static IReadOnlyList<string> Strings(JsonElement m, string key, bool required)
    {
        var o = new List<string>();
        JsonElement? v = Field(m, key);
        if (v == null && !required) return o;
        if (v is not { ValueKind: JsonValueKind.Array } || v.Value.GetArrayLength() > 50) throw Bad(key);
        foreach (JsonElement e in v.Value.EnumerateArray())
        {
            string? s = e.ValueKind == JsonValueKind.String ? e.GetString() : null;
            if (string.IsNullOrEmpty(s) || o.Contains(s)) throw Bad(key);
            o.Add(s);
        }
        return required && o.Count == 0 ? throw Bad(key) : o;
    }

    private static IReadOnlyList<PluginCollection> ReadCollections(JsonElement? v)
    {
        var o = new List<PluginCollection>();
        if (v == null) return o;
        if (v.Value.ValueKind != JsonValueKind.Array || v.Value.GetArrayLength() > 50) throw Bad("kolekce");
        foreach (JsonElement m in v.Value.EnumerateArray())
        {
            if (m.ValueKind != JsonValueKind.Object) throw Bad("kolekce");
            string id = Text(m, "id", Protocol.MaxPluginCollection, true);
            if (!Regex.IsMatch(id, @"\A[a-z0-9_]{1,32}\z") || o.Any(c => c.Id == id)) throw Bad("kolekce");
            o.Add(new PluginCollection(id, Text(m, "nazev", 60, true), Strings(m, "vyzaduje", false)));
        }
        foreach (PluginCollection c in o)
            if (c.Requires.Contains(c.Id) || !c.Requires.All(r => o.Any(x => x.Id == r))) throw Bad("vyzaduje");
        return o;
    }
}
