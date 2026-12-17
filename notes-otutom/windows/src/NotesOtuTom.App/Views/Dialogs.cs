using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace NotesOtuTom.App.Views;

public static class Dialogs
{
    private sealed class DialogShell
    {
        public Window Window { get; }
        public StackPanel Body { get; }

        public DialogShell(Window window, StackPanel body)
        {
            Window = window;
            Body = body;
        }
    }

    private static DialogShell CreateShell(Window? owner, string title, double width, bool error = false)
    {
        var win = new Window
        {
            Title = title,
            Width = width,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            WindowStartupLocation = owner != null && owner.IsLoaded
                ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            ShowInTaskbar = false,
            UseLayoutRounding = true,
            SnapsToDevicePixels = true
        };
        if (owner != null && owner.IsLoaded) win.Owner = owner;

        var body = new StackPanel();
        var header = new Grid
        {
            Background = Brushes.Transparent,
            Margin = new Thickness(0, 0, 0, 10)
        };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (error)
        {
            var icon = new TextBlock
            {
                Text = "⚠",
                FontSize = 18,
                Foreground = UiHelpers.Brush("DangerBrush"),
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.NoWrap
            };
            Grid.SetColumn(icon, 0);
            header.Children.Add(icon);
        }
        var titleBlock = new TextBlock
        {
            Text = title,
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiHelpers.Brush("TextBrush"),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(titleBlock, error ? 1 : 0);
        if (!error) Grid.SetColumnSpan(titleBlock, 2);
        header.Children.Add(titleBlock);
        header.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left || e.ButtonState != MouseButtonState.Pressed) return;
            try
            {
                win.DragMove();
            }
            catch (InvalidOperationException)
            {
                // Okno se právě přestalo přetahovat.
            }
        };
        body.Children.Add(header);

