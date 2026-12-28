using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NotesOtuTom.Core.Engine;

namespace NotesOtuTom.App.Views.Tasks;

/// <summary>
/// Tlačítka po přejetí úkolu (TaskSwipe.java, od 0.9.25): čtyři sady Projekt/Agenda × doleva/doprava.
/// Ve Windows se sada „doprava“ ukazuje jako ikony na řádku pod myší, nabídka pravého tlačítka má obě sady.
/// Uloženo v předvolbách jako jména akcí oddělená mezerou (stejně jako Android), pořadí podle katalogu.
/// </summary>
internal static class TaskSwipe
{
    /// <summary>Akce: jméno v předvolbách, ikona (znak písma nebo tvar; „+↑“ apod. jako text), popisek.</summary>
    public sealed record Action(string Id, string Glyph, string Label, bool Project, bool Agenda, bool Text = false);

    public const string Postpone = "\uE823";

    public static readonly IReadOnlyList<Action> All = new Action[]
    {
        new("done", TaskUi.Check, Lang.T("Splněno"), true, true),
        new("due", TaskUi.Calendar, Lang.T("Termín"), true, true),
        new("remind", TaskUi.Alarm, Lang.T("Upozornění"), true, true),
        new("postpone", Postpone, Lang.T("Odložit"), true, true),
        new("edit", TaskUi.Edit, Lang.T("Upravit"), true, true),
        new("show", TaskUi.Folder, Lang.T("Ukázat v projektu"), false, true),
        new("new-above", "+↑", Lang.T("Nový nad"), true, false, true),
        new("new-under", "+↳", Lang.T("Nový vnořený"), true, false, true),
        new("new-below", "+↓", Lang.T("Nový pod"), true, false, true),
        new("move-up", TaskUi.Up, Lang.T("Nahoru"), true, false),
        new("move-down", TaskUi.Down, Lang.T("Dolů"), true, false),
        new("move-left", TaskUi.Left, Lang.T("O úroveň výš"), true, false),
        new("move-right", TaskUi.Right, Lang.T("O úroveň níž"), true, false),
        new("delete", TaskUi.Trash, Lang.T("Smazat"), true, true),
    };

    // Výchozí = dosavadní pevná tlačítka (shodně s Androidem).
    private static readonly Dictionary<string, string> Defaults = new()
    {
        ["project_right"] = "done due remind",
        ["project_left"] = "delete new-above new-under new-below",
        ["agenda_right"] = "done due remind",
        ["agenda_left"] = "show",
    };

    private static string Key(bool agenda, bool left) => (agenda ? "agenda" : "project") + (left ? "_left" : "_right");

