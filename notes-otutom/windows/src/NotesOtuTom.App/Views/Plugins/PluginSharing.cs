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
        var items = new List<(string Label, Action Run)>
        {
            ("Sdílet se zařízeními", () =>
            {
                if (engine.Db.GetGroup(p.SpaceId) == null)
                {
                    if (engine.Db.GetContacts().Count == 0)
                    {
                        Dialogs.Info(win, p.Package.Name, "Nejdřív přidejte alespoň jedno zařízení.");
                        return;
                    }
                    engine.SharePluginSpace(p.SpaceId, p.Package.Name, null);
                }
                MembersDialogWindow.Show(win, engine, p.SpaceId);
            })
        };
        foreach (DataGroup g in engine.Db.GetGroups(2))
        {
            if (g.Id == p.SpaceId || !engine.Db.GetPluginIds(g.Id).Contains(p.Package.Id)) continue;
            string label = $"Použít sdílená data „{g.Name}“";
            items.Add((label, () =>
            {
                if (!Dialogs.Confirm(win, label, "Doplněk začne pracovat s těmito sdílenými daty. Jeho dosavadní data "
                        + "zůstanou uložená, ale přestanou se zobrazovat.", "Použít")) return;
                engine.Plugins.SetSpace(p.Package.Id, g.Id);
                changed();
            }));
        }
        return items;
    }
}
