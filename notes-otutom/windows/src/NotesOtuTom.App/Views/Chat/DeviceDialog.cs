using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NotesOtuTom.Core;
using NotesOtuTom.Core.Data;
using NotesOtuTom.Core.Engine;
using NotesOtuTom.Core.Net;

namespace NotesOtuTom.App.Views.Chat;

/// <summary>
/// Detail zařízení (obdoba ui/DeviceDialog.java): stav spojení, uložené adresy
/// se stavem, přidání adresy se zaškrtávátky známých IP + Jiná…, otisk pod ⓘ.
/// </summary>
public static class DeviceDialog
{
    public static void Show(Window? owner, Engine engine, string peerId)
    {
        if (engine.Db.GetContact(peerId) == null) return;
        var win = new DeviceDialogWindow(owner, engine, peerId);
        win.ShowDialog();
    }
}

internal sealed class DeviceDialogWindow : Window
{
    private readonly Engine _engine;
    private readonly string _peerId;
    private readonly StackPanel _pills = new() { Orientation = Orientation.Horizontal };
    private readonly StackPanel _addresses = new();
    private readonly TextBlock _more;
    private readonly TextBox _details;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private string? _lastRev;
    private readonly TextBlock _mineState = new()
    {
        FontSize = 14,
        Foreground = UiHelpers.Brush("Text2Brush"),
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 0, 0, 12)
    };

    private void ShowMine() => _mineState.Text = _engine.Db.MyDevice(_peerId) != 1 ? Lang.T("Štítky se s ním nesynchronizují.")
        : _engine.Db.MarkedByPeer(_peerId) ? Lang.T("Štítky se synchronizují.") : Lang.T("Čeká se, až druhé zařízení označí za své i toto.");

    public DeviceDialogWindow(Window? owner, Engine engine, string peerId)
    {
        _engine = engine;
        _peerId = peerId;
        Contact? first = engine.Db.GetContact(peerId);
        if (first == null) throw new InvalidOperationException(Lang.T("Zařízení neexistuje"));

        Title = first.Name;
        Width = 500;
        SizeToContent = SizeToContent.Height;
        MaxHeight = 720;
        MinWidth = 360;
        WindowStartupLocation = owner != null && owner.IsLoaded
            ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.CanResizeWithGrip;
        ShowInTaskbar = false;
        Background = UiHelpers.Brush("BgBrush");
        if (owner != null && owner.IsLoaded) Owner = owner;

        var root = new DockPanel { Margin = new Thickness(20, 12, 20, 14) };

        var bottom = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        var close = UiHelpers.Button(Lang.T("Zavřít"), "SecondaryButton", (_, _) => Close());
        close.IsCancel = true;
        bottom.Children.Add(close);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);

        var content = new StackPanel();
        content.Children.Add(_pills);
        var mine = new CheckBox
        {
            Content = Lang.T("Moje zařízení"),
            FontSize = 16,
            Foreground = UiHelpers.Brush("TextBrush"),
            VerticalContentAlignment = VerticalAlignment.Center,
            IsChecked = engine.Db.MyDevice(peerId) == 1,
            Margin = new Thickness(0, 12, 0, 2)
        };
        mine.Click += (_, _) =>
        {
            if (mine.IsChecked == true) _engine.SetMyDevice(_peerId, true);
            else
            {
                // Přestane být moje: co dostávalo ze sady Moje zařízení, jde rovnou odebrat.
                HashSet<string> rest = ShareItems.Marked(_engine);
                rest.Remove(_peerId);
                if (ShareItems.ConfirmLosses(this, _engine, _engine.DeviceSetLosses(DeviceSets.Mine, rest, null)) is { } kick)
                    _engine.SaveDeviceSet(DeviceSets.Mine, null, rest, null, kick);
                else mine.IsChecked = true;
            }
            ShowMine();
        };
        content.Children.Add(mine);
        content.Children.Add(_mineState);
        ShowMine();
        _timer.Tick += (_, _) => ShowMine();

        content.Children.Add(new TextBlock
        {
            Text = Lang.T("Adresy"),
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiHelpers.Brush("Text2Brush"),
            Margin = new Thickness(0, 16, 0, 2)
        });
        content.Children.Add(_addresses);

        var add = UiHelpers.Button(Lang.T("Přidat adresu"), "SecondaryButton", (_, _) => PickAddresses());
        add.HorizontalAlignment = HorizontalAlignment.Stretch;
        add.Margin = new Thickness(0, 8, 0, 0);
        content.Children.Add(add);

        _more = new TextBlock
        {
            Text = Lang.T("ⓘ  Otisk klíče"),
            FontSize = 14,
            Foreground = UiHelpers.Brush("Text2Brush"),
            Margin = new Thickness(0, 14, 0, 6),
            Cursor = Cursors.Hand,
            Background = Brushes.Transparent
        };
        _more.MouseLeftButtonUp += (_, _) => ToggleDetails();
        content.Children.Add(_more);

        _details = new TextBox
        {
            IsReadOnly = true,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            TextWrapping = TextWrapping.Wrap,
            Foreground = UiHelpers.Brush("Text2Brush"),
            FontSize = 13,
            Padding = new Thickness(0),
            Visibility = Visibility.Collapsed
        };
        content.Children.Add(_details);

        root.Children.Add(new ScrollViewer
        {
            Content = content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = 560
        });
        Content = root;

        Render();
        Loaded += (_, _) => _timer.Start();
        Closed += (_, _) => _timer.Stop();
        _timer.Tick += (_, _) => Render();
    }

    private void Render()
    {
        Contact? c = _engine.Db.GetContact(_peerId);
        if (c == null)
        {
            Close();
            return;
        }
        Title = c.Name;
        string? ip = _engine.IpTransport(_peerId);
        bool bt = _engine.HasBleConnection(_peerId);
        var rev = new StringBuilder();
        rev.Append(ip).Append(bt);
        foreach (string addr in c.Saved)
            rev.Append(addr).Append(_engine.AddressState(c.Id, addr));
        string current = rev.ToString();
        if (current == _lastRev) return;
        _lastRev = current;

        _pills.Children.Clear();
        _pills.Children.Add(UiHelpers.Pill(ip ?? "IP", ip != null));
        _pills.Children.Add(UiHelpers.Pill("BT", bt));

        _addresses.Children.Clear();
        foreach (string addr in c.Saved)
            _addresses.Children.Add(BuildAddressRow(c, addr));
    }

    private FrameworkElement BuildAddressRow(Contact c, string addr)
    {
        var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        HostPort? hp = NetInfo.ParseHostPort(addr, NetInfo.DefaultPort);
        string label = addr + (hp != null && NetInfo.IsTailscaleIp(hp.Host) ? "  · Tailscale" : "");
        var col = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        col.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 16,
            Foreground = UiHelpers.Brush("TextBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap
        });
        int st = _engine.AddressState(c.Id, addr);
        string state = st == Engine.AddrConnected ? "spojeno"
            : st == Engine.AddrFailed ? Lang.T("nedostupná") : Lang.T("zkouší se");
        Brush color = st == Engine.AddrConnected ? UiHelpers.Brush("GreenDarkBrush")
            : st == Engine.AddrFailed ? UiHelpers.Brush("DangerBrush")
            : UiHelpers.Brush("Text2Brush");
        col.Children.Add(new TextBlock { Text = state, FontSize = 13, Foreground = color });
        Grid.SetColumn(col, 0);
        row.Children.Add(col);

        var trash = UiHelpers.Button("🗑", "IconButton", (_, _) =>
        {
            Contact? cur = _engine.Db.GetContact(_peerId);
            if (cur == null) return;
            var saved = new List<string>(cur.Saved);
            saved.Remove(addr);
            _engine.SetSavedAddresses(cur.Id, saved);
            _lastRev = null;
            Render();
        });
        UiHelpers.A11y(trash, Lang.T("Smazat"));
        trash.Foreground = UiHelpers.Brush("DangerBrush");
        trash.FontSize = 17;
        trash.MinWidth = 40;
        trash.MinHeight = 40;
        Grid.SetColumn(trash, 1);
        row.Children.Add(trash);
        return row;
    }

    /// <summary>Nabídne všechny známé IP zařízení (zaškrtávátka) + ruční zadání.</summary>
    private void PickAddresses()
    {
        Contact? c = _engine.Db.GetContact(_peerId);
        if (c == null) return;
        var offer = new List<string>();
        foreach (string x in _engine.KnownAddresses(_peerId))
        {
            if (!c.Saved.Contains(x)) offer.Add(x);
        }
        if (offer.Count == 0)
        {
            ManualAddress();
            return;
        }

        var win = new Window
        {
            Title = Lang.T("Přidat adresu"),
            Width = 480,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            ShowInTaskbar = false,
            Background = UiHelpers.Brush("BgBrush")
        };
        var root = new StackPanel { Margin = new Thickness(20) };
        root.Children.Add(new TextBlock
        {
            Text = Lang.T("Přidat adresu"),
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 8)
        });

        var boxes = new List<(string Address, CheckBox Box)>();
        var list = new StackPanel();
        foreach (string address in offer)
        {
            HostPort? hp = NetInfo.ParseHostPort(address, NetInfo.DefaultPort);
            bool ts = hp != null && NetInfo.IsTailscaleIp(hp.Host);
            var cb = new CheckBox
            {
                Content = address + (ts ? "  · Tailscale" : ""),
                IsChecked = false,
                Margin = new Thickness(0, 4, 0, 4)
            };
            boxes.Add((address, cb));
            list.Children.Add(cb);
        }
        root.Children.Add(new ScrollViewer
        {
            Content = list,
            MaxHeight = 240,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        });

        bool other = false, save = false;
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0)
        };
        var cancel = UiHelpers.Button(Lang.T("Zrušit"), "TextButton", (_, _) => win.Close());
        var otherBtn = UiHelpers.Button(Lang.T("Jiná…"), "SecondaryButton", (_, _) => { other = true; win.Close(); });
        otherBtn.Margin = new Thickness(8, 0, 0, 0);
        var saveBtn = UiHelpers.Button(Lang.T("Uložit"), "PrimaryButton", (_, _) => { save = true; win.Close(); });
        saveBtn.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(cancel);
        buttons.Children.Add(otherBtn);
        buttons.Children.Add(saveBtn);
        root.Children.Add(buttons);
        win.Content = root;
        win.ShowDialog();

        if (other)
        {
            ManualAddress();
            return;
        }
        if (!save) return;

        Contact? cur = _engine.Db.GetContact(_peerId);
        if (cur == null) return;
        var saved = new List<string>(cur.Saved);
        foreach (var (address, box) in boxes)
        {
            if (box.IsChecked == true && !saved.Contains(address))
                saved.Add(address);
        }
        _engine.SetSavedAddresses(cur.Id, saved);
        _lastRev = null;
        Render();
    }

    private void ManualAddress()
    {
        string? text = Dialogs.Prompt(this, Lang.T("Přidat adresu"),
            Lang.T("Domácí nebo Tailscale IP, např. 192.168.1.20"), "");
        if (text == null) return;
        string value = text.Trim();
        if (value.Length == 0) return;
        if (NetInfo.ParseHostPort(value, NetInfo.DefaultPort) == null)
        {
            ShowToast(Lang.T("Neplatná adresa."));
            return;
        }
        Contact? c = _engine.Db.GetContact(_peerId);
        if (c == null) return;
        var saved = new List<string>(c.Saved);
        if (saved.Contains(value))
        {
            ShowToast(Lang.T("Adresa už je v seznamu."));
            return;
        }
        saved.Add(value);
        _engine.SetSavedAddresses(c.Id, saved);
        _lastRev = null;
        Render();
    }

    private void ToggleDetails()
    {
        if (_details.Visibility == Visibility.Visible)
        {
            _details.Visibility = Visibility.Collapsed;
            return;
        }
        Contact? c = _engine.Db.GetContact(_peerId);
        if (c == null) return;
        var sb = new StringBuilder();
        sb.Append(c.Pub == null ? "—" : Crypto.Fingerprint(c.Pub)).Append("\n\n");
        sb.Append("ID: ").Append(c.Id);
        var learned = new List<string>();
        if (c.Addresses != null)
        {
            foreach (string x in c.Addresses)
            {
                if (!c.Saved.Contains(x)) learned.Add(x);
            }
        }
        if (learned.Count > 0)
            sb.Append("\n\n").Append(string.Join("\n", learned));
        if (!string.IsNullOrEmpty(c.BtAddress))
            sb.Append("\nBT ").Append(c.BtAddress);
        sb.Append("\n\n").Append(Lang.T("Porovnejte otisk při osobním setkání. Stejný otisk = stejné zařízení."));
        _details.Text = sb.ToString();
        _details.Visibility = Visibility.Visible;
    }

    private static void ShowToast(string text)
    {
        (Application.Current as NotesOtuTom.App.App)?.ShowToast(text);
    }
}