    /// <summary>Vybrané akce v pořadí katalogu.</summary>
    public static List<Action> Chosen(Prefs prefs, bool agenda, bool left)
    {
        string k = Key(agenda, left);
        var on = new HashSet<string>(prefs.TaskSwipe(k, Defaults[k]).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return All.Where(x => on.Contains(x.Id) && (agenda ? x.Agenda : x.Project)).ToList();
    }

    public static FrameworkElement Icon(Action x, double size, System.Windows.Media.Brush brush) => x.Text
        ? new TextBlock { Text = x.Glyph, FontSize = size, FontWeight = FontWeights.Bold, Foreground = brush, VerticalAlignment = VerticalAlignment.Center }
        : TaskUi.Icon(x.Glyph, size, brush);

    public static Button Button(Action x, System.Action run)
    {
        Button b = TaskUi.IconButton(x.Glyph, x.Label, run);
        if (x.Text) b.Content = Icon(x, 15, UiHelpers.Brush("TextBrush"));
        return b;
    }

    /// <summary>Nastavení Úkolů: čtyři řádky jako v Orgzly, každý otevře mřížku ikon.</summary>
    public static void Settings(Window? owner, Prefs prefs, System.Action changed)
    {
        Dialogs.Sheet(owner, Lang.T("Nastavení úkolů"), close =>
        {
            var box = new StackPanel();
            box.Children.Add(TaskUi.Label(Lang.T("Tlačítka po přejetí"), 16, "TextBrush", true));
            TextBlock hint = TaskUi.Label(Lang.T("Vyberte, co se ukáže u úkolu. Ve Windows jsou tlačítka „doprava“ na řádku pod myší, obě sady v nabídce pravého tlačítka. Na telefonu, když vyberete jen jedno tlačítko, akce proběhne hned po přejetí."), 14, "Text2Brush");
            hint.Margin = new Thickness(0, 4, 0, 8);
            box.Children.Add(hint);
            string[] names = { Lang.T("Projekt – přejetí doleva"), Lang.T("Projekt – přejetí doprava"), Lang.T("Agenda – přejetí doleva"), Lang.T("Agenda – přejetí doprava") };
            for (int i = 0; i < 4; i++)
            {
                bool agenda = i >= 2, left = i % 2 == 0;
                string title = names[i];
                var row = new StackPanel();
                row.Children.Add(TaskUi.Label(title, 16, "TextBrush"));
                TextBlock count = TaskUi.Label(Summary(prefs, agenda, left), 14, "Text2Brush");
                row.Children.Add(count);
                var b = new Button
                {
                    Content = row, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 9, 12, 9),
                    Margin = new Thickness(0, 0, 0, 4), Background = UiHelpers.Brush("CardBrush"), BorderBrush = UiHelpers.Brush("DividerBrush"),
                    BorderThickness = new Thickness(1), Cursor = Cursors.Hand
                };
                System.Windows.Automation.AutomationProperties.SetName(b, title);
                b.Click += (_, _) =>
                {
                    if (!Grid(Window.GetWindow(b), prefs, title, agenda, left)) return;
                    count.Text = Summary(prefs, agenda, left);
                    changed();
                };
                box.Children.Add(b);
            }
            return box;
        });
    }

    private static string Summary(Prefs prefs, bool agenda, bool left)
    {
        List<Action> on = Chosen(prefs, agenda, left);
        return on.Count == 0 ? Lang.T("Nic – přejetí nic nedělá") : string.Join(", ", on.Select(x => x.Label));
    }

    /// <summary>Mřížka ikon s vícenásobným výběrem; vybraná má světlé pozadí.</summary>
    private static bool Grid(Window? owner, Prefs prefs, string title, bool agenda, bool left)
    {
        var on = new HashSet<string>(Chosen(prefs, agenda, left).Select(x => x.Id));
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 4 };
        foreach (Action x in All.Where(x => agenda ? x.Agenda : x.Project))
        {
            var cell = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            var circle = new Border { Width = 48, Height = 48, CornerRadius = new CornerRadius(24), HorizontalAlignment = HorizontalAlignment.Center };
            TextBlock name = TaskUi.Label(x.Label, 13, "Text2Brush");
            name.TextAlignment = TextAlignment.Center;
            name.Margin = new Thickness(0, 4, 0, 0);
            cell.Children.Add(circle);
            cell.Children.Add(name);
            void Paint()
            {
                bool sel = on.Contains(x.Id);
                var fg = sel ? UiHelpers.Brush("TextBrush") : System.Windows.Media.Brushes.White;
                circle.Background = sel ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xA8, 0xC7, 0xFA)) : UiHelpers.Brush("AccentDarkBrush");
                FrameworkElement icon = Icon(x, 18, fg);
                icon.HorizontalAlignment = HorizontalAlignment.Center;
                circle.Child = icon;
            }
            Paint();
            var b = new Button { Content = cell, Style = (Style)Application.Current.FindResource("IconButton"), Padding = new Thickness(2, 6, 2, 6), Width = 96 };
            System.Windows.Automation.AutomationProperties.SetName(b, x.Label);
            b.Click += (_, _) =>
            {
                if (!on.Remove(x.Id)) on.Add(x.Id);
                Paint();
            };
            grid.Children.Add(b);
        }
        if (Dialogs.Form(owner, title, grid, "OK") != 1) return false;
        prefs.SetTaskSwipe(Key(agenda, left), string.Join(' ', All.Where(x => on.Contains(x.Id)).Select(x => x.Id)));
        return true;
    }
}
