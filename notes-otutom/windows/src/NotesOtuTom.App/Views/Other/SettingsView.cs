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
public sealed class SettingsView : UserControl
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
        BuildIdentity(panel);
        BuildNetwork(panel);
        BuildCustomAddresses(panel);
        BuildAttachments(panel);
        BuildDiagnostics(panel);
        BuildAbout(panel);

        Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = panel
        };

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
        string current = _prefs.Theme();
        var box = new StackPanel();
        box.Children.Add(new TextBlock
        {
            Text = "Barevné téma",
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiHelpers.Brush("TextBrush")
        });
        box.Children.Add(UiHelpers.Hint("Tmavý vzhled používá barvy s kontrastem WCAG AA."));
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 10, 0, 8)
        };
        (string Key, string Label)[] options =
        {
            (Prefs.ThemeLight, "Světlý"),
            (Prefs.ThemeDark, "Tmavý"),
            (Prefs.ThemeSystem, "Podle systému")
        };
        foreach ((string key, string label) in options)
        {
            string value = key;
            bool selected = current == key;
            var b = UiHelpers.Button(label, selected ? "PrimaryButton" : "SecondaryButton", (_, _) =>
            {
                _prefs.SetTheme(value);
                Theme.Apply(_prefs);
                (Window.GetWindow(this) as NotesOtuTom.App.MainWindow)?.ReloadTheme();
                Bus.Toast("Vzhled změněn");
            });
            b.Margin = new Thickness(0, 0, 8, 0);
            row.Children.Add(b);
        }
        box.Children.Add(row);
        panel.Children.Add(OtherUi.Card(box, padding: new Thickness(16, 12, 16, 12)));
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
                _prefs.SetServiceEnabled(on);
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
        panel.Children.Add(OtherUi.Section("Vlastní adresy"));
        panel.Children.Add(UiHelpers.Hint(
            "Adresy tohoto zařízení pro pozvánky a spojení. Ostatní je zkoušejí přednostně."));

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
                Text = "Zatím žádné vlastní adresy.",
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
        panel.Children.Add(OtherUi.Card(box));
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
