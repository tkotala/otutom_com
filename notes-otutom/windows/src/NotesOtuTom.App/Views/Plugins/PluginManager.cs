using System.IO;
using System.Windows;
using Microsoft.Win32;
using NotesOtuTom.App.Views.Notes;
using NotesOtuTom.Core.Engine;
using NotesOtuTom.Core.Plugins;

namespace NotesOtuTom.App.Views.Plugins;

/// <summary>Instalace a nabídka doplňku (PluginSettings.java), společné pro Nastavení i sekci Doplňky; changed = změnil se seznam doplňků.</summary>
internal sealed class PluginManager(Window? win, Engine engine, Action changed)
{
    public void Install()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Nainstalovat doplněk",
            Filter = "Doplněk (*.notesplugin)|*.notesplugin|Všechny soubory (*.*)|*.*",
            Multiselect = true
        };
        if (dlg.ShowDialog(win) != true) return;
        // Víc souborů najednou: každý doplněk se potvrdí zvlášť (důvěra se týká každého balíčku).
        bool any = false;
        foreach (string file in dlg.FileNames)
        {
            Attempt(() =>
            {
                if (new FileInfo(file).Length > PluginPackage.MaxPackage)
                    throw new IOException("Balíček doplňku je příliš velký: " + Path.GetFileName(file));
                byte[] zip = File.ReadAllBytes(file);
                if (PluginSharing.ConfirmInstall(win, engine, zip)) any = true;
            });
        }
        if (any) changed();
    }

    /// <summary>Čtení i ukládání běží mimo vlákno okna: každý záznam se podepisuje.</summary>
    private async void ImportPluginData(InstalledPlugin p)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Načíst data ze souboru",
            Filter = "Data doplňku (*.json)|*.json|Všechny soubory (*.*)|*.*"
        };
        if (dlg.ShowDialog(win) != true) return;
        try
        {
            List<PluginImportRow> rows = await Task.Run(() =>
            {
                if (new FileInfo(dlg.FileName).Length > PluginImport.MaxFile)
                    throw new IOException("Soubor s daty je příliš velký");
                return PluginImport.Read(File.ReadAllBytes(dlg.FileName), p.Package);
            });
            string msg = $"Záznamů v souboru: {rows.Count}\n\nZáznamy, které už v doplňku jsou, se přepíšou podle souboru.";
            if (engine.Db.GetGroup(engine.Db.PluginSpace(p.SpaceId)) != null) msg += "\n\nData dostanou i zařízení, se kterými doplněk sdílíte.";
            if (!Dialogs.Confirm(win, $"Načíst data do doplňku „{p.Package.Name}“?", msg, "Načíst")) return;
            int n = await Task.Run(() => engine.ImportPluginRecords(p.SpaceId, p.Package.Id, rows));
            Bus.Toast($"Načteno: {n}, beze změny: {rows.Count - n}");
        }
        catch (Exception e)
        {
            Dialogs.Info(win, "Doplňky", e.Message);
        }
    }

    public void Menu(InstalledPlugin p)
    {
        var items = new List<(string Label, Action Run)>
        {
            (p.Enabled ? "Vypnout" : "Zapnout", () =>
            {
                engine.Plugins.SetEnabled(p.Package.Id, !p.Enabled);
                changed();
            })
        };
        if (p.Enabled && engine.Prefs.PluginHasSettings(p.Package.Id))
            items.Add(("Nastavení doplňku", () => (win as MainWindow)?.OpenPluginSettings(p.Package.Id)));
        items.AddRange(PluginSharing.Items(win, engine, p, changed));
        if (p.Package.Permissions.Contains("data")) items.Add(("Načíst data ze souboru", () => ImportPluginData(p)));
        items.Add(("Odinstalovat", () =>
        {
            int c = Dialogs.Choice(win, $"Odinstalovat „{p.Package.Name}“", "Data můžete ponechat, po nové instalaci "
                + "se znovu zobrazí. Smazání dat platí jen pro toto zařízení.", "Smazat i data", "Ponechat data");
            if (c < 0) return;
            engine.Plugins.Uninstall(p.Package.Id, c == 1);
            if (c == 1) engine.DeletePluginSpace(p.SpaceId);
            changed();
        }));
        int pick = NoteDialogs.Choose(win, p.Package.Name, items.Select(i => i.Label).ToArray());
        if (pick >= 0 && pick < items.Count) Attempt(items[pick].Run);
    }

    private void Attempt(Action run)
    {
        try { run(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            Dialogs.Info(win, "Doplňky", e.Message);
        }
    }
}
