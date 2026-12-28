using System.Windows;
using System.Windows.Controls;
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
        panel.Children.Add(OtherUi.Section(Lang.T("Úkoly")));
        var box = new StackPanel();
        box.Children.Add(OtherUi.ActionRow(Lang.T("Tlačítka po přejetí"), Lang.T("Co se ukáže u úkolu v projektu a v Agendě"),
            () => NotesOtuTom.App.Views.Tasks.TaskSwipe.Settings(Window.GetWindow(this), _prefs, () => { })));
        panel.Children.Add(OtherUi.Card(box));
    }

    private PluginManager Manager() => new(Window.GetWindow(this), _engine, Reopen);

    private void BuildPlugins(StackPanel panel)
    {
        panel.Children.Add(OtherUi.Section(Lang.T("Doplňky")));
        var box = new StackPanel();
        foreach (InstalledPlugin p in _engine.Plugins.List())
        {
            string info = p.Package.Version + " · " + p.Package.Author + (p.Enabled ? "" : " · vypnuto");
            Border row = OtherUi.ActionRow(p.Package.Name, info, () => Manager().Menu(p));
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
        box.Children.Add(OtherUi.ActionRow(Lang.T("Nainstalovat ze souboru"), null, () => Manager().Install()));
        panel.Children.Add(OtherUi.Card(box));
    }
}
