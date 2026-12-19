using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NotesOtuTom.App.Views;
using NotesOtuTom.Core.Data;
using NotesOtuTom.Core.Engine;
using NotesOtuTom.Core.Net;

namespace NotesOtuTom.App.Views.Other;

/// <summary>
/// Nastavení podle Android obrazovky (MainActivity.buildSettings / Prefs.java):
/// profil, identita, síť, vlastní adresy, limity příloh a diagnostické logy.
/// </summary>
public sealed partial class SettingsView : UserControl
{
    private readonly Engine _engine;
    private readonly Prefs _prefs;
    private readonly Db _db;
    private readonly TextBox _nameBox = new();
    private readonly StackPanel _addressesPanel = new();
    private readonly TextBlock _imageLimitValue = new();
    private readonly TextBlock _fileLimitValue = new();
    private readonly TextBlock _storageValue = new();
    private readonly TextBlock _filesValue = new();
    private readonly TextBlock _logPathValue = new();

    public SettingsView(Engine engine)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _prefs = _engine.Prefs;
        _db = _engine.Db;

        Background = UiHelpers.Brush("BgBrush");
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 16;

        var panel = new StackPanel { Margin = new Thickness(20, 12, 20, 28) };
        BuildProfile(panel);
        BuildAppearance(panel);
        BuildStartScreen(panel);
        BuildIdentity(panel);
        BuildNetwork(panel);
        // Moje obvyklé IP (od 0.9.25 vždy vidět): zkoušejí se první a předávají se druhým zařízením.
        BuildCustomAddresses(panel);
        BuildAttachments(panel);
        BuildNotesSettings(panel);
        BuildTasks(panel);
        BuildQuiet(panel);
        BuildPlugins(panel);
        BuildDiagnostics(panel);
        BuildAbout(panel);

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = panel
        };

        // Hledání v Nastavení (jako Android): filtruje karty a řádky bez diakritiky a velikosti písmen.
        var filter = new SettingsFilter(panel);
        var none = new TextBlock
        {
            Text = "Nic neodpovídá hledanému textu.",
            FontSize = 16,
            Foreground = UiHelpers.Brush("Text2Brush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 24, 0, 0),
            Visibility = Visibility.Collapsed
        };
        var search = new TextBox
        {
            FontSize = 16,
            Padding = new Thickness(30, 6, 8, 6),
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = UiHelpers.Brush("CardBrush"),
            Foreground = UiHelpers.Brush("TextBrush"),
            BorderBrush = UiHelpers.Brush("DividerBrush"),
            ToolTip = "Hledat v nastavení"
        };
        var placeholder = new TextBlock
        {
            Text = "🔍  Hledat v nastavení",
            FontSize = 16,
            Foreground = UiHelpers.Brush("Text2Brush"),
            IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0)
        };
        search.TextChanged += (_, _) =>
        {
            placeholder.Text = search.Text.Length == 0 ? "🔍  Hledat v nastavení" : "🔍";
            bool any = filter.Apply(search.Text);
            none.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
            scroll.ScrollToTop();
        };
        var searchBox = new Grid { Margin = new Thickness(20, 12, 20, 4) };
        searchBox.Children.Add(search);
        searchBox.Children.Add(placeholder);
        var top = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(searchBox, Dock.Top);
        top.Children.Add(searchBox);
        DockPanel.SetDock(none, Dock.Top);
        top.Children.Add(none);
        top.Children.Add(scroll);
        Content = top;

        UpdateLimits();
        UpdateStorage();
        RenderAddresses();
        Loaded += (_, _) =>
        {
            UpdateStorage();
            if (string.IsNullOrEmpty(_nameBox.Text))
                _nameBox.Text = _prefs.Name();
        };
    }

    // ------------------------------------------------------------------ profil

    private void BuildProfile(StackPanel panel)
    {
        panel.Children.Add(OtherUi.Section("Profil"));

        var box = new StackPanel();
        box.Children.Add(new TextBlock
        {
            Text = "Jméno",
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiHelpers.Brush("TextBrush")
        });
        _nameBox.Text = _prefs.Name();
        _nameBox.Style = (Style)Application.Current.FindResource("InputBox");
        _nameBox.Margin = new Thickness(0, 8, 0, 0);
        _nameBox.ToolTip = "Vaše jméno";
        box.Children.Add(_nameBox);

        var save = UiHelpers.Button("Uložit jméno", "PrimaryButton", (_, _) =>
        {
            string name = _nameBox.Text.Trim();
            if (name.Length == 0)
            {
                Bus.Toast("Zadejte prosím jméno.");
                return;
            }
            try
            {
                _engine.RenameSelf(name);
                if (_prefs.Name() != name)
                    Bus.Toast("Jméno je příliš dlouhé.");
                else
                    Bus.Toast("Jméno změněno");
            }
            catch (Exception ex)
            {
                Bus.Toast("Chyba: " + ex.Message);
            }
        });
        save.HorizontalAlignment = HorizontalAlignment.Left;
        save.Margin = new Thickness(0, 10, 0, 6);
        box.Children.Add(save);
        panel.Children.Add(OtherUi.Card(box, padding: new Thickness(16, 12, 16, 12)));
    }

    // ------------------------------------------------------------------ vzhled

    private void BuildAppearance(StackPanel panel)
    {
        panel.Children.Add(OtherUi.Section("Vzhled"));
        var box = new StackPanel();
        box.Children.Add(HintRow("Barevné téma a velikost textů pro celou aplikaci."));
        box.Children.Add(OtherUi.Divider());
        box.Children.Add(OtherUi.ActionRow("Barevné téma", ThemeLabel(), ShowThemeDialog));
        box.Children.Add(OtherUi.Divider());
        box.Children.Add(OtherUi.ActionRow("Velikost písma", _prefs.FontPercent() + " %", ShowFontDialog));
        panel.Children.Add(OtherUi.Card(box));
    }

    private static TextBlock HintRow(string text) => new()
    {
        Text = text,
        FontSize = 12,
        Foreground = UiHelpers.Brush("Text2Brush"),
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 10, 0, 8)
    };

    private static readonly (string Key, string Label)[] ThemeOptions =
    {
        (Prefs.ThemeLight, "Světlý"),
        (Prefs.ThemeDark, "Tmavý"),
        (Prefs.ThemeSystem, "Podle systému")
    };

    private string ThemeLabel()
    {
        foreach ((string key, string label) in ThemeOptions)
            if (key == _prefs.Theme()) return label;
        return "Podle systému";
    }

    private void ShowThemeDialog()
    {
        int selected = Array.FindIndex(ThemeOptions, o => o.Key == _prefs.Theme());
        int pick = Dialogs.Pick(Window.GetWindow(this), "Barevné téma",
            ThemeOptions.Select(o => o.Label).ToList(), selected);
        if (pick < 0 || pick == selected) return;
        _prefs.SetTheme(ThemeOptions[pick].Key);
        Theme.Apply(_prefs);
        (Window.GetWindow(this) as NotesOtuTom.App.MainWindow)?.ReloadTheme();
        Bus.Toast("Vzhled změněn");
    }

    private void ShowFontDialog()
    {
        var values = Enumerable.Range(0, 13).Select(i => 80 + i * 10).ToList();
        int selected = values.IndexOf(_prefs.FontPercent());
        int pick = Dialogs.Pick(Window.GetWindow(this), "Velikost písma",
            values.Select(v => v + " %").ToList(), selected);
        if (pick < 0 || pick == selected) return;
        _prefs.SetFontPercent(values[pick]);
        foreach (Window w in Application.Current.Windows)
            App.ApplyFontScale(w);
        Bus.Toast("Velikost písma změněna");
        Reopen();
    }

    /// <summary>Znovu sestaví Nastavení (nové hodnoty v řádcích) – jako switchTab(TAB_SETTINGS).</summary>
    private void Reopen()
    {
        (Window.GetWindow(this) as NotesOtuTom.App.MainWindow)?.ReopenTab();
    }

    // ------------------------------------------------------------------ výchozí obrazovka

    /// <summary>
    /// Menu a úvodní obrazovka (0.9.30, jako Android): všechny položky menu nad čarou i pod ní;
    /// klepnutí = úvodní obrazovka, oko = skrýt, šipky = pořadí. Překresluje se jen karta.
    /// </summary>
    private void BuildStartScreen(StackPanel panel)
    {
        panel.Children.Add(OtherUi.Section("Menu a úvodní obrazovka"));
        var box = new StackPanel();
        FillMenuBox(box);
        panel.Children.Add(OtherUi.Card(box));
    }

    private void FillMenuBox(StackPanel box)
    {
        box.Children.Clear();
        List<MenuLayout.Entry> l = MenuItems.Layout(_engine);
        string start = _prefs.StartKey();
        string shown = MenuLayout.Start(l, start, _prefs.LastKey());
        bool last = start == MenuLayout.Last;
        void Changed()
        {
            FillMenuBox(box);
            (Window.GetWindow(this) as NotesOtuTom.App.MainWindow)?.PluginsChanged();
        }
        box.Children.Add(HintRow("Klepnutím na položku ji nastavíte jako úvodní obrazovku (domeček). Okem položku v menu skryjete, šipkami změníte pořadí, i přes zelenou čáru."));
        box.Children.Add(OtherUi.Divider());
        box.Children.Add(MenuRow(last, null, "Poslední otevřená" + (last ? " – " + MenuItems.Label(_engine, shown) : ""), false, () =>
        {
            _prefs.SetStartKey(MenuLayout.Last);
            Changed();
        }, null));
        for (int i = 0; i < l.Count; i++)
        {
            MenuLayout.Entry e = l[i];
            var tools = new StackPanel { Orientation = Orientation.Horizontal };
            if (MenuLayout.CanHide(e.Key))
                tools.Children.Add(NotesOtuTom.App.Views.Tasks.TaskUi.IconButton(e.Hidden ? "\uED1A" : "\uE890", e.Hidden ? "Ukázat v menu" : "Skrýt v menu", () =>
                {
                    _prefs.SetMenuHidden(MenuLayout.SetHidden(_prefs.MenuHidden(), e.Key, !e.Hidden));
                    Changed();
                }, "Text2Brush"));
            else
                tools.Children.Add(new Border { Width = 38 });
            Button up = NotesOtuTom.App.Views.Tasks.TaskUi.IconButton("\uE74A", "Posunout nahoru", () =>
            {
                _prefs.SetMenuOrder(MenuLayout.Move(l, e.Key, -1));
                Changed();
            }, "Text2Brush");
            Button down = NotesOtuTom.App.Views.Tasks.TaskUi.IconButton("\uE74B", "Posunout dolů", () =>
            {
                _prefs.SetMenuOrder(MenuLayout.Move(l, e.Key, 1));
                Changed();
            }, "Text2Brush");
            up.IsEnabled = i > 0;
            up.Opacity = i > 0 ? 1 : 0.3;
            down.IsEnabled = i < l.Count - 1;
            down.Opacity = i < l.Count - 1 ? 1 : 0.3;
            tools.Children.Add(up);
            tools.Children.Add(down);
            if (e.Key == MenuLayout.Line)
            {
                var line = new Grid();
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var bar = new Border { Height = 2, Background = new SolidColorBrush(Color.FromRgb(0x7C, 0xB3, 0x42)), Margin = new Thickness(34, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                System.Windows.Automation.AutomationProperties.SetName(bar, "Zelená čára");
                line.Children.Add(bar);
                tools.Children.RemoveAt(0);
                tools.Children.Insert(0, new Border { Width = 38 });
                Grid.SetColumn(tools, 1);
                line.Children.Add(tools);
                box.Children.Add(line);
                continue;
            }
            string key = e.Key;
            box.Children.Add(MenuRow(!last && key == shown, key, MenuItems.Label(_engine, key), e.Hidden,
                e.IsScreen ? () => { _prefs.SetStartKey(key); Changed(); } : null, tools));
        }
    }

    /// <summary>Řádek seznamu menu: domeček u úvodní obrazovky, ikona, název (skrytý šedě), nástroje vpravo.</summary>
    private Border MenuRow(bool isStart, string? key, string label, bool hidden, Action? click, FrameworkElement? tools)
    {
        var grid = new Grid { MinHeight = 44 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (isStart)
        {
            var home = new TextBlock { Text = "\uE80F", FontFamily = MenuItems.IconFont, FontSize = 18, Foreground = UiHelpers.Brush("AccentBrush"), VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(home, "Úvodní obrazovka");
            grid.Children.Add(home);
        }
        if (key != null)
        {
            FrameworkElement icon = MenuItems.Icon(_engine, key, UiHelpers.Brush(hidden ? "Text2Brush" : "TextBrush"), 20);
            icon.Margin = new Thickness(12, 0, 0, 0);
            icon.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(icon, 1);
            grid.Children.Add(icon);
        }
        var text = new TextBlock { Text = label, FontSize = 16, Foreground = UiHelpers.Brush(hidden ? "Text2Brush" : "TextBrush"), Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(text, 2);
        grid.Children.Add(text);
        if (tools != null)
        {
            tools.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(tools, 3);
            grid.Children.Add(tools);
        }
        var row = new Border { Background = Brushes.Transparent, Child = grid };
        if (click != null)
        {
            row.Cursor = System.Windows.Input.Cursors.Hand;
            row.MouseLeftButtonUp += (_, ev) =>
            {
                if (ev.Handled) return;
                click();
                ev.Handled = true;
            };
        }
        return row;
    }

    // ------------------------------------------------------------------ poznámky

    private void BuildNotesSettings(StackPanel panel)
    {
        panel.Children.Add(OtherUi.Section("Poznámky"));
        var box = new StackPanel();
        box.Children.Add(HintRow("Vzhled editoru poznámek. Poslední nadpis (H4) má stejnou velikost jako běžný text, "
            + "H3, H2 a H1 jsou postupně větší."));
        box.Children.Add(OtherUi.Divider());
        box.Children.Add(OtherUi.ActionRow("Velikost písma poznámky", _prefs.NoteFontSp() + " sp", () =>
        {
            int[] values = { 12, 14, 16, 18, 20, 22, 24, 26, 28 };
            int pick = Dialogs.Pick(Window.GetWindow(this), "Velikost písma poznámky",
                values.Select(v => v + " sp").ToList(), Array.IndexOf(values, _prefs.NoteFontSp()));
            if (pick < 0) return;
            _prefs.SetNoteFontSp(values[pick]);
            Reopen();
        }));
        box.Children.Add(OtherUi.Divider());
        box.Children.Add(OtherUi.ActionRow("Krok nadpisů", _prefs.NoteHeadingStep() + " sp",
            () => NoteSlider("Krok nadpisů", _prefs.NoteHeadingStep(), 1, 16, "sp", _prefs.SetNoteHeadingStep)));
        box.Children.Add(OtherUi.Divider());
        box.Children.Add(OtherUi.ActionRow("Mezera nad nadpisy", _prefs.NoteHeadingSpace() + " px",
            () => NoteSlider("Mezera nad nadpisy", _prefs.NoteHeadingSpace(), 0, 50, "px", _prefs.SetNoteHeadingSpace)));
        box.Children.Add(OtherUi.Divider());
        box.Children.Add(OtherUi.ActionRow("Mezera pod bloky", _prefs.NoteBlockSpace() + " px",
            () => NoteSlider("Mezera pod bloky", _prefs.NoteBlockSpace(), 0, 50, "px", _prefs.SetNoteBlockSpace)));
        panel.Children.Add(OtherUi.Card(box));
    }

    private void NoteSlider(string title, int value, int min, int max, string unit, Action<int> save)
    {
        int? v = Dialogs.Slider(Window.GetWindow(this), title, value, min, max, unit);
        if (v == null || v == value) return;
        save(v.Value);
        Reopen();
    }

    // ------------------------------------------------------------------ identita

    private void BuildIdentity(StackPanel panel)
    {
        panel.Children.Add(OtherUi.Section("Moje identita"));

        var box = new StackPanel();
        try
        {
            IdentityStore.Identity id = IdentityStore.Get(_prefs);
            box.Children.Add(new TextBlock
            {
                Text = "ID identity",
                FontSize = 12,
                Foreground = UiHelpers.Brush("Text2Brush")
            });
            box.Children.Add(MonoBox(id.Id, 13, false, new Thickness(0, 2, 0, 8)));
            box.Children.Add(new TextBlock
            {
                Text = "Otisk klíče",
                FontSize = 12,
                Foreground = UiHelpers.Brush("Text2Brush")
            });
            box.Children.Add(MonoBox(id.Fingerprint, 12, true, new Thickness(0, 2, 0, 8)));
        }
        catch (Exception ex)
        {
            box.Children.Add(new TextBlock
            {
                Text = "Identitu nelze načíst: " + ex.Message,
                FontSize = 13,
                Foreground = UiHelpers.Brush("DangerBrush"),
                TextWrapping = TextWrapping.Wrap
            });
        }
        box.Children.Add(UiHelpers.Hint("Porovnejte otisk při osobním setkání. Stejný otisk = stejné zařízení."));
        // Jako Android: Zobrazit QR a Sdílet pozvánku (na PC = zkopírovat do schránky).
        var buttons = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var qr = UiHelpers.Button("Zobrazit QR", "PrimaryButton", (_, _) =>
            (Window.GetWindow(this) as NotesOtuTom.App.MainWindow)?.OpenMyQr());
        qr.Margin = new Thickness(0, 0, 4, 0);
        var share = UiHelpers.Button("Sdílet pozvánku", "SecondaryButton", (_, _) =>
        {
            try
            {
                Clipboard.SetText(_engine.CreateInvite());
                Bus.Toast("Pozvánka zkopírována do schránky");
            }
            catch (Exception ex)
            {
                Bus.Toast(string.IsNullOrWhiteSpace(ex.Message) ? "Chyba" : ex.Message);
            }
        });
        share.ToolTip = "Zkopíruje pozvánku notesotutom://… do schránky.";
        share.Margin = new Thickness(4, 0, 0, 0);
        Grid.SetColumn(share, 1);
        buttons.Children.Add(qr);
        buttons.Children.Add(share);
        box.Children.Add(buttons);
        panel.Children.Add(OtherUi.Card(box, padding: new Thickness(16, 12, 16, 12)));
    }

    private static TextBox MonoBox(string text, double size, bool wrap, Thickness margin)
    {
        return new TextBox
        {
            Text = text,
            IsReadOnly = true,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Foreground = UiHelpers.Brush("TextBrush"),
            FontFamily = new FontFamily("Consolas"),
            FontSize = size,
            Padding = new Thickness(0),
            Margin = margin,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            IsReadOnlyCaretVisible = false
        };
    }

    // ------------------------------------------------------------------ síť

    private void BuildNetwork(StackPanel panel)
    {
        panel.Children.Add(OtherUi.Section("Síť"));

        var box = new StackPanel();
        box.Children.Add(OtherUi.ToggleRow("LAN a Tailscale",
            "TCP server a objevování na místní síti",
            _prefs.LanEnabled(), on =>
            {
                _prefs.SetLanEnabled(on);
                _engine.ApplySettings();
            }));
        box.Children.Add(OtherUi.Divider());
        box.Children.Add(OtherUi.ToggleRow("Bluetooth (BLE)",
            "BLE spojení; zprávy se zkoušejí doručit i přes Bluetooth",
            _prefs.BtEnabled(), on =>
            {
                _prefs.SetBtEnabled(on);
                _engine.ApplySettings();
            }));
        box.Children.Add(OtherUi.Divider());
        box.Children.Add(OtherUi.ToggleRow("Úsporný režim",
            "Méně časté objevování, nižší spotřeba baterie",
            _prefs.Eco(), on =>
            {
                _prefs.SetEco(on);
                _engine.ApplySettings();
            }));
        box.Children.Add(OtherUi.Divider());
        box.Children.Add(OtherUi.ToggleRow("Běh na pozadí",
            "Přijímat zprávy i při zavřené aplikaci",
            _prefs.ServiceEnabled(), on =>
            {
                // Windows: zapnuto = zavření okna jen schová do oznamovací oblasti a aplikace
                // se spouští po přihlášení; vypnuto = zavřením okna aplikace skončí.
                _prefs.SetServiceEnabled(on);
                try { NotesOtuTom.App.Services.AutoStart.Set(on); }
                catch (Exception ex) { LogStore.Warn("Settings", "autostart", ex); }
                Bus.Toast(on ? "Běh na pozadí zapnut" : "Běh na pozadí vypnut");
            }));
        box.Children.Add(OtherUi.Divider());
        box.Children.Add(OtherUi.ActionRow("Porty",
            $"TCP {_engine.Port} · objevování UDP {NetInfo.DiscoveryPort}",
            null, chevron: false));
        box.Children.Add(OtherUi.Divider());
        box.Children.Add(OtherUi.ActionRow("Aktivní spojení",
            _engine.ConnectionCount().ToString(), null, chevron: false));
        panel.Children.Add(OtherUi.Card(box));
    }

    // ------------------------------------------------------------------ vlastní adresy

    private void BuildCustomAddresses(StackPanel panel)
    {
        panel.Children.Add(OtherUi.Section("Moje obvyklé IP"));
        panel.Children.Add(UiHelpers.Hint(
            "Adresy, na kterých toto zařízení bývá (např. Tailscale 100.x nebo pevná IP doma). Při připojování se zkoušejí první "
            + "a předávají se druhým zařízením při párování a v místní síti."));

        var box = new StackPanel();
        box.Children.Add(new TextBlock
        {
            Text = "Adresy seřaďte podle priority. První se zkouší jako první.",
            FontSize = 12,
            Foreground = UiHelpers.Brush("Text2Brush"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 4)
        });
        _addressesPanel.Margin = new Thickness(0, 4, 0, 2);
        box.Children.Add(_addressesPanel);

        var add = UiHelpers.Button("Přidat adresu", "SecondaryButton", (_, _) => AddAddress());
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.Margin = new Thickness(0, 6, 0, 6);
        box.Children.Add(add);
        panel.Children.Add(OtherUi.Card(box, padding: new Thickness(16, 8, 16, 10)));
    }

    private void RenderAddresses()
    {
        _addressesPanel.Children.Clear();
        List<string> addresses = _prefs.CustomAddresses();
        if (addresses.Count == 0)
        {
            _addressesPanel.Children.Add(new TextBlock
            {
                Text = "Zatím žádné. Přidejte IP adresu, hostname nebo host:port.",
                FontSize = 14,
                Foreground = UiHelpers.Brush("Text2Brush"),
                Margin = new Thickness(0, 8, 0, 8)
            });
            return;
        }

        for (int i = 0; i < addresses.Count; i++)
        {
            string address = addresses[i];
            if (i > 0)
                _addressesPanel.Children.Add(OtherUi.Divider());

            var badge = new Border
            {
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(13),
                Background = UiHelpers.Brush("GreenLightBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = (i + 1).ToString(),
                    FontSize = 12,
                    FontWeight = FontWeights.Bold,
                    Foreground = UiHelpers.Brush("GreenDarkBrush"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextWrapping = TextWrapping.NoWrap
                }
            };
            var value = new TextBlock
            {
                Text = address,
                FontSize = 14,
                Foreground = UiHelpers.Brush("TextBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
                Margin = new Thickness(10, 0, 6, 0),
                ToolTip = address
            };
            var delete = new Button
            {
                Content = "🗑",
                Style = (Style)Application.Current.FindResource("IconButton"),
                Foreground = UiHelpers.Brush("DangerBrush"),
                ToolTip = "Smazat",
                FontSize = 16
            };
            System.Windows.Automation.AutomationProperties.SetName(delete, "Smazat adresu");
            delete.Click += (_, _) =>
            {
                _prefs.RemoveCustomAddress(address);
                _engine.ApplySettings();
                Bus.Toast("Adresa odebrána");
                RenderAddresses();
            };

            var grid = new Grid { Margin = new Thickness(0, 5, 0, 5) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(badge, 0);
            Grid.SetColumn(value, 1);
            Grid.SetColumn(delete, 2);
            grid.Children.Add(badge);
            grid.Children.Add(value);
            grid.Children.Add(delete);
            _addressesPanel.Children.Add(grid);
        }
    }

    private void AddAddress()
    {
        string? text = Dialogs.Prompt(Window.GetWindow(this), "Přidat adresu",
            "Zadejte hostname, IP adresu nebo host:port.", "");
        if (text is null) return;
        string value = text.Trim();
        if (value.Length == 0) return;
        if (NetInfo.ParseHostPort(value, NetInfo.DefaultPort) is null)
        {
            Bus.Toast("Neplatná adresa.");
            return;
        }
        if (!_prefs.AddCustomAddress(value))
        {
            Bus.Toast("Adresa už je v seznamu.");
            return;
        }
        _engine.ApplySettings();
        Bus.Toast("Adresa přidána");
        RenderAddresses();
    }

    // ------------------------------------------------------------------ přílohy

    private void BuildAttachments(StackPanel panel)
    {
        panel.Children.Add(OtherUi.Section("Přílohy"));
        panel.Children.Add(UiHelpers.Hint(
            "Strop pro odesílané přílohy. Obrázky se nad limit automaticky zmenší do JPEG; "
            + "ostatní soubory nad limit se odmítnou. Bez jednotky se zadává MB."));

        var box = new StackPanel();
        box.Children.Add(LimitRow("Limit obrázků", _imageLimitValue, () => EditLimit(true)));
        box.Children.Add(OtherUi.Divider());
        box.Children.Add(LimitRow("Limit ostatních příloh", _fileLimitValue, () => EditLimit(false)));
        box.Children.Add(OtherUi.Divider());
        box.Children.Add(OtherUi.ActionRow("Obnovit výchozí 1 MB",
            "Obrázky i ostatní přílohy zpět na 1 MB", () =>
            {
                _prefs.ResetAttachmentLimits();
                Bus.Toast("Limity příloh obnoveny na 1 MB");
                UpdateLimits();
            }));
        panel.Children.Add(OtherUi.Card(box));
    }

    private static Border LimitRow(string title, TextBlock valueBlock, Action click)
    {
        valueBlock.FontSize = 12;
        valueBlock.Foreground = UiHelpers.Brush("Text2Brush");
        valueBlock.TextWrapping = TextWrapping.Wrap;

        var col = new StackPanel();
        col.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 15,
            Foreground = UiHelpers.Brush("TextBrush"),
            TextWrapping = TextWrapping.Wrap
        });
        col.Children.Add(valueBlock);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(col, 0);
        grid.Children.Add(col);
        var arrow = new TextBlock
        {
            Text = "›",
            FontSize = 20,
            Foreground = UiHelpers.Brush("Text2Brush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
            TextWrapping = TextWrapping.NoWrap
        };
        Grid.SetColumn(arrow, 1);
        grid.Children.Add(arrow);

        var row = new Border
        {
            Padding = new Thickness(0, 10, 0, 10),
            Background = Brushes.Transparent,
            Cursor = System.Windows.Input.Cursors.Hand,
            Child = grid
        };
        row.MouseLeftButtonUp += (_, e) =>
        {
            if (e.ChangedButton != System.Windows.Input.MouseButton.Left) return;
            click();
            e.Handled = true;
        };
        return row;
    }

    private void UpdateLimits()
    {
        int image = _prefs.ImageLimit();
        int file = _prefs.FileLimit();
        _imageLimitValue.Text = LimitLabel(image, Prefs.DefaultImageLimit);
        _fileLimitValue.Text = LimitLabel(file, Prefs.DefaultFileLimit);
    }

    private static string LimitLabel(int bytes, int defaultBytes)
    {
        string label = Prefs.FormatAttachmentLimit(bytes);
        if (bytes == defaultBytes)
            label += " · výchozí 1 MB";
        return label;
    }

    private void EditLimit(bool image)
    {
        string title = image ? "Limit obrázků" : "Limit ostatních příloh";
        int current = image ? _prefs.ImageLimit() : _prefs.FileLimit();
        string? text = Dialogs.Prompt(Window.GetWindow(this), title,
            "Např. 1,5 MB nebo 800 kB", Prefs.FormatAttachmentLimit(current));
        if (text is null) return;
        long parsed = Prefs.ParseAttachmentLimit(text);
        if (parsed < Prefs.MinAttachmentLimit || parsed > Prefs.MaxAttachmentLimit)
        {
            Bus.Toast("Neplatná hodnota. Zadejte číslo a jednotku (kB, MB), např. 1,5 MB.");
            return;
        }
        if (image)
            _prefs.SetImageLimit((int)parsed);
        else
            _prefs.SetFileLimit((int)parsed);
        Bus.Toast("Limit příloh změněn");
        UpdateLimits();
    }

    // ------------------------------------------------------------------ diagnostika

    private void BuildDiagnostics(StackPanel panel)
    {
        panel.Children.Add(OtherUi.Section("Úložiště a diagnostika"));

        var box = new StackPanel();
        _storageValue.FontSize = 14;
        _storageValue.Foreground = UiHelpers.Brush("TextBrush");
        _storageValue.TextWrapping = TextWrapping.Wrap;
        _filesValue.FontSize = 12;
        _filesValue.Foreground = UiHelpers.Brush("Text2Brush");
        _filesValue.TextWrapping = TextWrapping.Wrap;
        box.Children.Add(new Border
        {
            Padding = new Thickness(0, 9, 0, 7),
            Child = new StackPanel { Children = { _storageValue, _filesValue } }
        });
        box.Children.Add(OtherUi.Divider());
        box.Children.Add(OtherUi.ToggleRow("Diagnostika",
            "Zapisovat diagnostické logy do souboru",
            _prefs.DiagnosticsEnabled(), on =>
            {
                _prefs.SetDiagnosticsEnabled(on);
                LogStore.OnDiagnosticsChanged(on);
                Bus.Toast(on ? "Diagnostické logy zapnuty" : "Diagnostické logy vypnuty");
            }));
        box.Children.Add(OtherUi.Divider());

        _logPathValue.Text = LogStore.LocationLabel();
        _logPathValue.FontSize = 12;
        _logPathValue.Foreground = UiHelpers.Brush("Text2Brush");
        _logPathValue.TextWrapping = TextWrapping.Wrap;
        var logHeader = new StackPanel { Margin = new Thickness(0, 9, 0, 5) };
        logHeader.Children.Add(new TextBlock
        {
            Text = "Diagnostické logy",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiHelpers.Brush("TextBrush")
        });
        logHeader.Children.Add(new TextBlock
        {
            Text = "Automatické diagnostické záznamy běhu a pádů aplikace",
            FontSize = 12,
            Foreground = UiHelpers.Brush("Text2Brush"),
            TextWrapping = TextWrapping.Wrap
        });
        box.Children.Add(logHeader);
        box.Children.Add(new Border
        {
            Padding = new Thickness(0, 0, 0, 8),
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock
                    {
                        Text = "Složka diagnostických logů",
                        FontSize = 12,
                        Foreground = UiHelpers.Brush("Text2Brush")
                    },
                    _logPathValue
                }
            }
        });
        box.Children.Add(OtherUi.Divider());
        box.Children.Add(OtherUi.ActionRow("Zobrazit log",
            "Otevřít poslední diagnostický log", ViewLog));
        box.Children.Add(OtherUi.Divider());
        box.Children.Add(OtherUi.ActionRow("Exportovat log",
            "Uložit poslední diagnostický log do souboru", ExportLog));
        box.Children.Add(OtherUi.Divider());
        box.Children.Add(OtherUi.ActionRow("Složka diagnostických logů", LogStore.LocationLabel(), () =>
        {
            string? text = Dialogs.Prompt(Window.GetWindow(this), "Složka diagnostických logů",
                "Relativní cesta v Dokumentech nebo úplná cesta, např. NotesOtuTom/Logy", _prefs.LogDir());
            if (text == null) return;
            _prefs.SetLogDir(text);
            LogStore.ResetTarget();
            LogStore.Log("Settings", "log dir = " + _prefs.LogDir());
            Bus.Toast("Složka diagnostických logů změněna");
            Reopen();
        }));
        box.Children.Add(OtherUi.Divider());
        box.Children.Add(OtherUi.ActionRow("Smazat všechna data",
            "Odstranit zařízení, skupiny, zprávy a identitu", ConfirmDeleteAll));
        panel.Children.Add(OtherUi.Card(box));
    }

    /// <summary>Jako Android confirmDeleteAll: zastavit síť, smazat DB, přílohy, nastavení a identitu, začít znovu.</summary>
    private void ConfirmDeleteAll()
    {
        if (!Dialogs.Confirm(Window.GetWindow(this), "Smazat všechna data",
                "Opravdu smazat všechna data? Tuto akci nelze vrátit.", "Smazat vše"))
            return;
        try
        {
            _engine.Stop();
            _db.ClearAll();
            string dir = AttachmentStore.AttachmentsDir();
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            string plugins = Path.Combine(Path.GetDirectoryName(_prefs.FilePath) ?? AppInfo.DataDir, "doplnky");
            if (Directory.Exists(plugins)) Directory.Delete(plugins, true);
            _prefs.Reset();
            IdentityStore.ResetCache();
            // Nové spuštění = úvodní průvodce jako po instalaci.
            string? exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, "--restart") { UseShellExecute = true });
            ((App)Application.Current).ExitApplication();
        }
        catch (Exception ex)
        {
            Bus.Toast("Chyba: " + ex.Message);
        }
    }

    private void UpdateStorage()
    {
        long files = 0;
        try { files = AttachmentStore.DirSize(AttachmentStore.AttachmentsDir()); }
        catch { }
        long dbSize = 0;
        try
        {
            string dir = Path.GetDirectoryName(_prefs.FilePath) ?? AppInfo.DataDir;
            string dbFile = Path.Combine(dir, "vatra.db");
            if (File.Exists(dbFile))
                dbSize = new FileInfo(dbFile).Length;
        }
        catch { }
        int messages = 0;
        try { messages = _db.CountMessages(); }
        catch { }
        _storageValue.Text =
            $"{AttachmentStore.HumanSize(files + dbSize)} dat, {messages} zpráv";
        _filesValue.Text = $"Přílohy: {AttachmentStore.HumanSize(files)}";
    }

    private void ViewLog()
    {
        string? file = LogStore.LatestFile();
        if (file is null || !File.Exists(file))
        {
            Bus.Toast("Zatím není co zobrazit.");
            return;
        }
        string text;
        try
        {
            text = File.ReadAllText(file);
            const int max = 400_000;
            if (text.Length > max)
                text = "… (zkráceno na posledních " + max.ToString() + " znaků) …\n"
                    + text[^max..];
        }
        catch (Exception ex)
        {
            Bus.Toast("Log nelze načíst: " + ex.Message);
            return;
        }

        Window? owner = Window.GetWindow(this);
        var win = new Window
        {
            Title = "Diagnostické logy – " + Path.GetFileName(file),
            Width = 860,
            Height = 620,
            MinWidth = 520,
            MinHeight = 360,
            WindowStartupLocation = owner is not null && owner.IsLoaded
                ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            ShowInTaskbar = false,
            Background = UiHelpers.Brush("BgBrush")
        };
        if (owner is not null && owner.IsLoaded)
            win.Owner = owner;

        var root = new DockPanel { Margin = new Thickness(16) };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        var copy = UiHelpers.Button("Kopírovat", "SecondaryButton", (_, _) =>
        {
            try
            {
                Clipboard.SetText(text);
                Bus.Toast("Zkopírováno do schránky");
            }
            catch (Exception ex)
            {
                Bus.Toast("Chyba: " + ex.Message);
            }
        });
        var close = UiHelpers.Button("Zavřít", "PrimaryButton", (_, _) => win.Close());
        close.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(copy);
        buttons.Children.Add(close);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);

        var viewer = new TextBox
        {
            Text = text,
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12,
            Background = UiHelpers.Brush("CardBrush"),
            Foreground = UiHelpers.Brush("TextBrush"),
            BorderBrush = UiHelpers.Brush("DividerBrush"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        root.Children.Add(viewer);
        win.Content = root;
        win.ShowDialog();
    }

    private void ExportLog()
    {
        string? file = LogStore.LatestFile();
        if (file is null || !File.Exists(file))
        {
            Bus.Toast("Zatím není co sdílet.");
            return;
        }
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Exportovat diagnostický log",
            FileName = Path.GetFileName(file),
            Filter = "Log soubory (*.log)|*.log|Všechny soubory (*.*)|*.*",
            OverwritePrompt = true
        };
        Window? owner = Window.GetWindow(this);
        bool? ok = owner is not null && owner.IsLoaded ? dlg.ShowDialog(owner) : dlg.ShowDialog();
        if (ok != true) return;
        try
        {
            File.Copy(file, dlg.FileName, true);
            Bus.Toast("Log uložen: " + dlg.FileName);
        }
        catch (Exception ex)
        {
            Bus.Toast("Export selhal: " + ex.Message);
        }
    }

    // ------------------------------------------------------------------ o aplikaci

    private void BuildAbout(StackPanel panel)
    {
        panel.Children.Add(OtherUi.Section("O aplikaci"));
        string version = AppInfo.VersionLabel;
        string aboutText =
            version + "\n\n"
            + "Malý, šifrovaný peer-to-peer messenger pro Windows, "
            + "bez Toru a bez internetových serverů. Komunikuje pouze přes místní LAN, "
            + "Tailscale a Bluetooth (BLE GATT).\n\n"
            + "Zprávy jsou end-to-end šifrované (ECDH P-256 + AES-GCM). Podpisy skupinových "
            + "příspěvků (ECDSA P-256) brání podvržení. Přílohy mají výchozí limit 1 MB; "
            + "v Nastavení lze zvlášť nastavit limit obrázků a ostatních příloh.\n\n"
            + $"Verze: {AppInfo.VersionName} (kód {AppInfo.VersionCode})\n\n"
            + "Licence: GNU GPL v3. Zdrojový kód je open source.\n\n"
            + "Web a stažení: https://notes.otutom.com/";

        var box = new StackPanel();
        box.Children.Add(OtherUi.ActionRow("O aplikaci Notes OtuTom",
            version + " · Licence GPLv3", () =>
            {
                Dialogs.Info(Window.GetWindow(this), "O aplikaci Notes OtuTom", aboutText);
            }));
        panel.Children.Add(OtherUi.Card(box));
        panel.Children.Add(UiHelpers.Hint(
            "NotesOtuTom nikdy neposílá data na internet. LAN, Tailscale a Bluetooth jen mezi vašimi zařízeními."));
    }
}
