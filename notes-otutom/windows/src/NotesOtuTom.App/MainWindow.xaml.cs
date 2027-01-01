using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NotesOtuTom.App.Views;
using NotesOtuTom.App.Views.Chat;
using NotesOtuTom.App.Views.Notes;
using NotesOtuTom.Core;
using NotesOtuTom.Core.Data;
using NotesOtuTom.Core.Engine;
using NotesOtuTom.Core.Net;
using NotesOtuTom.Core.Plugins;
using Microsoft.Win32;
using DataContact = NotesOtuTom.Core.Data.Contact;
using DataGroup = NotesOtuTom.Core.Data.Group;
using Member = NotesOtuTom.Core.Data.Member;

namespace NotesOtuTom.App;

public partial class MainWindow : Window
{
    private const int TabDevices = 0;
    private const int TabGroups = 1;
    private const int TabNotes = 2;
    private const int TabQueue = 3;
    private const int TabSettings = 4;
    private const int TabPlugin = 5;
    private const int TabTasks = 6;

    private readonly App _app;
    private readonly Engine _engine;
    private readonly Prefs _prefs;
    private readonly Db _db;

    /// <summary>Položky menu, které otevírají sekci (klíč MenuLayout → tlačítko).</summary>
    private readonly List<(string Key, Button Button)> _navItems = new();
    private int _tab = TabDevices;
    private ChatView? _chat;
    private NotesView? _notes;
    private NotesOtuTom.App.Views.Tasks.TasksView? _tasks;
    private NotesOtuTom.App.Views.Other.SettingsView? _settings;
    private NotesOtuTom.App.Views.Plugins.PluginView? _pluginView;
    private string? _pluginId;
    private Action? _fabAction;
    private Action<FrameworkElement>? _titleAction;
    private bool _narrow;
    /// <summary>Pod touto šířkou okna je menu vysouvací jako na mobilu (☰).</summary>
    private const double NarrowWidth = 760;
    private AddDeviceWindow? _addWindow;
    private string _lastUiRevision = "";
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly DispatcherTimer _tickTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    public MainWindow(App app, Engine engine, Prefs prefs)
    {
        _app = app;
        _engine = engine;
        _prefs = prefs;
        _db = engine.Db;
        InitializeComponent();
        UiHelpers.A11y(BackButton, Lang.T("Zpět"));
        HeaderTitle.Text = Lang.T("Zařízení");
        _main = this;
        try
        {
            Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/notesotutom.ico"),
                BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        }
        catch { }
        VersionLabel.Text = AppInfo.VersionLabel + "\nApache 2.0";
        Bus.Event += OnBus;
        AttachmentStore.OpenRequested += OnAttachmentOpen;
        AttachmentStore.ShareRequested += OnAttachmentShare;
        AttachmentStore.SaveRequested += OnAttachmentSave;

        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            ToastBorder.Visibility = Visibility.Collapsed;
        };
        _tickTimer.Tick += (_, _) => OnTick();

        AllowDrop = true;
        PreviewDragOver += (_, e) =>
        {
            if (DroppedPlugin(e) == null) return;
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        };
        PreviewDrop += (_, e) =>
        {
            if (DroppedPlugin(e) is not { } file) return;
            e.Handled = true;
            // Dotaz až po dokončení přetažení, jinak by držel okno Průzkumníka.
            Dispatcher.BeginInvoke(() => OpenPluginFile(file));
        };

