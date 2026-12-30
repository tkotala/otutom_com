using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NotesOtuTom.Core;
using NotesOtuTom.Core.Engine;

namespace NotesOtuTom.App.Views.Chat;

/// <summary>Okno, kde změny platí až po Uložit (ui/SaveActivity.java): dole je vždy vidět, jestli je uloženo, a neuložený odchod se zeptá.</summary>
internal abstract class SaveWindow : Window
{
    protected readonly Engine Engine;
    protected readonly StackPanel Box = new() { Margin = new Thickness(0, 0, 8, 0) };
    private readonly TextBlock _state = new() { FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly Button _discard, _save;
    private readonly DockPanel _bottom = new() { Margin = new Thickness(0, 12, 0, 0) };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private string _revision = "";
    private bool _leaving;

    /// <summary>Načte uložený stav; false = už není co ukázat.</summary>
    protected abstract bool Load();
    protected abstract void Render();
    protected abstract bool Dirty { get; }
    /// <summary>Zeptá se na potřebné a uloží; false = uživatel to zrušil.</summary>
    protected abstract bool Save();

    protected SaveWindow(Window? owner, Engine engine)
    {
        Engine = engine;
        Width = 500;
        Height = 680;
        MinWidth = 360;
        MinHeight = 320;
        WindowStartupLocation = owner != null && owner.IsLoaded ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.CanResizeWithGrip;
        ShowInTaskbar = false;
        Background = UiHelpers.Brush("BgBrush");
        if (owner != null && owner.IsLoaded) Owner = owner;

        _save = UiHelpers.Button(Lang.T("Uložit"), "PrimaryButton", (_, _) => { if (Dirty && Save()) Reload(); });
        _discard = UiHelpers.Button(Lang.T("Zahodit"), "TextButton", (_, _) => Reload());
        _discard.Margin = new Thickness(0, 0, 8, 0);
        var close = UiHelpers.Button(Lang.T("Zavřít"), "TextButton", (_, _) => Close());
        close.IsCancel = false;
        close.Margin = new Thickness(0, 0, 8, 0);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Escape) return;
            e.Handled = true;
            Close();
        };
        foreach (Button b in new[] { _save, _discard, close })
        {
            DockPanel.SetDock(b, Dock.Right);
            _bottom.Children.Add(b);
        }
        _bottom.Children.Add(_state);
        DockPanel.SetDock(_bottom, Dock.Bottom);
        var root = new DockPanel { Margin = new Thickness(18, 12, 18, 14) };
        root.Children.Add(_bottom);
        root.Children.Add(new ScrollViewer { Content = Box, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;
        // Změny odjinud se ukážou jen tehdy, když tu nic neuloženého není.
        _timer.Tick += (_, _) => { if (!Dirty && Revision() != _revision) Reload(); };
        Loaded += (_, _) => _timer.Start();
        Closed += (_, _) => _timer.Stop();
    }

    protected void Reload()
    {
        // Napřed číslo změny, pak data: co přijde během načítání, se tak překreslí při dalším tiku.
        string at = Revision();
        if (!Load())
        {
            _leaving = true;
            if (IsLoaded) Close();
            return;
        }
        _revision = at;
        ShowAll();
    }

    /// <summary>Překreslí obsah a řekne, jestli je uloženo.</summary>
    protected void ShowAll()
    {
        Render();
        ShowState();
    }

    protected void ShowState()
    {
        bool dirty = Dirty;
        _state.Text = dirty ? Lang.T("Neuložené změny") : Lang.T("Vše uloženo");
        _state.Foreground = UiHelpers.Brush(dirty ? "WarnBrush" : "AccentDarkBrush");
        _discard.Visibility = dirty ? Visibility.Visible : Visibility.Collapsed;
        _save.IsEnabled = dirty;
    }

    /// <summary>Před odchodem: true = uloženo, zahozeno nebo nebylo co ukládat.</summary>
    protected bool Leave()
    {
        if (!Dirty) return true;
        int answer = Dialogs.Choice(this, Lang.T("Neuložené změny"), Lang.T("Uložit změny přístupů?"), Lang.T("Uložit"), Lang.T("Zahodit"), false);
        if (answer < 0 || answer == 1 && !Save()) return false;
        return true;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_leaving && !Leave()) e.Cancel = true;
        base.OnClosing(e);
    }

    protected void CloseNow()
    {
        _leaving = true;
        Close();
    }

    private string Revision() => Engine.Db.UiRevision() + "/" + Engine.SetsRevision();

    protected StackPanel Card(Panel to, string head)
    {
        to.Children.Add(ShareItems.Head(head, false));
        var rows = new StackPanel();
        to.Children.Add(new Border { Background = UiHelpers.Brush("CardBrush"), CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 4, 8, 4), Child = rows });
        return rows;
    }

    protected static void Wide(Panel to, string label, Action run)
    {
        Button b = UiHelpers.Button(label, "SecondaryButton", (_, _) => run());
        b.HorizontalAlignment = HorizontalAlignment.Stretch;
        b.Margin = new Thickness(0, 10, 0, 0);
        to.Children.Add(b);
    }
}
