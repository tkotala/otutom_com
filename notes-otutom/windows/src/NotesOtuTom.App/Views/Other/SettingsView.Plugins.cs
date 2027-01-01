using System.Windows;
using System.Windows.Controls;
using NotesOtuTom.App.Views.Notes;
using NotesOtuTom.App.Views.Plugins;
using NotesOtuTom.Core.Engine;
using NotesOtuTom.Core.Plugins;

namespace NotesOtuTom.App.Views.Other;

// Nastavení → Doplňky otevírá sekci Doplňky. Seznam tady je jen ve výsledcích hledání a jako náhrada, když sekce selže (PluginSettings.card).
public sealed partial class SettingsView
{
    /// <summary>Úkoly jsou základní funkce, ne doplněk (od 0.9.29 vlastní oddíl).</summary>
    private void BuildTasks()
    {
        Section(PageContent, Lang.T("Úkoly"));
        var box = new StackPanel();
        box.Children.Add(OtherUi.ActionRow(Lang.T("Tlačítka po přejetí"), Lang.T("Co se ukáže u úkolu v projektu a v Agendě"),
            () => NotesOtuTom.App.Views.Tasks.TaskSwipe.Settings(Window.GetWindow(this), _prefs, () => { })));
        Add(PageContent, OtherUi.Card(box));
    }

    private PluginManager Manager() => new(Window.GetWindow(this), _engine, Reopen);

    private void OpenPlugins()
    {
        _keepScroll = _scroll.VerticalOffset;
        (Window.GetWindow(this) as MainWindow)?.OpenPluginList(fromSettings: true);
    }

    private void BuildPlugins()
    {
        Section(PagePlugins, Lang.T("Doplňky"));
        var box = new StackPanel();
        foreach (InstalledPlugin p in _engine.Plugins.List())
        {
            string info = p.Package.Version + " · " + p.Package.Author + (p.Enabled ? "" : " · vypnuto");
            Border row = OtherUi.ActionRow(p.Package.Title, info, () => { if (Finding) OpenPlugins(); else Manager().Menu(p); });
            if (!p.Package.ByAuthor && row.Child is Grid { Children: [StackPanel col, ..] })
            {
                col.Children.Add(new TextBlock
                {
                    Text = Lang.T("⚠ Není od autora aplikace"),
                    FontSize = 12,
                    Foreground = UiHelpers.Brush("WarnBrush"),
                    TextWrapping = TextWrapping.Wrap
                });
            }
            box.Children.Add(row);
            box.Children.Add(OtherUi.Divider());
        }
        box.Children.Add(OtherUi.ActionRow(Lang.T("Nainstalovat ze souboru"), null, () => { if (Finding) OpenPlugins(); else Manager().Install(); }));
        Add(PagePlugins, OtherUi.Card(box));
    }
}
