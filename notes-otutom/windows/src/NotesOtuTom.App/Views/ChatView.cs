using System.Diagnostics;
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
using NotesOtuTom.App.Views.Chat;
using NotesOtuTom.App.Views.Notes;
using Microsoft.Win32;
using DataContact = NotesOtuTom.Core.Data.Contact;
using DataGroup = NotesOtuTom.Core.Data.Group;
using DataMessage = NotesOtuTom.Core.Data.Message;
using Member = NotesOtuTom.Core.Data.Member;

namespace NotesOtuTom.App.Views;

public sealed class ChatView : UserControl
{
    private readonly MainWindow _owner;
    private readonly Engine _engine;
    private readonly Prefs _prefs;
    private readonly Db _db;
    private readonly bool _group;
    private readonly string _convId;
    private string? _contactName;
    private DataContact? _contact;
    private DataGroup? _groupObj;
    private string _selfId = "";

    private readonly TextBlock _titleText = new Emoji.Wpf.TextBlock { FontSize = 19, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
    private readonly TextBlock _subtitleText = new() { FontSize = 13, Foreground = UiHelpers.Brush("Text2Brush"), TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
    private readonly Border _avatarHost = new() { Width = 40, Height = 40, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 10, 0) };
    private readonly Border _replyBar;
    private readonly TextBlock _replyLabel = new() { FontSize = 13, Foreground = UiHelpers.Brush("AccentDarkBrush"), TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _inviteBar;
    private readonly TextBlock _inviteLabel = new() { FontSize = 13, Foreground = UiHelpers.Brush("AccentDarkBrush"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly ScrollViewer _scroll;
    private readonly StackPanel _messagesPanel = new() { Margin = new Thickness(14, 8, 14, 10) };
    private readonly Border _removedBar;
    private readonly Border _attachBar;
    private readonly TextBlock _attachLabel = new() { FontSize = 13, Foreground = UiHelpers.Brush("TextBrush"), TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _composer;
    private readonly TextBox _input;
    private readonly TextBlock _placeholder = new() { Text = "", FontSize = 16, Foreground = UiHelpers.Brush("Text2Brush"), IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0), Visibility = Visibility.Collapsed };
    private readonly Button _sendButton;
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };

    private PreparedAttachment? _pendingAttachment;
    private string? _replyTo;
    private string _lastRevision = "";
    private bool _atBottom = true;
    /// <summary>Chat drží u nejnovější zprávy, dokud uživatel neodroluje nahoru nebo neskočí na jinou zprávu.</summary>
    private bool _stick = true;
    // Okno zpráv jako Android (ChatActivity): stránky po PAGE, nejvýš MAX_WINDOW.
    private const int Page = 150;
    private const int MaxWindow = 1200;
    private readonly List<DataMessage> _window = new();
    private bool _atNewest = true;
    private bool _hasOlder;
    private bool _paging;
    private string? _anchorId;
    private string? _scrollTo;
    private Button? _jumpNewest;
    private bool _disposed;
    private readonly Dictionary<string, FrameworkElement> _elementsById = new();
    // Výběr více zpráv (jako Android): lišta ✕ · Vybráno: N · 🗑 místo psaní.
    private bool _selecting;
    private readonly Dictionary<string, DataMessage> _selected = new();
    private readonly Border _selectBar;
    private readonly TextBlock _selectLabel = new() { FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };

    public string ConvKey { get; }
    public event Action? BackRequested;

    public ChatView(MainWindow owner, Engine engine, Prefs prefs, Db db, bool group, string convId)
    {
        _owner = owner;
        _engine = engine;
        _prefs = prefs;
        _db = db;
        _group = group;
        _convId = convId;
        ConvKey = (group ? "g:" : "c:") + convId;
        _selfId = IdentityStore.Get(prefs).Id;

        if (group)
        {
            _groupObj = _db.GetGroup(convId);
        }
        else
        {
            _contact = _db.GetContact(convId);
            _contactName = _contact?.Name;
        }

        var root = new Grid { Background = UiHelpers.Brush("BgBrush") };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // ---------- hlavička
        var header = new Border
        {
            Background = UiHelpers.Brush("CardBrush"),
            BorderBrush = UiHelpers.Brush("DividerBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(10, 10, 12, 10)
        };
        var headerGrid = new Grid();
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var back = UiHelpers.Button("←", "IconButton", (_, _) => BackRequested?.Invoke());
        UiHelpers.A11y(back, Lang.T("Zpět"));
        back.FontSize = 20;
        var nav = new StackPanel { Orientation = Orientation.Horizontal, Children = { back, MainWindow.MenuIcon() } };
        Grid.SetColumn(nav, 0);
        headerGrid.Children.Add(nav);
        Grid.SetColumn(_avatarHost, 1);
        headerGrid.Children.Add(_avatarHost);

        var titleCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titleCol.Children.Add(_titleText);
        titleCol.Children.Add(_subtitleText);
        Grid.SetColumn(titleCol, 2);
        headerGrid.Children.Add(titleCol);

        // Lišta jako Android: 🏷 Štítky, 🔍 Hledat v chatu/skupině, ⋮ menu.
        var tagsBtn = MainWindow.HeaderIcon("\uE8EC", Lang.T("Štítky"), () => _owner.OpenTags(_group, _convId));
        var searchBtn = MainWindow.HeaderIcon("\uE721", _group ? Lang.T("Hledat ve skupině") : Lang.T("Hledat v chatu"),
            () => _owner.OpenSearch(_group, _convId));
        Button menuBtn = null!;
        menuBtn = MainWindow.HeaderIcon("\uE712", Lang.T("Další možnosti"), () => { });
        menuBtn.ContextMenu = BuildChatMenu();
        menuBtn.Click += (_, _) =>
        {
            if (menuBtn.ContextMenu != null)
            {
                menuBtn.ContextMenu.PlacementTarget = menuBtn;
                menuBtn.ContextMenu.IsOpen = true;
            }
        };

        var menuHolder = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        menuHolder.Children.Add(tagsBtn);
        menuHolder.Children.Add(searchBtn);
        menuHolder.Children.Add(menuBtn);
        Grid.SetColumn(menuHolder, 3);
        headerGrid.Children.Add(menuHolder);
        header.Child = headerGrid;
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        // ---------- odpověď
        // Jako Android: ikona ↩, klik na text posune chat na zprávu, na kterou se odpovídá.
        var replyGrid = new Grid();
        replyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        replyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        replyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var replyIcon = new TextBlock
        {
            Text = "\uE97A",
            FontFamily = UiHelpers.IconFont,
            FontSize = 16,
            Foreground = UiHelpers.Brush("SentDarkBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0)
        };
        replyGrid.Children.Add(replyIcon);
        _replyLabel.Margin = new Thickness(8, 7, 6, 7);
        _replyLabel.Cursor = Cursors.Hand;
        _replyLabel.ToolTip = Lang.T("Přejít na zprávu");
        _replyLabel.MouseLeftButtonUp += (_, _) => { if (_replyTo != null) ScrollToMessage(_replyTo); };
        Grid.SetColumn(_replyLabel, 1);
        replyGrid.Children.Add(_replyLabel);
        var cancelReply = UiHelpers.Button("✕", "IconButton", (_, _) => CancelReply());
        UiHelpers.A11y(cancelReply, Lang.T("Zrušit odpověď"));
        Grid.SetColumn(cancelReply, 2);
        replyGrid.Children.Add(cancelReply);
        _replyBar = new Border
        {
            Background = UiHelpers.Brush("ReplyBgBrush"),
            Child = replyGrid,
            Visibility = Visibility.Collapsed
        };
        Grid.SetRow(_replyBar, 1);
        root.Children.Add(_replyBar);

        // ---------- pozvánky odeslané
        _inviteLabel.Margin = new Thickness(14, 7, 12, 7);
        _inviteLabel.ToolTip = Lang.T("Odeslané pozvánky vidíte tady i v seznamu skupin. Po připojení člena se pozvánka sama doručí.");
        _inviteBar = new Border
        {
            Background = UiHelpers.Brush("GreenLightBrush"),
            Child = _inviteLabel,
            Visibility = Visibility.Collapsed,
            Cursor = Cursors.Hand
        };
        _inviteBar.MouseLeftButtonUp += (_, _) => ShowMembersInfo();
        Grid.SetRow(_inviteBar, 2);
        root.Children.Add(_inviteBar);

        // ---------- zprávy
        _scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _messagesPanel,
            Background = UiHelpers.Brush("BgBrush")
        };
        _scroll.ScrollChanged += (_, e) =>
        {
            _atBottom = _scroll.VerticalOffset >= _scroll.ScrollableHeight - 30;
            bool resized = e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0;
            if (!resized && e.VerticalChange != 0) _stick = _atBottom && _atNewest;
            else if (resized && _stick && !_paging) _scroll.ScrollToEnd();
            if (_paging || e.VerticalChange == 0 && e.ExtentHeightChange != 0) { UpdateJumpButton(); return; }
            if (_scroll.ScrollableHeight > 0 && _scroll.VerticalOffset < 60 && _hasOlder)
                Dispatcher.BeginInvoke(new Action(LoadOlder), DispatcherPriority.Background);
            else if (_atBottom && !_atNewest)
                Dispatcher.BeginInvoke(new Action(LoadNewer), DispatcherPriority.Background);
            UpdateJumpButton();
        };
        // Tlačítko ↓ „Na nejnovější“ (Android jumpNewest).
        _jumpNewest = new Button
        {
            Content = new TextBlock { Text = "\uE74B", FontFamily = UiHelpers.IconFont, FontSize = 18, Foreground = Brushes.White },
            ToolTip = Lang.T("Na nejnovější"),
            Width = 44,
            Height = 44,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 14, 14),
            Visibility = Visibility.Collapsed,
            Style = (Style)Application.Current.FindResource("FabButton")
        };
        System.Windows.Automation.AutomationProperties.SetName(_jumpNewest, Lang.T("Na nejnovější"));
        _jumpNewest.Click += (_, _) => JumpToNewest();
        var scrollHost = new Grid();
        scrollHost.Children.Add(_scroll);
        scrollHost.Children.Add(_jumpNewest);
        Grid.SetRow(scrollHost, 3);
        root.Children.Add(scrollHost);

        // ---------- odebrané zařízení
        var removedGrid = new Grid();
        removedGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        removedGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var removedText = new TextBlock
        {
            Text = Lang.T("Druhé zařízení vás odebralo. Spojení nefunguje – je potřeba znovu spárovat."),
            Foreground = UiHelpers.Brush("DangerBrush"),
            FontWeight = FontWeights.SemiBold,
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0)
        };
        removedGrid.Children.Add(removedText);
        var rePair = UiHelpers.Button(Lang.T("Spárovat znovu"), "DangerButton", (_, _) =>
        {
            App.Current.MainWin?.OpenAddDeviceWindow();
        });
        rePair.FontSize = 14;
        rePair.Padding = new Thickness(12, 7, 12, 7);
        rePair.MinHeight = 34;
        Grid.SetColumn(rePair, 1);
        removedGrid.Children.Add(rePair);
        _removedBar = new Border
        {
            Background = UiHelpers.Brush("DangerLightBrush"),
            BorderBrush = UiHelpers.Brush("DangerBrush"),
            BorderThickness = new Thickness(0, 1, 0, 1),
            Padding = new Thickness(14, 9, 14, 9),
            Child = removedGrid,
            Visibility = Visibility.Collapsed
        };
        Grid.SetRow(_removedBar, 4);
        root.Children.Add(_removedBar);

        // ---------- příloha před odesláním
        var attachGrid = new Grid();
        attachGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        attachGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        attachGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        attachGrid.Children.Add(new TextBlock { Text = "📎", FontSize = 18, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 8, 0) });
        Grid.SetColumn(_attachLabel, 1);
        attachGrid.Children.Add(_attachLabel);
        var cancelAttach = UiHelpers.Button("✕", "IconButton", (_, _) => ClearAttachment());
        UiHelpers.A11y(cancelAttach, Lang.T("Zrušit"));
        Grid.SetColumn(cancelAttach, 2);
        attachGrid.Children.Add(cancelAttach);
        _attachBar = new Border
        {
            Background = UiHelpers.Brush("InputBgBrush"),
            Child = attachGrid,
            Visibility = Visibility.Collapsed
        };
        Grid.SetRow(_attachBar, 5);
        root.Children.Add(_attachBar);

        // ---------- psaní
        var composerGrid = new Grid();
        composerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        composerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        composerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var attachBtn = UiHelpers.Button("📎", "IconButton");
        // Jako Android pickAttachment: nabídka Fotografie / Soubor.
        var attachMenu = new ContextMenu();
        var attachImage = new MenuItem { Header = Lang.T("Fotografie") };
        attachImage.Click += (_, _) => PickAttachment(true);
        var attachFile = new MenuItem { Header = Lang.T("Soubor") };
        attachFile.Click += (_, _) => PickAttachment(false);
        attachMenu.Items.Add(attachImage);
        attachMenu.Items.Add(attachFile);
        attachBtn.ContextMenu = attachMenu;
        attachBtn.Click += (_, _) =>
        {
            attachMenu.PlacementTarget = attachBtn;
            attachMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
            attachMenu.IsOpen = true;
        };
        UiHelpers.A11y(attachBtn, Lang.T("Přiložit soubor"));
        attachBtn.FontSize = 20;
        Grid.SetColumn(attachBtn, 0);
        composerGrid.Children.Add(attachBtn);

        var inputBox = new Grid { Margin = new Thickness(4, 0, 8, 0) };
        _input = new TextBox
        {
            Style = (Style)Application.Current.FindResource("InputBox"),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 120,
            MinHeight = 44,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalContentAlignment = VerticalAlignment.Center,
            ToolTip = _group ? Lang.T("Napsat příspěvek…") : Lang.T("Napište zprávu…")
        };
        _placeholder.Text = _group ? Lang.T("Napsat příspěvek…") : Lang.T("Napište zprávu…");
        _input.TextChanged += (_, _) => UpdatePlaceholder();
        _input.GotFocus += (_, _) => UpdatePlaceholder();
        _input.LostFocus += (_, _) => UpdatePlaceholder();
        _input.PreviewKeyDown += OnInputKeyDown;
        inputBox.Children.Add(_input);
        inputBox.Children.Add(_placeholder);
        Grid.SetColumn(inputBox, 1);
        composerGrid.Children.Add(inputBox);

        // Jako Android: kulaté zelené tlačítko s ikonou ➤.
        _sendButton = UiHelpers.Button("", "FabButton", (_, _) => Send());
        _sendButton.Content = new TextBlock
        {
            Text = "\uE724",
            FontFamily = UiHelpers.IconFont,
            FontSize = 18,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        _sendButton.Width = 44;
        _sendButton.Height = 44;
        _sendButton.Margin = new Thickness(6, 0, 0, 0);
        _sendButton.VerticalAlignment = VerticalAlignment.Bottom;
        UiHelpers.A11y(_sendButton, Lang.T("Odeslat"));
        _sendButton.ToolTip = Lang.T("Odeslat");
        Grid.SetColumn(_sendButton, 2);
        composerGrid.Children.Add(_sendButton);

        var selectGrid = new Grid();
        selectGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        selectGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        selectGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var selCancel = MainWindow.HeaderIcon("\uE711", Lang.T("Zrušit výběr"), ExitSelection);
        selectGrid.Children.Add(selCancel);
        Grid.SetColumn(_selectLabel, 1);
        selectGrid.Children.Add(_selectLabel);
        var selDelete = MainWindow.HeaderIcon("\uE74D", Lang.T("Smazat vybrané"), DeleteSelected);
        selDelete.Foreground = UiHelpers.Brush("DangerBrush");
        var selActions = new StackPanel { Orientation = Orientation.Horizontal };
        selActions.Children.Add(MainWindow.HeaderIcon("\uE8EC", Lang.T("Štítky vybraných"), () => EditTags(_selected.Values.ToList())));
        selActions.Children.Add(selDelete);
        Grid.SetColumn(selActions, 2);
        selectGrid.Children.Add(selActions);
        _selectBar = new Border
        {
            Background = UiHelpers.Brush("CardBrush"),
            BorderBrush = UiHelpers.Brush("DividerBrush"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(6, 6, 10, 6),
            Child = selectGrid,
            Visibility = Visibility.Collapsed
        };
        Grid.SetRow(_selectBar, 6);
        root.Children.Add(_selectBar);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && _selecting) { ExitSelection(); e.Handled = true; }
        };

        _composer = new Border
        {
            Background = UiHelpers.Brush("CardBrush"),
            BorderBrush = UiHelpers.Brush("DividerBrush"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(8, 8, 8, 8),
            Child = composerGrid
        };
        Grid.SetRow(_composer, 6);
        root.Children.Add(_composer);

        Content = root;
        UpdatePlaceholder();

        Bus.SetOpenConversation(ConvKey);
        _db.MarkConversationRead(_group, _convId);
        UpdateHeaderAndState();
        RefreshMessages(scrollBottom: true);
        UpdateInviteBar();
        if (!_group) _engine.EnsureConnected(_convId);

        _tick.Tick += (_, _) => Tick();
        _tick.Start();
    }

    public void Deactivate()
    {
        if (_disposed) return;
        _disposed = true;
        _tick.Stop();
        Bus.ClearOpenConversation(ConvKey);
        CleanupPendingAttachment();
    }

    private void CleanupPendingAttachment()
    {
        if (_pendingAttachment != null)
        {
            try { if (File.Exists(_pendingAttachment.FilePath)) File.Delete(_pendingAttachment.FilePath); } catch { }
            _pendingAttachment = null;
        }
    }

    private void UpdatePlaceholder()
    {
        _placeholder.Visibility = string.IsNullOrEmpty(_input.Text) && !_input.IsKeyboardFocused
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            e.Handled = true;
            Send();
        }
    }

    // ------------------------------------------------------------------ veřejné události z MainWindow (Bus)

    public void OnBusRefresh()
    {
        if (_disposed) return;
        RefreshContactState();
        UpdateHeaderAndState();
        RefreshMessages(false);
        UpdateInviteBar();
    }

    public void OnBusConnection()
    {
        if (_disposed) return;
        UpdateHeaderAndState();
    }

    public void OnBusMessage()
    {
        if (_disposed) return;
        _db.MarkConversationRead(_group, _convId);
        RefreshMessages(false);
        UpdateHeaderAndState();
    }

    public void OnBusTransfer(string? key)
    {
        if (_disposed) return;
        if (key == null || key == ConvKey)
            RefreshMessages(false);
    }

    public void Tick()
    {
        if (_disposed) return;
        RefreshContactState();
        UpdateHeaderAndState();
        string rev = _db.ConversationRevision(_group, _convId);
        if (rev != _lastRevision)
        {
            RefreshMessages(false);
            UpdateInviteBar();
        }
    }

    private void RefreshContactState()
    {
        if (_group)
        {
            _groupObj = _db.GetGroup(_convId);
        }
        else
        {
            _contact = _db.GetContact(_convId);
            _contactName = _contact?.Name;
        }
    }

    // ------------------------------------------------------------------ hlavička a stav

    private void UpdateHeaderAndState()
    {
        if (_group)
        {
            _groupObj ??= _db.GetGroup(_convId);
            string name = _groupObj?.Name ?? Lang.T("Skupina");
            _titleText.Text = name;
            _avatarHost.Child = UiHelpers.Avatar(name, 40);
            List<Member> members = _db.GetActiveMembers(_convId);
            int online = 0;
            foreach (Member m in members)
                if (_engine.IsOnline(m.PeerId)) online++;
            _subtitleText.Text = Lang.T("{0} z {1} online", online, members.Count);
        }
        else
        {
            _contact ??= _db.GetContact(_convId);
            string name = _contact?.Name ?? _contactName ?? NetInfo.ShortId(_convId);
            _titleText.Text = name;
            _avatarHost.Child = UiHelpers.Avatar(name, 40);
            bool removed = _contact?.Removed() == true;
            if (removed)
            {
                _subtitleText.Text = Lang.T("Odebráno");
                _removedBar.Visibility = Visibility.Visible;
                _composer.Visibility = Visibility.Collapsed;
                _attachBar.Visibility = Visibility.Collapsed;
            }
            else
            {
                _removedBar.Visibility = Visibility.Collapsed;
                _composer.Visibility = Visibility.Visible;
                bool on = _engine.IsOnline(_convId);
                string sub = on ? "online" : "offline";
                if (on)
                {
                    var c = _engine.ConnectionFor(_convId);
                    if (c != null && !string.IsNullOrEmpty(c.Transport))
                        sub += " · " + TransportLabel(c.Transport);
                }
                _subtitleText.Text = sub;
            }
        }
    }

    private void UpdateInviteBar()
    {
        if (!_group)
        {
            _inviteBar.Visibility = Visibility.Collapsed;
            return;
        }
        var waiting = new List<string>();
        foreach (Member m in _db.GetActiveMembers(_convId))
        {
            if (m.Status == Protocol.MemberInvited)
            {
                waiting.Add(string.IsNullOrWhiteSpace(m.Name) ? NetInfo.ShortId(m.PeerId) : m.Name!);
            }
        }
        if (waiting.Count == 0)
        {
            _inviteBar.Visibility = Visibility.Collapsed;
            return;
        }
        _inviteLabel.Text = Lang.T("{0} pozvánek čeká · {1}\nOdeslané pozvánky vidíte tady i v seznamu skupin. Po připojení člena se pozvánka sama doručí.", waiting.Count, string.Join(", ", waiting));
        _inviteBar.Visibility = Visibility.Visible;
    }

    private void ShowMembersInfo()
    {
        if (!_group) return;
        // Jako Android: plný dialog členů (stav, pozvánky, odebrání).
        MembersDialogWindow.Show(Window.GetWindow(this), _engine, _convId);
        UpdateHeaderAndState();
    }

    // ------------------------------------------------------------------ zprávy

    private void RefreshMessages(bool scrollBottom)
    {
        if (scrollBottom) _stick = true;
        // Pozice, kterou má obnova zachovat (nová zpráva, změna stavu).
        string? keepId = null;
        double keepTop = 0;
        if (!_stick && _window.Count > 0)
            (keepId, keepTop) = FirstVisible();
        List<DataMessage>? loaded = null;
        if (_anchorId != null)
        {
            // Skok na konkrétní zprávu (hledání, citace) – okno kolem ní.
            loaded = _db.GetMessagesAround(_group, _convId, _anchorId, 2 * Page);
            _anchorId = null;
            if (loaded != null && loaded.Count > 0)
            {
                DataMessage last = loaded[^1];
                _atNewest = _db.GetMessagesBeside(_group, _convId, last.Timestamp, last.Id, false, 1).Count == 0;
                _hasOlder = true;
                keepId = null;
                _stick = false;
            }
        }
        if ((loaded == null || loaded.Count == 0) && !scrollBottom && _window.Count > 0)
        {
            // Obnova právě zobrazeného okna.
            DataMessage first = _window[0];
            DataMessage last = _window[^1];
            loaded = _atNewest
                ? _db.GetMessagesRange(_group, _convId, first.Timestamp, first.Id, 0, null, MaxWindow + Page)
                : _db.GetMessagesRange(_group, _convId, first.Timestamp, first.Id, last.Timestamp, last.Id, MaxWindow + Page);
        }
        if (loaded == null || loaded.Count == 0)
        {
            loaded = _db.GetMessages(_group, _convId, Page);
            _atNewest = true;
            _hasOlder = loaded.Count >= Page;
        }
        _window.Clear();
        _window.AddRange(loaded);
        RenderWindow();

        _lastRevision = _db.ConversationRevision(_group, _convId);
        _db.MarkConversationRead(_group, _convId);

        string? jump = _scrollTo;
        _scrollTo = null;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _scroll.UpdateLayout();
            if (jump != null && _elementsById.TryGetValue(jump, out FrameworkElement? target))
            {
                ScrollElementToTop(target, 40);
                Highlight(target);
            }
            else if (_stick && _atNewest)
            {
                _scroll.ScrollToEnd();
                _atBottom = true;
            }
            else if (keepId != null && _elementsById.TryGetValue(keepId, out FrameworkElement? keep))
            {
                ScrollElementToTop(keep, keepTop);
            }
            UpdateJumpButton();
        }), DispatcherPriority.Background);
    }

    /// <summary>Vykreslí zprávy v okně _window.</summary>
    private void RenderWindow()
    {
        _messagesPanel.Children.Clear();
        _elementsById.Clear();
        List<DataMessage> messages = _window;
        Dictionary<string, GroupInvite> invites = _group
            ? new Dictionary<string, GroupInvite>()
            : _db.GetGroupInvitesFor(_convId);
        var ids = messages.Select(m => m.Id).ToList();
        Dictionary<string, List<string>> tags = _db.GetTagsForMessages(ids);

        if (messages.Count == 0)
        {
            _messagesPanel.Children.Add(new TextBlock
            {
                Text = Lang.T("Zatím žádné zprávy"),
                FontSize = 14,
                Foreground = UiHelpers.Brush("Text2Brush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 40, 0, 0)
            });
        }
        else
        {
            foreach (DataMessage m in messages)
            {
                if (!_group && invites.TryGetValue(m.Id, out GroupInvite? inv))
                {
                    var card = BuildInviteCard(m, inv);
                    _messagesPanel.Children.Add(card);
                    _elementsById[m.Id] = card;
                    continue;
                }
                var bubble = BuildMessageBubble(m, tags.TryGetValue(m.Id, out var t) ? t : null);
                _messagesPanel.Children.Add(bubble);
                _elementsById[m.Id] = bubble;
            }
        }
    }

    /// <summary>První viditelná zpráva a její odstup od horního okraje.</summary>
    private (string? id, double top) FirstVisible()
    {
        foreach (DataMessage m in _window)
        {
            if (!_elementsById.TryGetValue(m.Id, out FrameworkElement? el) || !el.IsVisible) continue;
            double y = el.TransformToAncestor(_scroll).Transform(new Point(0, 0)).Y;
            if (y + el.ActualHeight > 0) return (m.Id, y);
        }
        return (null, 0);
    }

    private void ScrollElementToTop(FrameworkElement el, double offsetFromTop)
    {
        if (!el.IsVisible) return;
        double y = el.TransformToAncestor(_scroll).Transform(new Point(0, 0)).Y;
        _scroll.ScrollToVerticalOffset(Math.Max(0, _scroll.VerticalOffset + y - offsetFromTop));
    }

    /// <summary>Krátké zvýraznění zprávy po skoku (hledání, citace).</summary>
    private static void Highlight(FrameworkElement el)
    {
        if (el is not Border b) return;
        Brush? old = b.Background;
        b.Background = UiHelpers.Brush("AccentLightBrush");
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1400) };
        t.Tick += (_, _) => { t.Stop(); b.Background = old; };
        t.Start();
    }

    /// <summary>Doroloval nahoru: přidat starší stránku a nechat obsah na místě.</summary>
    private void LoadOlder()
    {
        if (_paging || !_hasOlder || _window.Count == 0) return;
        _paging = true;
        try
        {
            DataMessage first = _window[0];
            List<DataMessage> older = _db.GetMessagesBeside(_group, _convId, first.Timestamp, first.Id, true, Page);
            if (older.Count < Page) _hasOlder = false;
            if (older.Count == 0) return;
            (string? keepId, double keepTop) = FirstVisible();
            _window.InsertRange(0, older);
            while (_window.Count > MaxWindow)
            {
                _window.RemoveAt(_window.Count - 1);
                _atNewest = false;
            }
            RenderWindow();
            _scroll.UpdateLayout();
            if (keepId != null && _elementsById.TryGetValue(keepId, out FrameworkElement? keep))
                ScrollElementToTop(keep, keepTop);
        }
        finally
        {
            _paging = false;
            UpdateJumpButton();
        }
    }

    /// <summary>V okně ze starší historie doroloval dolů: přidat novější stránku.</summary>
    private void LoadNewer()
    {
        if (_paging || _atNewest || _window.Count == 0) return;
        _paging = true;
        try
        {
            DataMessage last = _window[^1];
            List<DataMessage> newer = _db.GetMessagesBeside(_group, _convId, last.Timestamp, last.Id, false, Page);
            if (newer.Count < Page) _atNewest = true;
            if (newer.Count == 0) return;
            (string? keepId, double keepTop) = FirstVisible();
            _window.AddRange(newer);
            while (_window.Count > MaxWindow)
            {
                _window.RemoveAt(0);
                _hasOlder = true;
            }
            RenderWindow();
            _scroll.UpdateLayout();
            if (keepId != null && _elementsById.TryGetValue(keepId, out FrameworkElement? keep))
                ScrollElementToTop(keep, keepTop);
        }
        finally
        {
            _paging = false;
            UpdateJumpButton();
        }
    }

    /// <summary>Tlačítko ↓: okno nesahá k nejnovějším, nebo je konec daleko.</summary>
    private void UpdateJumpButton()
    {
        if (_jumpNewest == null) return;
        bool show = _window.Count > 0
            && (!_atNewest || _scroll.ScrollableHeight - _scroll.VerticalOffset > Math.Max(400, _scroll.ViewportHeight));
        _jumpNewest.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    private void JumpToNewest()
    {
        if (!_atNewest)
        {
            _window.Clear();
            RefreshMessages(true);
        }
        else
        {
            _stick = true;
            _scroll.ScrollToEnd();
        }
        _jumpNewest!.Visibility = Visibility.Collapsed;
    }

    /// <summary>Skok na zprávu (z hledání, citace): v okně odroluje, jinak načte okno kolem ní.</summary>
    public bool JumpTo(string id)
    {
        if (_elementsById.TryGetValue(id, out FrameworkElement? el))
        {
            _stick = false;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _scroll.UpdateLayout();
                ScrollElementToTop(el, 40);
                Highlight(el);
                UpdateJumpButton();
            }), DispatcherPriority.Background);
            return true;
        }
        DataMessage? m = _db.GetMessage(id);
        if (m == null || (_group ? !m.Group || m.GroupId != _convId : m.Group || m.PeerId != _convId))
            return false;
        _anchorId = id;
        _scrollTo = id;
        RefreshMessages(false);
        return true;
    }

    private Border BuildInviteCard(DataMessage m, GroupInvite inv)
    {
        var col = new StackPanel();
        col.Children.Add(new TextBlock
        {
            Text = inv.Notebook() ? Lang.T("Byli jste pozváni do sešitu")
                : inv.PluginSpace() ? Lang.T("Byli jste pozváni ke sdílení dat") : Lang.T("Byli jste pozváni do skupiny"),
            FontSize = 14,
            Foreground = UiHelpers.Brush("Text2Brush")
        });
        col.Children.Add(new TextBlock
        {
            Text = inv.Name ?? "",
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 2, 0, 2)
        });
        col.Children.Add(new TextBlock
        {
            Text = UiHelpers.Time(m.Timestamp),
            FontSize = 12,
            Foreground = UiHelpers.Brush("Text2Brush")
        });
        if (inv.State == Engine.InvitePending)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            var decline = UiHelpers.Button(Lang.T("Odmítnout"), "SecondaryButton", (_, _) =>
            {
                _engine.AnswerGroupInvite(inv.GroupId, false);
                RefreshMessages(false);
            });
            decline.Margin = new Thickness(0, 0, 8, 0);
            var accept = UiHelpers.Button(Lang.T("Přijmout"), "PrimaryButton", (_, _) =>
            {
                if (!_engine.AnswerGroupInvite(inv.GroupId, true))
                    _owner.ShowToast(Lang.T("Pozvánku se nepodařilo přijmout."));
                RefreshMessages(false);
            });
            row.Children.Add(decline);
            row.Children.Add(accept);
            col.Children.Add(row);
        }
        else
        {
            bool ok = inv.State == Engine.InviteAccepted;
            col.Children.Add(new TextBlock
            {
                Text = ok ? Lang.T("✓ Přijato") : Lang.T("Odmítnuto"),
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                Foreground = ok ? UiHelpers.Brush("GreenDarkBrush") : UiHelpers.Brush("Text2Brush"),
                Margin = new Thickness(0, 8, 0, 0)
            });
        }
        return new Border
        {
            Background = UiHelpers.Brush("GreenLightBrush"),
            BorderBrush = UiHelpers.Brush("OnlineBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14, 12, 14, 12),
            Margin = new Thickness(10, 6, 10, 6),
            Child = col
        };
    }

    private Border BuildMessageBubble(DataMessage m, List<string>? tags)
    {
        bool outgoing = !m.Incoming;
        if (_group && m.AuthorId == _selfId) outgoing = true;

        var content = new StackPanel();

        // hlavička bubliny
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        string meta = "";
        if (_group && !outgoing && !string.IsNullOrWhiteSpace(m.AuthorName))
            meta += m.AuthorName + "  ·  ";
        meta += UiHelpers.Time(m.Timestamp);
        var metaText = new TextBlock
        {
            Text = meta,
            FontSize = 12,
            Foreground = outgoing ? UiHelpers.Brush("OutgoingText2Brush") : UiHelpers.Brush("Text2Brush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (_group && !outgoing && !string.IsNullOrWhiteSpace(m.AuthorName))
        {
            metaText.FontWeight = FontWeights.SemiBold;
            metaText.Foreground = UiHelpers.ReadableOn(
                UiHelpers.AvatarColor(m.AuthorName), UiHelpers.Brush("CardBrush"));
            metaText.Opacity = 1;
        }
        Grid.SetColumn(metaText, 0);
        head.Children.Add(metaText);

        var copyBtn = UiHelpers.Button("⧉", "IconButton", (_, _) => CopyText(CopyTextOf(m)));
        UiHelpers.A11y(copyBtn, Lang.T("Kopírovat zprávu"));
        copyBtn.FontSize = 13;
        copyBtn.MinWidth = 26;
        copyBtn.MinHeight = 24;
        copyBtn.Padding = new Thickness(3);
        copyBtn.Foreground = outgoing
            ? UiHelpers.Brush("OutgoingText2Brush") : UiHelpers.Brush("Text2Brush");
        copyBtn.Opacity = outgoing ? 1 : 0.75;
        Grid.SetColumn(copyBtn, 1);
        head.Children.Add(copyBtn);
        content.Children.Add(head);

        // citace
        if (!string.IsNullOrWhiteSpace(m.ReplyTo))
        {
            DataMessage? q = _db.GetMessage(m.ReplyTo!);
            string quoteText;
            if (q == null)
            {
                quoteText = Lang.T("↪ Odpovědět");
            }
            else
            {
                string qa = string.IsNullOrWhiteSpace(q.AuthorName) ? "" : q.AuthorName + ": ";
                quoteText = "↪ " + qa + Db.Preview(q);
            }
            var quote = new Border
            {
                Background = outgoing ? UiHelpers.Hex("#33FFFFFF") : UiHelpers.Brush("InputBgBrush"),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(6, 4, 6, 4),
                Margin = new Thickness(0, 5, 0, 0),
                Child = new TextBlock
                {
                    Text = quoteText,
                    FontSize = 12,
                    Foreground = outgoing
                        ? UiHelpers.Brush("OutgoingText2Brush") : UiHelpers.Brush("Text2Brush"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    TextWrapping = TextWrapping.NoWrap
                }
            };
            if (q != null)
            {
                quote.Cursor = Cursors.Hand;
                string qid = q.Id;
                quote.MouseLeftButtonUp += (_, _) => ScrollToMessage(qid);
            }
            content.Children.Add(quote);
        }

        // příloha
        if (m.HasAttachment())
            content.Children.Add(BuildAttachment(m, outgoing));

        // text
        if (!string.IsNullOrEmpty(m.Text))
        {
            var body = new TextBlock
            {
                Text = m.Text,
                FontSize = 16,
                Foreground = outgoing ? Brushes.White : UiHelpers.Brush("TextBrush"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0)
            };
            UiHelpers.WebLinks(body, m.Text, outgoing ? Brushes.White : UiHelpers.Brush("LinkBrush"));
            content.Children.Add(body);
        }

        // štítky
        if (tags != null && tags.Count > 0)
        {
            var wrap = new WrapPanel { Margin = new Thickness(0, 5, 0, 0) };
            foreach (string tag in tags)
            {
                wrap.Children.Add(new Border
                {
                    Background = outgoing ? UiHelpers.Hex("#33FFFFFF") : UiHelpers.Brush("AccentLightBrush"),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(8, 2, 8, 2),
                    Margin = new Thickness(0, 0, 4, 4),
                    Child = new TextBlock
                    {
                        Text = tag,
                        FontSize = 12,
                        Foreground = outgoing ? Brushes.White : UiHelpers.Brush("AccentDarkBrush")
                    }
                });
            }
            content.Children.Add(wrap);
        }

        // průběh přenosu
        Engine.TransferProgress? progress = _engine.TransferProgressFor(m.Id);
        if (progress != null)
        {
            var prow = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            prow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            prow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var pb = new ProgressBar
            {
                Maximum = 1000,
                Value = Math.Max(0, Math.Min(1000, 1000.0 * progress.Done / Math.Max(1, progress.Total))),
                Height = 7,
                Margin = new Thickness(0, 0, 8, 0),
                Foreground = outgoing ? Brushes.White : UiHelpers.Brush("AccentBrush"),
                Background = outgoing ? UiHelpers.Hex("#33FFFFFF") : UiHelpers.Brush("DividerBrush"),
                BorderThickness = new Thickness(0)
            };
            prow.Children.Add(pb);
            string label = string.Format(progress.Incoming ? Lang.T("Stahování {0} %") : Lang.T("Přenos {0} %"), progress.Percent());
            if (!string.IsNullOrEmpty(progress.Transport))
                label += " · " + TransportLabel(progress.Transport);
            var pl = new TextBlock
            {
                Text = label,
                FontSize = 11,
                Foreground = outgoing
                    ? UiHelpers.Brush("OutgoingText2Brush") : UiHelpers.Brush("Text2Brush")
            };
            Grid.SetColumn(pl, 1);
            prow.Children.Add(pl);
            content.Children.Add(prow);
        }

        // stav doručení
        if (outgoing)
        {
            bool delivered = m.State == Protocol.StateDelivered || m.State == Protocol.StateDeliveredBt;
            int ticks = delivered ? 2 : m.State == Protocol.StateSent ? 1 : 0;
            string state;
            if (m.State == Protocol.StateDeliveredBt) state = Lang.T("Doručeno přes Bluetooth");
            else if (m.State == Protocol.StateDelivered) state = _group ? Lang.T("Doručeno všem") : Lang.T("Doručeno");
            else if (m.State == Protocol.StateSent) state = Lang.T("Odesláno");
            else if (m.State == Protocol.StateQueued) state = Lang.T("Ve frontě");
            else if (m.State == Protocol.StateFailed) state = Lang.T("Odeslání se nezdařilo. Zpráva zůstane ve frontě.");
            else state = "";
            if (!_group && m.State == Protocol.StateSent)
            {
                var conn = _engine.ConnectionFor(_convId);
                if (conn != null && !string.IsNullOrEmpty(conn.Transport))
                    state += " · " + TransportLabel(conn.Transport);
            }
            if (!string.IsNullOrEmpty(state) || ticks > 0)
            {
                var srow = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Margin = new Thickness(0, 3, 0, 0)
                };
                if (ticks > 0)
                {
                    srow.Children.Add(new TextBlock
                    {
                        Text = ticks == 2 ? "✓✓" : "✓",
                        FontSize = 12,
                        FontWeight = FontWeights.Bold,
                        Foreground = delivered
                            ? Brushes.White : UiHelpers.Brush("OutgoingText2Brush"),
                        Margin = new Thickness(0, 0, 4, 0),
                        VerticalAlignment = VerticalAlignment.Center
                    });
                }
                srow.Children.Add(new TextBlock
                {
                    Text = state,
                    FontSize = 11,
                    Foreground = UiHelpers.Brush("OutgoingText2Brush"),
                    TextWrapping = TextWrapping.NoWrap
                });
                content.Children.Add(srow);
            }
        }

        var bubble = new Border
        {
            Background = outgoing ? UiHelpers.Brush("SentBrush") : UiHelpers.Brush("CardBrush"),
            BorderBrush = UiHelpers.Brush("DividerBrush"),
            BorderThickness = outgoing ? new Thickness(0) : new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12, 8, 10, 8),
            Margin = outgoing ? new Thickness(60, 3, 0, 3) : new Thickness(0, 3, 60, 3),
            MaxWidth = 680,
            HorizontalAlignment = outgoing ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            Child = content,
            ContextMenu = BuildMessageMenu(m)
        };
        if (_selecting && _selected.ContainsKey(m.Id))
        {
            bubble.BorderBrush = UiHelpers.Brush("AccentDarkBrush");
            bubble.BorderThickness = new Thickness(3);
        }
        // Zpráva s otevřeným kontextovým menu se zvýrazní (jako Android menuFor).
        bubble.ContextMenuOpening += (_, _) =>
        {
            if (_selecting) return;
            bubble.BorderBrush = UiHelpers.Brush("AccentBrush");
            bubble.BorderThickness = new Thickness(2);
        };
        bubble.ContextMenuClosing += (_, _) =>
        {
            if (_selecting) return;
            bubble.BorderBrush = UiHelpers.Brush("DividerBrush");
            bubble.BorderThickness = outgoing ? new Thickness(0) : new Thickness(1);
        };
        // Ve výběru klik zprávu označí/odznačí (neotevírá přílohu ani obrázek).
        bubble.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (!_selecting) return;
            e.Handled = true;
            ToggleSelected(m);
        };
        return bubble;
    }

    private UIElement BuildAttachment(DataMessage m, bool outgoing)
    {
        string? path = null;
        try
        {
            if (!string.IsNullOrEmpty(m.AttachmentId) && AttachmentStore.Exists(m.AttachmentId))
                path = AttachmentStore.FileFor(m.AttachmentId);
        }
        catch
        {
            path = null;
        }
        bool available = path != null && File.Exists(path);

        if (m.IsImage() && available)
        {
            BitmapImage? bmp = LoadBitmap(path!, 700);
            if (bmp != null)
            {
                var image = new Image
                {
                    Source = bmp,
                    MaxWidth = 340,
                    MaxHeight = 280,
                    Stretch = Stretch.Uniform,
                    Cursor = Cursors.Hand
                };
                var frame = new Border
                {
                    Background = UiHelpers.Brush("InputBgBrush"),
                    CornerRadius = new CornerRadius(9),
                    Margin = new Thickness(0, 4, 0, 0),
                    ClipToBounds = true,
                    Child = image,
                    ContextMenu = BuildImageMenu(path!, m.AttachmentName ?? Path.GetFileName(path!))
                };
                image.MouseLeftButtonUp += (_, _) => OpenImageViewer(path!, m.AttachmentName);
                return frame;
            }
        }

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(new TextBlock
        {
            Text = available ? "📄" : "⬇",
            FontSize = 20,
            Foreground = outgoing ? Brushes.White : UiHelpers.Brush("Text2Brush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 8, 0)
        });
        var col = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        col.Children.Add(new TextBlock
        {
            Text = string.IsNullOrEmpty(m.AttachmentName) ? Lang.T("Soubor") : m.AttachmentName,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = outgoing ? Brushes.White : UiHelpers.Brush("TextBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            MaxWidth = 240
        });
        bool pluginFile = Plugins.PluginSharing.IsPluginFile(m.AttachmentName);
        string sub = available
            ? pluginFile ? Lang.T("Nainstalovat doplněk") : Lang.T("Otevřít přílohu")
            : Lang.T("{0} · Stáhnout přílohu", AttachmentStore.HumanSize(m.AttachmentSize));
        col.Children.Add(new TextBlock
        {
            Text = sub,
            FontSize = 11,
            Foreground = outgoing
                ? UiHelpers.Brush("OutgoingText2Brush") : UiHelpers.Brush("Text2Brush")
        });
        Grid.SetColumn(col, 1);
        row.Children.Add(col);

        var frame2 = new Border
        {
            Background = outgoing ? UiHelpers.Hex("#22FFFFFF") : UiHelpers.Brush("InputBgBrush"),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(8),
            Margin = new Thickness(0, 4, 0, 0),
            Cursor = Cursors.Hand,
            Child = row
        };
        frame2.ContextMenu = BuildAttachmentMenu(m, available ? path : null);
        frame2.MouseLeftButtonUp += (_, _) =>
        {
            if (available && path != null && pluginFile)
                Plugins.PluginSharing.InstallFromChat(Window.GetWindow(this), _engine, path);
            else if (available && path != null)
                OpenAttachmentFile(path);
            else
                _engine.DownloadAttachment(m);
        };
        return frame2;
    }

    private ContextMenu BuildImageMenu(string path, string name)
    {
        var menu = new ContextMenu();
        var open = new MenuItem { Header = Lang.T("Otevřít") };
        open.Click += (_, _) => OpenImageViewer(path, name);
        var save = new MenuItem { Header = Lang.T("Uložit jako…") };
        save.Click += (_, _) => SaveFileAs(path, name);
        var copy = new MenuItem { Header = Lang.T("Kopírovat") };
        copy.Click += (_, _) => CopyImage(path);
        menu.Items.Add(open);
        menu.Items.Add(save);
        menu.Items.Add(copy);
        return menu;
    }

    private ContextMenu BuildAttachmentMenu(DataMessage m, string? path)
    {
        var menu = new ContextMenu();
        if (path != null)
        {
            var open = new MenuItem { Header = Lang.T("Otevřít přílohu") };
            open.Click += (_, _) => OpenAttachmentFile(path);
            var save = new MenuItem { Header = Lang.T("Uložit jako…") };
            save.Click += (_, _) => SaveFileAs(path, m.AttachmentName ?? Path.GetFileName(path));
            var copy = new MenuItem { Header = Lang.T("Kopírovat") };
            copy.Click += (_, _) =>
            {
                if (m.IsImage()) CopyImage(path);
                else CopyText(m.AttachmentName ?? Path.GetFileName(path));
            };
            menu.Items.Add(open);
            menu.Items.Add(save);
            menu.Items.Add(copy);
        }
        else
        {
            var download = new MenuItem { Header = Lang.T("Stáhnout přílohu") };
            download.Click += (_, _) => _engine.DownloadAttachment(m);
            menu.Items.Add(download);
        }
        return menu;
    }

    private ContextMenu BuildMessageMenu(DataMessage m)
    {
        var menu = new ContextMenu();
        if (!string.IsNullOrEmpty(m.Text))
        {
            var copy = new MenuItem { Header = Lang.T("Kopírovat") };
            copy.Click += (_, _) => CopyText(CopyTextOf(m));
            menu.Items.Add(copy);
        }
        var reply = new MenuItem { Header = Lang.T("Odpovědět") };
        reply.Click += (_, _) => SetReply(m);
        menu.Items.Add(reply);
        var editTags = new MenuItem { Header = Lang.T("Upravit štítky") };
        editTags.Click += (_, _) => EditTags(new List<DataMessage> { m });
        menu.Items.Add(editTags);

        if (m.HasAttachment())
        {
            bool available = !string.IsNullOrEmpty(m.AttachmentId) && AttachmentStore.Exists(m.AttachmentId);
            if (available)
            {
                string path = AttachmentStore.FileFor(m.AttachmentId!);
                var open = new MenuItem { Header = Lang.T("Otevřít přílohu") };
                open.Click += (_, _) =>
                {
                    if (m.IsImage()) OpenImageViewer(path, m.AttachmentName);
                    else OpenAttachmentFile(path);
                };
                var save = new MenuItem { Header = Lang.T("Uložit jako…") };
                save.Click += (_, _) => SaveFileAs(path, m.AttachmentName ?? Path.GetFileName(path));
                var copy = new MenuItem { Header = m.IsImage() ? Lang.T("Kopírovat obrázek") : Lang.T("Kopírovat název") };
                copy.Click += (_, _) =>
                {
                    if (m.IsImage()) CopyImage(path);
                    else CopyText(m.AttachmentName ?? Path.GetFileName(path));
                };
                menu.Items.Add(open);
                menu.Items.Add(save);
                menu.Items.Add(copy);
            }
            else
            {
                var dl = new MenuItem { Header = Lang.T("Stáhnout přílohu") };
                dl.Click += (_, _) => _engine.DownloadAttachment(m);
                menu.Items.Add(dl);
            }
        }

        var info = new MenuItem { Header = Lang.T("Informace o zprávě") };
        info.Click += (_, _) => ShowMessageInfo(m);
        menu.Items.Add(info);

        var select = new MenuItem { Header = Lang.T("Označit více zpráv") };
        select.Click += (_, _) => StartSelection(m);
        menu.Items.Add(select);

        var delete = new MenuItem { Header = Lang.T("Smazat zprávu") };
        delete.Click += (_, _) => ConfirmDelete(new List<DataMessage> { m });
        menu.Items.Add(delete);
        return menu;
    }

    private ContextMenu BuildChatMenu()
    {
        var menu = new ContextMenu();
        if (_group)
        {
            var members = new MenuItem { Header = Lang.T("Členové") };
            members.Click += (_, _) => ShowMembersInfo();
            var invite = new MenuItem { Header = Lang.T("Pozvat člena") };
            invite.Click += (_, _) => InviteMember();
            var clear = new MenuItem { Header = Lang.T("Vyčistit chat") };
            clear.Click += (_, _) => ClearChat();
            var rename = new MenuItem { Header = Lang.T("Přejmenovat skupinu") };
            rename.Click += (_, _) => RenameGroup();
            var leave = new MenuItem { Header = Lang.T("Opustit skupinu") };
            leave.Click += (_, _) =>
            {
                string name = _groupObj?.Name ?? "skupinu";
                if (Dialogs.Confirm(Window.GetWindow(this), Lang.T("Opustit skupinu"),
                    Lang.T("Opustit skupinu {0}? Místní historie bude smazána.", name), Lang.T("Opustit skupinu")))
                {
                    _engine.LeaveGroup(_convId);
                    BackRequested?.Invoke();
                }
            };
            var selectG = new MenuItem { Header = Lang.T("Označit více zpráv") };
            selectG.Click += (_, _) => StartSelection(null);
            menu.Items.Add(members);
            menu.Items.Add(invite);
            menu.Items.Add(selectG);
            menu.Items.Add(clear);
            menu.Items.Add(rename);
            var import = new MenuItem { Header = Lang.T("Import zpráv") };
            import.Click += (_, _) => ImportMessages();
            menu.Items.Add(import);
            menu.Items.Add(leave);
        }
        else
        {
            var info = new MenuItem { Header = Lang.T("Adresy") };
            info.Click += (_, _) => ShowDeviceInfo();
            var access = new MenuItem { Header = Lang.T("Sady a přístupy") };
            access.Click += (_, _) => AccessDialog.Show(Window.GetWindow(this), _engine, _convId);
            var clear = new MenuItem { Header = Lang.T("Vyčistit chat") };
            clear.Click += (_, _) => ClearChat();
            var selectC = new MenuItem { Header = Lang.T("Označit více zpráv") };
            selectC.Click += (_, _) => StartSelection(null);
            menu.Items.Add(info);
            menu.Items.Add(access);
            menu.Items.Add(selectC);
            menu.Items.Add(clear);
        }
        return menu;
    }

    /// <summary>Čtení i ukládání běží mimo vlákno okna: každá zpráva se podepisuje.</summary>
    private async void ImportMessages()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = Lang.T("Import zpráv"),
            Filter = Lang.T("Zprávy (*.json)|*.json|Všechny soubory (*.*)|*.*")
        };
        Window? win = Window.GetWindow(this);
        if (dlg.ShowDialog(win) != true) return;
        string group = _convId;
        try
        {
            List<MessageImportItem> items = await Task.Run(() =>
            {
                if (new System.IO.FileInfo(dlg.FileName).Length > MessageImport.MaxFile)
                    throw new System.IO.IOException(Lang.T("Soubor se zprávami je příliš velký"));
                return MessageImport.Read(System.IO.File.ReadAllBytes(dlg.FileName));
            });
            if (!Dialogs.Confirm(win, Lang.T("Importovat do skupiny „{0}“?", _groupObj?.Name), Lang.T("Zpráv v souboru: {0}\n\nUloží se pod vaším jménem s původním datem a dostanou je i ostatní členové skupiny. Zprávy, které už tu jsou, se nezdvojí.", items.Count), Lang.T("Importovat"))) return;
            var (added, same, deleted) = await Task.Run(() => _engine.ImportMessages(group, items));
            Bus.Toast(Lang.T("Importováno: {0}, už tu bylo: {1}{2}", added, same, (deleted > 0 ? Lang.T(", dřív smazané: {0}", deleted) : "")));
        }
        catch (Exception e)
        {
            Dialogs.Info(win, Lang.T("Import zpráv"), e.Message);
        }
    }

    private void RenameGroup()
    {
        string name = _groupObj?.Name ?? _db.GetGroup(_convId)?.Name ?? Lang.T("Skupina");
        string? text = Dialogs.Prompt(Window.GetWindow(this), Lang.T("Přejmenovat skupinu"),
            Lang.T("Název skupiny"), name);
        if (text == null) return;
        try
        {
            _engine.RenameGroup(_convId, text);
            Bus.Toast(Lang.T("Skupina přejmenována"));
            RefreshContactState();
            UpdateHeaderAndState();
        }
        catch (Exception ex)
        {
            Bus.Toast(string.IsNullOrWhiteSpace(ex.Message) ? Lang.T("Chyba") : ex.Message);
        }
    }

    private void ShowDeviceInfo()
    {
        // Jako Android: dialog zařízení (název, ID, otisk, přejmenování, přístupy).
        DeviceDialog.Show(Window.GetWindow(this), _engine, _convId);
        _contact = _db.GetContact(_convId);
        UpdateHeaderAndState();
    }

    private void InviteMember()
    {
        var members = _db.GetActiveMembers(_convId);
        var candidates = new List<DataContact>();
        foreach (DataContact c in _db.GetContacts())
        {
            if (!members.Any(m => m.PeerId == c.Id))
                candidates.Add(c);
        }
        if (candidates.Count == 0)
        {
            Dialogs.Info(Window.GetWindow(this), Lang.T("Pozvat člena"), Lang.T("Všechna zařízení už jsou ve skupině."));
            return;
        }
        var win = new Window
        {
            Title = Lang.T("Pozvat člena"),
            Width = 400,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Window.GetWindow(this),
            ShowInTaskbar = false,
            Background = UiHelpers.Brush("BgBrush")
        };
        var root = new StackPanel { Margin = new Thickness(20) };
        root.Children.Add(new TextBlock { Text = Lang.T("Pozvat člena"), FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
        var list = new StackPanel();
        foreach (DataContact c in candidates)
        {
            var b = UiHelpers.Button(c.Name, "SecondaryButton", (_, _) =>
            {
                _engine.InviteToGroup(_convId, c.Id);
                _owner.ShowToast(Lang.T("Novému členovi se automaticky nahraje celá historie skupiny."));
                win.DialogResult = true;
            });
            b.Margin = new Thickness(0, 0, 0, 6);
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            list.Children.Add(b);
        }
        root.Children.Add(list);
        var cancel = UiHelpers.Button(Lang.T("Zrušit"), "TextButton", (_, _) => win.DialogResult = false);
        cancel.HorizontalAlignment = HorizontalAlignment.Right;
        root.Children.Add(cancel);
        win.Content = root;
        win.ShowDialog();
    }

    // ------------------------------------------------------------------ výběr více zpráv

    private void StartSelection(DataMessage? first)
    {
        _selecting = true;
        _selected.Clear();
        if (first != null) _selected[first.Id] = first;
        if (_replyBar.Visibility == Visibility.Visible) CancelReply();
        _composer.Visibility = Visibility.Collapsed;
        _attachBar.Visibility = Visibility.Collapsed;
        _selectBar.Visibility = Visibility.Visible;
        UpdateSelectBar();
        if (first == null) Bus.Toast(Lang.T("Kliknutím na zprávy je označte."));
    }

    private void ToggleSelected(DataMessage m)
    {
        if (!_selected.Remove(m.Id)) _selected[m.Id] = m;
        UpdateSelectBar();
    }

    private void ExitSelection()
    {
        if (!_selecting) return;
        _selecting = false;
        _selected.Clear();
        _selectBar.Visibility = Visibility.Collapsed;
        _composer.Visibility = Visibility.Visible;
        if (_pendingAttachment != null) _attachBar.Visibility = Visibility.Visible;
        RefreshMessages(false);
    }

    private void UpdateSelectBar()
    {
        _selectLabel.Text = Lang.T("Vybráno: {0}", _selected.Count);
        RefreshMessages(false);
    }

    private void DeleteSelected()
    {
        if (_selected.Count == 0)
        {
            Bus.Toast(Lang.T("Kliknutím na zprávy je označte."));
            return;
        }
        ConfirmDelete(_selected.Values.ToList());
    }

    /// <summary>Smazání jedné i více zpráv: jen tady, nebo u všech v konverzaci (jako Android).</summary>
    private void ConfirmDelete(List<DataMessage> list)
    {
        if (list.Count == 0) return;
        bool one = list.Count == 1;
        int r = Dialogs.Choice(Window.GetWindow(this),
            one ? Lang.T("Smazat zprávu") : Lang.T("Smazat zprávy ({0})", list.Count),
            one ? Lang.T("Smazat zprávu jen na tomto zařízení, nebo i u ostatních v konverzaci?")
                : Lang.T("Smazat vybrané zprávy jen na tomto zařízení, nebo i u ostatních v konverzaci?"),
            Lang.T("U všech"), Lang.T("Jen tady"));
        if (r < 0) return;
        _selecting = false;
        _selected.Clear();
        _selectBar.Visibility = Visibility.Collapsed;
        _composer.Visibility = Visibility.Visible;
        _engine.DeleteMessages(list, r == 1);
        RefreshMessages(false);
    }

    /// <summary>Okno štítků pro jednu i více vybraných zpráv.</summary>
    private void EditTags(List<DataMessage> list)
    {
        if (list.Count == 0)
        {
            Bus.Toast(Lang.T("Kliknutím na zprávy je označte."));
            return;
        }
        if (TagPicker.Edit(Window.GetWindow(this), _db, Db.TagScope(_group, _convId), list.Select(m => m.Id),
                list.Count == 1 ? CopyTextOf(list[0]) : null)) ExitSelection();
        RefreshMessages(false);
    }

    private void ClearChat()
    {
        // S jiným zařízením jde chat vyčistit i u něj.
        if (!_group)
        {
            int pick = Dialogs.Pick(Window.GetWindow(this), Lang.T("Vyčistit chat"),
                new List<string> { Lang.T("Na obou zařízeních"), Lang.T("Jen tady") }, -1);
            if (pick < 0) return;
            if (!Dialogs.Confirm(Window.GetWindow(this), Lang.T("Vyčistit chat"),
                    pick == 0 ? Lang.T("Smazat všechny zprávy této konverzace? Smažou se i u druhého zařízení (až se příště spojí). Nejde to vrátit.")
                        : Lang.T("Smazat všechny zprávy této konverzace jen na tomto zařízení? Druhému zařízení zůstanou. Nejde to vrátit."),
                    Lang.T("Vyčistit chat")))
                return;
            if (pick == 0) _engine.ClearConversationEverywhere(_convId);
            else _engine.ClearConversation(false, _convId);
            RefreshMessages(true);
            return;
        }
        if (Dialogs.Confirm(Window.GetWindow(this), Lang.T("Vyčistit chat"),
            Lang.T("Smazat všechny zprávy této konverzace jen na tomto zařízení? Ostatním zůstanou. Nejde to vrátit."),
            Lang.T("Vyčistit chat")))
        {
            _engine.ClearConversation(_group, _convId);
            RefreshMessages(true);
        }
    }

    private void ShowMessageInfo(DataMessage m)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine(Lang.T("Autor: {0}", (m.AuthorName ?? NetInfo.ShortId(m.AuthorId))));
        sb.AppendLine(Lang.T("Čas: {0}", UiHelpers.DateTimeText(m.Timestamp)));
        sb.AppendLine(Lang.T("ID zprávy: {0}", m.Id));
        if (m.HasAttachment())
            sb.AppendLine(Lang.T("Příloha: {0} ({1})", m.AttachmentName, AttachmentStore.HumanSize(m.AttachmentSize)));
        sb.AppendLine();
        string state = m.State switch
        {
            Protocol.StateDeliveredBt => Lang.T("Doručeno přes Bluetooth"),
            Protocol.StateDelivered => _group ? Lang.T("Doručeno všem") : Lang.T("Doručeno"),
            Protocol.StateSent => Lang.T("Odesláno"),
            Protocol.StateQueued => Lang.T("Ve frontě"),
            Protocol.StateFailed => Lang.T("Odeslání se nezdařilo. Zpráva zůstane ve frontě."),
            _ => Lang.T("Přijato")
        };
        sb.AppendLine(state);
        Dialogs.Info(Window.GetWindow(this), Lang.T("Informace o zprávě"), sb.ToString());
    }

    // ------------------------------------------------------------------ odesílání a přílohy

    private void Send()
    {
        if (!_group && _contact?.Removed() == true) return;
        string text = _input.Text;
        if (string.IsNullOrWhiteSpace(text) && _pendingAttachment == null) return;
        if (text.Length > Protocol.MaxText)
        {
            _owner.ShowToast(Lang.T("Zpráva je příliš dlouhá (max. 8 000 znaků)."));
            return;
        }
        try
        {
            if (_group)
                _engine.SendGroupPost(_convId, text, _replyTo, _pendingAttachment);
            else
                _engine.SendText(_convId, text, _replyTo, _pendingAttachment);
            _pendingAttachment = null;
            _input.Text = "";
            _attachBar.Visibility = Visibility.Collapsed;
            CancelReply();
            UpdatePlaceholder();
            RefreshMessages(true);
        }
        catch (Exception ex)
        {
            _owner.ShowToast(string.IsNullOrWhiteSpace(ex.Message) ? Lang.T("Odeslání se nezdařilo. Zpráva zůstane ve frontě.") : ex.Message);
        }
    }

    private async void PickAttachment(bool image = false)
    {
        var dlg = new OpenFileDialog
        {
            Title = image ? Lang.T("Přiložit fotografii") : Lang.T("Přiložit soubor"),
            Filter = image
                ? Lang.T("Obrázky|*.jpg;*.jpeg;*.png;*.gif;*.bmp;*.webp;*.heic|Všechny soubory (*.*)|*.*")
                : Lang.T("Všechny soubory (*.*)|*.*|Obrázky|*.jpg;*.jpeg;*.png;*.gif;*.bmp;*.webp")
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            string source = dlg.FileName;
            string name = Path.GetFileName(source);
            var info = new FileInfo(source);
            bool isImage = AttachmentStore.IsImage(AttachmentStore.MimeFromName(name), name);
            long limit = isImage ? _prefs.ImageLimit() : _prefs.FileLimit();
            if (info.Length > Protocol.MaxAttachment)
            {
                _owner.ShowToast(Lang.T("Příloha je příliš velká."));
                return;
            }
            if (info.Length > limit
                && !Dialogs.Confirm(Window.GetWindow(this), Lang.T("Příloha je větší než limit"),
                    Lang.T("Soubor má {0}, limit v Nastavení je {1}.\n\nVelký soubor se může přenášet dlouho (přes Bluetooth i desítky minut) a příjemci zabere místo. Odeslat i tak?", AttachmentStore.HumanSize(info.Length), AttachmentStore.HumanSize(limit)),
                    Lang.T("Odeslat i tak")))
                return;
            string tempDir = Path.Combine(Path.GetTempPath(), "NotesOtuTom-attach");
            Directory.CreateDirectory(tempDir);
            string temp = Path.Combine(tempDir, Guid.NewGuid().ToString("N") + Path.GetExtension(name));
            _attachLabel.Text = Lang.T("{0} · {1} · Načítání…", name, AttachmentStore.HumanSize(info.Length));
            _attachBar.Visibility = Visibility.Visible;
            // Velký soubor kopírovat mimo UI vlákno, okno nesmí zamrznout.
            await System.Threading.Tasks.Task.Run(() => File.Copy(source, temp, overwrite: true));
            CleanupPendingAttachment();
            _pendingAttachment = new PreparedAttachment(temp, name, AttachmentStore.MimeFromName(name), info.Length);
            _attachLabel.Text = Lang.T("{0} · {1} · Příloha připravena k odeslání", name, AttachmentStore.HumanSize(info.Length));
            _attachBar.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            _owner.ShowToast(Lang.T("Přílohu se nepodařilo připravit: {0}", ex.Message));
        }
    }

    private void ClearAttachment()
    {
        CleanupPendingAttachment();
        _attachBar.Visibility = Visibility.Collapsed;
    }

    private void SetReply(DataMessage m)
    {
        _replyTo = m.Id;
        string author = m.AuthorId == _selfId ? Lang.T("Vy") : (m.AuthorName ?? "");
        string preview = Db.Preview(m);
        _replyLabel.Text = Lang.T("Odpovídáte {0}: {1}", author, preview);
        _replyBar.Visibility = Visibility.Visible;
        _input.Focus();
    }

    private void CancelReply()
    {
        _replyTo = null;
        _replyBar.Visibility = Visibility.Collapsed;
    }

    private void ScrollToMessage(string id)
    {
        if (!JumpTo(id))
            _owner.ShowToast(Lang.T("Původní zpráva už není v chatu."));
    }

    private static string CopyTextOf(DataMessage m)
    {
        if (!string.IsNullOrWhiteSpace(m.Text)) return m.Text!;
        if (!string.IsNullOrEmpty(m.AttachmentName)) return m.AttachmentName!;
        return "";
    }

    private void CopyText(string text)
    {
        try
        {
            Clipboard.SetText(text ?? "");
            _owner.ShowToast(Lang.T("Zkopírováno do schránky"));
        }
        catch (Exception ex)
        {
            _owner.ShowToast(Lang.T("Chyba: {0}", ex.Message));
        }
    }

    private void CopyImage(string path)
    {
        try
        {
            BitmapImage? bmp = LoadBitmap(path, 0);
            if (bmp != null)
            {
                Clipboard.SetImage(bmp);
                _owner.ShowToast(Lang.T("Zkopírováno do schránky"));
                return;
            }
        }
        catch
        {
            // zkusit alespoň cestu
        }
        CopyText(path);
    }

    private void SaveFileAs(string path, string name)
    {
        var dlg = new SaveFileDialog
        {
            Title = Lang.T("Uložit jako…"),
            FileName = string.IsNullOrWhiteSpace(name) ? Path.GetFileName(path) : name,
            Filter = Lang.T("Všechny soubory|*.*")
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            File.Copy(path, dlg.FileName, overwrite: true);
            _owner.ShowToast(Lang.T("Uloženo"));
        }
        catch (Exception ex)
        {
            Dialogs.Info(Window.GetWindow(this), Lang.T("Chyba"), Lang.T("Uložení se nepovedlo.\n{0}", ex.Message));
        }
    }

    private void OpenImageViewer(string path, string? name)
    {
        var viewer = new ImageViewerWindow(path, name) { Owner = Window.GetWindow(this) };
        viewer.Show();
    }

    private void OpenAttachmentFile(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _owner.ShowToast(Lang.T("Pro tento soubor není nainstalovaná aplikace. {0}", ex.Message));
        }
    }

    private static BitmapImage? LoadBitmap(string path, int decodeWidth)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            if (decodeWidth > 0)
                bmp.DecodePixelWidth = decodeWidth;
            bmp.UriSource = new Uri(Path.GetFullPath(path));
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static string TransportLabel(string? transport)
    {
        if (transport == null) return "";
        if (transport == "Bluetooth" || transport == "BLE") return "BT";
        if (transport == "Tailscale") return "Tailscale";
        if (transport == "LAN") return "LAN";
        return transport;
    }
}
