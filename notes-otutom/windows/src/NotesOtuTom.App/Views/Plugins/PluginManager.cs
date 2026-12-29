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
            Title = Lang.T("Nainstalovat doplněk"),
            Filter = Lang.T("Doplněk (*.notesplugin)|*.notesplugin|Všechny soubory (*.*)|*.*"),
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
                    throw new IOException(Lang.T("Balíček doplňku je příliš velký: {0}", Path.GetFileName(file)));
                byte[] zip = File.ReadAllBytes(file);
                if (!PluginSharing.Language(win, zip) && PluginSharing.ConfirmInstall(win, engine, zip)) any = true;
            });
        }
        if (any) changed();
    }

    /// <summary>Čtení i ukládání běží mimo vlákno okna: každý záznam se podepisuje.</summary>
    private async void ImportPluginData(InstalledPlugin p)
    {
        var dlg = new OpenFileDialog
        {
            Title = Lang.T("Načíst data ze souboru"),
            Filter = Lang.T("Data doplňku (*.json)|*.json|Všechny soubory (*.*)|*.*")
        };
        if (dlg.ShowDialog(win) != true) return;
        try
        {
            List<PluginImportRow> rows = await Task.Run(() =>
            {
                if (new FileInfo(dlg.FileName).Length > PluginImport.MaxFile)
                    throw new IOException(Lang.T("Soubor s daty je příliš velký"));
                return PluginImport.Read(File.ReadAllBytes(dlg.FileName), p.Package);
            });
            string msg = Lang.T("Záznamů v souboru: {0}\n\nZáznamy, které už v doplňku jsou, se přepíšou podle souboru.", rows.Count);
            if (engine.Db.GetGroup(engine.Db.PluginSpace(p.SpaceId)) != null) msg += Lang.T("\n\nData dostanou i zařízení, se kterými doplněk sdílíte.");
            if (!Dialogs.Confirm(win, Lang.T("Načíst data do doplňku „{0}“?", p.Package.Title), msg, Lang.T("Načíst"))) return;
            int n = await Task.Run(() => engine.ImportPluginRecords(p.SpaceId, p.Package.Id, rows));
            Bus.Toast(Lang.T("Načteno: {0}, beze změny: {1}", n, rows.Count - n));
        }
        catch (Exception e)
        {
            Dialogs.Info(win, Lang.T("Doplňky"), e.Message);
        }
    }

    public void Menu(InstalledPlugin p)
    {
        var items = new List<(string Label, Action Run)>
        {
            (p.Enabled ? Lang.T("Vypnout") : Lang.T("Zapnout"), () =>
            {
                engine.Plugins.SetEnabled(p.Package.Id, !p.Enabled);
                changed();
            })
        };
        if (p.Enabled && engine.Prefs.PluginHasSettings(p.Package.Id))
            items.Add((Lang.T("Nastavení doplňku"), () => (win as MainWindow)?.OpenPluginSettings(p.Package.Id)));
        items.AddRange(PluginSharing.Items(win, engine, p, changed));
        if (p.Package.Permissions.Contains("data")) items.Add((Lang.T("Načíst data ze souboru"), () => ImportPluginData(p)));
        items.Add((Lang.T("Odinstalovat"), () =>
        {
            int c = Dialogs.Choice(win, Lang.T("Odinstalovat „{0}“", p.Package.Title), Lang.T("Data můžete ponechat, po nové instalaci se znovu zobrazí. Smazání dat platí jen pro toto zařízení."), Lang.T("Smazat i data"), Lang.T("Ponechat data"));
            if (c < 0) return;
            engine.Plugins.Uninstall(p.Package.Id, c == 1);
            if (c == 1) engine.DeletePluginSpace(p.SpaceId);
            changed();
        }));
        int pick = NoteDialogs.Choose(win, p.Package.Title, items.Select(i => i.Label).ToArray());
        if (pick >= 0 && pick < items.Count) Attempt(items[pick].Run);
    }

    private void Attempt(Action run)
    {
        try { run(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            Dialogs.Info(win, Lang.T("Doplňky"), e.Message);
        }
    }
}
