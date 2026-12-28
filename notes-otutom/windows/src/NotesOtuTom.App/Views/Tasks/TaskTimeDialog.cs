using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using NotesOtuTom.Core.Tasks;

namespace NotesOtuTom.App.Views.Tasks;

/// <summary>
/// Nastavení termínu nebo upozornění: den, čas, opakovač; u upozornění předstih a opakované upozornění (TaskTimeDialog.java).
/// Od 0.9.25 bez času ukončení a zpoždění a opakovač jen v režimu „++“; dřívější čas ukončení a posun zůstanou.
/// </summary>
internal sealed class TaskTimeDialog
{
    private const string Units = "hdwmy";
    private static string[] UnitNames => new[] { Lang.T("h"), Lang.T("den"), Lang.T("týden"), Lang.T("měsíc"), Lang.T("rok") };
    private const string NagUnits = "smh";
    private static readonly string[] NagUnitNames = { "s", "min", "h" };

    private readonly Window? _owner;
    private readonly bool _remind;
    private DateOnly _date;
    private TimeOnly _time, _end;
    private string _repeat;
    private int _every, _shift, _nag;
    private char _everyUnit, _shiftUnit, _nagUnit;
    private bool _hasTime, _hasEnd, _hasRepeat, _hasShift, _hasNag;
    private readonly StackPanel _body = new();

    private TaskTimeDialog(Window? owner, bool remind, TaskTime? t)
    {
        _owner = owner;
        _remind = remind;
        DateTime now = DateTime.Now;
        _date = t?.Date ?? DateOnly.FromDateTime(now);
        _hasTime = t?.Time != null;
        _time = t?.Time ?? new TimeOnly(now.Hour, now.Minute);
        _hasEnd = t?.End != null;
        _end = t?.End ?? _time;
        _hasRepeat = t?.Repeat != null;
        _repeat = "++";
        _every = _hasRepeat ? t!.Every : 1;
        _everyUnit = _hasRepeat ? t!.EveryUnit : 'w';
        _hasShift = t is { Shift: not 0 };
        _shift = _hasShift ? t!.Shift : 1;
        _shiftUnit = _hasShift ? t!.ShiftUnit : 'd';
        _hasNag = t is { Nag: not 0 };
        _nag = _hasNag ? t!.Nag : 5;
        _nagUnit = _hasNag ? t!.NagUnit : 'm';
    }

    /// <summary>false = zrušeno; result null = smazat čas.</summary>
    public static bool Show(Window? owner, bool remind, TaskTime? t, out TaskTime? result)
    {
        var d = new TaskTimeDialog(owner, remind, t);
        d.Render();
        int how = Dialogs.Form(owner, remind ? Lang.T("Upozornění") : Lang.T("Termín"), d._body, Lang.T("Nastavit"), t == null ? null : Lang.T("Smazat"));
        result = how == 1 ? d.Value() : null;
        return how >= 0;
    }

    private TaskTime Value() => new(_date, _hasTime ? _time : null, _hasTime && _hasEnd ? _end : null, _hasRepeat ? _repeat : null, _every, _everyUnit,
        _hasShift ? _shift : 0, _shiftUnit, _remind && _hasNag ? _nag : 0, _nagUnit);

    private void Render()
    {
        _body.Children.Clear();
        TextBlock sum = TaskUi.Label(TaskUi.Format(Value()), 18, "TextBrush", true);
        sum.HorizontalAlignment = HorizontalAlignment.Center;
        sum.Margin = new Thickness(0, 0, 0, 10);
        _body.Children.Add(sum);
        Button day = Pill(TaskUi.Day(_date), true, () =>
        {
            string? iso = Plugins.PluginScreen.PickDate(Window.GetWindow(_body), Lang.T("Den"), _date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            if (iso != null) _date = DateOnly.ParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        });
        _body.Children.Add(day);
        var quick = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Margin = new Thickness(0, 8, 0, 6) };
        foreach ((string label, int plus) in new[] { (Lang.T("Dnes"), 0), (Lang.T("Zítra"), 1), (Lang.T("Za týden"), 7) })
        {
            DateOnly d = DateOnly.FromDateTime(DateTime.Today).AddDays(plus);
            Button b = Pill(label, d == _date, () => _date = d);
            b.Margin = new Thickness(plus == 0 ? 0 : 4, 0, plus == 7 ? 0 : 4, 0);
            quick.Children.Add(b);
        }
        _body.Children.Add(quick);
        Row(Lang.T("Čas"), TaskTime.Hm(_time), _hasTime, true, () => Pick(ref _time, ref _hasTime, Lang.T("Čas")), on => _hasTime = on);
        Row(Lang.T("Opakovač"), "+" + _every + _everyUnit, _hasRepeat, true, () => Interval(true), on => _hasRepeat = on);
        if (!_remind) return;
        Row(Lang.T("Předstih"), "-" + _shift + _shiftUnit, _hasShift, true, () => Interval(false), on => _hasShift = on);
        Row(Lang.T("Opakovat upozornění"), "~" + _nag + (_nagUnit == 'm' ? " min" : " " + _nagUnit), _hasNag, true, Nag, on => _hasNag = on);
    }

