using System.IO;
using System.Windows;
using NotesOtuTom.App.Views.Notes;
using NotesOtuTom.Core.Engine;
using NotesOtuTom.Core.Plugins;
using DataGroup = NotesOtuTom.Core.Data.Group;

namespace NotesOtuTom.App.Views.Plugins;

/// <summary>Sdílení dat doplňku (PluginSettings.share): z Nastavení i přímo ze sekce doplňku.</summary>
internal static class PluginSharing
{
    public const string UseSharedText = "Data doplňku z tohoto zařízení se přidají ke sdíleným a uvidí je všichni, kdo je sdílejí. "
        + "U stejného záznamu zůstane novější.";

    /// <summary>Ověří balíček, zeptá se a nainstaluje. Stejně z Nastavení i z chatu.</summary>
    public static bool ConfirmInstall(Window? win, Engine engine, byte[] zip)
    {
        PluginPackage p = engine.Plugins.Inspect(zip);
        bool yes = p.ByAuthor
            ? Dialogs.Confirm(win, $"Nainstalovat doplněk „{p.Name}“?",
                $"Od autora aplikace.\n\nVerze: {p.Version}", "Nainstalovat")
            : Dialogs.Confirm(win, $"Důvěřujete doplňku „{p.Name}“?",
                $"Není od autora aplikace.\n\nUvedený autor: {p.Author}\nVerze: {p.Version}", "Důvěřuji, nainstalovat");
        if (!yes) return false;
        engine.Plugins.Install(zip);
        engine.AnnouncePlugins();
        Bus.Toast($"Doplněk {p.Name} nainstalován");
        return true;
    }

    public static bool IsPluginFile(string? name)
        => name != null && name.EndsWith(PluginPackage.Extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>Doplněk z přílohy v chatu.</summary>
    public static void InstallFromChat(Window? win, Engine engine, string path)
    {
        try
        {
            if (new FileInfo(path).Length > PluginPackage.MaxPackage)
                throw new IOException("Balíček doplňku je příliš velký");
            byte[] zip = File.ReadAllBytes(path);
            PluginPackage p = engine.Plugins.Inspect(zip);
            if (engine.Plugins.Get(p.Id)?.Package.Version == p.Version)
                Dialogs.Info(win, p.Name, $"Verze {p.Version} už je nainstalovaná.");
            else if (ConfirmInstall(win, engine, zip))
                (win as MainWindow)?.PluginsChanged();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            Dialogs.Info(win, "Doplňky", e.Message);
        }
    }

    /// <summary>Se sdílenými daty se podle potřeby pošle i doplněk.</summary>
    public static bool ConfirmShare(Window? win, string plugin, string device)
        => Dialogs.Confirm(win, $"Sdílet {plugin} se zařízením {device}?",
            $"Pokud na zařízení {device} doplněk chybí nebo je starší, pošle se mu po přijetí pozvánky do chatu i doplněk. "
            + "Nainstaluje se odtud.", "Ano, pokračovat");

    /// <summary>changed = doplněk přešel na jiná data.</summary>
    public static void Show(Window? win, Engine engine, InstalledPlugin p, Action changed)
    {
        List<(string Label, Action Run)> items = Items(win, engine, p, changed);
        int pick = items.Count == 1 ? 0 : NoteDialogs.Choose(win, p.Package.Name, items.Select(i => i.Label).ToArray());
        if (pick < 0 || pick >= items.Count) return;
        try { items[pick].Run(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            Dialogs.Info(win, "Doplňky", e.Message);
        }
    }

    public static List<(string Label, Action Run)> Items(Window? win, Engine engine, InstalledPlugin p, Action changed)
    {
        string space = engine.Db.PluginSpace(p.SpaceId);
        var items = new List<(string Label, Action Run)>
        {
            ("Sdílet se zařízeními", () =>
            {
                if (engine.Db.GetGroup(space) == null)
                {
                    if (engine.Db.GetContacts().Count == 0)
                    {
                        Dialogs.Info(win, p.Package.Name, "Nejdřív přidejte alespoň jedno zařízení.");
                        return;
                    }
                    engine.SharePluginSpace(space, p.Package.Name, null);
                }
                MembersDialogWindow.Show(win, engine, space);
            })
        };
        // Moje zařízení se slučují sama, tohle zbývá pro data sdílená s někým jiným.
        if (engine.OtherPluginSpace(space, p.Package.Id) is { } g)
        {
            string label = $"Sloučit se sdílenými daty „{g.Name}“";
            items.Add((label, () =>
            {
                if (!Dialogs.Confirm(win, label, UseSharedText, "Sloučit")) return;
                engine.JoinPluginSpace(p.Package.Id, g.Id);
                changed();
            }));
        }
        return items;
    }
}
