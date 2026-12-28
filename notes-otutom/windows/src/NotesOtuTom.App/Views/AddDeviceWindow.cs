using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NotesOtuTom.Core;
using NotesOtuTom.Core.Data;
using NotesOtuTom.Core.Engine;
using NotesOtuTom.Core.Net;
using QRCoder;
using DataContact = NotesOtuTom.Core.Data.Contact;

namespace NotesOtuTom.App.Views;

/// <summary>
/// Průvodce přidáním zařízení (obdoba Android AddContactActivity).
/// </summary>
public sealed class AddDeviceWindow : Window
{
    private const int ModeSearch = 0;
    private const int ModePair = 1;
    private const int ModeSave = 2;
    private const int ModeQr = 3;

    private const int FilterAll = 0;
    private const int FilterLan = 1;
    private const int FilterBt = 2;

    private readonly MainWindow _owner;
    private readonly Engine _engine;
    private readonly Prefs _prefs;
    private readonly Db _db;

    private readonly TextBlock _titleText = new()
    {
        Text = Lang.T("Přidat zařízení"),
        FontSize = 20,
        FontWeight = FontWeights.SemiBold,
        VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.NoWrap
    };
    private readonly Button _backButton;
    private readonly ScrollViewer _scroll;
    private readonly StackPanel _content = new() { Margin = new Thickness(18, 8, 18, 24) };
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(1200) };

    private int _mode = ModeSearch;
    private int _filter = FilterAll;

    private Engine.Pairing? _pairing;
    private int _lastPairState = -1;
    private int _lastPairWrong = -1;
    private bool _lastPairConfirmed;
    private bool _lastPairCodeOk;
    private bool _lastPairLocalConfirmed;

    private TextBox? _codeInput;
    private TextBlock? _pairStatus;
    private TextBlock? _peerStatus;
    private Button? _pairButton;
    private StackPanel? _nearbyBox;
    private readonly HashSet<string> _askedRequests = new();
    private string? _savePeerId;
    private bool _updatingCode;
    private bool _closed;
    private string _lastNearbyRevision = "";

    public string? ResultPeerId { get; private set; }

    public AddDeviceWindow(MainWindow owner, Engine engine, Prefs prefs, Db db,
        Engine.Pairing? initialPairing = null, string? peerId = null)
    {
        _owner = owner;
        _engine = engine;
        _prefs = prefs;
        _db = db;

        Title = Lang.T("Přidat zařízení");
        Width = 540;
        Height = 720;
        MinWidth = 440;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = UiHelpers.Brush("BgBrush");
        ShowInTaskbar = false;

        var root = new DockPanel();

        var header = new Border
        {
            Background = UiHelpers.Brush("CardBrush"),
            BorderBrush = UiHelpers.Brush("DividerBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(8, 10, 14, 10)
        };
        var headerGrid = new Grid();
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _backButton = UiHelpers.Button("←", "IconButton", (_, _) => GoBack());
        UiHelpers.A11y(_backButton, Lang.T("Zpět"));
        _backButton.FontSize = 20;
        Grid.SetColumn(_backButton, 0);
        headerGrid.Children.Add(_backButton);

        _titleText.Margin = new Thickness(6, 0, 0, 0);
        Grid.SetColumn(_titleText, 1);
        headerGrid.Children.Add(_titleText);

        var close = UiHelpers.Button("✕", "IconButton", (_, _) => Close());
        UiHelpers.A11y(close, Lang.T("Zavřít"));
        Grid.SetColumn(close, 3);
        headerGrid.Children.Add(close);
        header.Child = headerGrid;
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        _scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _content
        };
        root.Children.Add(_scroll);
        Content = root;

        Bus.Event += OnBus;
        Bus.SetPairScreenOpen(true);
        Activated += (_, _) => Bus.SetAppVisible(true);
        Loaded += (_, _) =>
        {
            Bus.SetAppVisible(true);
            AskPendingRequests();
        };
        Closed += (_, _) => OnWindowClosed();
        _tick.Tick += (_, _) => OnTick();

        Engine.Pairing? existing = null;
        if (initialPairing != null)
            existing = initialPairing;
        else if (!string.IsNullOrWhiteSpace(peerId))
            existing = _engine.GetPairing(peerId);
        if (existing != null)
            ShowPairing(existing);
        else
            ShowMode(ModeSearch);
        _tick.Start();
    }

    private void OnWindowClosed()
    {
        if (_closed) return;
        _closed = true;
        _tick.Stop();
        Bus.Event -= OnBus;
        if (_pairing != null && _pairing.Active())
            _engine.CancelPairing(_pairing);
        Bus.SetPairScreenOpen(false);
        bool mainVisible = _owner.IsVisible && _owner.WindowState != WindowState.Minimized && _owner.IsActive;
        Bus.SetAppVisible(mainVisible);
    }

    // ------------------------------------------------------------------ navigace

    private void GoBack()
    {
        if (_mode == ModeSearch)
        {
            Close();
        }
        else if (_mode == ModePair)
        {
            if (_pairing != null && _pairing.Active())
                _engine.CancelPairing(_pairing);
            _pairing = null;
            ShowMode(ModeSearch);
        }
        else if (_mode == ModeSave)
        {
            Close();
        }
        else
        {
            ShowMode(ModeSearch);
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            GoBack();
            e.Handled = true;
            return;
        }
        base.OnKeyDown(e);
    }

    /// <summary>Otevře rovnou „Můj QR“ (Nastavení → Moje identita → Zobrazit QR).</summary>
    public void ShowMyQr() => ShowMode(ModeQr);

    private void ShowMode(int next)
    {
        _mode = next;
        _codeInput = null;
        _pairStatus = null;
        _peerStatus = null;
        _pairButton = null;
        _nearbyBox = null;
        _content.Children.Clear();
        _scroll.ScrollToTop();
        _backButton.Visibility = Visibility.Visible;

        switch (next)
        {
            case ModePair:
                _titleText.Text = Lang.T("Párování");
                BuildPair();
                break;
            case ModeSave:
                _titleText.Text = Lang.T("Párování");
                BuildSave();
                break;
            case ModeQr:
                _titleText.Text = "QR";
                BuildQr();
                break;
            default:
                _titleText.Text = Lang.T("Přidat zařízení");
                BuildSearch();
                break;
        }
    }

    // ------------------------------------------------------------------ hledání

    private void BuildSearch()
    {
        var top = new StackPanel();

        var search = UiHelpers.Button(Lang.T("Hledat zařízení"), "PrimaryButton", (_, _) =>
        {
            _engine.SearchNow();
            _owner.ShowToast(Lang.T("Hledám…"));
            FillNearby();
        });
        search.HorizontalAlignment = HorizontalAlignment.Stretch;
        top.Children.Add(search);

        var chips = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 12, 0, 0)
        };
        string[] labels = { "LAN + BT", "LAN", "BT" };
        for (int i = 0; i < labels.Length; i++)
        {
            int index = i;
            bool selected = _filter == i;
            var chip = new Button
            {
                Content = new TextBlock
                {
                    Text = labels[i],
                    FontSize = 14,
                    FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = selected ? Brushes.White : UiHelpers.Brush("TextBrush"),
                    TextWrapping = TextWrapping.NoWrap
                },
                Style = (Style)FindResource("BaseButton"),
                Background = selected ? UiHelpers.Brush("AccentBrush") : UiHelpers.Brush("InputBgBrush"),
                Padding = new Thickness(14, 6, 14, 6),
                MinHeight = 34,
                Margin = new Thickness(0, 0, 6, 0)
            };
            chip.Click += (_, _) =>
            {
                _filter = index;
                ShowMode(ModeSearch);
            };
            chips.Children.Add(chip);
        }
        top.Children.Add(chips);

        var row = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var ip = UiHelpers.Button(Lang.T("Zadat IP"), "SecondaryButton", (_, _) => AskIp());
        ip.Margin = new Thickness(0, 0, 4, 0);
        var qr = UiHelpers.Button("QR", "SecondaryButton", (_, _) => ShowMode(ModeQr));
        qr.Margin = new Thickness(4, 0, 0, 0);
        Grid.SetColumn(ip, 0);
        Grid.SetColumn(qr, 1);
        row.Children.Add(ip);
        row.Children.Add(qr);
        top.Children.Add(row);

        _content.Children.Add(UiHelpers.Card(top));

        var section = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(2, 6, 0, 8)
        };
        section.Children.Add(new TextBlock
        {
            Text = Lang.T("Zařízení v okolí"),
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiHelpers.Brush("Text2Brush")
        });
        section.Children.Add(UiHelpers.InfoIcon(Lang.T("Otevřete Přidat zařízení i na druhém zařízení.")));
        _content.Children.Add(section);

        _nearbyBox = new StackPanel();
        _content.Children.Add(UiHelpers.Card(_nearbyBox, new Thickness(14, 10, 14, 10)));
        FillNearby();
    }

    private string NearbyRevision()
    {
        var sb = new System.Text.StringBuilder();
        string self = IdentityStore.Get(_prefs).Id;
        foreach (SeenPeer p in _engine.SeenPeers())
        {
            if (p.Id == self) continue;
            sb.Append(p.Id).Append(':').Append(p.Name).Append(':')
                .Append(p.Host).Append(':').Append(p.BtMac).Append(':')
                .Append(p.Port).Append(':').Append(p.LastSeen).Append(';');
        }
        sb.Append(_filter);
        return sb.ToString();
    }

    private void FillNearby()
    {
        if (_nearbyBox is null) return;
        _lastNearbyRevision = NearbyRevision();
        _nearbyBox.Children.Clear();

        string self = IdentityStore.Get(_prefs).Id;
        var peers = new List<SeenPeer>();
        foreach (SeenPeer p in _engine.SeenPeers())
        {
            if (string.IsNullOrEmpty(p.Id) || p.Id == self) continue;
            DataContact? ct = _db.GetContact(p.Id);
            if (ct != null && ct.Accepted()) continue;
            bool lan = p.Host != null;
            bool bt = p.BtMac != null;
            if (_filter == FilterLan && !lan) continue;
            if (_filter == FilterBt && !bt) continue;
            peers.Add(p);
        }

        // Stejné zařízení pod starší identitou (přeinstalace, stará aplikace) se stejnou
        // adresou nebo BLE MAC: ukázat jen naposledy viděné (viz Android fillNearby).
        peers.Sort((a, b) => b.LastSeen.CompareTo(a.LastSeen));
        var used = new HashSet<string>();
        var unique = new List<SeenPeer>();
        foreach (SeenPeer p in peers)
        {
            string? h = string.IsNullOrEmpty(p.Host) ? null : "h:" + p.Host;
            string? m = string.IsNullOrEmpty(p.BtMac) ? null : "m:" + p.BtMac.ToUpperInvariant();
            if ((h != null && used.Contains(h)) || (m != null && used.Contains(m)))
                continue;
            if (h != null) used.Add(h);
            if (m != null) used.Add(m);
            unique.Add(p);
        }
        peers = unique;

        if (peers.Count == 0)
        {
            var empty = UiHelpers.Hint(Lang.T("Otevřete Přidat zařízení i na druhém zařízení."));
            empty.Margin = new Thickness(0, 4, 0, 4);
            _nearbyBox.Children.Add(empty);
            return;
        }

        foreach (SeenPeer p in peers)
        {
            string name = string.IsNullOrWhiteSpace(p.Name) ? NetInfo.ShortId(p.Id) : p.Name;
            var grid = new Grid { Margin = new Thickness(0, 4, 0, 4), Cursor = Cursors.Hand };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var av = UiHelpers.Avatar(name, 44);
            av.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(av, 0);
            grid.Children.Add(av);

            var col = new StackPanel { Margin = new Thickness(12, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            col.Children.Add(new TextBlock
            {
                Text = name,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap
            });
            var pills = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
            if (p.Host != null)
                pills.Children.Add(UiHelpers.Pill(NetInfo.IsTailscaleIp(p.Host) ? "Tailscale" : "LAN", true));
            if (p.BtMac != null)
                pills.Children.Add(UiHelpers.Pill("BT", true));
            col.Children.Add(pills);
            Grid.SetColumn(col, 1);
            grid.Children.Add(col);

            var go = new TextBlock
            {
                Text = "›",
                FontSize = 26,
                Foreground = UiHelpers.Brush("Text2Brush"),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(go, 2);
            grid.Children.Add(go);

            var row = new Border
            {
                Background = Brushes.Transparent,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(4, 4, 6, 4),
                Child = grid
            };
            row.MouseLeftButtonUp += (_, _) =>
            {
                Engine.Pairing p2 = _engine.StartPairing(p);
                ShowPairing(p2);
            };
            _nearbyBox.Children.Add(row);
        }
    }

    private void AskIp()
    {
        string? text = Dialogs.Prompt(this, Lang.T("Zadat IP"),
            Lang.T("např. 192.168.1.20 nebo 100.101.102.103"), "");
        if (text is null) return;
        text = text.Trim();
        if (text.Length == 0) return;
        if (NetInfo.ParseHostPort(text, NetInfo.DefaultPort) == null)
        {
            _owner.ShowToast(Lang.T("Zadejte platnou adresu, např. 192.168.1.20:47821 nebo telefon.tailnet.ts.net"));
            return;
        }
        Engine.Pairing? p = _engine.StartPairingHost(text);
        if (p != null) ShowPairing(p);
    }

    // ------------------------------------------------------------------ párování

    private void ShowPairing(Engine.Pairing? p)
    {
        if (p == null)
        {
            _owner.ShowToast(Lang.T("Zařízení se nepodařilo spojit."));
            return;
        }
        _pairing = p;
        _lastPairState = -1;
        _lastPairWrong = -1;
        _lastPairConfirmed = false;
        _lastPairCodeOk = false;
        _lastPairLocalConfirmed = false;
        ShowMode(ModePair);
    }

    private void RefreshPairIfChanged()
    {
        Engine.Pairing? p = _pairing;
        if (p == null) return;
        if (p.State == _lastPairState)
        {
            UpdatePairStatus();
            return;
        }
        if (p.State == Engine.Pairing.Done)
        {
            _lastPairState = p.State;
            _owner.ShowToast(Lang.T("Zařízení přidáno"));
            string? pid = p.PeerId;
            if (pid == null || _engine.KnownAddresses(pid).Count == 0)
            {
                OpenDevice(pid);
                return;
            }
            _savePeerId = pid;
            ShowMode(ModeSave);
            return;
        }
        ShowMode(ModePair);
    }

    private void UpdatePairStatus()
    {
        Engine.Pairing? p = _pairing;
        if (p == null || _pairStatus is null) return;

        if (p.CodeOk || p.LocalConfirmed)
        {
            // Jako Android updatePairStatus: po potvrzení u sebe čekáme na druhé zařízení.
            _pairStatus.Text = p.LocalConfirmed ? Lang.T("✓ Potvrzeno – čeká se na druhé zařízení") : Lang.T("✓ Kód sedí – dokončuji…");
            _pairStatus.Foreground = UiHelpers.Brush("GreenDarkBrush");
        }
        else if (p.Wrong > 0)
        {
            _pairStatus.Text = Lang.T("Kód nesedí. Zbývá pokusů: {0}", Math.Max(0, 3 - p.Wrong));
            _pairStatus.Foreground = UiHelpers.Brush("DangerBrush");
        }
        else
        {
            _pairStatus.Text = "";
        }
        _pairStatus.Visibility = string.IsNullOrEmpty(_pairStatus.Text)
            ? Visibility.Collapsed : Visibility.Visible;

        if (_pairButton != null)
        {
            bool enabled = p.CodeOk && !p.LocalConfirmed;
            _pairButton.IsEnabled = enabled;
            _pairButton.Opacity = enabled ? 1 : 0.45;
        }
        if (_codeInput != null && (p.CodeOk || p.LocalConfirmed))
        {
            _codeInput.IsEnabled = false;
            _codeInput.Background = UiHelpers.Brush("InputBgBrush");
        }
        if (_peerStatus != null)
            _peerStatus.Visibility = p.PeerConfirmed ? Visibility.Visible : Visibility.Collapsed;

        _lastPairState = p.State;
        _lastPairWrong = p.Wrong;
        _lastPairConfirmed = p.PeerConfirmed;
        _lastPairCodeOk = p.CodeOk;
        _lastPairLocalConfirmed = p.LocalConfirmed;
    }

    private void BuildPair()
    {
        Engine.Pairing? p = _pairing;
        if (p == null)
        {
            ShowMode(ModeSearch);
            return;
        }
        _lastPairState = p.State;
        _lastPairWrong = p.Wrong;
        _lastPairConfirmed = p.PeerConfirmed;
        _lastPairCodeOk = p.CodeOk;
        _lastPairLocalConfirmed = p.LocalConfirmed;

        string name = string.IsNullOrWhiteSpace(p.Name)
            ? NetInfo.ShortId(p.PeerId ?? "") : p.Name!;

        var card = new StackPanel { HorizontalAlignment = HorizontalAlignment.Stretch };
        var avatar = UiHelpers.Avatar(name, 64);
        avatar.HorizontalAlignment = HorizontalAlignment.Center;
        card.Children.Add(avatar);
        card.Children.Add(new TextBlock
        {
            Text = name,
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 8, 0, 0)
        });

        if (p.State == Engine.Pairing.Failed)
        {
            card.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(p.Error) ? Lang.T("Párování se nepovedlo.") : p.Error,
                Foreground = UiHelpers.Brush("DangerBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 14, 0, 0)
            });
            var again = UiHelpers.Button(Lang.T("Zkusit znovu"), "PrimaryButton", (_, _) =>
            {
                _pairing = null;
                ShowMode(ModeSearch);
            });
            again.HorizontalAlignment = HorizontalAlignment.Stretch;
            again.Margin = new Thickness(0, 16, 0, 0);
            card.Children.Add(again);
            _content.Children.Add(UiHelpers.Card(card));
            return;
        }

        if (p.State != Engine.Pairing.Codes)
        {
            card.Children.Add(new TextBlock
            {
                Text = Lang.T("Spojuji…"),
                Foreground = UiHelpers.Brush("Text2Brush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 14, 0, 0)
            });
            var progress = new ProgressBar
            {
                IsIndeterminate = true,
                Width = 44,
                Height = 8,
                Margin = new Thickness(0, 14, 0, 0),
                Foreground = UiHelpers.Brush("AccentBrush"),
                Background = UiHelpers.Brush("InputBgBrush"),
                BorderThickness = new Thickness(0)
            };
            card.Children.Add(progress);
            _content.Children.Add(UiHelpers.Card(card));
            return;
        }

        if (!p.Initiator)
        {
            if (!p.LocalConfirmed)
            {
                card.Children.Add(new TextBlock
                {
                    Text = Lang.T("{0} chce spárovat toto zařízení.", name),
                    FontSize = 16,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 16, 0, 0)
                });
                var accept = UiHelpers.Button(Lang.T("Přijmout"), "PrimaryButton", (_, _) =>
                {
                    _engine.ConfirmPairing(_pairing);
                    ShowMode(ModePair);
                });
                accept.HorizontalAlignment = HorizontalAlignment.Stretch;
                accept.Margin = new Thickness(0, 16, 0, 0);
                card.Children.Add(accept);
                var reject = UiHelpers.Button(Lang.T("Odmítnout"), "TextButton", (_, _) =>
                {
                    if (_pairing != null && _pairing.Active())
                        _engine.CancelPairing(_pairing);
                    _pairing = null;
                    ShowMode(ModeSearch);
                });
                reject.HorizontalAlignment = HorizontalAlignment.Stretch;
                reject.Margin = new Thickness(0, 8, 0, 0);
                card.Children.Add(reject);
                _content.Children.Add(UiHelpers.Card(card));
                return;
            }

            card.Children.Add(new TextBlock
            {
                Text = Lang.T("Opište tento kód na zařízení {0}", name),
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 16, 0, 0)
            });
            card.Children.Add(new TextBlock
            {
                Text = GroupCode(p.MyCode),
                FontSize = 40,
                FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 4, 0, 0)
            });
            card.Children.Add(new TextBlock
            {
                Text = Lang.T("Po opsání kódu se párování dokončí samo."),
                FontSize = 14,
                Foreground = UiHelpers.Brush("Text2Brush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 0)
            });
            _content.Children.Add(UiHelpers.Card(card));
            return;
        }

        // Iniciátor: žádný vlastní kód ani tlačítko Párovat, jen pole na kód z druhého zařízení.
        _content.Children.Add(UiHelpers.Card(card));

        var enter = new StackPanel();
        enter.Children.Add(new TextBlock
        {
            Text = Lang.T("Opište kód ze zařízení {0}", name),
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap
        });
        var how = UiHelpers.Hint(Lang.T("Na zařízení {0} klepněte na Přijmout – zobrazí se tam kód.", name));
        how.Margin = new Thickness(0, 4, 0, 0);
        enter.Children.Add(how);

        _codeInput = new TextBox
        {
            Style = (Style)FindResource("InputBox"),
            FontSize = 24,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            MaxLength = 6,
            Margin = new Thickness(0, 10, 0, 0),
            ToolTip = Lang.T("Šestimístný kód z druhého zařízení")
        };
        _codeInput.PreviewTextInput += (_, e) =>
        {
            foreach (char ch in e.Text)
            {
                if (ch < '0' || ch > '9')
                {
                    e.Handled = true;
                    return;
                }
            }
        };
        _codeInput.TextChanged += OnCodeChanged;
        enter.Children.Add(_codeInput);

        _pairStatus = new TextBlock
        {
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 8, 0, 0),
            Visibility = Visibility.Collapsed
        };
        enter.Children.Add(_pairStatus);
        _content.Children.Add(UiHelpers.Card(enter));

        UpdatePairStatus();
        _codeInput.Focus();
    }

    private void OnCodeChanged(object sender, TextChangedEventArgs e)
    {
        if (_updatingCode) return;
        Engine.Pairing? cur = _pairing;
        var box = sender as TextBox;
        if (cur == null || box == null || cur.CodeOk) return;
        if (box.Text.Length != 6) return;
        if (cur.State != Engine.Pairing.Codes) return;

        bool ok = _engine.CheckPairCode(cur, box.Text);
        if (ok)
        {
            _engine.ConfirmPairing(cur);
            if (box.IsEnabled)
                box.IsEnabled = false;
            box.Background = UiHelpers.Brush("InputBgBrush");
        }
        else if (cur.Active())
        {
            _updatingCode = true;
            try
            {
                box.Text = "";
            }
            finally
            {
                _updatingCode = false;
            }
        }
        UpdatePairStatus();
    }

    private static string GroupCode(string? code) => UiHelpers.GroupCode(code);

    // ------------------------------------------------------------------ uložení adres

    private void BuildSave()
    {
        Engine.Pairing? p = _pairing;
        string? pid = _savePeerId ?? p?.PeerId;
        if (string.IsNullOrWhiteSpace(pid))
        {
            Close();
            return;
        }

        var card = new StackPanel();
        card.Children.Add(new TextBlock
        {
            Text = Lang.T("Uložit adresy pro rychlejší spojení?"),
            FontSize = 18,
            FontWeight = FontWeights.SemiBold
        });
        var hint = new TextBlock
        {
            Text = Lang.T("Vyberte adresy, které se mají zkoušet přednostně."),
            FontSize = 13,
            Foreground = UiHelpers.Brush("Text2Brush"),
            Margin = new Thickness(0, 4, 0, 8)
        };
        hint.ToolTip = Lang.T("Domácí IP a Tailscale adresy se hodí uložit. Veřejné adresy se mohou měnit.");
        card.Children.Add(hint);

        DataContact? cur = _db.GetContact(pid);
        var boxes = new List<(string Address, CheckBox Box)>();
        foreach (string label in _engine.KnownAddresses(pid))
        {
            if (cur != null && cur.Saved.Contains(label)) continue;
            HostPort? hp = NetInfo.ParseHostPort(label, NetInfo.DefaultPort);
            if (hp == null) continue;
            var cb = new CheckBox
            {
                Content = label + (NetInfo.IsTailscaleIp(hp.Host) ? "  · Tailscale" : ""),
                IsChecked = NetInfo.IsPrivateIpv4(hp.Host) || NetInfo.IsTailscaleIp(hp.Host),
                Margin = new Thickness(0, 6, 0, 0)
            };
            boxes.Add((label, cb));
            card.Children.Add(cb);
        }

        if (boxes.Count == 0)
        {
            OpenDevice(pid);
            return;
        }
        _content.Children.Add(UiHelpers.Card(card));

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var skip = UiHelpers.Button(Lang.T("Přeskočit"), "SecondaryButton", (_, _) => OpenDevice(pid));
        skip.Margin = new Thickness(0, 0, 4, 0);
        var save = UiHelpers.Button(Lang.T("Uložit"), "PrimaryButton", (_, _) =>
        {
            DataContact? ct = _db.GetContact(pid);
            var saved = new List<string>(ct?.Saved ?? new List<string>());
            foreach (var (address, box) in boxes)
            {
                if (box.IsChecked == true && !saved.Contains(address))
                    saved.Add(address);
            }
            _engine.SetSavedAddresses(pid, saved);
            OpenDevice(pid);
        });
        save.Margin = new Thickness(4, 0, 0, 0);
        Grid.SetColumn(skip, 0);
        Grid.SetColumn(save, 1);
        row.Children.Add(skip);
        row.Children.Add(save);
        _content.Children.Add(row);
    }

    private void OpenDevice(string? peerId)
    {
        if (!string.IsNullOrWhiteSpace(peerId))
            ResultPeerId = peerId;
        Close();
    }

    // ------------------------------------------------------------------ QR

    private void BuildQr()
    {
        var mine = new StackPanel();
        mine.Children.Add(new TextBlock
        {
            Text = Lang.T("Můj QR"),
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        try
        {
            string code = _engine.CreateInvite();
            var image = GenerateQr(code, 260);
            if (image != null)
            {
                image.HorizontalAlignment = HorizontalAlignment.Center;
                image.Margin = new Thickness(0, 12, 0, 0);
                mine.Children.Add(image);
            }
            var buttons = new Grid { Margin = new Thickness(0, 12, 0, 0) };
            buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var share = UiHelpers.Button(Lang.T("Sdílet pozvánku"), "SecondaryButton", (_, _) =>
            {
                try
                {
                    Clipboard.SetText(code);
                    _owner.ShowToast(Lang.T("Zkopírováno do schránky"));
                }
                catch (Exception ex)
                {
                    _owner.ShowToast(Lang.T("Chyba: {0}", ex.Message));
                }
            });
            share.ToolTip = Lang.T("Zkopíruje pozvánku do schránky.");
            share.Margin = new Thickness(0, 0, 4, 0);
            var copy = UiHelpers.Button(Lang.T("Kopírovat"), "SecondaryButton", (_, _) =>
            {
                try
                {
                    Clipboard.SetText(code);
                    _owner.ShowToast(Lang.T("Zkopírováno do schránky"));
                }
                catch (Exception ex)
                {
                    _owner.ShowToast(Lang.T("Chyba: {0}", ex.Message));
                }
            });
            copy.Margin = new Thickness(4, 0, 0, 0);
            Grid.SetColumn(share, 0);
            Grid.SetColumn(copy, 1);
            buttons.Children.Add(share);
            buttons.Children.Add(copy);
            mine.Children.Add(buttons);
        }
        catch (Exception ex)
        {
            mine.Children.Add(new TextBlock
            {
                Text = Lang.T("Chyba: {0}", ex.Message),
                FontSize = 14,
                Foreground = UiHelpers.Brush("DangerBrush"),
                Margin = new Thickness(0, 8, 0, 0)
            });
        }
        _content.Children.Add(UiHelpers.Card(mine));

        var other = new StackPanel();
        other.Children.Add(new TextBlock
        {
            Text = Lang.T("Přidat druhé zařízení"),
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 8)
        });

        var paste = UiHelpers.Button(Lang.T("Vložit kód"), "PrimaryButton", (_, _) =>
        {
            string clipboard = "";
            try { clipboard = Clipboard.GetText() ?? ""; } catch { }
            string? text = Dialogs.Prompt(this, Lang.T("Vložit kód"), "notesotutom://i/…", clipboard);
            if (text != null) AddCode(text);
        });
        paste.HorizontalAlignment = HorizontalAlignment.Stretch;
        other.Children.Add(paste);

        var fromImage = UiHelpers.Button(Lang.T("Vybrat QR ze souboru"), "SecondaryButton", (_, _) =>
        {
            // Jako Android „Vybrat QR ze souboru“ (ZXing).
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = Lang.T("Vybrat QR ze souboru"),
                Filter = Lang.T("Obrázky|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|Všechny soubory (*.*)|*.*")
            };
            if (dlg.ShowDialog(this) != true) return;
            string? code = DecodeQrFromFile(dlg.FileName);
            if (code == null)
                Dialogs.Info(this, Lang.T("Vybrat QR ze souboru"), Lang.T("Na obrázku se nepodařilo najít QR kód."));
            else
                AddCode(code);
        });
        fromImage.HorizontalAlignment = HorizontalAlignment.Stretch;
        fromImage.Margin = new Thickness(0, 8, 0, 0);
        other.Children.Add(fromImage);
        _content.Children.Add(UiHelpers.Card(other));

        var hint = UiHelpers.Hint(Lang.T("Nechte druhé zařízení naskenovat váš QR, nebo vložte jeho kód."));
        hint.Margin = new Thickness(4, 0, 4, 0);
        _content.Children.Add(hint);
    }

    /// <summary>Přečte QR kód z obrázku (ZXing, jako Android AddContactActivity); null = nenalezen.</summary>
    internal static string? DecodeQrFromFile(string path)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(path);
            bmp.EndInit();
            var src = new FormatConvertedBitmap(bmp, System.Windows.Media.PixelFormats.Bgra32, null, 0);
            int w = src.PixelWidth, h = src.PixelHeight, stride = w * 4;
            byte[] px = new byte[stride * h];
            src.CopyPixels(px, stride, 0);
            var reader = new ZXing.BarcodeReaderGeneric
            {
                AutoRotate = true,
                Options = new ZXing.Common.DecodingOptions
                {
                    TryHarder = true,
                    TryInverted = true,
                    PossibleFormats = new[] { ZXing.BarcodeFormat.QR_CODE }
                }
            };
            ZXing.Result? r = reader.Decode(new ZXing.RGBLuminanceSource(px, w, h, ZXing.RGBLuminanceSource.BitmapFormat.BGRA32));
            return string.IsNullOrWhiteSpace(r?.Text) ? null : r!.Text;
        }
        catch (Exception ex)
        {
            LogStore.Warn("AddDevice", "QR z obrázku", ex);
            return null;
        }
    }

    private static Image? GenerateQr(string text, int size)
    {
        try
        {
            using var gen = new QRCodeGenerator();
            using QRCodeData data = gen.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
            int modules = Math.Max(1, data.ModuleMatrix.Count);
            int ppm = Math.Max(1, size / modules);
            var png = new PngByteQRCode(data);
            byte[] bytes = png.GetGraphic(ppm, new byte[] { 0, 0, 0 }, new byte[] { 255, 255, 255 });
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = new MemoryStream(bytes);
            bmp.EndInit();
            bmp.Freeze();
            double pixels = modules * ppm;
            var image = new Image
            {
                Source = bmp,
                Width = pixels,
                Height = pixels,
                Stretch = Stretch.Fill,
                SnapsToDevicePixels = true
            };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
            return image;
        }
        catch
        {
            return null;
        }
    }

    private void AddCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return;
        string trimmed = code.Trim();
        Invite inv;
        try
        {
            inv = Invite.Parse(trimmed);
        }
        catch
        {
            _owner.ShowToast(Lang.T("Neplatná pozvánka."));
            return;
        }
        if (inv.IsResponse())
        {
            SubmitInvite(trimmed);
            return;
        }
        string name = string.IsNullOrWhiteSpace(inv.Name) ? NetInfo.ShortId(inv.PeerId) : inv.Name;
        string? check = Engine.QrCheckCode(inv.Pub, IdentityStore.Get(_prefs).Pub);
        string message = check == null
            ? Lang.T("Druhé zařízení přidání jen potvrdí.")
            : Lang.T("Kontrolní kód: {0}\nStejný kód se ukáže na zařízení {1}, kde přidání potvrdíte.", GroupCode(check), name);
        if (Dialogs.Confirm(this, Lang.T("Přidat {0}?", name), message, Lang.T("Přidat"), Lang.T("Odmítnout")))
        {
            SubmitInvite(trimmed);
        }
    }

    private void SubmitInvite(string code)
    {
        try
        {
            Invite inv = _engine.AddContactFromInvite(code.Trim());
            if (!inv.IsResponse())
                _owner.ShowToast(Lang.T("Odesláno – potvrďte na druhém zařízení"));
            Close();
        }
        catch (ArgumentException ex)
        {
            string m = ex.Message;
            string msg = m == "self" ? Lang.T("Nemůžete přidat sami sebe.")
                : m == "invite-token" ? Lang.T("Tento QR už není platný. Nechte si zobrazit novou pozvánku.")
                : Lang.T("Neplatná pozvánka.");
            _owner.ShowToast(msg);
        }
        catch
        {
            _owner.ShowToast(Lang.T("Neplatná pozvánka."));
        }
    }

    private void AskPendingRequests()
    {
        if (_closed) return;
        foreach (PendingRequest r in _db.GetPendingRequests())
        {
            if (_askedRequests.Contains(r.PeerId)) continue;
            _askedRequests.Add(r.PeerId);
            string name = string.IsNullOrWhiteSpace(r.Name) ? NetInfo.ShortId(r.PeerId) : r.Name!;
            string? check = Engine.QrCheckCode(IdentityStore.Get(_prefs).Pub, r.Pub);
            string message = check == null
                ? Lang.T("Druhé zařízení přidání jen potvrdí.")
                : Lang.T("Kontrolní kód: {0}\nMusí souhlasit s kódem na zařízení {1}.", GroupCode(check), name);
            if (Dialogs.Confirm(this, Lang.T("Přidat {0}?", name), message, Lang.T("Přidat"), Lang.T("Odmítnout")))
            {
                _engine.AcceptRequest(r.PeerId);
                ResultPeerId = r.PeerId;
                Close();
                return;
            }
            _engine.DeclineRequest(r.PeerId);
        }
    }

    // ------------------------------------------------------------------ Bus a timer

    private void OnBus(string kind, object? data)
    {
        if (_closed) return;
        switch (kind)
        {
            case Bus.REFRESH:
            case Bus.CONNECTION:
                if (_mode == ModeSearch) FillNearby();
                break;
            case Bus.PAIR:
                if (_mode == ModePair && ReferenceEquals(data, _pairing))
                {
                    RefreshPairIfChanged();
                }
                else if (data is Engine.Pairing p)
                {
                    if (!p.Initiator && p.Active() && (_mode == ModeSearch || _mode == ModeQr))
                        ShowPairing(p);
                }
                break;
            case Bus.REQUEST:
                AskPendingRequests();
                break;
            case Bus.TOAST:
                if (data is string toast)
                    _owner.ShowToast(toast);
                break;
        }
    }

    private void OnTick()
    {
        if (_closed) return;
        if (_mode == ModeSearch && _nearbyBox != null)
        {
            string rev = NearbyRevision();
            if (rev != _lastNearbyRevision)
                FillNearby();
        }
    }
}
