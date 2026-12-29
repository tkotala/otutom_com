using System.Globalization;
using System.IO;
using System.Windows;
using NotesOtuTom.Core.Engine;
using NotesOtuTom.Core.Plugins;

namespace NotesOtuTom.App.Views.Other;

/// <summary>Jazyk aplikace (LangSettings.java): načtení při startu, volba v Nastavení, instalace balíčku a jednorázová nabídka.</summary>
internal static class LangSettings
{
    private static LangStore Store => new(Path.Combine(AppInfo.DataDir, "jazyky"));

    private static string SystemTag => CultureInfo.CurrentUICulture.Name;

    /// <summary>Před prvním oknem.</summary>
    public static void Load(Prefs prefs)
    {
        LangStore s = Store;
        string code = s.Resolve(prefs.Language(), SystemTag);
        if (s.Apply(code) is { } e) LogStore.Warn("App", "jazyk " + code, e);
    }

    public static string Label(Prefs prefs)
    {
        string name = LangStore.Name(Lang.Code);
        return prefs.Language().Length == 0 ? Lang.T("Podle systému ({0})", name) : name;
    }

    public static void Show(Window? win, Prefs prefs)
    {
        LangStore s = Store;
        var items = new List<(string Code, string Label)> { (LangStore.BySystem, Lang.T("Podle systému")), (LangStore.Cs, LangStore.Name(LangStore.Cs)), (LangStore.En, LangStore.Name(LangStore.En)) };
        foreach (string c in s.Installed())
        {
            items.Add((c, LangStore.Name(c)));
            if (s.Version(c) is { } v && PluginPackage.CompareVersions(v, AppInfo.VersionName) < 0)
                items.Add(("+" + c, Lang.T("{0} – stáhnout novější", LangStore.Name(c))));
        }
        foreach ((string code, string name) in LangStore.Web)
            if (!s.Installed(code)) items.Add(("+" + code, Lang.T("{0} – stáhnout", name)));
        int selected = Math.Max(0, items.FindIndex(i => i.Code == prefs.Language()));
        int pick = Dialogs.Pick(win, Lang.T("Jazyk"), items.Select(i => i.Label).ToList(), selected);
        if (pick < 0 || pick == selected) return;
        string choice = items[pick].Code;
        if (choice.StartsWith('+')) Download(win, choice[1..]);
        else Use(win, prefs, choice);
    }

    private static void Download(Window? win, string code)
    {
        if (!Dialogs.Confirm(win, LangStore.Name(code), Lang.T("Balíček se stáhne v prohlížeči z notes.otutom.com. Stažený soubor pak otevřete v Notes OtuTom a jazyk se přepne."),
                Lang.T("Stáhnout"))) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(LangStore.Url(code)) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { Bus.Toast(Lang.T("Odkaz nemá co otevřít, chybí prohlížeč.")); }
    }

    /// <summary>Texty jsou v už sestavených oknech, proto se aplikace spustí znovu.</summary>
    private static void Use(Window? win, Prefs prefs, string code)
    {
        prefs.SetLanguage(code);
        if (Dialogs.Confirm(win, Lang.T("Jazyk"), Lang.T("Aplikace se teď spustí znovu, aby se jazyk projevil všude."), Lang.T("Spustit znovu")))
            App.Current.Restart();
    }

    /// <summary>Jazykový balíček otevřený kteroukoli cestou, kterou se otevírají doplňky.</summary>
    public static void Install(Window? win, Prefs prefs, PluginPackage p)
    {
        if (!Dialogs.Confirm(win, Lang.T("Nainstalovat jazyk {0}?", p.Name), Lang.T("Aplikace se přepne do tohoto jazyka. Změnit ho můžete v Nastavení → Vzhled a menu."),
                Lang.T("Nainstalovat"))) return;
        Use(win, prefs, Store.Install(p, AppInfo.VersionName));
    }

    /// <summary>Jednou nabídne balíček v jazyce systému, když na webu je a uživatel si jazyk sám nevybral.</summary>
    public static void Offer(Window? win, Prefs prefs)
    {
        string s = LangStore.SystemCode(SystemTag);
        if (prefs.Language().Length > 0 || LangStore.Web.All(w => w.Code != s) || Store.Installed(s) || !prefs.OfferLanguage(s)) return;
        Download(win, s);
    }
}
