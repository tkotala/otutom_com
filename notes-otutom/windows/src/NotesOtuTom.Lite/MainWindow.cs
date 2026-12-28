using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using NotesOtuTom.Core;
using QRCoder;

namespace NotesOtuTom.Lite;

/// <summary>Jediné okno Lite: založení kanálu, adresa pro prohlížeč a sdílené položky. Vzor je Android CastPanel.</summary>
public sealed class MainWindow : Window
{
    private readonly CastHub _hub;
    private readonly StackPanel _start = new(), _room = new(), _info = new(), _items = new();
    private readonly WrapPanel _tabs = new();
    private readonly TextBox _password, _text;
    private readonly Button _open;
    private readonly TextBlock _error, _empty, _status;
    private readonly Dictionary<string, Card> _cards = new();
    private int _selected;
    private string _shownInfo = "";
    private bool _pending;

    private sealed class Card
    {
        public required Border View;
        public string Key = "";
        public long Order;
        public bool Editing;
    }

    internal int CardCount => _items.Children.Count;

    public MainWindow(CastHub hub)
    {
        _hub = hub;
        Title = "Notes OtuTom Lite";
        Width = 520;
        Height = 760;
        MinWidth = 340;
        MinHeight = 420;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 16;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SetResourceReference(BackgroundProperty, "BgBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");

        _status = new TextBlock { Foreground = new SolidColorBrush(Color.FromRgb(0xC9, 0xD3, 0xDC)), FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis };
        var title = new TextBlock { Text = Lang.T("Vysílání"), FontSize = 20, FontWeight = FontWeights.Bold, Foreground = Brushes.White };
        var head = new Border { Padding = new Thickness(18, 12, 18, 12), Child = new StackPanel { Children = { title, _status } } };
        head.SetResourceReference(Border.BackgroundProperty, "NavBrush");

        _password = Input(Lang.T("Heslo nebo PIN"));
        _password.KeyDown += (_, e) => { if (e.Key == Key.Enter) _ = OpenChannel(_password.Text); };
        _open = Btn(Lang.T("Připojit"), "BaseButton", () => _ = OpenChannel(_password.Text));
        _error = Label("", "DangerBrush");
        _error.Visibility = Visibility.Collapsed;
        _start.Children.Add(Boxed(new StackPanel
        {
            Children =
            {
                Label(Lang.T("Sdílejte text, odkazy a soubory ve stejné síti. Kdo zadá stejné heslo, vidí totéž: další Lite, telefon s Notes OtuTom i obyčejný prohlížeč.")),
                Gap(14), Bold(Lang.T("Heslo nebo PIN (nejméně 6 znaků)")), Gap(6), _password, _error, Gap(12),
                Btn(Lang.T("Náhodný PIN"), "OutlineButton", () => _password.Text = RandomPin()), Gap(8), _open,
            }
        }));
        _start.Children.Add(Label(Lang.T("Autor: OtuTom, notes.otutom.com · Licence Apache 2.0"), "Text2Brush", 14));

        _text = Input(Lang.T("Text nebo odkaz"));
        _text.AcceptsReturn = true;
        _text.TextWrapping = TextWrapping.Wrap;
        _text.MinHeight = 84;
        _text.MaxHeight = 220;
        _text.MaxLength = Cast.MaxText;
        _text.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _text.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.Control) return;
            e.Handled = true;
            AddText();
        };
        _empty = Label(Lang.T("Zatím tu nic není. Co přidáte, uvidí všichni se stejným heslem."), "Text2Brush");
        _empty.TextAlignment = TextAlignment.Center;
        _empty.Margin = new Thickness(16, 28, 16, 0);
        _room.Children.Add(_tabs);
        _room.Children.Add(Boxed(_info));
        _room.Children.Add(Boxed(new StackPanel
        {
            Children = { Bold(Lang.T("Text nebo odkaz")), Gap(6), _text, Gap(10), Row(Btn(Lang.T("Přidat"), "BaseButton", AddText), Btn(Lang.T("Soubor"), "OutlineButton", PickFiles)) }
        }));
        _room.Children.Add(_empty);
        _room.Children.Add(_items);

        var body = new StackPanel { Margin = new Thickness(14), MaxWidth = 760, Children = { _start, _room } };
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body, Focusable = false };
        var root = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);
        root.Children.Add(scroll);
        Content = root;

        AllowDrop = true;
        DragOver += (_, e) =>
        {
            e.Effects = Current() != null && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        };
        Drop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] files) AddFiles(files); };
        Closing += (_, e) =>
        {
            CastHub.Channel? c = Current();
            if (c != null && _hub.Items(c).Count > 0 && !Ask(Lang.T("Ukončit vysílání? Obsah se z tohoto počítače smaže."))) e.Cancel = true;
        };
        // Změny chodí z pracovních vláken a po dávkách; překreslí se jednou.
        _hub.Changed += () =>
        {
            if (Volatile.Read(ref _pending)) return;
            Volatile.Write(ref _pending, true);
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () => { Volatile.Write(ref _pending, false); Refresh(); });
        };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => Refresh();
        timer.Start();
        Refresh();
        _password.Focus();
    }

    // ---------------------------------------------------------------- kanály

    private CastHub.Channel? Current()
    {
        List<CastHub.Channel> all = _hub.Channels();
        CastHub.Channel? c = all.Find(x => x.Number == _selected) ?? all.FirstOrDefault();
        if (c != null) _selected = c.Number;
        return c;
    }

    private static string RandomPin() => RandomNumberGenerator.GetInt32(100_000_000).ToString("D8");

    internal async Task OpenChannel(string password)
    {
        if (!_open.IsEnabled) return;
        string? problem = null;
        if (!Cast.PasswordOk(password)) problem = Lang.T("Heslo musí mít nejméně 6 znaků.");
        else
        {
            _open.IsEnabled = false;
            _open.Content = Lang.T("Připojuji…");
            try
            {
                CastHub.Channel? c = await Task.Run(() =>
                {
                    bool fresh = !_hub.IsRunning;
                    _hub.Start();
                    CastHub.Channel? made = _hub.AddChannel(password);
                    if (made == null && fresh) _hub.Stop();
                    return made;
                });
                if (c == null) problem = Lang.T("Kanál s tímto heslem už běží.");
                else
                {
                    _selected = c.Number;
                    _password.Clear();
                }
            }
            catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or UnauthorizedAccessException)
            {
                problem = Lang.T("Vysílání nejde spustit: {0}", e.Message);
            }
            _open.IsEnabled = true;
            _open.Content = Lang.T("Připojit");
        }
        _error.Text = problem ?? "";
        _error.Visibility = problem == null ? Visibility.Collapsed : Visibility.Visible;
        if (problem != null && Current() != null) Say(problem);
        Refresh();
    }

    private void CloseChannel(CastHub.Channel c)
    {
        if (!Ask(Lang.T("Odpojit se od kanálu? Obsah se z tohoto počítače smaže."))) return;
        Task.Run(() =>
        {
            if (_hub.Channels().Count > 1) _hub.RemoveChannel(c);
            else _hub.Stop();
        });
    }

    // ---------------------------------------------------------------- překreslení

    internal void Refresh()
    {
        CastHub.Channel? c = Current();
        _start.Visibility = c == null ? Visibility.Visible : Visibility.Collapsed;
        _room.Visibility = c == null ? Visibility.Collapsed : Visibility.Visible;
        if (c == null)
        {
            _status.Text = Lang.T("Nepřipojeno");
            _shownInfo = "";
            _cards.Clear();
            _items.Children.Clear();
            return;
        }
        List<CastHub.Channel> all = _hub.Channels();
        List<string> urls = _hub.Urls(), people = _hub.People(c);
        _status.Text = people.Count == 0 ? Lang.T("Zatím nikdo není připojený") : Lang.T("Připojeno: {0}", string.Join(", ", people));
        _status.ToolTip = _status.Text;
        string info = c.Number + "|" + all.Count + "|" + string.Join(",", urls) + "|" + (people.Count == 0);
        if (info != _shownInfo)
        {
            if (!_shownInfo.StartsWith(c.Number + "|", StringComparison.Ordinal))
            {
                _cards.Clear();
                _items.Children.Clear();
            }
            _shownInfo = info;
            BuildInfo(c, all, urls, people.Count == 0);
        }
        RefreshItems(c);
    }

    private void BuildInfo(CastHub.Channel c, List<CastHub.Channel> all, List<string> urls, bool alone)
    {
        _tabs.Children.Clear();
        if (all.Count > 1)
        {
            foreach (CastHub.Channel o in all)
            {
                Button b = Btn(Lang.T("Kanál {0}", o.Number), o == c ? "BaseButton" : "OutlineButton", () => { _selected = o.Number; Refresh(); });
                b.Margin = new Thickness(0, 0, 8, 10);
                _tabs.Children.Add(b);
            }
        }
        _info.Children.Clear();
        _info.Children.Add(Label(Lang.T("V prohlížeči otevřete:"), "Text2Brush"));
        if (urls.Count == 0) _info.Children.Add(Label(Lang.T("Počítač není v místní síti."), "WarnBrush"));
        foreach (string url in urls.Take(3))
        {
            Button b = Btn(url, "TextButton", () => ShowQr(url).ShowDialog());
            b.HorizontalAlignment = HorizontalAlignment.Left;
            b.Padding = new Thickness(0);
            b.ToolTip = Lang.T("Ukázat QR kód");
            _info.Children.Add(b);
        }
        _info.Children.Add(Label(Lang.T("Heslo: {0}", c.Password)));
        if (alone) _info.Children.Add(Label(Lang.T("Když se ostatní nemohou připojit, povolte aplikaci v bráně Windows Firewall."), "Text2Brush", 14));
        _info.Children.Add(Gap(10));
        Button leave = Btn(Lang.T("Odpojit"), "OutlineButton", () => CloseChannel(c));
        _info.Children.Add(all.Count < Cast.MaxChannels ? Row(leave, Btn(Lang.T("Další kanál"), "TextButton", AskChannel)) : Row(leave));
    }

    private void RefreshItems(CastHub.Channel c)
    {
        List<Cast.Item> items = _hub.Items(c);
        var wanted = new List<Card>();
        foreach (Cast.Item i in items)
        {
            string id = Crypto.Hex(i.Id);
            int progress = i.Kind == Cast.KindFile ? _hub.Progress(c, i) : -1;
            bool ready = i.Kind != Cast.KindFile || _hub.FilePath(i) != null;
            string key = $"{i.Version}|{Crypto.Hex(i.Writer)}|{progress}|{ready}|{_hub.NeedsNetwork(c, i)}";
            if (!_cards.TryGetValue(id, out Card? card)) _cards[id] = card = new Card { View = Boxed(null) };
            // Rozepsaná úprava se nepřekresluje ani nepřesouvá, jinak by ztratila kurzor.
            if (!card.Editing)
            {
                card.Order = i.Time;
                if (card.Key != key) Fill(card, c, i, progress, ready);
                card.Key = key;
            }
            wanted.Add(card);
        }
        foreach (string gone in _cards.Where(e => !wanted.Contains(e.Value)).Select(e => e.Key).ToList())
        {
            _items.Children.Remove(_cards[gone].View);
            _cards.Remove(gone);
        }
        wanted = wanted.OrderByDescending(x => x.Order).ToList();
        for (int n = 0; n < wanted.Count; n++)
        {
            if (n < _items.Children.Count && ReferenceEquals(_items.Children[n], wanted[n].View)) continue;
            _items.Children.Remove(wanted[n].View);
            _items.Children.Insert(n, wanted[n].View);
        }
        _empty.Visibility = wanted.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Fill(Card card, CastHub.Channel c, Cast.Item i, int progress, bool ready)
    {
        var p = new StackPanel();
        var row = new List<UIElement>();
        if (i.Title.Length > 0) p.Children.Add(Bold(i.Title));
        string meta = i.Author + " · " + DateTimeOffset.FromUnixTimeMilliseconds(Math.Min(i.Time, 253_402_300_799_999)).LocalDateTime.ToString("d. M. H:mm");
        if (i.Kind == Cast.KindFile)
        {
            meta = Size(i.Size) + " · " + meta + (ready ? "" : progress < 0 ? (_hub.NeedsNetwork(c, i) ? Lang.T(" · čeká na stejnou síť (přes Bluetooth jen do 2 MB)") : Lang.T(" · čeká na stažení")) : $" · stahuje se {progress} %");
            if (ready) row.Add(Btn(Lang.T("Uložit jako…"), "TextButton", () => Save(i)));
        }
        else
        {
            bool link = CastHub.IsLink(i.Text);
            var body = new TextBox
            {
                Text = i.Text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0),
                Background = Brushes.Transparent, FontSize = 16, MaxHeight = 320, Padding = new Thickness(0),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, IsTabStop = false,
            };
            body.SetResourceReference(ForegroundProperty, link ? "LinkBrush" : "TextBrush");
            AutomationProperties.SetName(body, Lang.T("Text položky"));
            p.Children.Add(body);
            if (link) row.Add(Btn(Lang.T("Otevřít"), "TextButton", () => Process.Start(new ProcessStartInfo(i.Text.Trim()) { UseShellExecute = true })?.Dispose()));
            row.Add(Btn(Lang.T("Kopírovat"), "TextButton", () => Copy(i.Text)));
            row.Add(Btn(Lang.T("Upravit"), "TextButton", () => Edit(card, c, i)));
        }
        row.Add(Btn(Lang.T("Smazat"), "DangerTextButton", () => { if (Ask(Lang.T("Smazat všem?"))) Task.Run(() => _hub.Delete(c, i.Id)); }));
        p.Children.Add(Label(meta, "Text2Brush", 14));
        p.Children.Add(Row(row.ToArray()));
        card.View.Child = p;
    }

    /// <summary>Úprava se ukládá průběžně, ostatní ji vidí asi do sekundy.</summary>
    private void Edit(Card card, CastHub.Channel c, Cast.Item i)
    {
        card.Editing = true;
        TextBox box = Input(Lang.T("Upravit text"));
        box.AcceptsReturn = true;
        box.TextWrapping = TextWrapping.Wrap;
        box.MinHeight = 110;
        box.MaxHeight = 360;
        box.MaxLength = Cast.MaxText;
        box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        box.Text = i.Text;
        string saved = i.Text;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        void SaveNow()
        {
            timer.Stop();
            if (box.Text == saved) return;
            saved = box.Text;
            string text = saved;
            _hub.PutText(c, i.Id, i.Title, text);
        }
        timer.Tick += (_, _) => SaveNow();
        box.TextChanged += (_, _) => { timer.Stop(); timer.Start(); };
        card.View.Child = new StackPanel
        {
            Children = { box, Gap(6), Row(Btn(Lang.T("Hotovo"), "TextButton", () =>
            {
                SaveNow();
                card.Editing = false;
                card.Key = "";
                Refresh();
            })) }
        };
        box.Focus();
        box.CaretIndex = box.Text.Length;
    }

    // ---------------------------------------------------------------- akce

    private void AddText()
    {
        CastHub.Channel? c = Current();
        if (c == null || string.IsNullOrWhiteSpace(_text.Text)) return;
        if (_hub.PutText(c, null, "", _text.Text)) _text.Clear();
        Refresh();
    }

    private void PickFiles()
    {
        var d = new OpenFileDialog { Multiselect = true };
        if (d.ShowDialog(this) == true) AddFiles(d.FileNames);
    }

    private void AddFiles(string[] files)
    {
        CastHub.Channel? c = Current();
        if (c == null) return;
        Task.Run(() =>
        {
            foreach (string f in files)
            {
                string? problem = null;
                try
                {
                    using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    if (!_hub.PutFile(c, Path.GetFileName(f), "", s)) problem = Lang.T("kanál už neběží nebo je plný");
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { problem = e.Message; }
                if (problem != null) Dispatcher.BeginInvoke(() => Say(Lang.T("Soubor {0} nejde přidat: {1}", Path.GetFileName(f), problem)));
            }
        });
    }

    private void Save(Cast.Item i)
    {
        string? from = _hub.FilePath(i);
        if (from == null) return;
        // Název poslal někdo jiný: jen holé jméno bez cesty a zakázaných znaků.
        string name = string.Concat(i.Title.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch)).Trim(' ', '.');
        var d = new SaveFileDialog { FileName = name.Length == 0 ? "soubor" : name, Filter = Lang.T("Všechny soubory|*.*") };
        if (d.ShowDialog(this) != true) return;
        string to = d.FileName;
        Task.Run(() =>
        {
            try { File.Copy(from, to, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Dispatcher.BeginInvoke(() => Say(Lang.T("Uložení se nepovedlo: {0}", e.Message))); }
        });
    }

    private void Copy(string text)
    {
        try { Clipboard.SetText(text); }
        catch (System.Runtime.InteropServices.ExternalException) { Say(Lang.T("Schránku právě používá jiný program.")); }
    }

    private void AskChannel()
    {
        TextBox box = Input(Lang.T("Heslo nebo PIN"));
        box.Text = RandomPin();
        Window d = Popup(Lang.T("Další kanál"), new StackPanel { Children = { Label(Lang.T("Jiné heslo = jiný obsah (nejméně 6 znaků).")), Gap(8), box } });
        Button ok = Btn(Lang.T("Připojit"), "BaseButton", () => d.DialogResult = true);
        ok.IsDefault = true;
        ((StackPanel)d.Content).Children.Add(Gap(14));
        ((StackPanel)d.Content).Children.Add(ok);
        if (d.ShowDialog() == true) _ = OpenChannel(box.Text);
    }

    private Window ShowQr(string url)
    {
        using QRCodeData data = new QRCodeGenerator().CreateQrCode(url, QRCodeGenerator.ECCLevel.M);
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = new MemoryStream(new PngByteQRCode(data).GetGraphic(10));
        bmp.EndInit();
        var img = new Image { Source = bmp, Width = 280, Height = 280 };
        AutomationProperties.SetName(img, Lang.T("QR kód adresy {0}", url));
        return Popup(url, new StackPanel { Children = { img, Gap(10), Btn(Lang.T("Kopírovat adresu"), "OutlineButton", () => Copy(url)) } });
    }

    /// <summary>Samokontrola: dialog s QR kódem se musí dát sestavit i vykreslit.</summary>
    internal void CheckDialogs()
    {
        Window d = ShowQr("http://127.0.0.1:" + _hub.Port);
        d.Show();
        d.UpdateLayout();
        d.Close();
        Card card = _cards.Values.First(x => x.Key.Length > 0);
        CastHub.Channel c = Current()!;
        Edit(card, c, _hub.Items(c).First(i => i.Kind == Cast.KindText));
        UpdateLayout();
    }

    private Window Popup(string title, StackPanel content)
    {
        content.Margin = new Thickness(20);
        var d = new Window
        {
            Title = title, Content = content, SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize, FontFamily = FontFamily,
            FontSize = 16, MinWidth = 320, MaxWidth = 460, Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
        };
        d.SetResourceReference(BackgroundProperty, "BgBrush");
        d.SetResourceReference(ForegroundProperty, "TextBrush");
        d.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) d.Close(); };
        return d;
    }

    private bool Ask(string question) =>
        MessageBox.Show(this, question, Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    private void Say(string text) => MessageBox.Show(this, text, Title, MessageBoxButton.OK, MessageBoxImage.Information);

    // ---------------------------------------------------------------- prvky

    private static string Size(long n) => n < 1024 ? n + " B" : n < 1 << 20 ? (n / 1024.0).ToString("0.0") + " kB" : (n / 1048576.0).ToString("0.0") + " MB";

    private static TextBlock Label(string s, string? brush = null, double size = 16)
    {
        var t = new TextBlock { Text = s, FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) };
        if (brush != null) t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }

    private static TextBlock Bold(string s)
    {
        TextBlock t = Label(s);
        t.FontWeight = FontWeights.SemiBold;
        return t;
    }

    private static FrameworkElement Gap(double h) => new Border { Height = h };

    private static Button Btn(string text, string style, Action run)
    {
        var b = new Button { Content = text };
        b.SetResourceReference(StyleProperty, style);
        b.Click += (_, _) => run();
        return b;
    }

    private static TextBox Input(string name)
    {
        var t = new TextBox();
        t.SetResourceReference(StyleProperty, "InputBox");
        AutomationProperties.SetName(t, name);
        return t;
    }

    private static WrapPanel Row(params UIElement[] buttons)
    {
        var w = new WrapPanel();
        foreach (UIElement b in buttons)
        {
            if (b is Button x) x.Margin = new Thickness(0, 0, 8, 4);
            w.Children.Add(b);
        }
        return w;
    }

    private static Border Boxed(UIElement? child)
    {
        var b = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(16, 14, 16, 12), Margin = new Thickness(0, 0, 0, 12), Child = child };
        b.SetResourceReference(Border.BackgroundProperty, "CardBrush");
        return b;
    }
}
