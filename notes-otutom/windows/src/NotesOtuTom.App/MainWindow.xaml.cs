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

    private readonly App _app;
    private readonly Engine _engine;
    private readonly Prefs _prefs;
    private readonly Db _db;

    private readonly Button[] _navButtons = new Button[5];
    private int _tab = TabDevices;
    private ChatView? _chat;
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
        try
        {
            Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/notesotutom.ico"),
                BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        }
        catch { }
        VersionLabel.Text = AppInfo.VersionLabel;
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
        _tickTimer.Start();

        BuildNav();
        int start = _prefs.EffectiveStartScreen();
        SwitchTab(start is 0 or 1 ? start : TabDevices);

        Closing += (_, e) =>
        {
            if (!_app.IsExiting)
            {
                e.Cancel = true;
                Hide();
                Bus.SetAppVisible(false);
            }
        };
        IsVisibleChanged += (_, _) => UpdateVisible();
        Activated += (_, _) => UpdateVisible();
        Deactivated += (_, _) => UpdateVisible();
        Loaded += (_, _) => UpdateVisible();
    }

    private void UpdateVisible()
    {
        bool visible = IsVisible && IsActive && WindowState != WindowState.Minimized;
        Bus.SetAppVisible(visible);
    }

    // ------------------------------------------------------------------ navigace

    private static readonly System.Windows.Media.FontFamily IconFont =
        new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private void BuildNav()
    {
        string[] labels = { "Zařízení", "Skupiny", "Poznámky", "Fronta", "Nastavení" };
        // Systémové ikony Windows 11 (Segoe Fluent Icons), na Windows 10 Segoe MDL2 Assets –
        // stejné kódy: Devices, People, QuickNote, Switch, Setting.
        string[] icons = { "\uE772", "\uE716", "\uE70B", "\uE8AB", "\uE713" };
        NavPanel.Children.Clear();
        for (int i = 0; i < labels.Length; i++)
        {
            int index = i;
            var content = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            content.Children.Add(new TextBlock
            {
                Text = icons[i],
                FontFamily = IconFont,
                FontSize = 18,
                Width = 30,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.NoWrap
            });
            var label = new TextBlock
            {
                Text = labels[i],
                FontSize = 16,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.NoWrap
            };
            content.Children.Add(label);
            var b = new Button
            {
                Content = content,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                FocusVisualStyle = null,
                Style = (Style)FindResource("BaseButton"),
                Background = Brushes.Transparent,
                Foreground = UiHelpers.Brush("TextBrush"),
                FontWeight = FontWeights.Normal,
                Padding = new Thickness(14, 10, 12, 10),
                Margin = new Thickness(0, 2, 0, 2)
            };
            b.Click += (_, _) => SwitchTab(index);
            _navButtons[i] = b;
            NavPanel.Children.Add(b);
        }
    }

    private void UpdateNavStyle()
    {
        for (int i = 0; i < _navButtons.Length; i++)
        {
            bool sel = i == _tab;
            _navButtons[i].Background = sel ? UiHelpers.Brush("AccentLightBrush") : Brushes.Transparent;
            _navButtons[i].Foreground = sel ? UiHelpers.Brush("AccentDarkBrush") : UiHelpers.Brush("TextBrush");
            _navButtons[i].FontWeight = sel ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    private void SwitchTab(int tab)
    {
        CloseChat();
        _tab = tab;
        if (tab == TabDevices || tab == TabGroups)
            _prefs.SetLastTab(tab);
        HeaderBorder.Visibility = Visibility.Visible;
        ContentHost.Children.Clear();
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
                HeaderTitle.Text = "Poznámky";
                HeaderInfo.ToolTip = "Poznámky a sešity se synchronizují přímo mezi zařízeními.";
                HeaderActions.Children.Clear();
                ContentHost.Children.Add(new NotesOtuTom.App.Views.Notes.NotesView(_engine));
                break;
            case TabQueue:
                HeaderTitle.Text = "Fronta";
                HeaderInfo.ToolTip = "Zprávy čekající na doručení.";
                HeaderActions.Children.Clear();
                ContentHost.Children.Add(new NotesOtuTom.App.Views.Other.QueueView(_engine));
                break;
            default:
                HeaderTitle.Text = "Nastavení";
                HeaderInfo.ToolTip = "Profil, síť, přílohy a diagnostika.";
                HeaderActions.Children.Clear();
                ContentHost.Children.Add(new NotesOtuTom.App.Views.Other.SettingsView(_engine));
                break;
        }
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
            Text = "Připravuje se",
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
        HeaderTitle.Text = "Zařízení";
        HeaderInfo.ToolTip = "Přidejte zařízení – vyhledáním v okolí, podle IP nebo QR kódem.";
        HeaderActions.Children.Clear();
        HeaderActions.Children.Add(UiHelpers.Button("+ Přidat zařízení", "PrimaryButton", (_, _) => OpenAddDeviceWindow()));

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        var list = new StackPanel { Margin = new Thickness(20, 16, 20, 24) };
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

        List<DataContact> devices = _db.GetDeviceList();
        if (devices.Count == 0)
        {
            list.Children.Add(BuildEmptyState("▤", "Zatím žádná zařízení",
                "Přidejte zařízení – vyhledáním v okolí, podle IP nebo QR kódem.",
                "Přidat zařízení", () => OpenAddDeviceWindow()));
            return;
        }

        foreach (DataContact c in devices)
            list.Children.Add(BuildDeviceRow(c));
    }

    private Border BuildPendingBanner(List<PendingRequest> reqs, List<DataContact> pendingOut)
    {
        var box = new StackPanel();
        if (reqs.Count > 0)
        {
            var header = new StackPanel { Orientation = Orientation.Horizontal };
            header.Children.Add(new TextBlock
            {
                Text = $"Žádosti o přidání ({reqs.Count})",
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = UiHelpers.Brush("AccentDarkBrush")
            });
            header.Children.Add(UiHelpers.InfoIcon("Druhé zařízení chce přidat toto zařízení. Přijměte nebo odmítněte."));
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
                Text = check == null
                    ? $"Zařízení {name} chce přidat toto zařízení."
                    : $"Kontrolní kód: {UiHelpers.GroupCode(check)}. "
                        + $"Musí souhlasit s kódem na zařízení {name}.",
                FontSize = 12,
                Foreground = UiHelpers.Brush("Text2Brush")
            });
            Grid.SetColumn(col, 1);
            row.Children.Add(col);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var decline = UiHelpers.Button("Odmítnout", "DangerTextButton", (_, _) =>
            {
                _engine.DeclineRequest(r.PeerId);
                RefreshCurrent();
            });
            decline.FontSize = 14;
            var accept = UiHelpers.Button("Přijmout", "SecondaryButton", (_, _) =>
            {
                string? check = Engine.QrCheckCode(IdentityStore.Get(_prefs).Pub, r.Pub);
                string message = check == null
                    ? "Druhé zařízení přidání jen potvrdí."
                    : $"Kontrolní kód: {UiHelpers.GroupCode(check)}\nMusí souhlasit s kódem na zařízení {name}.";
                if (!Dialogs.Confirm(this, $"Přidat {name}?", message, "Přidat", "Odmítnout"))
                    return;
                _engine.AcceptRequest(r.PeerId);
                RefreshCurrent();
            });
            accept.FontSize = 14;
            accept.Padding = new Thickness(12, 6, 12, 6);
            accept.MinHeight = 34;
            actions.Children.Add(decline);
            actions.Children.Add(accept);
            Grid.SetColumn(actions, 2);
            row.Children.Add(actions);
            box.Children.Add(row);
        }
        if (pendingOut.Count > 0)
        {
            var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, reqs.Count > 0 ? 12 : 0, 0, 0) };
            header.Children.Add(new TextBlock
            {
                Text = $"Čeká na druhou stranu ({pendingOut.Count})",
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = UiHelpers.Brush("AccentDarkBrush")
            });
            header.Children.Add(UiHelpers.InfoIcon("Nechte protějšek naskenovat váš QR."));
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
                Text = "Čeká se na potvrzení protějškem.",
                FontSize = 12,
                Foreground = UiHelpers.Brush("Text2Brush")
            });
            Grid.SetColumn(col, 1);
            row.Children.Add(col);
            var cancel = UiHelpers.Button("Zrušit", "DangerTextButton", (_, _) =>
            {
                if (Dialogs.Confirm(this, "Zrušit", $"Zrušit čekající zařízení „{c.Name}“?", "Zrušit"))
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

    private Border BuildDeviceRow(DataContact c)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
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
            pills.Children.Add(UiHelpers.PillCustom("Odebráno", UiHelpers.Brush("DangerFillBrush"), Brushes.White));
        }
        else
        {
            string? ip = _engine.IpTransport(c.Id);
            pills.Children.Add(UiHelpers.Pill(ip ?? "IP", ip != null));
            pills.Children.Add(UiHelpers.Pill("BT", _engine.HasBleConnection(c.Id)));
        }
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
        return row;
    }

    private ContextMenu BuildDeviceMenu(DataContact c)
    {
        var menu = new ContextMenu();
        var rename = new MenuItem { Header = "Přejmenovat zařízení" };
        rename.Click += (_, _) =>
        {
            string? text = Dialogs.Prompt(this, "Přejmenovat zařízení", "Název zařízení", c.Name);
            if (!string.IsNullOrWhiteSpace(text))
            {
                _db.UpdateContactName(c.Id, text.Trim());
                RefreshCurrent();
            }
        };
        var info = new MenuItem { Header = "Zařízení" };
        info.Click += (_, _) => ShowDeviceInfo(c);
        var access = new MenuItem { Header = "Přístupy" };
        access.Click += (_, _) => AccessDialog.Show(this, _engine, c.Id);
        var delete = new MenuItem { Header = "Odebrat zařízení" };
        delete.Click += (_, _) =>
        {
            if (Dialogs.Confirm(this, "Odebrat zařízení",
                $"Odebrat zařízení {c.Name}? Historie zpráv bude smazána a zařízení ztratí přístup do společných skupin a sešitů.",
                "Odebrat"))
            {
                _engine.DeleteContact(c.Id);
                RefreshCurrent();
            }
        };
        menu.Items.Add(rename);
        menu.Items.Add(info);
        menu.Items.Add(access);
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
            FontSize = 56,
            Foreground = UiHelpers.Brush("DividerBrush"),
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
        HeaderTitle.Text = "Skupiny";
        HeaderInfo.ToolTip = "Vytvořte skupinu a pozvěte do ní zařízení.";
        HeaderActions.Children.Clear();
        HeaderActions.Children.Add(UiHelpers.Button("+ Nová skupina", "PrimaryButton", (_, _) => CreateGroupDialog()));

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        var list = new StackPanel { Margin = new Thickness(20, 16, 20, 24) };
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
            list.Children.Add(BuildEmptyState("◉", "Zatím žádné skupiny",
                "Vytvořte skupinu a pozvěte do ní zařízení.",
                "Nová skupina", () => CreateGroupDialog()));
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
            Text = string.IsNullOrEmpty(g.LastMessage) ? "Zatím žádné zprávy" : g.LastMessage!,
            FontSize = 13,
            Foreground = UiHelpers.Brush("Text2Brush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap
        });
        col.Children.Add(new TextBlock
        {
            Text = $"{g.MemberCount} členů",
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
                Text = $"{invited} pozvánek čeká",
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
        var members = new MenuItem { Header = "Členové" };
        members.Click += (_, _) => ShowGroupMembers(g.Id);
        var rename = new MenuItem { Header = "Přejmenovat skupinu" };
        rename.Click += (_, _) => RenameGroupFlow(g);
        var leave = new MenuItem { Header = "Opustit skupinu" };
        leave.Click += (_, _) =>
        {
            if (Dialogs.Confirm(this, "Opustit skupinu",
                $"Opustit skupinu {g.Name}? Místní historie bude smazána.", "Opustit"))
            {
                _engine.LeaveGroup(g.Id);
                RefreshCurrent();
            }
        };
        menu.Items.Add(members);
        menu.Items.Add(rename);
        menu.Items.Add(leave);
        row.ContextMenu = menu;
        return row;
    }

    private void RenameGroupFlow(DataGroup g)
    {
        string? text = Dialogs.Prompt(this, "Přejmenovat skupinu", "Název skupiny", g.Name);
        if (text == null) return;
        try
        {
            _engine.RenameGroup(g.Id, text);
            ShowToast("Skupina přejmenována");
            RefreshCurrent();
        }
        catch (Exception ex)
        {
            ShowToast(string.IsNullOrWhiteSpace(ex.Message) ? "Chyba" : ex.Message);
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
            Title = "Nová skupina",
            Width = 440,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            ShowInTaskbar = false,
            Background = UiHelpers.Brush("BgBrush")
        };
        var root = new StackPanel { Margin = new Thickness(20) };
        root.Children.Add(new TextBlock { Text = "Nová skupina", FontSize = 18, FontWeight = FontWeights.SemiBold });
        root.Children.Add(UiHelpers.Hint("Např. Sousedé, Práce, Tým"));
        var nameBox = new TextBox
        {
            Style = (Style)FindResource("InputBox"),
            Margin = new Thickness(0, 4, 0, 12)
        };
        root.Children.Add(nameBox);
        root.Children.Add(new TextBlock { Text = "Vyberte zařízení", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
        var contacts = _db.GetContacts();
        var boxes = new List<(string Id, CheckBox Box)>();
        if (contacts.Count == 0)
            root.Children.Add(UiHelpers.Hint("Nejdřív přidejte alespoň jedno zařízení."));
        var contactsPanel = new StackPanel { MaxHeight = 220 };
        var cs = new ScrollViewer { Content = contactsPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        foreach (DataContact c in contacts)
        {
            var cb = new CheckBox { Content = c.Name };
            boxes.Add((c.Id, cb));
            contactsPanel.Children.Add(cb);
        }
        root.Children.Add(cs);
        root.Children.Add(UiHelpers.Hint("Novému členovi se automaticky nahraje celá historie skupiny."));
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        var cancel = UiHelpers.Button("Zrušit", "TextButton", (_, _) => win.DialogResult = false);
        var create = UiHelpers.Button("Vytvořit skupinu", "PrimaryButton", (_, _) => win.DialogResult = true);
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
            ShowToast("Zadejte název skupiny.");
            return;
        }
        try
        {
            var selected = boxes.Where(x => x.Box.IsChecked == true).Select(x => x.Id).ToList();
            _engine.CreateGroup(name, selected);
            ShowToast("Skupina vytvořena");
            RefreshCurrent();
        }
        catch (Exception ex)
        {
            ShowToast("Chyba: " + ex.Message);
        }
    }

    // ------------------------------------------------------------------ chat

    private void OpenChat(string id, bool group)
    {
        CloseChat();
        HeaderBorder.Visibility = Visibility.Collapsed;
        ContentHost.Children.Clear();
        _chat = new ChatView(this, _engine, _prefs, _db, group, id);
        _chat.BackRequested += () =>
        {
            CloseChat();
            SwitchTab(_tab);
        };
        ContentHost.Children.Add(_chat);
    }

    private void CloseChat()
    {
        if (_chat is null) return;
        _chat.Deactivate();
        _chat = null;
        HeaderBorder.Visibility = Visibility.Visible;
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
                ShowToast("Otevření se nepovedlo: " + ex.Message);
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
                ShowToast("Zkopírováno do schránky");
            }
            catch (Exception ex)
            {
                ShowToast("Kopírování do schránky se nepovedlo: " + ex.Message);
            }
        });
    }

    private void OnAttachmentSave(AttachmentStore.AttachmentAction action)
    {
        RunOnUi(() =>
        {
            var dlg = new SaveFileDialog
            {
                Title = "Uložit jako…",
                FileName = string.IsNullOrWhiteSpace(action.Name) ? Path.GetFileName(action.Path) : action.Name,
                Filter = "Všechny soubory (*.*)|*.*"
            };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                File.Copy(action.Path, dlg.FileName, overwrite: true);
                ShowToast("Uloženo");
            }
            catch (Exception ex)
            {
                Dialogs.Info(this, "Chyba", "Uložení se nepovedlo.\n" + ex.Message);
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
        UpdateNetLabel();
        if (_chat != null)
        {
            _chat.Tick();
            return;
        }
        string rev = _db.UiRevision();
        if (rev != _lastUiRevision)
        {
            _lastUiRevision = rev;
            RefreshCurrent();
        }
    }

    private void UpdateNetLabel()
    {
        int count = _engine.ConnectionCount();
        NetLabel.Text = count > 0 ? $"Spojení: {count}" : "Běží · připraveno";
    }

    public void RefreshCurrent()
    {
        if (_chat != null) return;
        if (_tab == TabDevices || _tab == TabGroups)
            SwitchTab(_tab);
    }

    /// <summary>Po změně světlého/tmavého vzhledu znovu sestaví aktuální obrazovku.</summary>
    public void ReloadTheme()
    {
        BuildNav();
        SwitchTab(_tab);
    }

    public void ShowToast(string text)
    {
        ToastText.Text = text;
        ToastBorder.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Start();
    }
}
