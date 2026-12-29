using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NotesOtuTom.Core.Engine;
using NotesOtuTom.Core.Tasks;

namespace NotesOtuTom.App.Views.Tasks;

/// <summary>Upozornění úkolů vpravo dole nad ostatními okny. Balón z oznamovací oblasti neumí tlačítka a sám zmizí.</summary>
internal sealed class ReminderWindow : Window
{
    private static ReminderWindow? _open;
    private readonly StackPanel _items = new();

    private ReminderWindow()
    {
        Title = Lang.T("Upozornění");
        Width = 400;
        MaxHeight = SystemParameters.WorkArea.Height;
        SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Content = new ScrollViewer { Content = _items, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        SizeChanged += (_, _) =>
        {
            Rect r = SystemParameters.WorkArea;
            Left = r.Right - ActualWidth;
            Top = r.Bottom - ActualHeight;
        };
        Closed += (_, _) => _open = null;
    }

    public static void Add(Engine engine, TaskProject p, TaskItem t, Action<string, string> open)
    {
        _open ??= new ReminderWindow();
        ReminderWindow win = _open;
        string key = p.Space + "/" + t.Id;
        foreach (FrameworkElement old in win._items.Children.OfType<FrameworkElement>().Where(x => Equals(x.Tag, key)).ToList()) win._items.Children.Remove(old);

        var body = new StackPanel();
        var card = UiHelpers.DialogCard(body, new Thickness(16, 12, 12, 12), new Thickness(12, 6, 12, 10));
        card.Tag = key;
        void Done()
        {
            win._items.Children.Remove(card);
            if (win._items.Children.Count == 0) win.Close();
        }
        var head = new DockPanel();
        Button x = TaskUi.IconButton(TaskUi.Close, Lang.T("Zavřít"), Done, "Text2Brush");
        DockPanel.SetDock(x, Dock.Right);
        head.Children.Add(x);
        FrameworkElement icon = TaskUi.Icon(TaskUi.Alarm, 20, UiHelpers.Brush("AccentDarkBrush"));
        icon.Margin = new Thickness(0, 0, 10, 0);
        DockPanel.SetDock(icon, Dock.Left);
        head.Children.Add(icon);
        var text = new StackPanel { Cursor = Cursors.Hand, Background = Brushes.Transparent };
        text.Children.Add(TaskUi.Label(t.Title.Length == 0 ? p.Name : t.Title, 16, "TextBrush", true));
        text.Children.Add(TaskUi.Label(p.Name + " · " + TaskUi.Format(t.Remind!), 14, "Text2Brush"));
        text.MouseLeftButtonUp += (_, _) =>
        {
            Done();
            open(p.Space, t.Id);
        };
        head.Children.Add(text);
        body.Children.Add(head);
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        row.Children.Add(UiHelpers.Button(Lang.T("Odložit 5 min"), "TextButton", (_, _) =>
        {
            engine.Reminders?.Snooze(p.Space, t.Id);
            Done();
        }));
        Button ok = UiHelpers.Button(Lang.T("Splněno"), "PrimaryButton", (_, _) =>
        {
            var store = new TaskStore(engine);
            if (store.Get(p.Space, t.Id) is { Done: false } now) store.Save(p.Space, new[] { now.WithState(TaskItem.StateDone, DateTime.Now) });
            Done();
        });
        ok.Margin = new Thickness(8, 0, 0, 0);
        row.Children.Add(ok);
        body.Children.Add(row);
        win._items.Children.Add(card);
        if (!win.IsVisible) win.Show();
        System.Media.SystemSounds.Asterisk.Play();
    }

    /// <summary>Denní upozornění doplňku (od 0.9.29): klepnutí otevře jeho sekci.</summary>
    public static void AddPlugin(NotesOtuTom.Core.Plugins.InstalledPlugin p, NotesOtuTom.Core.Plugins.PluginReminder r, Action<string> open)
    {
        _open ??= new ReminderWindow();
        ReminderWindow win = _open;
        string key = "doplnek/" + p.Package.Id;
        foreach (FrameworkElement old in win._items.Children.OfType<FrameworkElement>().Where(x => Equals(x.Tag, key)).ToList()) win._items.Children.Remove(old);

        var body = new StackPanel();
        var card = UiHelpers.DialogCard(body, new Thickness(16, 12, 12, 12), new Thickness(12, 6, 12, 10));
        card.Tag = key;
        void Done()
        {
            win._items.Children.Remove(card);
            if (win._items.Children.Count == 0) win.Close();
        }
        var head = new DockPanel();
        Button x = TaskUi.IconButton(TaskUi.Close, Lang.T("Zavřít"), Done, "Text2Brush");
        DockPanel.SetDock(x, Dock.Right);
        head.Children.Add(x);
        FrameworkElement icon = TaskUi.Icon(TaskUi.Alarm, 20, UiHelpers.Brush("AccentDarkBrush"));
        icon.Margin = new Thickness(0, 0, 10, 0);
        DockPanel.SetDock(icon, Dock.Left);
        head.Children.Add(icon);
        var text = new StackPanel { Cursor = Cursors.Hand, Background = Brushes.Transparent };
        text.Children.Add(TaskUi.Label(r.Title.Length == 0 ? p.Package.Title : r.Title, 16, "TextBrush", true));
        if (r.Text.Length > 0) text.Children.Add(TaskUi.Label(r.Text, 14, "Text2Brush"));
        text.MouseLeftButtonUp += (_, _) =>
        {
            Done();
            open(p.Package.Id);
        };
        head.Children.Add(text);
        body.Children.Add(head);
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        row.Children.Add(UiHelpers.Button(Lang.T("Otevřít"), "PrimaryButton", (_, _) =>
        {
            Done();
            open(p.Package.Id);
        }));
        body.Children.Add(row);
        win._items.Children.Add(card);
        if (!win.IsVisible) win.Show();
        System.Media.SystemSounds.Asterisk.Play();
    }
}