        BuildNav();
        Fab.Content = new TextBlock { Text = "\uE710", FontFamily = IconFont, FontSize = 22, Foreground = Brushes.White };
        Fab.Click += (_, _) => _fabAction?.Invoke();
        MenuButton.Click += (_, _) => OpenDrawer();
        BackButton.Click += (_, _) =>
        {
            if (_settings != null) _settings.GoBack();
            else if (!BackToSettings()) _pluginView?.GoBack();
        };
        DrawerScrim.MouseLeftButtonUp += (_, _) => CloseDrawer();
        HeaderTitleBox.MouseLeftButtonUp += (_, _) => _titleAction?.Invoke(HeaderTitleBox);
        SizeChanged += (_, _) => ApplyResponsiveLayout();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            if (DrawerOverlay.Visibility == Visibility.Visible) { CloseDrawer(); e.Handled = true; }
            else if (SubPageHost.Children.Count > 0) { CloseSubPage(); e.Handled = true; }
            else if (_settings?.GoBack() == true || BackToSettings()) e.Handled = true;
        };
        OpenStart();

        Closing += (_, e) =>
        {
            if (!_app.IsExiting)
            {
                if (!_prefs.ServiceEnabled())
                {
                    // Běh na pozadí vypnutý: zavřením okna aplikace skončí (jako zastavená služba v Androidu).
                    e.Cancel = true;
                    _app.ExitApplication();
                    return;
                }
                e.Cancel = true;
                Hide();
                Bus.SetAppVisible(false);
            }
        };
        IsVisibleChanged += (_, _) => UpdateVisible();
        Activated += (_, _) => UpdateVisible();
        Deactivated += (_, _) => UpdateVisible();
        Loaded += (_, _) => UpdateVisible();
        _tickTimer.Start();
    }

    private void UpdateVisible()
    {
        bool visible = IsVisible && IsActive && WindowState != WindowState.Minimized;
        Bus.SetAppVisible(visible);
    }

    // ------------------------------------------------------------------ navigace

    private static readonly System.Windows.Media.FontFamily IconFont =
        new("Segoe Fluent Icons, Segoe MDL2 Assets");

    /// <summary>Položky menu v pořadí z Nastavení → Menu: nad zelenou čarou a pod ní (jako Android).</summary>
    private void BuildNav()
    {
        NavPanel.Children.Clear();
        NavPanelBottom.Children.Clear();
        _navItems.Clear();
        List<MenuLayout.Entry> layout = Views.Other.MenuItems.Layout(_engine);
        foreach (bool below in new[] { false, true })
        foreach (MenuLayout.Entry e in MenuLayout.Visible(layout, below))
        {
            Button b = NavButton(Views.Other.MenuItems.Glyph(e.Key), Views.Other.MenuItems.Label(_engine, e.Key));
            if (e.IsPlugin) SetPluginIcon(b, e.PluginId!);
            string key = e.Key;
            if (key == MenuLayout.Font)
            {
                b.Click += (_, _) => ShowFontDialog();
                if (b.Content is StackPanel fsp && fsp.Children[0] is TextBlock fglyph)
                    fglyph.Foreground = NavIcon;
            }
            else
            {
                b.Click += (_, _) => OpenKey(key);
                _navItems.Add((key, b));
            }
            (below ? NavPanelBottom : NavPanel).Children.Add(b);
        }
        UpdateNavStatus();
        UpdateNavStyle();
    }

    /// <summary>Ikona doplňku místo obecného glyfu. Vadná ikona nesmí zabránit otevření okna, zůstane glyf.</summary>
    private void SetPluginIcon(Button b, string id)
    {
        try
        {
            if (b.Content is not StackPanel row || row.Children[0] is not TextBlock glyph
                || _engine.Plugins.Get(id) is not { } p
                || Views.Plugins.PluginIcons.Get(p.Package, NavIcon) is not { } icon) return;
            icon.Margin = glyph.Margin;
            icon.Width = icon.Height = 24;
            // Obsazené místo WPF přepsat nedovolí (Children[0] = … vyhodí výjimku), proto odebrat a vložit.
            row.Children.RemoveAt(0);
            row.Children.Insert(0, icon);
        }
        catch (Exception ex)
        {
            LogStore.Warn("Doplňky", "ikona v menu: " + id, ex);
        }
    }

    /// <summary>Úvodní obrazovka podle Nastavení → Menu (i doplněk); když ji nejde otevřít, ukážou se Zařízení.</summary>
    private void OpenStart()
    {
        try
        {
            OpenKey(MenuLayout.Start(Views.Other.MenuItems.Layout(_engine), _prefs.StartKey(), _prefs.LastKey()));
        }
        catch (Exception ex)
        {
            LogStore.Warn("App", "úvodní obrazovka", ex);
            _pluginId = null;
            SwitchTab(TabDevices);
        }
    }

    /// <summary>Otevře položku menu podle klíče MenuLayout.</summary>
    private void OpenKey(string key)
    {
        if (MenuLayout.PluginOf(key, PluginRuntime.Overview) is { } id)
        {
            _pluginId = id;
            SwitchTab(TabPlugin);
        }
        else SwitchTab(TabOf(key));
    }

    private static int TabOf(string key) => key switch
    {
        MenuLayout.Groups => TabGroups,
        MenuLayout.Notes => TabNotes,
        MenuLayout.Tasks => TabTasks,
        MenuLayout.Settings => TabSettings,
        _ => TabDevices
    };

    /// <summary>Klíč MenuLayout otevřené sekce (Fronta patří k Zařízením).</summary>
    private string CurrentKey() => _tab switch
    {
        TabPlugin => MenuLayout.KeyOfPlugin(_pluginId, PluginRuntime.Overview),
        TabGroups => MenuLayout.Groups,
        TabNotes => MenuLayout.Notes,
        TabTasks => MenuLayout.Tasks,
        TabSettings => MenuLayout.Settings,
        _ => MenuLayout.Devices
    };

    private void ShowFontDialog()
    {
        var values = Enumerable.Range(0, 13).Select(i => 80 + i * 10).ToList();
        int selected = values.IndexOf(_prefs.FontPercent());
        int pick = Views.Dialogs.Pick(this, Lang.T("Velikost písma"), values.Select(v => v + " %").ToList(), selected);
        if (pick < 0 || pick == selected) return;
        _prefs.SetFontPercent(values[pick]);
        foreach (Window w in Application.Current.Windows)
            App.ApplyFontScale(w);
        Bus.Toast(Lang.T("Velikost písma změněna"));
        if (_tab == 4) SwitchTab(4);
    }

    private Button NavButton(string glyph, string text)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        content.Children.Add(new TextBlock
        {
            Text = glyph,
            FontFamily = IconFont,
            FontSize = 20,
            Width = 24,
            Margin = new Thickness(0, 0, 18, 0),
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.NoWrap
        });
        content.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 16,
            Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.NoWrap
        });
        var b = new Button
        {
            Content = content,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            FocusVisualStyle = null,
            Style = (Style)FindResource("NavItemButton"),
            Padding = new Thickness(20, 14, 20, 14)
        };
        System.Windows.Automation.AutomationProperties.SetName(b, text);
        return b;
    }

    private static readonly Brush NavSelectedBg = Frozen(Color.FromArgb(0x44, 0x7C, 0xB3, 0x42));
    private static readonly Brush NavIconSelected = Frozen(Color.FromRgb(0xC5, 0xE1, 0xA5));
    private static readonly Brush NavIcon = Frozen(Color.FromRgb(0xB8, 0xC4, 0xCF));
    private static readonly Brush NavOff = Frozen(Color.FromRgb(0x8F, 0xA3, 0xB5));

    private static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    /// <summary>Tečka u Zařízení: některá sada čeká na krok tady.</summary>
    private void UpdateNavDot()
    {
        if (_navItems.FirstOrDefault(n => n.Item1 == MenuLayout.Devices).Item2 is not { Content: StackPanel row } b) return;
        bool on = _engine.SetNeedsMe();
        if (on == row.Children.Count > 2) return;
        if (on) row.Children.Add(new System.Windows.Shapes.Ellipse { Width = 10, Height = 10, Fill = UiHelpers.Brush("DangerFillBrush"), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        else row.Children.RemoveAt(2);
        System.Windows.Automation.AutomationProperties.SetHelpText(b, on ? Lang.T("Sada čeká na potvrzení") : "");
    }

    private void UpdateNavStyle()
    {
        UpdateNavDot();
        string current = CurrentKey();
        foreach ((string key, Button b) in _navItems)
        {
            bool sel = key == current;
            // Vybraná položka: bílý tučný text (8:1) a světle zelená ikona na zeleném podkladu (jako Android).
            b.Background = sel ? NavSelectedBg : Brushes.Transparent;
            if (b.Content is StackPanel sp && sp.Children.Count >= 2 && sp.Children[1] is TextBlock label)
            {
                Brush tint = sel ? NavIconSelected : NavIcon;
                if (sp.Children[0] is TextBlock icon) icon.Foreground = tint;
                else if (sp.Children[0] is Viewbox { Child: Canvas { Children: [System.Windows.Shapes.Path path] } }) path.Fill = tint;
                label.FontWeight = sel ? FontWeights.Bold : FontWeights.Normal;
            }
        }
    }

    /// <summary>Hlavička menu (avatar, jméno, ID · spojení) a ikony LAN/BT: zelená = zde zapnuto a připraveno, spojení ukazují řádky zařízení.</summary>
    private void UpdateNavStatus()
    {
        string name = _prefs.Name();
        NavName.Text = name;
        NavAvatarHost.Child = UiHelpers.Avatar(name, 56);
        int n = _engine.ConnectionCount();
        NavStatus.Text = "ID " + NetInfo.ShortId(IdentityStore.Get(_prefs).Id)
            + (n > 0 ? Lang.T(" · spojení: {0}", n) : "");
        Brush green = UiHelpers.Brush("AccentBrush");
        LanIcon.Foreground = _engine.LanReady() ? green : NavOff;
        BtIcon.Foreground = _engine.BtReady() ? green : NavOff;
    }

    /// <param name="keep">Jen přestavění téže obrazovky: Nastavení zůstane na své podstránce.</param>
    private void SwitchTab(int tab, bool keep = false)
    {
        if (!keep)
        {
            NotesOtuTom.App.Views.Other.SettingsView.Reset();
            _fromSettings = false;
        }
        CloseChat();
        CloseAllSubPages();
        CloseDrawer();
        _tab = tab;
        if (tab != TabSettings && (tab != TabPlugin || _pluginId != null))
            _prefs.SetLastKey(CurrentKey());
        HeaderBorder.Visibility = Visibility.Visible;
        ContentHost.Children.Clear();
        _notes = null;
        _tasks = null;
        _settings = null;
        ClosePlugin();
        _titleAction = null;
        HeaderTitleBox.Cursor = null;
        HeaderTitleBox.ToolTip = null;
        HeaderSubtitle.Visibility = Visibility.Collapsed;
        HeaderInfo.Visibility = Visibility.Visible;
        SetFab(null, null);
        UpdateNavStyle();
        switch (tab)
        {
            case TabDevices:
                BuildDevicesPage();
                break;
            case TabGroups:
                BuildGroupsPage();
                break;
            case TabNotes:
                HeaderInfo.ToolTip = Lang.T("Poznámky a sešity se synchronizují přímo mezi zařízeními.");
                _notes = new NotesView(_engine);
                _notes.HeaderChanged += ApplyNotesHeader;
                _notes.EditorVisibleChanged += open =>
                {
                    // Editor má vlastní lištu (← Zpět) jako NoteActivity v Androidu.
                    HeaderBorder.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
                    Fab.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
                };
                _titleAction = anchor => _notes?.ShowNotebookChooser(anchor);
                HeaderTitleBox.Cursor = Cursors.Hand;
                ContentHost.Children.Add(_notes);
                ApplyNotesHeader();
                SetFab(Lang.T("Nová poznámka"), () => _notes?.NewNote());
                break;
            case TabTasks:
                HeaderInfo.Visibility = Visibility.Collapsed;
                _tasks = new NotesOtuTom.App.Views.Tasks.TasksView(_engine);
                _tasks.HeaderChanged += ApplyTasksHeader;
                ContentHost.Children.Add(_tasks);
                ApplyTasksHeader();
                break;
            case TabQueue:
                HeaderTitle.Text = Lang.T("Fronta zpráv");
                HeaderInfo.ToolTip = Lang.T("Zprávy čekající na doručení.");
                HeaderActions.Children.Clear();
                ContentHost.Children.Add(new NotesOtuTom.App.Views.Other.QueueView(_engine)
                    { OpenConversation = (id, g) => OpenChat(id, g) });
                break;
            case TabPlugin:
                if (_pluginId == null || (_pluginId == PluginRuntime.Overview ? PluginRuntime.OverviewPlugin() : _engine.Plugins.Get(_pluginId)) is not { Enabled: true } plugin)
                {
                    SwitchTab(TabDevices);
                    return;
                }
                HeaderInfo.Visibility = Visibility.Collapsed;
                HeaderActions.Children.Clear();
                HeaderTitle.Text = plugin.Package.SectionTitle;
                _pluginView = new NotesOtuTom.App.Views.Plugins.PluginView(_engine, _prefs, plugin);
                _pluginView.HeaderChanged += ApplyPluginHeader;
                _pluginView.Failed += () =>
                {
                    if (plugin.Package.Id != PluginRuntime.Overview)
                    {
                        OpenPluginList(_fromSettings);
                        return;
                    }
                    // Selhal samotný přehled: doplněk musí jít vypnout nebo odinstalovat i tak.
                    SwitchTab(TabSettings);
                    _settings?.Open(NotesOtuTom.App.Views.Other.SettingsView.PagePlugins);
                };
                _pluginView.SpaceChanged += () => SwitchTab(TabPlugin);
                ContentHost.Children.Add(_pluginView);
                break;
            default:
                HeaderInfo.ToolTip = Lang.T("Profil, síť, přílohy a diagnostika.");
                HeaderActions.Children.Clear();
                _settings = new NotesOtuTom.App.Views.Other.SettingsView(_engine);
                _settings.HeaderChanged += ApplySettingsHeader;
                ContentHost.Children.Add(_settings);
                ApplySettingsHeader();
                break;
        }
    }

    private void ApplySettingsHeader()
    {
        if (_settings is not { } view) return;
        HeaderTitle.Text = view.HeaderTitle;
        BackButton.Visibility = view.CanGoBack ? Visibility.Visible : Visibility.Collapsed;
        HeaderInfo.Visibility = view.CanGoBack ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ApplyTasksHeader()
    {
        if (_tasks is not { } view) return;
        HeaderTitle.Text = view.HeaderTitle;
        HeaderActions.Children.Clear();
        foreach ((string glyph, string label, Action run) in view.HeaderActions())
            HeaderActions.Children.Add(HeaderIcon(glyph, label, run));
        SetFab(Lang.T("Nový úkol"), view.Selecting ? null : view.AddNew);
    }

    /// <summary>Klepnutí na upozornění úkolu.</summary>
    public void OpenTask(string space, string id)
    {
        SwitchTab(TabTasks);
        _tasks?.Reveal(space, id);
    }

    /// <summary>Klepnutí na denní upozornění doplňku: jeho sekce.</summary>
    public void OpenPlugin(string id)
    {
        _pluginId = id;
        SwitchTab(TabPlugin);
    }

    /// <summary>Sekce Doplňky otevřená z Nastavení: Zpět vede do Nastavení na stejné místo.</summary>
    private bool _fromSettings;

    /// <summary>Sekce Doplňky rovnou na seznamu doplňků (Nastavení → Doplňky, selhání doplňku).</summary>
    public void OpenPluginList(bool fromSettings)
    {
        try { _engine.Plugins.SetLocal(PluginRuntime.Overview, "stav", """{"zalozka":"doplnky"}"""); }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { LogStore.Warn("Doplňky", "záložka přehledu", e); }
        _pluginId = PluginRuntime.Overview;
        _fromSettings = fromSettings;
        SwitchTab(TabPlugin, keep: fromSettings);
    }

    private bool LeadsToSettings => _fromSettings && _pluginId == PluginRuntime.Overview && _pluginView is { CanGoBack: false };

    private bool BackToSettings()
    {
        if (!LeadsToSettings) return false;
        _fromSettings = false;
        SwitchTab(TabSettings, keep: true);
        return true;
    }

    /// <summary>Klepnutí na záznam v přehledu Doplňky: ukáže ho jeho doplněk, Zpět se vrátí do přehledu.</summary>
    public void OpenPluginRecord(string id, string collection, string key)
    {
        _pluginId = id;
        SwitchTab(TabPlugin, keep: _fromSettings);
        if (_pluginView is not { } view) return;
        view.OpenRecordOnStart(collection, key);
        view.RecordClosed += () =>
        {
            _pluginId = PluginRuntime.Overview;
            SwitchTab(TabPlugin, keep: _fromSettings);
        };
    }

    /// <summary>Nastavení → Doplňky → Nastavení doplňku: sekce doplňku otevřená rovnou v jeho nastavení.</summary>
    public void OpenPluginSettings(string id)
    {
        _pluginId = id;
        SwitchTab(TabPlugin);
        _pluginView?.OpenSettingsOnStart();
    }

    /// <summary>Soubor doplňku z Průzkumníka, ze Sdílet nebo přetažený do okna.</summary>
    public void OpenPluginFile(string path)
    {
        if (NotesOtuTom.App.Views.Plugins.PluginSharing.IsPluginFile(path))
            NotesOtuTom.App.Views.Plugins.PluginSharing.InstallFromChat(this, _engine, path);
    }

    private static string? DroppedPlugin(DragEventArgs e)
        => (e.Data.GetData(DataFormats.FileDrop) as string[])?.FirstOrDefault(NotesOtuTom.App.Views.Plugins.PluginSharing.IsPluginFile);

    private void ClosePlugin()
    {
        _pluginView?.Close();
        _pluginView = null;
        BackButton.Visibility = Visibility.Collapsed;
    }

    /// <summary>Lišta otevřené obrazovky doplňku.</summary>
    private void ApplyPluginHeader()
    {
        if (_pluginView is not { } view) return;
        HeaderTitle.Text = view.HeaderTitle;
        HeaderSubtitle.Text = view.HeaderSubtitle;
        HeaderSubtitle.Visibility = view.HeaderSubtitle.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        BackButton.Visibility = view.CanGoBack || LeadsToSettings ? Visibility.Visible : Visibility.Collapsed;
        Action? title = view.TitleAction;
        _titleAction = title == null ? null : _ => title();
        HeaderTitleBox.Cursor = title == null ? null : Cursors.Hand;
        HeaderActions.Children.Clear();
        foreach ((string glyph, string label, Action run) in view.HeaderActions())
            HeaderActions.Children.Add(HeaderIcon(glyph, label, run));
        SetFab(view.Plus?.Label, view.Plus?.Run);
    }

    /// <summary>Lišta Poznámek z NotesView: „Sešit ▾“, počet a ikony jako Android.</summary>
    private void ApplyNotesHeader()
    {
        if (_notes is null || _tab != TabNotes) return;
        HeaderTitle.Text = _notes.HeaderTitle;
        HeaderSubtitle.Text = _notes.HeaderSubtitle;
        HeaderSubtitle.Visibility = Visibility.Visible;
        HeaderInfo.Visibility = Visibility.Collapsed;
        HeaderTitleBox.ToolTip = Lang.T("Vybrat sešit");
        HeaderActions.Children.Clear();
        foreach (var (glyph, tip, run) in _notes.HeaderActions())
        {
            Button? b = null;
            b = HeaderIcon(glyph, tip, () => run(b!));
            HeaderActions.Children.Add(b);
        }
    }

    /// <summary>Ikonové tlačítko lišty (Segoe Fluent Icons / MDL2) s popiskem.</summary>
    /// <summary>Zařízení s plusem (ic_device_add z Androidu); písmo ikon takový znak nemá.</summary>
    public const string DeviceAddIcon = "M15,1H5C3.9,1 3,1.9 3,3V21C3,22.1 3.9,23 5,23H12V21H5V19H12V17H5V5H15V10H17V3C17,1.9 16.1,1 15,1Z"
        + "M18,12H16V16H12V18H16V22H18V18H22V16H18Z";

    /// <summary>glyph = znak písma ikon, nebo tvar (začíná „M“ a má víc znaků).</summary>
    public static Button HeaderIcon(string glyph, string tooltip, Action action)
    {
        var b = new Button
        {
            Style = (Style)Application.Current.FindResource("IconButton"),
            Content = glyph.Length > 1
                ? new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse(glyph), Fill = UiHelpers.Brush("TextBrush"), Width = 18, Height = 20,
                    Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center
                }
                : new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = 18, VerticalAlignment = VerticalAlignment.Center },
            ToolTip = tooltip,
            MinWidth = 40,
            MinHeight = 40,
            Margin = new Thickness(2, 0, 0, 0),
            Foreground = UiHelpers.Brush("TextBrush")
        };
        UiHelpers.A11y(b, tooltip);
        b.Click += (_, _) => action();
        return b;
    }

    private void SetFab(string? tooltip, Action? action)
    {
        _fabAction = action;
        Fab.Visibility = action == null ? Visibility.Collapsed : Visibility.Visible;
        Fab.ToolTip = tooltip;
        if (tooltip != null) UiHelpers.A11y(Fab, tooltip);
    }

    // ------------------------------------------------------------------ úzké okno: vysouvací menu

    private void ApplyResponsiveLayout()
    {
        bool narrow = ActualWidth > 0 && ActualWidth < NarrowWidth;
        if (narrow == _narrow) return;
        _narrow = narrow;
        if (narrow)
        {
            RootGrid.Children.Remove(NavBorder);
            NavColumn.Width = new GridLength(0);
            DrawerHost.Child = NavBorder;
            MenuButton.Visibility = Visibility.Visible;
        }
        else
        {
            CloseDrawer();
            DrawerHost.Child = null;
            Grid.SetColumn(NavBorder, 0);
            RootGrid.Children.Insert(0, NavBorder);
            NavColumn.Width = new GridLength(260);
            MenuButton.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>Platí už při stavbě okna, kdy App.MainWin ještě není.</summary>
    private static MainWindow _main = null!;

    /// <summary>☰ pro chat, editor a podstránky s vlastní hlavičkou; vidět je jako hlavní ☰ jen v úzkém okně.</summary>
    public static Button MenuIcon()
    {
        Button b = HeaderIcon("\uE700", "Menu", _main.OpenDrawer);
        b.Margin = new Thickness(0, 0, 6, 0);
        b.SetBinding(VisibilityProperty, new System.Windows.Data.Binding(nameof(Visibility)) { Source = _main.MenuButton });
        return b;
    }

    private void OpenDrawer()
    {
        if (!_narrow) return;
        DrawerOverlay.Visibility = Visibility.Visible;
        var slide = new TranslateTransform(-300, 0);
        DrawerHost.RenderTransform = slide;
        slide.BeginAnimation(TranslateTransform.XProperty,
            new System.Windows.Media.Animation.DoubleAnimation(-300, 0, TimeSpan.FromMilliseconds(180)));
    }

    private void CloseDrawer()
    {
        DrawerOverlay.Visibility = Visibility.Collapsed;
    }

    // ------------------------------------------------------------------ podstránky Hledání a Štítky

    /// <summary>Podstránka přes lištu i obsah (obdoba samostatné aktivity v Androidu) s ← Zpět.</summary>
    private void OpenSubPage(string title, string? subtitle, UIElement view)
    {
        CloseDrawer();
        var page = new Grid { Background = UiHelpers.Brush("BgBrush") };
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var header = new Border
        {
            Background = UiHelpers.Brush("CardBrush"),
            BorderBrush = UiHelpers.Brush("DividerBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(10, 10, 12, 10)
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var back = HeaderIcon("\uE72B", Lang.T("Zpět"), CloseSubPage);
        back.Margin = new Thickness(0, 0, 8, 0);
        row.Children.Add(back);
        row.Children.Add(MenuIcon());
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock { Text = title, FontSize = 19, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.NoWrap });
        if (!string.IsNullOrWhiteSpace(subtitle))
            titles.Children.Add(new Emoji.Wpf.TextBlock { Text = subtitle, FontSize = 13, Foreground = UiHelpers.Brush("Text2Brush"), TextWrapping = TextWrapping.NoWrap });
        row.Children.Add(titles);
        header.Child = row;
        page.Children.Add(header);
        Grid.SetRow(view, 1);
        page.Children.Add(view);
        SubPageHost.Children.Add(page);
        SubPageHost.Visibility = Visibility.Visible;
    }

    private void CloseSubPage()
    {
        int n = SubPageHost.Children.Count;
        if (n > 0) SubPageHost.Children.RemoveAt(n - 1);
        if (SubPageHost.Children.Count == 0) SubPageHost.Visibility = Visibility.Collapsed;
    }

    private void CloseAllSubPages()
    {
        SubPageHost.Children.Clear();
        SubPageHost.Visibility = Visibility.Collapsed;
    }

    private string? ConvName(bool? group, string? convId)
    {
        if (string.IsNullOrEmpty(convId)) return null;
        return group == true ? _db.GetGroup(convId)?.Name : _db.GetContact(convId)?.Name;
    }

    /// <summary>Hledání (globální z lišty Skupin, nebo v chatu/skupině) – jako SearchActivity.</summary>
    public void OpenSearch(bool? group, string? convId, List<string>? filter = null)
    {
        var view = new NotesOtuTom.App.Views.Other.SearchView(_engine, group, convId, filter);
        view.OpenRequested += (peerId, groupId, noteId, msgId) =>
        {
            CloseAllSubPages();
            if (!string.IsNullOrEmpty(noteId))
            {
                SwitchTab(TabNotes);
                _notes?.OpenNoteById(noteId!);
            }
            else if (!string.IsNullOrEmpty(peerId))
            {
                OpenChat(peerId!, false, msgId);
            }
            else if (!string.IsNullOrEmpty(groupId))
            {
                OpenChat(groupId!, true, msgId);
            }
        };
        OpenSubPage(Lang.T("Hledat"), ConvName(group, convId), view);
    }

    /// <summary>Štítky chatu: okno filtru, Hotovo ukáže zprávy s vybranými štítky.</summary>
    public void OpenTags(bool group, string convId)
    {
        var filter = new List<string>();
        if (TagPicker.Filter(this, _db, NotesOtuTom.Core.Data.Db.TagScope(group, convId), filter) && filter.Count > 0)
            OpenSearch(group, convId, filter);
    }

    private void BuildPlaceholder(string title, string tooltip)
    {
        HeaderTitle.Text = title;
        HeaderInfo.ToolTip = tooltip;
        HeaderActions.Children.Clear();
        var box = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        box.Children.Add(new TextBlock
        {
            Text = Lang.T("Připravuje se"),
            FontSize = 22,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiHelpers.Brush("Text2Brush"),
            HorizontalAlignment = HorizontalAlignment.Center
        });
        box.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 14,
            Foreground = UiHelpers.Brush("DividerBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 0)
        });
        ContentHost.Children.Add(box);
    }

    // ------------------------------------------------------------------ stránka Zařízení

    private void BuildDevicesPage()
    {
        HeaderTitle.Text = Lang.T("Zařízení");
        HeaderInfo.ToolTip = Lang.T("Přidejte zařízení – vyhledáním v okolí, podle IP nebo QR kódem.");
        HeaderActions.Children.Clear();
        // Fronta (dřív v menu) je v liště Zařízení, jako v Androidu.
        HeaderActions.Children.Add(HeaderIcon("\uE8AB", Lang.T("Fronta zpráv"), () => SwitchTab(TabQueue)));
        SetFab(Lang.T("Přidat zařízení"), () => OpenAddDeviceWindow());

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        var list = new StackPanel { Margin = new Thickness(20, 16, 20, 92) };
        scroll.Content = list;
        ContentHost.Children.Add(scroll);
        RefreshDevices(list);
    }

    private void RefreshDevices(StackPanel? list = null)
    {
        if (list is null)
        {
            if (_tab != TabDevices || _chat != null) return;
            ContentHost.Children.Clear();
            BuildDevicesPage();
            return;
        }

        list.Children.Clear();
        List<PendingRequest> reqs = _db.GetPendingRequests();
        List<DataContact> pendingOut = _db.GetPendingContacts();
        if (reqs.Count > 0 || pendingOut.Count > 0)
            list.Children.Add(BuildPendingBanner(reqs, pendingOut));
        List<Engine.RosterInfo> rosters = _engine.GetRosters();
        foreach (Engine.RosterInfo r in rosters.Where(r => r.Open).OrderBy(r => r.Step == Engine.SetStep.Waiting))
            list.Children.Add(Views.Chat.RosterCard.Step(_engine, r, RefreshCurrent));

        List<DataContact> devices = _db.GetDeviceList();
        if (devices.Count == 0)
        {
            list.Children.Add(BuildEmptyState("\uE8EA", Lang.T("Zatím žádná zařízení"),
                Lang.T("Přidejte zařízení – vyhledáním v okolí, podle IP nebo QR kódem."),
                Lang.T("Přidat zařízení"), () => OpenAddDeviceWindow()));
            return;
        }

        list.Children.Add(BuildDevicesTabs());
        if (_setsTab)
        {
            BuildSets(list, rosters);
            return;
        }
        List<Engine.SetInfo> sets = _engine.GetDeviceSets();
        foreach (DataContact c in devices)
            list.Children.Add(BuildDeviceRow(c, sets));
    }

    /// <summary>V Zařízeních je otevřená záložka Sady.</summary>
    private bool _setsTab;

    /// <summary>Záložky Zařízení a Sady nad seznamem.</summary>
    private StackPanel BuildDevicesTabs()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        foreach (bool sets in new[] { false, true })
        {
            var b = UiHelpers.Button(sets ? Lang.T("Sady") : Lang.T("Zařízení"), sets == _setsTab ? "PrimaryButton" : "SecondaryButton", (_, _) =>
            {
                _setsTab = sets;
                RefreshCurrent();
            });
            b.Margin = new Thickness(0, 0, 8, 0);
            row.Children.Add(b);
        }
        return row;
    }

    /// <summary>Sady: která zařízení v nich jsou a co mají; klepnutí otevře detail.</summary>
    private void BuildSets(StackPanel list, List<Engine.RosterInfo> rosters)
    {
        SetFab(null, null);
        string selfId = IdentityStore.Get(_prefs).Id;
        foreach (Engine.SetInfo s in _engine.GetDeviceSets())
        {
            var col = new StackPanel();
            void Text(string text, double size, bool bold, string brush) => col.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = text, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, Foreground = UiHelpers.Brush(brush), TextWrapping = TextWrapping.Wrap
            });
            Text(s.Name, 17, true, "TextBrush");
            string devices = string.Join(", ", s.Devices.Where(d => !s.Waiting.Contains(d.Key)).Select(d => d.Key == selfId ? _prefs.Name() : d.Value));
            string items = string.Join(", ", s.Shares.Select(_db.GetGroup).OfType<DataGroup>().Select(g => ShareItems.Title(_engine, g)));
            if (devices.Length > 0) Text(devices, 14, false, "Text2Brush");
            if (s.Roster is { Step: not Engine.SetStep.Valid } step) Text(Views.Chat.RosterCard.Text(step), 14, false, "WarnBrush");
            if (items.Length > 0) Text(Lang.T("Mají: {0}", items), 16, false, "TextBrush");
            Border card = UiHelpers.Card(col);
            card.Cursor = Cursors.Hand;
            card.MouseLeftButtonUp += (_, _) =>
            {
                SetDialog.Show(this, _engine, s.Id);
                RefreshCurrent();
            };
            list.Children.Add(card);
        }
        foreach (Engine.RosterInfo r in rosters.Where(r => !r.Own && r.Inside))
            list.Children.Add(Views.Chat.RosterCard.Foreign(this, _engine, r, RefreshCurrent));
        var add = UiHelpers.Button("+ " + Lang.T("Nová sada"), "SecondaryButton", (_, _) =>
        {
            SetDialog.Create(this, _engine);
            RefreshCurrent();
        });
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.Margin = new Thickness(0, 10, 0, 0);
        list.Children.Add(add);
    }

    private Border BuildPendingBanner(List<PendingRequest> reqs, List<DataContact> pendingOut)
    {
        var box = new StackPanel();
        if (reqs.Count > 0)
        {
            var header = new StackPanel { Orientation = Orientation.Horizontal };
            header.Children.Add(new TextBlock
            {
                Text = Lang.T("Žádosti o přidání ({0})", reqs.Count),
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = UiHelpers.Brush("AccentDarkBrush")
            });
            header.Children.Add(UiHelpers.InfoIcon(Lang.T("Druhé zařízení chce přidat toto zařízení. Přijměte nebo odmítněte.")));
            box.Children.Add(header);
        }
        foreach (PendingRequest r in reqs)
        {
            string name = string.IsNullOrWhiteSpace(r.Name) ? NetInfo.ShortId(r.PeerId) : r.Name!;
            var row = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var av = UiHelpers.Avatar(name, 40);
            Grid.SetColumn(av, 0);
            row.Children.Add(av);
            var col = new StackPanel { Margin = new Thickness(10, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            string? check = Engine.QrCheckCode(IdentityStore.Get(_prefs).Pub, r.Pub);
            col.Children.Add(new Emoji.Wpf.TextBlock { Text = name, FontWeight = FontWeights.SemiBold });
            col.Children.Add(new TextBlock
            {
                // Jako Android: „X chce přidat toto zařízení. · kód 123 456“.
                Text = Lang.T("{0} chce přidat toto zařízení.{1}", name, (check == null ? "" : Lang.T(" · kód {0} {1}", check.Substring(0, 3), check.Substring(3)))),
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                Foreground = UiHelpers.Brush("Text2Brush")
            });
            Grid.SetColumn(col, 1);
            row.Children.Add(col);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var decline = UiHelpers.Button(Lang.T("Odmítnout"), "DangerTextButton", (_, _) =>
            {
                _engine.DeclineRequest(r.PeerId);
                RefreshCurrent();
            });
            decline.FontSize = 14;
            var accept = UiHelpers.Button(Lang.T("Přijmout"), "SecondaryButton", (_, _) =>
            {
                // Jako Android: přijetí bez dalšího dotazu – kontrolní kód je vidět přímo v řádku.
                _engine.AcceptRequest(r.PeerId);
                RefreshCurrent();
            });
            accept.FontSize = 14;
            accept.Padding = new Thickness(12, 6, 12, 6);
            accept.MinHeight = 34;
            actions.Children.Add(accept);
            actions.Children.Add(decline);
            Grid.SetColumn(actions, 2);
            row.Children.Add(actions);
            box.Children.Add(row);
        }
        if (pendingOut.Count > 0)
        {
            var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, reqs.Count > 0 ? 12 : 0, 0, 0) };
            header.Children.Add(new TextBlock
            {
                Text = Lang.T("Čeká na druhou stranu ({0})", pendingOut.Count),
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = UiHelpers.Brush("AccentDarkBrush")
            });
            header.Children.Add(UiHelpers.InfoIcon(Lang.T("Nechte protějšek naskenovat váš QR.")));
            box.Children.Add(header);
        }
        foreach (DataContact c in pendingOut)
        {
            var row = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var av = UiHelpers.Avatar(c.Name, 40);
            Grid.SetColumn(av, 0);
            row.Children.Add(av);
            var col = new StackPanel { Margin = new Thickness(10, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            col.Children.Add(new Emoji.Wpf.TextBlock { Text = c.Name, FontWeight = FontWeights.SemiBold });
            col.Children.Add(new TextBlock
            {
                Text = Lang.T("Čeká se na potvrzení protějškem."),
                FontSize = 12,
                Foreground = UiHelpers.Brush("Text2Brush")
            });
            Grid.SetColumn(col, 1);
            row.Children.Add(col);
            var cancel = UiHelpers.Button(Lang.T("Zrušit"), "DangerTextButton", (_, _) =>
            {
                if (Dialogs.Confirm(this, Lang.T("Zrušit"), Lang.T("Zrušit čekající zařízení „{0}“?", c.Name), Lang.T("Zrušit")))
                {
                    _engine.DeleteContact(c.Id);
                    RefreshCurrent();
                }
            });
            cancel.FontSize = 14;
            Grid.SetColumn(cancel, 2);
            row.Children.Add(cancel);
            box.Children.Add(row);
        }
        return new Border
        {
            Background = UiHelpers.Brush("GreenLightBrush"),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(16, 14, 16, 14),
            Margin = new Thickness(0, 0, 0, 12),
            Child = box
        };
    }

    private Border BuildDeviceRow(DataContact c, List<Engine.SetInfo> sets)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var av = UiHelpers.Avatar(c.Name, 48);
        av.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(av, 0);
        grid.Children.Add(av);

        var col = new StackPanel { Margin = new Thickness(12, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        col.Children.Add(new Emoji.Wpf.TextBlock
        {
            Text = c.Name,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap
        });
        var pills = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 5, 0, 0) };
        if (c.Removed())
        {
            pills.Children.Add(UiHelpers.PillCustom(Lang.T("Odebráno"), UiHelpers.Brush("DangerFillBrush"), Brushes.White));
        }
        else
        {
            string? ip = _engine.IpTransport(c.Id);
            pills.Children.Add(UiHelpers.Pill(ip ?? "IP", ip != null));
            pills.Children.Add(UiHelpers.Pill("BT", _engine.HasBleConnection(c.Id)));
        }
        string inSets = string.Join(", ", sets.Where(s => s.Devices.ContainsKey(c.Id) && !s.Waiting.Contains(c.Id)).Select(s => s.Name));
        if (inSets.Length > 0)
            pills.Children.Add(new Emoji.Wpf.TextBlock { Text = inSets, FontSize = 14, Foreground = UiHelpers.Brush("Text2Brush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) });
        col.Children.Add(pills);
        Grid.SetColumn(col, 1);
        grid.Children.Add(col);

        var right = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        right.Children.Add(new TextBlock
        {
            Text = UiHelpers.ListTime(c.LastMessageTime),
            FontSize = 12,
            Foreground = UiHelpers.Brush("Text2Brush"),
            HorizontalAlignment = HorizontalAlignment.Right
        });
        if (c.Unread > 0)
        {
            var badge = new Border
            {
                Background = UiHelpers.Brush("AccentBrush"),
                CornerRadius = new CornerRadius(10),
                MinWidth = 20,
                Height = 20,
                Padding = new Thickness(5, 0, 5, 0),
                Margin = new Thickness(0, 6, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Right,
                Child = new TextBlock
                {
                    Text = c.Unread > 99 ? "99+" : c.Unread.ToString(),
                    FontSize = 11,
                    FontWeight = FontWeights.Bold,
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            right.Children.Add(badge);
        }
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);
        Button detail = HeaderIcon("\uE946", Lang.T("Sady a přístupy"), () =>
        {
            AccessDialog.Show(this, _engine, c.Id);
            RefreshCurrent();
        });
        detail.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(detail, 3);
        grid.Children.Add(detail);

        var row = new Border
        {
            Background = UiHelpers.Brush("CardBrush"),
            BorderBrush = UiHelpers.Brush("DividerBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 11, 14, 11),
            Margin = new Thickness(0, 0, 0, 8),
            Cursor = Cursors.Hand,
            Child = grid
        };
        row.MouseLeftButtonUp += (_, _) => OpenChat(c.Id, false);
        row.ContextMenu = BuildDeviceMenu(c);
        row.ToolTip = Lang.T("Pravým tlačítkem další možnosti");
        return row;
    }

    private ContextMenu BuildDeviceMenu(DataContact c)
    {
        var menu = new ContextMenu();
        var rename = new MenuItem { Header = Lang.T("Přejmenovat zařízení") };
        rename.Click += (_, _) =>
        {
            string? text = Dialogs.Prompt(this, Lang.T("Přejmenovat zařízení"), Lang.T("Název zařízení"), c.Name);
            if (!string.IsNullOrWhiteSpace(text))
            {
                _db.UpdateContactName(c.Id, text.Trim());
                RefreshCurrent();
            }
        };
        var info = new MenuItem { Header = Lang.T("Adresy") };
        info.Click += (_, _) => ShowDeviceInfo(c);
        var access = new MenuItem { Header = Lang.T("Sady a přístupy") };
        access.Click += (_, _) =>
        {
            AccessDialog.Show(this, _engine, c.Id);
            RefreshCurrent();
        };
        var delete = new MenuItem { Header = Lang.T("Odebrat zařízení") };
        delete.Click += (_, _) =>
        {
            if (Dialogs.Confirm(this, Lang.T("Odebrat zařízení"),
                Lang.T("Odebrat zařízení {0}? Historie zpráv bude smazána a zařízení ztratí přístup do společných skupin a sešitů.", c.Name),
                Lang.T("Smazat")))
            {
                _engine.DeleteContact(c.Id);
                RefreshCurrent();
            }
        };
        menu.Items.Add(access);
        menu.Items.Add(info);
        menu.Items.Add(rename);
        menu.Items.Add(delete);
        return menu;
    }

    private void ShowDeviceInfo(DataContact c)
    {
        DeviceDialog.Show(this, _engine, c.Id);
    }

    private Border BuildEmptyState(string icon, string title, string hint, string buttonText, Action action)
    {
        var box = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(28, 60, 28, 60)
        };
        box.Children.Add(new TextBlock
        {
            Text = icon,
            FontFamily = UiHelpers.IconFont,
            FontSize = 56,
            Foreground = UiHelpers.Brush("Text2Brush"),
            HorizontalAlignment = HorizontalAlignment.Center
        });
        box.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 10, 0, 0)
        });
        box.Children.Add(new TextBlock
        {
            Text = hint,
            FontSize = 13,
            Foreground = UiHelpers.Brush("Text2Brush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 6, 0, 0),
            MaxWidth = 420
        });
        var b = UiHelpers.Button(buttonText, "PrimaryButton", (_, _) => action());
        b.HorizontalAlignment = HorizontalAlignment.Center;
        b.Margin = new Thickness(0, 18, 0, 0);
        box.Children.Add(b);
        return new Border
        {
            Background = UiHelpers.Brush("CardBrush"),
            BorderBrush = UiHelpers.Brush("DividerBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Child = box
        };
    }

    // ------------------------------------------------------------------ stránka Skupiny

    private void BuildGroupsPage()
    {
        HeaderTitle.Text = Lang.T("Skupiny");
        HeaderInfo.ToolTip = Lang.T("Vytvořte skupinu a pozvěte do ní zařízení.");
        HeaderActions.Children.Clear();
        HeaderActions.Children.Add(HeaderIcon("\uE721", Lang.T("Hledat"), () => OpenSearch(null, null)));
        SetFab(Lang.T("Nová skupina"), CreateGroupDialog);

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        var list = new StackPanel { Margin = new Thickness(20, 16, 20, 92) };
        scroll.Content = list;
        ContentHost.Children.Add(scroll);
        RefreshGroups(list);
    }

    private void RefreshGroups(StackPanel? list = null)
    {
        if (list is null)
        {
            if (_tab != TabGroups || _chat != null) return;
            ContentHost.Children.Clear();
            BuildGroupsPage();
            return;
        }
        list.Children.Clear();
        List<DataGroup> groups = _db.GetGroups(0);
        if (groups.Count == 0)
        {
            list.Children.Add(BuildEmptyState("\uE716", Lang.T("Zatím žádné skupiny"),
                Lang.T("Vytvořte skupinu a pozvěte do ní zařízení."),
                Lang.T("Nová skupina"), () => CreateGroupDialog()));
            return;
        }
        foreach (DataGroup g in groups)
            list.Children.Add(BuildGroupRow(g));
    }

    private Border BuildGroupRow(DataGroup g)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var av = UiHelpers.Avatar(g.Name, 48);
        av.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(av, 0);
        grid.Children.Add(av);

        var col = new StackPanel { Margin = new Thickness(12, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        col.Children.Add(new Emoji.Wpf.TextBlock
        {
            Text = g.Name,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap
        });
        col.Children.Add(new TextBlock
        {
            Text = string.IsNullOrEmpty(g.LastMessage) ? Lang.T("Zatím žádné zprávy") : g.LastMessage!,
            FontSize = 13,
            Foreground = UiHelpers.Brush("Text2Brush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap
        });
        col.Children.Add(new TextBlock
        {
            Text = Lang.T("{0} členů", g.MemberCount),
            FontSize = 11,
            Foreground = UiHelpers.Brush("Text2Brush")
        });
        int invited = 0;
        foreach (Member m in _db.GetActiveMembers(g.Id))
            if (m.Status == Protocol.MemberInvited) invited++;
        if (invited > 0)
        {
            col.Children.Add(new TextBlock
            {
                Text = Lang.T("{0} pozvánek čeká", invited),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = UiHelpers.Brush("WarnBrush")
            });
        }
        Grid.SetColumn(col, 1);
        grid.Children.Add(col);

        var right = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        right.Children.Add(new TextBlock
        {
            Text = UiHelpers.ListTime(g.LastMessageTime),
            FontSize = 12,
            Foreground = UiHelpers.Brush("Text2Brush"),
            HorizontalAlignment = HorizontalAlignment.Right
        });
        if (g.Unread > 0)
        {
            right.Children.Add(new Border
            {
                Background = UiHelpers.Brush("AccentBrush"),
                CornerRadius = new CornerRadius(10),
                MinWidth = 20,
                Height = 20,
                Padding = new Thickness(5, 0, 5, 0),
                Margin = new Thickness(0, 6, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Right,
                Child = new TextBlock
                {
                    Text = g.Unread > 99 ? "99+" : g.Unread.ToString(),
                    FontSize = 11,
                    FontWeight = FontWeights.Bold,
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            });
        }
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);

        var row = new Border
        {
            Background = UiHelpers.Brush("CardBrush"),
            BorderBrush = UiHelpers.Brush("DividerBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 16, 14, 16),
            Margin = new Thickness(0, 0, 0, 8),
            Cursor = Cursors.Hand,
            Child = grid
        };
        row.MouseLeftButtonUp += (_, _) => OpenChat(g.Id, true);

        var menu = new ContextMenu();
        var members = new MenuItem { Header = Lang.T("Členové") };
        members.Click += (_, _) => ShowGroupMembers(g.Id);
        var rename = new MenuItem { Header = Lang.T("Přejmenovat skupinu") };
        rename.Click += (_, _) => RenameGroupFlow(g);
        var leave = new MenuItem { Header = Lang.T("Opustit skupinu") };
        leave.Click += (_, _) =>
        {
            if (Dialogs.Confirm(this, Lang.T("Opustit skupinu"),
                Lang.T("Opustit skupinu {0}? Místní historie bude smazána.", g.Name), Lang.T("Opustit skupinu")))
            {
                _engine.LeaveGroup(g.Id);
                RefreshCurrent();
            }
        };
        menu.Items.Add(members);
        menu.Items.Add(rename);
        menu.Items.Add(leave);
        row.ContextMenu = menu;
        row.ToolTip = Lang.T("Pravým tlačítkem další možnosti");
        return row;
    }

    private void RenameGroupFlow(DataGroup g)
    {
        string? text = Dialogs.Prompt(this, Lang.T("Přejmenovat skupinu"), Lang.T("Název skupiny"), g.Name);
        if (text == null) return;
        try
        {
            _engine.RenameGroup(g.Id, text);
            ShowToast(Lang.T("Skupina přejmenována"));
            RefreshCurrent();
        }
        catch (Exception ex)
        {
            ShowToast(string.IsNullOrWhiteSpace(ex.Message) ? Lang.T("Chyba") : ex.Message);
        }
    }

    private void ShowGroupMembers(string groupId)
    {
        MembersDialogWindow.Show(this, _engine, groupId);
    }

    private void CreateGroupDialog()
    {
        var win = new Window
        {
            Title = Lang.T("Nová skupina"),
            Width = 440,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            ShowInTaskbar = false,
            Background = UiHelpers.Brush("BgBrush")
        };
        var root = new StackPanel { Margin = new Thickness(20) };
        root.Children.Add(new TextBlock { Text = Lang.T("Nová skupina"), FontSize = 18, FontWeight = FontWeights.SemiBold });
        var nameBox = new TextBox
        {
            Style = (Style)FindResource("InputBox"),
            Tag = Lang.T("Např. Sousedé, Práce, Tým"),
            Margin = new Thickness(0, 4, 0, 12)
        };
        root.Children.Add(new TextBlock { Text = Lang.T("Název skupiny"), FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 0) });
        root.Children.Add(nameBox);
        root.Children.Add(UiHelpers.Hint(Lang.T("Vytvořte skupinu a pozvěte do ní zařízení.")));
        root.Children.Add(new TextBlock { Text = Lang.T("Členové"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 4) });
        var contacts = _db.GetContacts();
        var boxes = new List<(string Id, CheckBox Box)>();
        if (contacts.Count == 0)
            root.Children.Add(UiHelpers.Hint(Lang.T("Nejdřív přidejte alespoň jedno zařízení.")));
        var contactsPanel = new StackPanel { MaxHeight = 220 };
        var cs = new ScrollViewer { Content = contactsPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        foreach (DataContact c in contacts)
        {
            var cb = new CheckBox { Content = c.Name };
            boxes.Add((c.Id, cb));
            contactsPanel.Children.Add(cb);
        }
        root.Children.Add(cs);
        root.Children.Add(UiHelpers.Hint(Lang.T("Novému členovi se automaticky nahraje celá historie skupiny.")));
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        var cancel = UiHelpers.Button(Lang.T("Zrušit"), "TextButton", (_, _) => win.DialogResult = false);
        // Jako Android: bez názvu dialog nezavírat (výběr členů zůstane).
        var create = UiHelpers.Button(Lang.T("Vytvořit skupinu"), "PrimaryButton", (_, _) =>
        {
            if (nameBox.Text.Trim().Length == 0)
            {
                ShowToast(Lang.T("Název skupiny"));
                nameBox.Focus();
                return;
            }
            win.DialogResult = true;
        });
        create.Margin = new Thickness(8, 0, 0, 0);
        row.Children.Add(cancel);
        row.Children.Add(create);
        root.Children.Add(row);
        win.Content = root;
        win.Loaded += (_, _) => nameBox.Focus();
        if (win.ShowDialog() != true) return;
        string name = nameBox.Text.Trim();
        if (name.Length == 0)
        {
            ShowToast(Lang.T("Zadejte název skupiny."));
            return;
        }
        try
        {
            var selected = boxes.Where(x => x.Box.IsChecked == true).Select(x => x.Id).ToList();
            DataGroup g = _engine.CreateGroup(name, selected);
            RefreshCurrent();
            OpenChat(g.Id, true);
        }
        catch (Exception ex)
        {
            ShowToast(Lang.T("Chyba: {0}", ex.Message));
        }
    }

    // ------------------------------------------------------------------ chat

    /// <summary>Doplněk, projekt úkolů a sešit nemají chat: místo prázdné konverzace otevřít přímo je.</summary>
    private bool OpenShared(string groupId)
    {
        if (_db.GetGroup(groupId) is not { } g || !(g.Notebook() || g.PluginSpace())) return false;
        CloseChat();
        CloseAllSubPages();
        CloseDrawer();
        if (g.Notebook())
        {
            _prefs.SetLastNotebook(g.Id);
            SwitchTab(TabNotes);
            return true;
        }
        List<string> ids = _db.GetPluginIds(g.Id);
        if (ids.Contains(NotesOtuTom.Core.Tasks.TaskItem.Plugin))
        {
            SwitchTab(TabTasks);
            return true;
        }
        string space = _db.PluginSpace(g.Id);
        var plugin = _engine.Plugins.List().FirstOrDefault(p => ids.Contains(p.Package.Id) || _db.PluginSpace(p.SpaceId) == space);
        OpenPlugin(plugin?.Package.Id ?? PluginRuntime.Overview);
        return true;
    }

    private void OpenChat(string id, bool group, string? jumpToMessage = null)
    {
        if (group && OpenShared(id)) return;
        CloseChat();
        CloseAllSubPages();
        CloseDrawer();
        HeaderBorder.Visibility = Visibility.Collapsed;
        SetFab(null, null);
        _notes = null;
        _tasks = null;
        _settings = null;
        ClosePlugin();
        ContentHost.Children.Clear();
        _chat = new ChatView(this, _engine, _prefs, _db, group, id);
        _chat.BackRequested += () =>
        {
            CloseChat();
            SwitchTab(_tab);
        };
        ContentHost.Children.Add(_chat);
        if (!string.IsNullOrEmpty(jumpToMessage)) _chat.JumpTo(jumpToMessage!);
    }

    private void CloseChat()
    {
        if (_chat is null) return;
        _chat.Deactivate();
        _chat = null;
        HeaderBorder.Visibility = Visibility.Visible;
    }

    /// <summary>Můj QR kód (pozvánka) – jako InviteDialogs.show v Androidu.</summary>
    public void OpenMyQr()
    {
        OpenAddDeviceWindow();
        _addWindow?.ShowMyQr();
    }

    public void OpenAddDeviceWindow(Engine.Pairing? initialPairing = null, string? peerId = null)
    {
        if (_addWindow is not null)
        {
            try
            {
                if (_addWindow.WindowState == WindowState.Minimized)
                    _addWindow.WindowState = WindowState.Normal;
                _addWindow.Activate();
            }
            catch { }
            return;
        }
        _addWindow = new AddDeviceWindow(this, _engine, _prefs, _db, initialPairing, peerId);
        _addWindow.Owner = this;
        _addWindow.Closed += (_, _) =>
        {
            string? peer = _addWindow?.ResultPeerId;
            _addWindow = null;
            if (_tab == TabDevices || _tab == TabGroups)
                RefreshCurrent();
            if (!string.IsNullOrEmpty(peer))
                OpenChat(peer!, false);
            Bus.SetAppVisible(IsVisible && IsActive);
        };
        _addWindow.Show();
    }

    // ------------------------------------------------------------------ události příloh

    private void OnAttachmentOpen(AttachmentStore.AttachmentAction action)
    {
        RunOnUi(() =>
        {
            try
            {
                Process.Start(new ProcessStartInfo(action.Path) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                ShowToast(Lang.T("Otevření se nepovedlo: {0}", ex.Message));
            }
        });
    }

    private void OnAttachmentShare(AttachmentStore.AttachmentAction action)
    {
        RunOnUi(() =>
        {
            try
            {
                if (action.Mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
                    || AttachmentStore.IsImage(action.Mime, action.Name))
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.UriSource = new Uri(Path.GetFullPath(action.Path));
                    bmp.EndInit();
                    bmp.Freeze();
                    Clipboard.SetImage(bmp);
                }
                else if (action.Mime.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
                    || action.Mime.Equals("application/json", StringComparison.OrdinalIgnoreCase)
                    || action.Mime.Equals("application/xml", StringComparison.OrdinalIgnoreCase))
                {
                    Clipboard.SetText(File.ReadAllText(action.Path));
                }
                else
                {
                    var files = new StringCollection();
                    files.Add(Path.GetFullPath(action.Path));
                    Clipboard.SetFileDropList(files);
                }
                ShowToast(Lang.T("Zkopírováno do schránky"));
            }
            catch (Exception ex)
            {
                ShowToast(Lang.T("Kopírování do schránky se nepovedlo: {0}", ex.Message));
            }
        });
    }

    private void OnAttachmentSave(AttachmentStore.AttachmentAction action)
    {
        RunOnUi(() =>
        {
            var dlg = new SaveFileDialog
            {
                Title = Lang.T("Uložit jako…"),
                FileName = string.IsNullOrWhiteSpace(action.Name) ? Path.GetFileName(action.Path) : action.Name,
                Filter = Lang.T("Všechny soubory (*.*)|*.*")
            };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                File.Copy(action.Path, dlg.FileName, overwrite: true);
                ShowToast(Lang.T("Uloženo"));
            }
            catch (Exception ex)
            {
                Dialogs.Info(this, Lang.T("Chyba"), Lang.T("Uložení se nepovedlo.\n{0}", ex.Message));
            }
        });
    }

    private void RunOnUi(Action action)
    {
        if (Dispatcher.CheckAccess())
            action();
        else
            Dispatcher.BeginInvoke(action);
    }

    // ------------------------------------------------------------------ Bus a timer

    private void OnBus(string kind, object? data)
    {
        switch (kind)
        {
            case Bus.TOAST:
                if (data is string toast)
                    ShowToast(toast);
                break;
            case Bus.REFRESH:
                UpdateNavDot();
                if (_chat != null) _chat.OnBusRefresh();
                else RefreshCurrent();
                break;
            case Bus.CONNECTION:
                UpdateNetLabel();
                if (_chat != null) _chat.OnBusConnection();
                else if (_tab == TabDevices) RefreshCurrent();
                break;
            case Bus.MESSAGE:
                if (data is string key && _chat != null && _chat.ConvKey == key)
                    _chat.OnBusMessage();
                else if (_chat == null)
                    RefreshCurrent();
                break;
            case Bus.TRANSFER:
                if (_chat != null) _chat.OnBusTransfer(data as string);
                break;
            case Bus.REQUEST:
                if (_chat != null)
                {
                    CloseChat();
                    SwitchTab(TabDevices);
                }
                else if (_tab != TabDevices)
                    SwitchTab(TabDevices);
                else
                    RefreshCurrent();
                break;
            case Bus.PAIR:
                if (data is Engine.Pairing p && !p.Initiator && p.Active() && _addWindow is null)
                    OpenAddDeviceWindow(p, p.PeerId);
                break;
            case Bus.OPEN_CONVERSATION:
                if (data is string conv && conv.Length > 2)
                {
                    bool isGroup = conv.StartsWith("g:");
                    if (isGroup || conv.StartsWith("c:"))
                        OpenChat(conv.Substring(2), isGroup);
                }
                break;
        }
    }

    private void OnTick()
    {
        if (_prefs.Onboarded() && IsActive) Views.Chat.MyDevices.Ask(this, _engine);
        UpdateNetLabel();
        if (_chat != null)
        {
            _chat.Tick();
            return;
        }
        _tasks?.Tick();
        string rev = _db.UiRevision();
        if (rev != _lastUiRevision)
        {
            _lastUiRevision = rev;
            RefreshCurrent();
        }
    }

    private void UpdateNetLabel()
    {
        UpdateNavStatus();
    }

    public void RefreshCurrent()
    {
        // Otevřená podstránka (Hledání/Štítky) se sama obnovuje; přestavba sekce by ji zavřela.
        if (_chat != null || SubPageHost.Children.Count > 0) return;
        if (_tab == TabDevices || _tab == TabGroups)
            SwitchTab(_tab);
    }

    /// <summary>Znovu sestaví právě otevřenou sekci (Nastavení po změně hodnoty).</summary>
    /// <summary>Doplněk přibyl z chatu; otevřený chat zůstane.</summary>
    public void PluginsChanged() => BuildNav();

    public void ReopenTab()
    {
        if (_chat != null || SubPageHost.Children.Count > 0) return;
        BuildNav();   // mohla přibýt nebo zmizet sekce doplňku
        SwitchTab(_tab, keep: true);
    }

    /// <summary>Po změně světlého/tmavého vzhledu znovu sestaví aktuální obrazovku.</summary>
    public void ReloadTheme()
    {
        BuildNav();
        SwitchTab(_tab, keep: true);
    }

    public void ShowToast(string text)
    {
        ToastText.Text = text;
        ToastBorder.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Start();
    }
}
