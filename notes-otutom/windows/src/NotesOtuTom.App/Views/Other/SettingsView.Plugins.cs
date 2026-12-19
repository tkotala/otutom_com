using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using NotesOtuTom.App.Views.Notes;
using NotesOtuTom.App.Views.Plugins;
using NotesOtuTom.Core.Engine;
using NotesOtuTom.Core.Plugins;

namespace NotesOtuTom.App.Views.Other;

// Nastavení → Doplňky (PluginSettings.java): seznam, instalace ze souboru, zapnutí, sdílení a odinstalace.
public sealed partial class SettingsView
{
    /// <summary>Úkoly jsou základní funkce, ne doplněk (od 0.9.29 vlastní oddíl).</summary>
    private void BuildTasks(StackPanel panel)
    {
        panel.Children.Add(OtherUi.Section("Úkoly"));
        var box = new StackPanel();
        box.Children.Add(OtherUi.ActionRow("Tlačítka po přejetí", "Co se ukáže u úkolu v projektu a v Agendě",
            () => NotesOtuTom.App.Views.Tasks.TaskSwipe.Settings(Window.GetWindow(this), _prefs, () => { })));
        panel.Children.Add(OtherUi.Card(box));
    }

    private void BuildPlugins(StackPanel panel)
    {
        panel.Children.Add(OtherUi.Section("Doplňky"));
        var box = new StackPanel();
        foreach (InstalledPlugin p in _engine.Plugins.List())
        {
            string info = p.Package.Version + " · " + p.Package.Author + (p.Enabled ? "" : " · vypnuto");
            Border row = OtherUi.ActionRow(p.Package.Name, info, () => PluginMenu(p));
            if (!p.Package.ByAuthor && row.Child is Grid { Children: [StackPanel col, ..] })
            {
                col.Children.Add(new TextBlock
                {
                    Text = "⚠ Není od autora aplikace",
                    FontSize = 12,
                    Foreground = UiHelpers.Brush("WarnBrush"),
                    TextWrapping = TextWrapping.Wrap
                });
            }
            box.Children.Add(row);
            box.Children.Add(OtherUi.Divider());
        }
        box.Children.Add(OtherUi.ActionRow("Nainstalovat ze souboru", null, InstallPlugin));
        panel.Children.Add(OtherUi.Card(box));
    }

    private void InstallPlugin()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Nainstalovat doplněk",
            Filter = "Doplněk (*.notesplugin)|*.notesplugin|Všechny soubory (*.*)|*.*",
            Multiselect = true
        };
        Window? win = Window.GetWindow(this);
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
                if (PluginSharing.ConfirmInstall(win, _engine, zip)) any = true;
            });
        }
        if (any) Reopen();
    }

    /// <summary>Čtení i ukládání běží mimo vlákno okna: každý záznam se podepisuje.</summary>
    private async void ImportPluginData(InstalledPlugin p)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Načíst data ze souboru",
            Filter = "Data doplňku (*.json)|*.json|Všechny soubory (*.*)|*.*"
        };
        Window? win = Window.GetWindow(this);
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
            if (_db.GetGroup(p.SpaceId) != null) msg += "\n\nData dostanou i zařízení, se kterými doplněk sdílíte.";
            if (!Dialogs.Confirm(win, $"Načíst data do doplňku „{p.Package.Name}“?", msg, "Načíst")) return;
            int n = await Task.Run(() => _engine.ImportPluginRecords(p.SpaceId, p.Package.Id, rows));
            Bus.Toast($"Načteno: {n}, beze změny: {rows.Count - n}");
        }
        catch (Exception e)
        {
            Dialogs.Info(win, "Doplňky", e.Message);
        }
    }

    private void PluginMenu(InstalledPlugin p)
    {
        Window? win = Window.GetWindow(this);
        var items = new List<(string Label, Action Run)>
        {
            (p.Enabled ? "Vypnout" : "Zapnout", () =>
            {
                _engine.Plugins.SetEnabled(p.Package.Id, !p.Enabled);
                Reopen();
            })
        };
        if (p.Enabled && _prefs.PluginHasSettings(p.Package.Id))
            items.Add(("Nastavení doplňku", () => (win as MainWindow)?.OpenPluginSettings(p.Package.Id)));
        items.AddRange(PluginSharing.Items(win, _engine, p, Reopen));
        if (p.Package.Permissions.Contains("data")) items.Add(("Načíst data ze souboru", () => ImportPluginData(p)));
        items.Add(("Odinstalovat", () =>
        {
            int c = Dialogs.Choice(win, $"Odinstalovat „{p.Package.Name}“", "Data můžete ponechat, po nové instalaci "
                + "se znovu zobrazí. Smazání dat platí jen pro toto zařízení.", "Smazat i data", "Ponechat data");
            if (c < 0) return;
            _engine.Plugins.Uninstall(p.Package.Id, c == 1);
            if (c == 1) _engine.DeletePluginSpace(p.SpaceId);
            Reopen();
        }));
        int pick = NoteDialogs.Choose(win, p.Package.Name, items.Select(i => i.Label).ToArray());
        if (pick >= 0 && pick < items.Count) Attempt(items[pick].Run);
    }

    private void Attempt(Action run)
    {
        try { run(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            Dialogs.Info(Window.GetWindow(this), "Doplňky", e.Message);
        }
    }
}
