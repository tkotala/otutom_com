using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NotesOtuTom.App.Views.Notes;
using NotesOtuTom.Core;
using NotesOtuTom.Core.Engine;
using NotesOtuTom.Core.Plugins;

namespace NotesOtuTom.App.Views.Plugins;

/// <summary>
/// Sekce doplňku (PluginActivity.java): doplněk běží mimo vlákno okna, obrazovky vykreslí aplikace nativně.
/// Hlavičku, akce a plovoucí tlačítko ukazuje MainWindow.
/// </summary>
internal sealed class PluginView : UserControl
{
    public event Action? HeaderChanged;
    /// <summary>Doplněk neběží, sekci je třeba zavřít.</summary>
    public event Action? Failed;

    /// <summary>Doplněk přešel na jiná data, sekci je třeba otevřít znovu.</summary>
    public event Action? SpaceChanged;

    /// <summary>Uživatel zavřel záznam otevřený z přehledu Doplňky.</summary>
    public event Action? RecordClosed;

    /// <summary>Vestavěný přehled Doplňky: smí otevírat záznamy a spravovat doplňky.</summary>
    private readonly bool _overview;
    private (string Collection, string Key)? _openRecord;

    /// <summary>Po spuštění rovnou ukáže jeden záznam.</summary>
    public void OpenRecordOnStart(string collection, string key) => _openRecord = (collection, key);

    /// <summary>Víc ikon by v úzkém okně nenechalo místo názvu.</summary>
    private const int MaxIcons = 2;

    private readonly Engine _engine;
    private readonly Prefs _prefs;
    private readonly InstalledPlugin _plugin;
    private readonly PluginScreen _screen, _above, _below;
    private readonly StackPanel _content;
    private readonly Border _aboveBox, _belowBox;
    /// <summary>Obrazovka jako chat: nejnovější dole, drží u konce, dokud uživatel neodroluje.</summary>
    private bool _chat, _stick;
    /// <summary>Jiná hodnota odKonce = skočit na konec (odeslaná zpráva).</summary>
    private string _endKey = "";
    private readonly ScrollViewer _scroll;
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly Dictionary<int, double> _scrolls = new();
    private readonly object _queueLock = new();
    private Task _queue = Task.CompletedTask;
    private PluginRuntime? _runtime;
    private volatile bool _closed;
    private JsonElement _shown;
    private int _sent, _screenNo = -1;

    public bool CanGoBack { get; private set; }

