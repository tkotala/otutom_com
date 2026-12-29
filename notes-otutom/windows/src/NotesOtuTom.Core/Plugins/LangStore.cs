using System.Text;
using System.Text.RegularExpressions;

namespace NotesOtuTom.Core.Plugins;

/// <summary>
/// Jazyk aplikace. Vzor: LangStore.java. Čeština je v kódu, angličtina součástí aplikace, další jazyky jsou podepsané balíčky
/// .notesplugin s údajem „jazyk“ a souborem jazyk.json. Balíček nemá kód ani oprávnění a mezi doplňky se neukazuje.
/// </summary>
public sealed class LangStore(string dir)
{
    public const string BySystem = "", Cs = "cs", En = "en", FileName = "jazyk.json";

    /// <summary>Balíčky, které na webu opravdu jsou (stejně LangStore.java).</summary>
    private static readonly string[] Ready = { "da", "de", "es", "fr", "it", "nl", "no", "pl", "pt", "ro", "sk", "fi", "sv" };

    /// <summary>Kód a název v tom jazyce.</summary>
    private static readonly (string Code, string Name)[] Names =
    {
        ("da", "Dansk"), ("de", "Deutsch"), ("es", "Español"), ("fr", "Français"), ("it", "Italiano"), ("nl", "Nederlands"), ("no", "Norsk"),
        ("pl", "Polski"), ("pt", "Português"), ("ro", "Română"), ("sk", "Slovenčina"), ("fi", "Suomi"), ("sv", "Svenska")
    };

    public static readonly IReadOnlyList<(string Code, string Name)> Web = Names.Where(n => Ready.Contains(n.Code)).ToArray();

    public static string Url(string code) => "https://notes.otutom.com/jazyky/" + code + PluginPackage.Extension;

    /// <summary>Název jazyka v něm samém; neznámý = kód.</summary>
    public static string Name(string code) => code switch
    {
        Cs => "Čeština",
        En => "English",
        _ => Names.FirstOrDefault(w => w.Code == code).Name ?? code
    };

    /// <summary>Kód jazyka systému tak, jak ho používají balíčky.</summary>
    public static string SystemCode(string? tag)
    {
        string c = (tag ?? "").ToLowerInvariant().Split('-', '_')[0];
        return c is "nb" or "nn" ? "no" : c;
    }

    /// <summary>Který jazyk opravdu použít. Bez balíčku má slovenský systém češtinu, ostatní angličtinu.</summary>
    public string Resolve(string choice, string? systemTag)
    {
        if (Available(choice)) return choice;
        string s = SystemCode(systemTag);
        return Available(s) ? s : s == "sk" ? Cs : En;
    }

    private bool Available(string code) => code is Cs or En || Installed(code);

    public bool Installed(string code) => ValidCode(code) && File.Exists(PathOf(code));

    public List<string> Installed() => !Directory.Exists(dir) ? new List<string>()
        : Directory.GetFiles(dir, "*.json").Select(f => Path.GetFileNameWithoutExtension(f)!).Where(ValidCode).OrderBy(c => c, StringComparer.Ordinal).ToList();

    /// <summary>Verze nainstalovaného balíčku, null = není.</summary>
    public string? Version(string code)
    {
        try
        {
            if (!Installed(code)) return null;
            using var d = System.Text.Json.JsonDocument.Parse(File.ReadAllText(PathOf(code)));
            return d.RootElement.GetProperty("verze").GetString();
        }
        catch (Exception e) when (IsBad(e)) { return null; }
    }

    /// <summary>Uloží ověřený balíček a vrátí kód jazyka.</summary>
    public string Install(PluginPackage p, string appVersion)
    {
        if (p.Language == null) throw new IOException(Lang.T("Soubor není jazykový balíček"));
        if (PluginPackage.CompareVersions(appVersion, p.MinApp) < 0)
            throw new IOException(Lang.T("Jazyk potřebuje Notes OtuTom {0} nebo novější", p.MinApp));
        byte[] data = p.File(FileName) ?? throw new IOException(Lang.T("V balíčku chybí {0}", FileName));
        string code;
        try { code = Lang.Check(new UTF8Encoding(false, true).GetString(data)); }
        catch (Exception e) when (IsBad(e)) { code = ""; }
        if (code != p.Language) throw new IOException(Lang.T("Soubor není jazykový balíček"));
        Directory.CreateDirectory(dir);
        string tmp = Path.Combine(dir, code + ".tmp");
        File.WriteAllBytes(tmp, data);
        File.Move(tmp, PathOf(code), true);
        return code;
    }

    /// <summary>Přepne texty aplikace. Poškozený balíček nesmí aplikaci zastavit: zůstane angličtina a vrátí se chyba.</summary>
    public Exception? Apply(string code)
    {
        if (code == Cs) { Lang.Load(null); return null; }
        string english = English();
        if (code != En)
        {
            try { Lang.Load(File.ReadAllText(PathOf(code)), english); return null; }
            catch (Exception e) when (IsBad(e)) { Lang.Load(english); return e; }
        }
        Lang.Load(english);
        return null;
    }

    private static bool IsBad(Exception e) => e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException
        or KeyNotFoundException or InvalidOperationException or DecoderFallbackException;

    private static string English()
    {
        using Stream s = typeof(LangStore).Assembly.GetManifestResourceStream("jazyk/en.json")!;
        using var r = new StreamReader(s, Encoding.UTF8);
        return r.ReadToEnd();
    }

    private string PathOf(string code) => Path.Combine(dir, code + ".json");

    internal static bool ValidCode(string? c) => c != null && Regex.IsMatch(c, "^[a-z]{2,3}(-[a-z0-9]{2,8})?\\z");
}