        win.Content = UiHelpers.DialogCard(body);
        return new DialogShell(win, body);
    }

    private static TextBox MessageText(string text)
    {
        return new TextBox
        {
            Text = text,
            IsReadOnly = true,
            IsTabStop = false,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Foreground = UiHelpers.Brush("TextBrush"),
            FontSize = 16,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 360,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(0),
            Margin = new Thickness(0, 0, 0, 16)
        };
    }

    private static StackPanel ButtonRow()
    {
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
    }

    private static void SetResult(Window win, bool result)
    {
        try
        {
            win.DialogResult = result;
        }
        catch (InvalidOperationException)
        {
            win.Close();
        }
    }

    private static void WireKeys(Window win, Action cancel, Action accept)
    {
        win.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                cancel();
                return;
            }
            if (e.Key != Key.Enter) return;
            if (Keyboard.Modifiers != ModifierKeys.None) return;
            if (Keyboard.FocusedElement is TextBox box && box.AcceptsReturn) return;
            if (Keyboard.FocusedElement is Button) return;
            e.Handled = true;
            accept();
        };
    }

    public static string? Prompt(Window? owner, string title, string hint, string initial = "",
        bool multiline = false, IReadOnlyList<string>? chips = null, string chipsTitle = "Existující štítky")
    {
        var shell = CreateShell(owner, title, 440);
        var win = shell.Window;
        var body = shell.Body;

        if (!string.IsNullOrWhiteSpace(hint))
            body.Children.Add(UiHelpers.Hint(hint));

        var box = new TextBox
        {
            Text = initial,
            Style = (Style)Application.Current.FindResource("InputBox"),
            Tag = hint,
            AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            Height = multiline ? 100 : double.NaN,
            Margin = new Thickness(0, 4, 0, 16)
        };
        body.Children.Add(box);

        // Klikací čipy (jako Android showTagDialog): klik doplní štítek do pole, pokud tam ještě není.
        if (chips != null && chips.Count > 0)
        {
            box.Margin = new Thickness(0, 4, 0, 8);
            body.Children.Add(new TextBlock
            {
                Text = chipsTitle,
                FontSize = 13,
                Foreground = UiHelpers.Brush("Text2Brush"),
                Margin = new Thickness(0, 4, 0, 4)
            });
            var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
            foreach (string chip in chips)
            {
                string tag = chip;
                var b = new Button
                {
                    Content = tag,
                    Style = (Style)Application.Current.FindResource("OutlineButton"),
                    Padding = new Thickness(10, 3, 10, 3),
                    Margin = new Thickness(0, 0, 6, 6),
                    ToolTip = "Přidat štítek " + tag
                };
                b.Click += (_, _) =>
                {
                    var parts = box.Text.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
                    if (parts.Any(x => string.Equals(x, tag, StringComparison.OrdinalIgnoreCase))) return;
                    string t = box.Text.Trim();
                    if (t.Length > 0 && !t.EndsWith(",")) t += ", ";
                    else if (t.Length > 0) t += " ";
                    box.Text = t + tag;
                    box.CaretIndex = box.Text.Length;
                    box.Focus();
                };
                wrap.Children.Add(b);
            }
            body.Children.Add(wrap);
        }

        var row = ButtonRow();
        var cancel = UiHelpers.Button("Zrušit", "TextButton", (_, _) => SetResult(win, false));
        cancel.IsCancel = true;
        var ok = UiHelpers.Button("OK", "PrimaryButton", (_, _) => SetResult(win, true));
        ok.IsDefault = true;
        ok.Margin = new Thickness(8, 0, 0, 0);
        row.Children.Add(cancel);
        row.Children.Add(ok);
        body.Children.Add(row);

        WireKeys(win, () => SetResult(win, false), () => SetResult(win, true));
        win.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return win.ShowDialog() == true ? box.Text : null;
    }

    public static bool Confirm(Window? owner, string title, string message, string positive = "OK",
        string? negative = "Zrušit", bool danger = false)
    {
        var shell = CreateShell(owner, title, 440);
        var win = shell.Window;
        var body = shell.Body;

        body.Children.Add(new TextBlock
        {
            Text = message,
            FontSize = 16,
            Foreground = UiHelpers.Brush("TextBrush"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 18)
        });

        var row = ButtonRow();
        if (negative != null)
        {
            var no = UiHelpers.Button(negative, "TextButton", (_, _) => SetResult(win, false));
            no.IsCancel = true;
            row.Children.Add(no);
        }
        var yes = UiHelpers.Button(positive, danger ? "DangerButton" : UiHelpers.ActionButtonStyle(positive),
            (_, _) => SetResult(win, true));
        yes.IsDefault = true;
        yes.Margin = new Thickness(8, 0, 0, 0);
        row.Children.Add(yes);
        body.Children.Add(row);

        WireKeys(win, () => SetResult(win, false), () => SetResult(win, true));
        return win.ShowDialog() == true;
    }

    /// <summary>Tři volby jako Android (pozitivní / neutrální / Zrušit): 1 = pozitivní, 0 = neutrální, -1 = zrušeno.</summary>
    public static int Choice(Window? owner, string title, string message, string positive, string neutral,
        bool danger = true)
    {
        var shell = CreateShell(owner, title, 460);
        var win = shell.Window;
        var body = shell.Body;
        body.Children.Add(new TextBlock
        {
            Text = message,
            FontSize = 16,
            Foreground = UiHelpers.Brush("TextBrush"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 18)
        });
        int result = -1;
        var row = ButtonRow();
        var no = UiHelpers.Button("Zrušit", "TextButton", (_, _) => SetResult(win, false));
        no.IsCancel = true;
        row.Children.Add(no);
        var mid = UiHelpers.Button(neutral, "OutlineButton", (_, _) => { result = 0; SetResult(win, true); });
        mid.Margin = new Thickness(8, 0, 0, 0);
        row.Children.Add(mid);
        var yes = UiHelpers.Button(positive, danger ? "DangerButton" : "PrimaryButton",
            (_, _) => { result = 1; SetResult(win, true); });
        yes.Margin = new Thickness(8, 0, 0, 0);
        row.Children.Add(yes);
        body.Children.Add(row);
        WireKeys(win, () => SetResult(win, false), () => { });
        return win.ShowDialog() == true ? result : -1;
    }

    /// <summary>Vlastní obsah s tlačítky: 1 = hlavní, 0 = červené vedlejší, -1 = zrušeno. V textu focus ukládá Ctrl + Enter.</summary>
    public static int Form(Window? owner, string title, UIElement content, string positive, string? neutral = null, TextBox? focus = null)
    {
        var shell = CreateShell(owner, title, 460);
        var win = shell.Window;
        shell.Body.Children.Add(content);
        int result = -1;
        var row = ButtonRow();
        row.Margin = new Thickness(0, 12, 0, 0);
        if (neutral != null) row.Children.Add(UiHelpers.Button(neutral, "DangerTextButton", (_, _) => { result = 0; SetResult(win, true); }));
        var no = UiHelpers.Button("Zrušit", "TextButton", (_, _) => SetResult(win, false));
        no.IsCancel = true;
        row.Children.Add(no);
        var yes = UiHelpers.Button(positive, "PrimaryButton", (_, _) => { result = 1; SetResult(win, true); });
        yes.Margin = new Thickness(8, 0, 0, 0);
        row.Children.Add(yes);
        shell.Body.Children.Add(row);
        WireKeys(win, () => SetResult(win, false), () => { result = 1; SetResult(win, true); });
        if (focus != null)
        {
            focus.PreviewKeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.Control) return;
                e.Handled = true;
                result = 1;
                SetResult(win, true);
            };
            win.Loaded += (_, _) => { focus.Focus(); focus.CaretIndex = focus.Text.Length; };
        }
        return win.ShowDialog() == true ? result : -1;
    }

    /// <summary>Okno jen s tlačítkem Zavřít; build dostane způsob, jak okno zavřít z obsahu.</summary>
    public static void Sheet(Window? owner, string title, Func<Action, UIElement> build)
    {
        var shell = CreateShell(owner, title, 440);
        var win = shell.Window;
        shell.Body.Children.Add(build(() => SetResult(win, true)));
        var row = ButtonRow();
        row.Margin = new Thickness(0, 12, 0, 0);
        var close = UiHelpers.Button("Zavřít", "TextButton", (_, _) => SetResult(win, false));
        close.IsCancel = true;
        row.Children.Add(close);
        shell.Body.Children.Add(row);
        win.ShowDialog();
    }

    /// <summary>Výběr jedné volby ze seznamu (Android setSingleChoiceItems): index, nebo -1 = zrušeno.</summary>
    public static int Pick(Window? owner, string title, IReadOnlyList<string> items, int selected)
    {
        var shell = CreateShell(owner, title, 380);
        var win = shell.Window;
        var body = shell.Body;
        int result = -1;
        var list = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        for (int i = 0; i < items.Count; i++)
        {
            int index = i;
            bool sel = i == selected;
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var mark = new TextBlock
            {
                Text = sel ? "\uE73E" : "",
                FontFamily = UiHelpers.IconFont,
                FontSize = 16,
                Foreground = UiHelpers.Brush("AccentBrush"),
                VerticalAlignment = VerticalAlignment.Center
            };
            row.Children.Add(mark);
            var label = new TextBlock
            {
                Text = items[i],
                FontSize = 16,
                FontWeight = sel ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = UiHelpers.Brush("TextBrush"),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(label, 1);
            row.Children.Add(label);
            var b = new Button
            {
                Content = row,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Style = (Style)Application.Current.FindResource("NavItemButton"),
                Foreground = UiHelpers.Brush("TextBrush"),
                Padding = new Thickness(8, 10, 8, 10)
            };
            System.Windows.Automation.AutomationProperties.SetName(b, items[i]);
            b.Click += (_, _) => { result = index; SetResult(win, true); };
            list.Children.Add(b);
        }
        body.Children.Add(list);
        var row2 = ButtonRow();
        var no = UiHelpers.Button("Zrušit", "TextButton", (_, _) => SetResult(win, false));
        no.IsCancel = true;
        row2.Children.Add(no);
        body.Children.Add(row2);
        WireKeys(win, () => SetResult(win, false), () => { });
        return win.ShowDialog() == true ? result : -1;
    }

    /// <summary>Posuvník celého čísla (Android showNoteSlider): nová hodnota, nebo null = zrušeno.</summary>
    public static int? Slider(Window? owner, string title, int value, int min, int max, string unit)
    {
        var shell = CreateShell(owner, title, 420);
        var win = shell.Window;
        var body = shell.Body;
        var valueText = new TextBlock
        {
            Text = value + " " + unit,
            FontSize = 22,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiHelpers.Brush("TextBrush"),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        body.Children.Add(valueText);
        var slider = new System.Windows.Controls.Slider
        {
            Minimum = min,
            Maximum = max,
            Value = value,
            IsSnapToTickEnabled = true,
            TickFrequency = 1,
            SmallChange = 1,
            LargeChange = 2,
            Margin = new Thickness(0, 10, 0, 18)
        };
        System.Windows.Automation.AutomationProperties.SetName(slider, title);
        slider.ValueChanged += (_, _) => valueText.Text = (int)slider.Value + " " + unit;
        body.Children.Add(slider);
        var row = ButtonRow();
        var no = UiHelpers.Button("Zrušit", "TextButton", (_, _) => SetResult(win, false));
        no.IsCancel = true;
        row.Children.Add(no);
        var yes = UiHelpers.Button("OK", "PrimaryButton", (_, _) => SetResult(win, true));
        yes.IsDefault = true;
        yes.Margin = new Thickness(8, 0, 0, 0);
        row.Children.Add(yes);
        body.Children.Add(row);
        WireKeys(win, () => SetResult(win, false), () => SetResult(win, true));
        slider.Loaded += (_, _) => slider.Focus();
        return win.ShowDialog() == true ? (int)slider.Value : null;
    }

    public static void Info(Window? owner, string title, string message)
    {
        var shell = CreateShell(owner, title, 480);
        var win = shell.Window;
        var body = shell.Body;

        body.Children.Add(MessageText(message));
        var ok = UiHelpers.Button("OK", "PrimaryButton", (_, _) => SetResult(win, true));
        ok.IsDefault = true;
        ok.HorizontalAlignment = HorizontalAlignment.Right;
        body.Children.Add(ok);

        WireKeys(win, () => SetResult(win, false), () => SetResult(win, true));
        win.ShowDialog();
    }

    public static void Message(Window? owner, string text, string title = "Notes OtuTom",
        bool error = false)
    {
        var shell = CreateShell(owner, title, 480, error);
        var win = shell.Window;
        var body = shell.Body;

        body.Children.Add(MessageText(text));
        var ok = UiHelpers.Button("OK", "PrimaryButton", (_, _) => SetResult(win, true));
        ok.IsDefault = true;
        ok.HorizontalAlignment = HorizontalAlignment.Right;
        body.Children.Add(ok);

        WireKeys(win, () => SetResult(win, false), () => SetResult(win, true));
        win.ShowDialog();
    }
}