    /// <summary>Opakované upozornění: po prvním upozornění znovu každých n s/min/h, dokud úkol není splněn.</summary>
    private void Nag()
    {
        char unit = _nagUnit;
        var v = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        v.Children.Add(TaskUi.Label(Lang.T("Od prvního upozornění zazní znovu po této době, dokud úkol nesplníte."), 14, "Text2Brush"));
        var n = new TextBox
        {
            Text = _nag.ToString(CultureInfo.InvariantCulture), MaxLength = 3, Margin = new Thickness(0, 10, 0, 6),
            Style = (Style)Application.Current.FindResource("InputBox")
        };
        v.Children.Add(n);
        Choice(v, NagUnitNames, NagUnits.IndexOf(unit), i => unit = NagUnits[i]);
        if (Dialogs.Form(Window.GetWindow(_body) ?? _owner, Lang.T("Opakovat upozornění"), v, Lang.T("Nastavit")) != 1) return;
        int count = int.TryParse(n.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int x) ? Math.Max(1, x) : 5;
        if (unit == 's' && count < 10) count = 10;
        (_nag, _nagUnit, _hasNag) = (count, unit, true);
    }

    private Button Pill(string text, bool on, Action run)
        => UiHelpers.Button(text, on ? "PrimaryButton" : "OutlineButton", (_, _) =>
        {
            run();
            Render();
        });

    private void Row(string label, string value, bool on, bool enabled, Action edit, Action<bool> set)
    {
        var line = new DockPanel { Margin = new Thickness(0, 6, 0, 0), IsEnabled = enabled, Opacity = enabled ? 1 : 0.45 };
        Button b = Pill(value, on, edit);
        b.MinWidth = 100;
        DockPanel.SetDock(b, Dock.Right);
        line.Children.Add(b);
        var c = new CheckBox { IsChecked = on, MinHeight = 40, VerticalContentAlignment = VerticalAlignment.Center, Content = TaskUi.Label(label, 16, "TextBrush") };
        c.Click += (_, _) =>
        {
            set(c.IsChecked == true);
            Render();
        };
        line.Children.Add(c);
        _body.Children.Add(line);
    }

    private void Pick(ref TimeOnly time, ref bool has, string title)
    {
        Window? win = Window.GetWindow(_body);
        string? s = Dialogs.Prompt(win, title, Lang.T("Hodiny a minuty, např. 19:30"), TaskTime.Hm(time));
        if (s == null) return;
        if (TimeOnly.TryParseExact(s.Trim().Replace('.', ':'), new[] { "H:mm", "H" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out TimeOnly t))
        {
            time = t;
            has = true;
        }
        else Dialogs.Info(win, title, Lang.T("Zadejte čas jako 19:30."));
    }

    /// <summary>Opakovač (druh, počet, jednotka) nebo posun (počet, jednotka).</summary>
    private void Interval(bool repeater)
    {
        char unit = repeater ? _everyUnit : _shiftUnit;
        var v = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        v.Children.Add(TaskUi.Label(repeater
            ? Lang.T("Po splnění se doba přičítá, dokud termín není v budoucnu. Zmeškané dny jsou v Agendě Po termínu a jedno splnění je splní všechny.")
            : Lang.T("O kolik dřív upozornit a ukázat v Agendě"), 14, "Text2Brush"));
        var n = new TextBox
        {
            Text = (repeater ? _every : _shift).ToString(CultureInfo.InvariantCulture), MaxLength = 3, Margin = new Thickness(0, 10, 0, 6),
            Style = (Style)Application.Current.FindResource("InputBox")
        };
        v.Children.Add(n);
        Choice(v, UnitNames, Units.IndexOf(unit), i => unit = Units[i]);
        if (Dialogs.Form(Window.GetWindow(_body) ?? _owner, repeater ? Lang.T("Opakovač") : Lang.T("Předstih"), v, Lang.T("Nastavit")) != 1) return;
        int count = int.TryParse(n.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int x) ? Math.Max(1, x) : 1;
        if (repeater) (_every, _everyUnit, _hasRepeat) = (count, unit, true);
        else (_shift, _shiftUnit, _hasShift) = (count, unit, true);
    }

    private static void Choice(Panel to, string[] labels, int at, Action<int> set)
    {
        var g = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Margin = new Thickness(0, 4, 0, 6) };
        void Draw(int sel)
        {
            set(sel);
            g.Children.Clear();
            for (int i = 0; i < labels.Length; i++)
            {
                int k = i;
                Button b = UiHelpers.Button(labels[i], i == sel ? "PrimaryButton" : "OutlineButton", (_, _) => Draw(k));
                b.Padding = new Thickness(4, 8, 4, 8);
                b.Margin = new Thickness(2, 0, 2, 0);
                g.Children.Add(b);
            }
        }
        Draw(Math.Max(0, at));
        to.Children.Add(g);
    }
}
