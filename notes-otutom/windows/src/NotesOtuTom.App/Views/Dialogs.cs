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
        bool multiline = false)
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
            AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            Height = multiline ? 100 : double.NaN,
            Margin = new Thickness(0, 4, 0, 16)
        };
        body.Children.Add(box);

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
        string? negative = "Zrušit")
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
        var yes = UiHelpers.Button(positive, UiHelpers.ActionButtonStyle(positive),
            (_, _) => SetResult(win, true));
        yes.IsDefault = true;
        yes.Margin = new Thickness(8, 0, 0, 0);
        row.Children.Add(yes);
        body.Children.Add(row);

        WireKeys(win, () => SetResult(win, false), () => SetResult(win, true));
        return win.ShowDialog() == true;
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