    public PluginView(Engine engine, Prefs prefs, InstalledPlugin plugin)
    {
        (_engine, _prefs, _plugin) = (engine, prefs, plugin);
        _overview = plugin.Package.Id == PluginRuntime.Overview;
        // Dole místo, aby plovoucí tlačítko nezakrylo poslední řádek.
        var content = _content = new StackPanel { MaxWidth = 760, Margin = new Thickness(16, 16, 16, 88) };
        _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = content };
        _scroll.ScrollChanged += (_, e) =>
        {
            bool resized = e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0;
            if (!resized && e.VerticalChange != 0) _stick = _scroll.VerticalOffset >= _scroll.ScrollableHeight - 30;
            else if (resized && _chat && _stick) _scroll.ScrollToEnd();
        };
        var (above, below) = (new StackPanel { MaxWidth = 760 }, new StackPanel { MaxWidth = 760 });
        _aboveBox = Edge(above, new Thickness(0, 0, 0, 1));
        _belowBox = Edge(below, new Thickness(0, 1, 0, 0));
        DockPanel.SetDock(_aboveBox, Dock.Top);
        DockPanel.SetDock(_belowBox, Dock.Bottom);
        Content = new DockPanel { Children = { _aboveBox, _belowBox, _scroll } };
        FontSize = 16;
        _screen = new PluginScreen(content, NoteStyle.FromPrefs(prefs), Fire);
        _above = new PluginScreen(above, NoteStyle.FromPrefs(prefs), Fire);
        _below = new PluginScreen(below, NoteStyle.FromPrefs(prefs), Fire);
        _refresh.Tick += (_, _) =>
        {
            _refresh.Stop();
            if (_screenNo < 0) return;
            if (AdoptShared()) SpaceChanged?.Invoke();
            else Run(r => r.Render());
        };
        using (JsonDocument loading = JsonDocument.Parse("""[{"typ":"prazdno","text":"Načítání…"}]"""))
            _screen.Show(loading.RootElement.Clone(), 0, true);
        Bus.Event += OnBus;
        Run(r => r.Render());
        Loaded += OnFirstLoaded;
    }

    /// <summary>Pevný pruh nad nebo pod posuvným obsahem.</summary>
    private static Border Edge(StackPanel inner, Thickness line) => new()
    {
        Child = inner, Background = UiHelpers.Brush("CardBrush"), BorderBrush = UiHelpers.Brush("DividerBrush"), BorderThickness = line,
        Padding = new Thickness(16, 10, 16, 0), Visibility = Visibility.Collapsed
    };

    private static void ShowEdge(PluginScreen part, Border box, JsonElement specs, int answered, bool fresh)
    {
        bool any = specs.ValueKind == JsonValueKind.Array && specs.GetArrayLength() > 0;
        part.Show(specs, answered, fresh);
        box.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnFirstLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnFirstLoaded;
        Dispatcher.BeginInvoke(() =>
        {
            if (!_closed && (AdoptShared() || OfferShared())) SpaceChanged?.Invoke();
        });
    }

    /// <summary>Prostor doplňku; po sloučení ten společný, i když okno zůstalo otevřené.</summary>
    private string Space => _engine.Db.PluginSpace(_plugin.SpaceId);

    /// <summary>Bez vlastních dat doplněk rovnou ukáže data, která s námi někdo sdílí. true = přešel na ně.</summary>
    private bool AdoptShared() => !_overview && !_engine.Db.HasPluginData(Space, _plugin.Package.Id)
        && _engine.OtherPluginSpace(Space, _plugin.Package.Id) is { } g && UseSpace(g.Id);

    /// <summary>Vlastní data se sama neskryjí: na sdílená se jednou zeptáme, později to jde přes ikonu sdílení.</summary>
    private bool OfferShared()
    {
        if (_overview) return false;
        // Pozvánka v chatu se snadno přehlédne: nepotvrzenou nabídne přímo doplněk.
        if (_engine.Db.GetPendingPluginInvite(_plugin.Package.Name) is { } inv && _engine.Db.GetGroup(inv.GroupId) == null)
        {
            string who = _engine.Db.GetContact(inv.PeerId)?.Name ?? inv.PeerId[..8];
            Window? win = Window.GetWindow(this);
            if (!Dialogs.Confirm(win, Lang.T("Sdílet „{0}“?", _plugin.Package.Title),
                    Lang.T("{0} vás zve ke sdílení dat tohoto doplňku. Po přijetí uvidíte a budete upravovat společná data; vaše dosavadní se k nim přidají.", who), Lang.T("Přijmout")))
                return false;
            if (!_engine.AnswerGroupInvite(inv.GroupId, true) || _engine.Db.GetGroup(inv.GroupId) == null)
            {
                Dialogs.Info(win, _plugin.Package.Title, Lang.T("Pozvánku se nepodařilo přijmout."));
                return false;
            }
            return UseSpace(inv.GroupId);
        }
        if (_engine.OtherPluginSpace(Space, _plugin.Package.Id) is not { } g) return false;
        string asked = "plugin_space:" + _plugin.Package.Id + ":" + g.Id;
        if (_prefs.Flag(asked)) return false;
        _prefs.SetFlag(asked);
        return Dialogs.Confirm(Window.GetWindow(this), Lang.T("Sloučit se sdílenými daty „{0}“", g.Name), PluginSharing.UseSharedText, Lang.T("Sloučit"))
            && UseSpace(g.Id);
    }

    private bool UseSpace(string spaceId)
    {
        try
        {
            System.Windows.Input.Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait;
            _engine.JoinPluginSpace(_plugin.Package.Id, spaceId);
            return true;
        }
        catch (Exception e) when (e is System.IO.IOException or InvalidOperationException)
        {
            LogStore.Warn("Doplněk", "přechod na sdílená data", e);
            return false;
        }
        finally
        {
            System.Windows.Input.Mouse.OverrideCursor = null;
        }
    }

    public string HeaderTitle => PluginScreen.Str(_shown, "nazev") is { Length: > 0 } t ? t : _plugin.Package.SectionTitle ?? _plugin.Package.Title;
    public string HeaderSubtitle => PluginScreen.Str(_shown, "podnazev");

    /// <summary>Klepnutí na nadpis, null = nic nedělá.</summary>
    public Action? TitleAction => PluginScreen.Fn(_shown, "onNazev") is >= 0 and var id ? () => Fire(id, null) : null;

    public (string Label, Action Run)? Plus => PluginScreen.Get(_shown, "plus") is { ValueKind: JsonValueKind.Object } p
        ? (PluginScreen.Str(p, "text"), () => Fire(PluginScreen.Fn(p, "onClick"), null)) : null;

    /// <summary>Akce s ikonou jsou v liště, ostatní pod ⋯. Na úvodní obrazovce přidá aplikace sdílení.</summary>
    public IEnumerable<(string Glyph, string Label, Action Run)> HeaderActions()
    {
        List<JsonElement> all = PluginScreen.Maps(PluginScreen.Get(_shown, "akce"));
        List<JsonElement> icons = all.Where(x => PluginScreen.Str(x, "ikona").Length > 0).ToList();
        foreach (JsonElement x in icons)
            yield return (PluginScreen.Icon(PluginScreen.Str(x, "ikona")), PluginScreen.Str(x, "text"), () => Fire(PluginScreen.Fn(x, "onClick"), null));
        List<(string Label, Action Run)> more = Items(all.Where(x => PluginScreen.Str(x, "ikona").Length == 0));
        if (!CanGoBack && _plugin.Package.Permissions.Contains("data"))
        {
            if (icons.Count < MaxIcons) yield return (MainWindow.DeviceAddIcon, Lang.T("Sdílet se zařízeními"), Share);
            else more.Add((Lang.T("Sdílet se zařízeními"), Share));
        }
        if (HasSettings) more.Add((Lang.T("Nastavení"), OpenSettings));
        if (more.Count > 0) yield return ("\uE712", Lang.T("Další volby"), () => Menu(_plugin.Package.Title, more));
    }

    public void GoBack()
    {
        if (CanGoBack) Fire(0, null);
    }

    public void Close()
    {
        if (_closed) return;
        CommitCells();
        _closed = true;
        _refresh.Stop();
        Bus.Event -= OnBus;
        lock (_queueLock) _queue = _queue.ContinueWith(_ => _runtime?.Dispose(), TaskScheduler.Default);
    }

    private void OnBus(string kind, object? data)
    {
        if (kind != Bus.REFRESH) return;
        // Hromadná synchronizace hlásí každý záznam zvlášť, překreslí se jednou.
        Dispatcher.BeginInvoke(() =>
        {
            if (_closed) return;
            _refresh.Stop();
            _refresh.Start();
        });
    }

    /// <summary>id -1 = popis funkci nemá, nic se neposílá.</summary>
    private int Fire(int id, object? value)
    {
        if (id < 0) return _sent;
        CommitCells();
        return Run(r => r.Event(id, value));
    }

    /// <summary>Rozepsaná buňka tabulky se uloží dřív, než se stane cokoli jiného (klepnutí na pilulku, zpět, zavření).</summary>
    private void CommitCells()
    {
        foreach (PluginScreen s in new[] { _above, _screen, _below }) s.Commit((id, value) => Run(r => r.Commit(id, value)));
    }

    /// <summary>Volání jdou po jednom v pořadí, v jakém vznikla; odpověď se zpracuje v okně.</summary>
    private int Run(Func<PluginRuntime, JsonElement> call)
    {
        int no = ++_sent;
        lock (_queueLock)
        {
            _queue = _queue.ContinueWith(_ =>
            {
                if (_closed) return;
                try
                {
                    _runtime ??= new PluginRuntime(_plugin.Package, _engine.PluginData(_plugin), null, _overview ? _engine.PluginOverview() : null);
                    JsonElement r = call(_runtime);
                    Dispatcher.BeginInvoke(() => OnResult(r, no));
                }
                catch (Exception e)
                {
                    Dispatcher.BeginInvoke(() => OnFailed(e.Message));
                }
            }, TaskScheduler.Default);
        }
        return no;
    }

    private void OnFailed(string message)
    {
        if (_closed) return;
        Close();
        LogStore.Log("Doplněk", _plugin.Package.Id + ": " + message);
        Dialogs.Info(Window.GetWindow(this), _plugin.Package.Title, message);
        Failed?.Invoke();
    }

    private void OnResult(JsonElement r, int no)
    {
        if (_closed) return;
        CanGoBack = PluginScreen.Yes(r, "zpet");
        HasSettings = PluginScreen.Yes(r, "nastaveni");
        bool has = PluginScreen.Get(r, "nastaveni").ValueKind != JsonValueKind.Undefined;
        if (has != _prefs.PluginHasSettings(_plugin.Package.Id)) _prefs.SetPluginHasSettings(_plugin.Package.Id, has);
        if (HasSettings && _openSettings)
        {
            _openSettings = false;
            OpenSettings();
        }
        JsonElement s = PluginScreen.Get(r, "obrazovka");
        if (s.ValueKind == JsonValueKind.Object) ShowScreen(s, PluginScreen.Get(r, "cislo").GetInt32(), no);
        string error = PluginScreen.Str(r, "chyba");
        if (error.Length > 0)
        {
            LogStore.Log("Doplněk", _plugin.Package.Id + ": " + error);
            Dialogs.Info(Window.GetWindow(this), _plugin.Package.Title, error);
        }
        foreach (JsonElement e in PluginScreen.Maps(PluginScreen.Get(r, "ucinky")))
            if (!_closed) RunEffect(PluginScreen.Str(e, "druh"), PluginScreen.Get(e, "data"));
        if (_closed) return;
        if (PluginScreen.Yes(r, "konec") && RecordClosed != null) RecordClosed();
        else if (_openRecord is { } x)
        {
            _openRecord = null;
            Run(rt => rt.Record(x.Collection, x.Key));
        }
    }

    private void ShowScreen(JsonElement s, int screenNo, int answered)
    {
        bool fresh = screenNo != _screenNo;
        if (fresh && _screenNo >= 0) _scrolls[_screenNo] = _scroll.VerticalOffset;
        _shown = s;
        bool was = _chat;
        JsonElement key = PluginScreen.Get(s, "odKonce");
        _chat = key.ValueKind is JsonValueKind.True or JsonValueKind.Number;
        string endKey = _chat ? key.GetRawText() : "";
        // Při čtení starších zpráv zůstane první viditelná na místě, i když nad ní něco přibude.
        FrameworkElement? first = _content.Children.OfType<FrameworkElement>().FirstOrDefault(x => x is not Button && Top(x) + x.ActualHeight > 0);
        double offset = first == null ? 0 : Top(first);
        bool end = _chat && (!was || _stick || endKey != _endKey);
        _endKey = endKey;
        _screen.Show(PluginScreen.Get(s, "obsah"), answered, fresh);
        ShowEdge(_above, _aboveBox, PluginScreen.Get(s, "nahore"), answered, fresh);
        ShowEdge(_below, _belowBox, PluginScreen.Get(s, "dole"), answered, fresh);
        _content.Margin = new Thickness(16, 16, 16, _chat ? 6 : 88);
        if (end && !(fresh && _scrolls.ContainsKey(screenNo)))
        {
            _stick = true;
            _screenNo = screenNo;
            _scroll.UpdateLayout();
            _scroll.ScrollToEnd();
        }
        else if (!fresh && was && !_chat) _scroll.ScrollToTop();
        else if (!fresh && _chat && first != null)
        {
            _scroll.UpdateLayout();
            if (_content.Children.Contains(first)) _scroll.ScrollToVerticalOffset(_scroll.VerticalOffset + Top(first) - offset);
        }
        else if (fresh)
        {
            _screenNo = screenNo;
            _scrolls.Remove(screenNo, out double y);
            _scroll.UpdateLayout();
            _scroll.ScrollToVerticalOffset(y);
        }
        HeaderChanged?.Invoke();
    }

    /// <summary>Odstup prvku od horního okraje viditelné části.</summary>
    private double Top(FrameworkElement x) => x.IsDescendantOf(_scroll) ? x.TransformToAncestor(_scroll).Transform(new Point(0, 0)).Y : 0;

    /// <summary>Doplněk má vlastní nastavení (notes.settings) a uživatel v něm právě není.</summary>
    public bool HasSettings { get; private set; }

    private bool _openSettings;

    /// <summary>Z Nastavení → Doplňky: po spuštění rovnou otevře nastavení doplňku.</summary>
    public void OpenSettingsOnStart() => _openSettings = true;

    public void OpenSettings()
    {
        CommitCells();
        Run(r => r.Settings());
    }

    private void Share() => PluginSharing.Show(Window.GetWindow(this), _engine, _plugin, () => SpaceChanged?.Invoke());

    private List<(string Label, Action Run)> Items(IEnumerable<JsonElement> items) => items
        .Select(x => (PluginScreen.Str(x, "text"), (Action)(() => Fire(PluginScreen.Fn(x, "onClick"), null)))).ToList();

    private void Menu(string title, List<(string Label, Action Run)> items)
    {
        int i = NoteDialogs.Choose(Window.GetWindow(this), title, items.Select(x => x.Label).ToArray());
        if (i >= 0) items[i].Run();
    }

    private static readonly System.Net.Http.HttpClient Http = new(new System.Net.Http.HttpClientHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 5 })
    {
        Timeout = TimeSpan.FromSeconds(20)
    };

    /// <summary>
    /// notes.rss.fetch (od 0.9.26) a notes.json.fetch (od 0.9.38, jako PluginActivity.fetch): jen se stejnojmenným oprávněním a jen https,
    /// nejvýš 5 MB za 20 s, rozbor RssFeed nebo JsonFeed a doplňku se pošle JSON jako text. Doplněk sám síť nemá.
    /// </summary>
    private async void Fetch(string kind, string url, int done)
    {
        bool rss = kind == "rss";
        string what = rss ? Lang.T("Kanál") : Lang.T("Soubor");
        if (done < 0) return;
        if (!_plugin.Package.Permissions.Contains(kind) || !url.StartsWith("https://", StringComparison.Ordinal) || !Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
        {
            Fire(done, RssFeed.Error(Lang.T("Doplněk nemá oprávnění {0} nebo adresa není https.", (rss ? "RSS" : "json"))));
            return;
        }
        string result;
        try
        {
            result = await System.Threading.Tasks.Task.Run(async () =>
            {
                using var req = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, uri);
                req.Headers.TryAddWithoutValidation("User-Agent", "NotesOtuTom/" + AppInfo.VersionName + (rss ? " (RSS)" : ""));
                req.Headers.TryAddWithoutValidation("Accept", rss ? "application/rss+xml, application/atom+xml, application/xml, text/xml" : "application/json");
                using var res = await Http.SendAsync(req, System.Net.Http.HttpCompletionOption.ResponseHeadersRead);
                if (res.RequestMessage?.RequestUri?.Scheme != "https") return RssFeed.Error(Lang.T("{0} přesměroval mimo https.", what));
                if (!res.IsSuccessStatusCode) return RssFeed.Error(Lang.T("Server odpověděl {0}.", (int)res.StatusCode));
                await using Stream s = await res.Content.ReadAsStreamAsync();
                var b = new MemoryStream();
                byte[] buf = new byte[16384];
                for (int n; (n = await s.ReadAsync(buf)) > 0;)
                {
                    b.Write(buf, 0, n);
                    if (b.Length > RssFeed.MaxBytes) return RssFeed.Error(Lang.T("{0} je větší než 5 MB.", what));
                }
                return rss ? RssFeed.Parse(b.ToArray()) : JsonFeed.Parse(b.ToArray());
            });
        }
        catch (Exception e) when (e is System.Net.Http.HttpRequestException or TaskCanceledException or IOException)
        {
            LogStore.Log("Doplněk", _plugin.Package.Id + ": " + kind + " " + e.Message);
            result = RssFeed.Error(Lang.T("{0} se nepodařilo stáhnout.", what));
        }
        if (!_closed) Fire(done, result);
    }

    /// <summary>notes.jwpub.articles (od 0.9.61): články jedné publikace přímo z jw.org.</summary>
    private async void JwPubArticles(JsonElement m, int done)
    {
        if (done < 0) return;
        string symbol = PluginScreen.Str(m, "symbol");
        int issue = m.TryGetProperty("cislo", out JsonElement c) && c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out int n) ? n : 0;
        string result = await System.Threading.Tasks.Task.Run(() => JwServerWork.FetchArticles(_plugin.Package, symbol, issue));
        if (!_closed) Fire(done, result);
    }

    /// <summary>notes.jwpub.pick (od 0.9.38): výběr souboru .jwpub, doplněk dostane údaje z manifestu a seznam článků, ne text.</summary>
    private async void PickJwPub(Window? win, int done)
    {
        if (done < 0) return;
        if (!_plugin.Package.Permissions.Contains("jwpub"))
        {
            Fire(done, RssFeed.Error(Lang.T("Doplněk nemá oprávnění jwpub.")));
            return;
        }
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = Lang.T("Vybrat publikaci"), Filter = Lang.T("Publikace JW Library (*.jwpub)|*.jwpub|Všechny soubory (*.*)|*.*") };
        if (dlg.ShowDialog(win) != true)
        {
            Fire(done, "{\"ok\":false,\"zruseno\":true}");
            return;
        }
        string result;
        try
        {
            result = await System.Threading.Tasks.Task.Run(() =>
            {
                using FileStream f = File.OpenRead(dlg.FileName);
                return JwPub.Read(f);
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            LogStore.Log("Doplněk", _plugin.Package.Id + ": jwpub " + e.Message);
            result = RssFeed.Error(Lang.T("Soubor nelze přečíst."));
        }
        if (!_closed) Fire(done, result);
    }

    /// <summary>notes.tags.edit a filter (od 0.9.37): společné okno štítků nad záznamy doplňku.</summary>
    private void OpenTags(Window? win, JsonElement m, bool filter)
    {
        string collection = PluginScreen.Str(m, "kolekce");
        if (!PluginHost.CanTag(_plugin.Package, collection))
        {
            LogStore.Log("Doplněk", _plugin.Package.Id + ": štítky nepovoleny");
            return;
        }
        string scope = NotesOtuTom.Core.Data.Db.PluginTagScope(Space, _plugin.Package.Id, collection);
        List<string> list = Strings(PluginScreen.Get(m, filter ? "vybrane" : "klice")), words = Strings(PluginScreen.Get(m, "tvary"));
        int done = PluginScreen.Fn(m, "onHotovo");
        if (filter)
        {
            TagPicker.PluginFilter(win, _engine.Db, scope, list, words);
            Fire(done, list);
        }
        else if (list.Count > 0 && TagPicker.Plugin(win, _engine.Db, scope, list, words, PluginScreen.Str(m, "nahled"))) Fire(done, null);
    }

    private static List<string> Strings(JsonElement l) => l.ValueKind != JsonValueKind.Array ? new()
        : l.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList();

    private void OpenLink(string url)
    {
        if (!_plugin.Package.Permissions.Contains("odkazy") || !url.StartsWith("https://", StringComparison.Ordinal)
            || !Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
        {
            LogStore.Log("Doplněk", _plugin.Package.Id + ": odkaz nepovolen");
            return;
        }
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { Bus.Toast(Lang.T("Odkaz nemá co otevřít, chybí prohlížeč.")); }
    }

    private PluginManager Manager(Window? win) => new(win, _engine, () =>
    {
        (win as MainWindow)?.PluginsChanged();
        if (!_closed) Run(r => r.Render());
    });

    private void RunEffect(string kind, JsonElement m)
    {
        Window? win = Window.GetWindow(this);
        string title = PluginScreen.Str(m, "nazev"), value = PluginScreen.Str(m, "hodnota");
        int yes = PluginScreen.Fn(m, "onAno");
        switch (kind)
        {
            case "zprava":
                if (m.ValueKind == JsonValueKind.String) Bus.Toast(m.GetString()!);
                break;
            case "kopie":
                if (m.ValueKind != JsonValueKind.String) break;
                try { Clipboard.SetText(m.GetString()!); Bus.Toast(Lang.T("Zkopírováno")); }
                catch (System.Runtime.InteropServices.ExternalException) { Bus.Toast(Lang.T("Schránku právě používá jiný program, zkuste to znovu.")); }
                break;
            case "odkaz":
                OpenLink(m.ValueKind == JsonValueKind.String ? m.GetString()! : "");
                break;
            case "zaznam" when _overview:
                (win as MainWindow)?.OpenPluginRecord(PluginScreen.Str(m, "doplnek"), PluginScreen.Str(m, "kolekce"), PluginScreen.Str(m, "klic"));
                break;
            case "doplnek" when _overview:
                if (_engine.Plugins.Get(PluginScreen.Str(m, "doplnek")) is { } p) Manager(win).Menu(p);
                break;
            case "instalace" when _overview:
                Manager(win).Install();
                break;
            case "jwpub":
                PickJwPub(win, PluginScreen.Fn(m, "onHotovo"));
                break;
            case "jwpub_clanky":
                JwPubArticles(m, PluginScreen.Fn(m, "onHotovo"));
                break;
            case "rss":
            case "json":
                Fetch(kind, PluginScreen.Str(m, "adresa"), PluginScreen.Fn(m, "onHotovo"));
                break;
            case "stitky":
            case "stitky_filtr":
                OpenTags(win, m, kind == "stitky_filtr");
                break;
            case "dotaz":
            {
                string ok = PluginScreen.Str(m, "ano") is { Length: > 0 } a ? a : "OK", no = PluginScreen.Str(m, "ne");
                bool danger = PluginScreen.Yes(m, "nebezpecne");
                if (no.Length == 0)
                {
                    if (Dialogs.Confirm(win, title, PluginScreen.Str(m, "text"), ok, danger: danger)) Fire(yes, null);
                    break;
                }
                int c = Dialogs.Choice(win, title, PluginScreen.Str(m, "text"), ok, no, danger);
                if (c == 1) Fire(yes, null);
                else if (c == 0) Fire(PluginScreen.Fn(m, "onNe"), null);
                break;
            }
            case "nabidka":
                Menu(title, Items(PluginScreen.Maps(PluginScreen.Get(m, "polozky"))));
                break;
            case "text":
            {
                bool multi = PluginScreen.Yes(m, "vice");
                string? t = Dialogs.Prompt(win, title, PluginScreen.Str(m, "napoveda"), value, multi);
                if (t != null) Fire(yes, multi ? t.Replace("\r\n", "\n") : t.Trim());
                break;
            }
            case "datum":
                if (PluginScreen.PickDate(win, title, value) is { } d) Fire(yes, d);
                break;
            default:
                LogStore.Log("Doplněk", _plugin.Package.Id + ": neznámý účinek " + kind);
                break;
        }
    }
}
