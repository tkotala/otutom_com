using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using NotesOtuTom.Core.Tasks;

namespace NotesOtuTom.App.Views.Other;

// Nastavení → Noční klid (QuietSettings.java, od 0.9.25): období, kdy se pozastaví všechna upozornění; po konci se doručí.
public sealed partial class SettingsView
{
    private static string[] QuietDays => new[] { Lang.T("po"), Lang.T("út"), Lang.T("st"), Lang.T("čt"), Lang.T("pá"), Lang.T("so"), Lang.T("ne") };

    private void BuildQuiet(StackPanel panel)
    {
        panel.Children.Add(OtherUi.Section(Lang.T("Noční klid")));
        var box = new StackPanel();
        QuietHours q = QuietHours.Parse(_prefs.QuietHours());
        for (int i = 0; i < q.Rules.Count; i++)
        {
            QuietHours.Rule r = q.Rules[i];
            int at = i;
            box.Children.Add(OtherUi.ActionRow(DaysText(r.Days), Hm(r.From) + " – " + Hm(r.To), () => EditQuiet(at, r)));
            box.Children.Add(OtherUi.Divider());
        }
        box.Children.Add(OtherUi.ActionRow(Lang.T("Přidat období"), q.Rules.Count == 0 ? Lang.T("V klidu se upozornění pozastaví a ukážou se po jeho konci") : null,
            () => EditQuiet(-1, new QuietHours.Rule(127, new TimeOnly(22, 0), new TimeOnly(6, 0)))));
        panel.Children.Add(OtherUi.Card(box));
    }

    private static string Hm(TimeOnly t) => t.ToString("H:mm", CultureInfo.InvariantCulture);

    internal static string DaysText(int d) => d switch
    {
        127 => Lang.T("Každý den"),
        31 => Lang.T("Po–Pá"),
        96 => Lang.T("So, Ne"),
        _ => string.Join(", ", Enumerable.Range(0, 7).Where(i => (d & (1 << i)) != 0).Select(i => QuietDays[i]))
    };

    private void SaveQuiet(int at, QuietHours.Rule? r)
    {
        var all = QuietHours.Parse(_prefs.QuietHours()).Rules.ToList();
        if (at < 0 && r != null) all.Add(r);
        else if (r == null) all.RemoveAt(at);
        else all[at] = r;
        _prefs.SetQuietHours(new QuietHours(all).ToString());
        Reopen();
    }

    /// <summary>Okno období: dny v týdnu (rychle Každý den / Po–Pá / So, Ne), od, do; přes půlnoc, když do je dřív než od.</summary>
    private void EditQuiet(int at, QuietHours.Rule r)
    {
        int days = r.Days;
        TimeOnly from = r.From, to = r.To;
        var v = new StackPanel();
        v.Children.Add(new TextBlock
        {
            Text = Lang.T("Zprávy, žádosti i upozornění úkolů se v tomto období neukážou; doručí se po jeho konci. Když je „do“ dřív než „od“, období trvá přes půlnoc."),
            FontSize = 14, Foreground = UiHelpers.Brush("Text2Brush"), TextWrapping = TextWrapping.Wrap
        });
        var quick = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Margin = new Thickness(0, 10, 0, 0) };
        var dayRow = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Margin = new Thickness(0, 8, 0, 0) };
        var times = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Margin = new Thickness(0, 10, 0, 0) };
        v.Children.Add(quick);
        v.Children.Add(dayRow);
        v.Children.Add(times);
        void Paint()
        {
            quick.Children.Clear();
            foreach ((string name, int mask) in new[] { (Lang.T("Každý den"), 127), (Lang.T("Po–Pá"), 31), (Lang.T("So, Ne"), 96) })
            {
                Button b = UiHelpers.Button(name, days == mask ? "PrimaryButton" : "OutlineButton", (_, _) => { days = mask; Paint(); });
                b.Margin = new Thickness(2, 0, 2, 0);
                quick.Children.Add(b);
            }
            dayRow.Children.Clear();
            for (int i = 0; i < 7; i++)
            {
                int bit = 1 << i;
                Button b = UiHelpers.Button(QuietDays[i], (days & bit) != 0 ? "PrimaryButton" : "OutlineButton", (_, _) => { days ^= bit; Paint(); });
                b.Margin = new Thickness(2, 0, 2, 0);
                b.Padding = new Thickness(2, 8, 2, 8);
                dayRow.Children.Add(b);
            }
            times.Children.Clear();
            foreach (bool start in new[] { true, false })
            {
                Button b = UiHelpers.Button((start ? Lang.T("Od ") : Lang.T("Do ")) + Hm(start ? from : to), "SecondaryButton", (_, _) =>
                {
                    Window? win = Window.GetWindow(v);
                    string? s = Dialogs.Prompt(win, start ? Lang.T("Od") : Lang.T("Do"), Lang.T("Hodiny a minuty, např. 22:00"), Hm(start ? from : to));
                    if (s == null) return;
                    if (!TimeOnly.TryParseExact(s.Trim().Replace('.', ':'), new[] { "H:mm", "H" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out TimeOnly t))
                    {
                        Dialogs.Info(win, Lang.T("Noční klid"), Lang.T("Zadejte čas jako 22:00."));
                        return;
                    }
                    if (start) from = t;
                    else to = t;
                    Paint();
                });
                b.Margin = new Thickness(2, 0, 2, 0);
                times.Children.Add(b);
            }
        }
        Paint();
        int how = Dialogs.Form(Window.GetWindow(this), Lang.T("Noční klid"), v, Lang.T("Uložit"), at >= 0 ? Lang.T("Smazat") : null);
        if (how == 0) SaveQuiet(at, null);
        else if (how == 1)
        {
            if (days == 0) NotesOtuTom.Core.Engine.Bus.Toast(Lang.T("Vyberte aspoň jeden den."));
            else SaveQuiet(at, new QuietHours.Rule(days, from, to));
        }
    }
}
