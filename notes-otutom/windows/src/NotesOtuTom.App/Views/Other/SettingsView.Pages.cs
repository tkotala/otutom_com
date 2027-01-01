using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using NotesOtuTom.Core.Engine;
using NotesOtuTom.Core.Tasks;

namespace NotesOtuTom.App.Views.Other;

// Nastavení jako seznam podstránek (SettingsPages.java, od 0.9.52): široké okno má seznam vlevo a obsah vpravo, úzké jako telefon.
// Karty všech podstránek leží v jednom sloupci a vidět je jen vybraná; hledání proto prochází všechny a přepínače ve výsledku fungují.
public sealed partial class SettingsView
{
    public const int PagePlugins = 6;
    private const int Home = -1, PageProfile = 0, PageLook = 1, PageLink = 2, PageRun = 3, PageQuiet = 4, PageContent = 5, PageStorage = 7, PageAbout = 8;
    private const double WideFrom = 760;

    private sealed record Page(string Glyph, string Title, Func<string> State);

    /// <summary>Nadpis oddílu (Label není null) nebo karta.</summary>
    private sealed record Part(int Page, UIElement View, string? Label, bool Hint);

    // Zůstávají i po přestavění obrazovky, odchodem z Nastavení se zapomenou.
    private static int _page = Home;
    private static string _query = "";
    private static double _keepScroll;

    private readonly List<Page> _pages = new();
    private readonly List<Part> _parts = new();
    private readonly StackPanel _groups = new() { Margin = new Thickness(20, 6, 20, 28) };
    private readonly StackPanel _rows = new();
    private readonly TextBox _search = new();
    private readonly Grid _searchBox = new() { Margin = new Thickness(20, 12, 20, 4) };
    private readonly ScrollViewer _list = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly ColumnDefinition _left = new(), _right = new();
    private readonly TextBlock _none = new();
    private SettingsFilter _filter = null!;
    private bool _wide;

    /// <summary>Změnil se nadpis nebo tlačítko Zpět.</summary>
    public event Action? HeaderChanged;

    private static bool Finding => _query.Trim().Length > 0;

    public string HeaderTitle => _wide || _page == Home ? Lang.T("Nastavení") : _pages[_page].Title;

    public bool CanGoBack => !_wide && _page != Home;

    public static void Reset()
    {
        _page = Home;
        _query = "";
        _keepScroll = 0;
    }

    private void DefinePages()
    {
        _pages.Add(new Page("\uE77B", Lang.T("Profil a identita"), _prefs.Name));
        _pages.Add(new Page("\uE771", Lang.T("Vzhled a menu"), () => ThemeLabel() + " · " + _prefs.FontPercent() + " %"));
        _pages.Add(new Page("\uE701", Lang.T("Připojení"), () => (_prefs.LanEnabled(), _prefs.BtEnabled()) switch
        {
            (true, true) => Lang.T("LAN a Bluetooth zapnuté"),
            (true, false) => Lang.T("Zapnutá jen LAN"),
            (false, true) => Lang.T("Zapnuté jen Bluetooth"),
            _ => Lang.T("Všechno vypnuté")
        }));
        _pages.Add(new Page("\uE83F", Lang.T("Běh na pozadí a baterie"), () =>
            (_prefs.ServiceEnabled() ? Lang.T("Zapnutý") : Lang.T("Vypnutý")) + (_prefs.Eco() ? " · " + Lang.T("Úsporný režim") : "")));
        _pages.Add(new Page("\uE708", Lang.T("Noční klid"), () =>
        {
            var r = QuietHours.Parse(_prefs.QuietHours()).Rules;
            return r.Count == 0 ? Lang.T("Vypnutý") : Hm(r[0].From) + " – " + Hm(r[0].To) + (r.Count > 1 ? " · +" + (r.Count - 1) : "");
        }));
        _pages.Add(new Page("\uE70B", Lang.T("Poznámky, úkoly a přílohy"), () =>
            Lang.T("Písmo {0} sp, obrázky do {1}", _prefs.NoteFontSp(), Prefs.FormatAttachmentLimit(_prefs.ImageLimit()))));
        _pages.Add(new Page("\uEA86", Lang.T("Doplňky"), () => Lang.T("Nainstalováno: {0}", _engine.Plugins.List().Count())));
        _pages.Add(new Page("\uEDA2", Lang.T("Úložiště a logy"), () => _used + " · " + (_prefs.DiagnosticsEnabled() ? Lang.T("logy zapnuté") : Lang.T("logy vypnuté"))));
        _pages.Add(new Page("\uE946", Lang.T("Aktualizace a o aplikaci"), () => AppInfo.VersionLabel));
    }

    /// <summary>Nadpis oddílu; delší vysvětlení se otevře klepnutím na ⓘ.</summary>
    private void Section(int page, string label, string? hint = null)
    {
        TextBlock t = OtherUi.Section(label);
        if (hint != null)
        {
            t.Cursor = Cursors.Hand;
            t.HorizontalAlignment = HorizontalAlignment.Left;
            t.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                Dialogs.Info(Window.GetWindow(this), label, hint);
            };
        }
        _parts.Add(new Part(page, t, label, hint != null));
    }

    private void Add(int page, UIElement view) => _parts.Add(new Part(page, view, null, false));

    private void BuildPages()
    {
        foreach (Part p in _parts.OrderBy(p => p.Page)) _groups.Children.Add(p.View);
        _filter = new SettingsFilter(_groups);

        _none.Text = Lang.T("Nic neodpovídá hledanému textu.");
        _none.FontSize = 16;
        _none.TextWrapping = TextWrapping.Wrap;
        _none.Foreground = UiHelpers.Brush("Text2Brush");
        _none.HorizontalAlignment = HorizontalAlignment.Center;
        _none.Margin = new Thickness(20, 24, 20, 0);
        _scroll.Content = new StackPanel { Children = { _none, _groups } };
        Border card = OtherUi.Card(_rows);
        card.Margin = new Thickness(20, 8, 20, 20);
        _list.Content = card;

        _search.Text = _query;
        _search.FontSize = 16;
        _search.Padding = new Thickness(30, 6, 8, 6);
        _search.VerticalContentAlignment = VerticalAlignment.Center;
        _search.Background = UiHelpers.Brush("CardBrush");
        _search.Foreground = UiHelpers.Brush("TextBrush");
        _search.BorderBrush = UiHelpers.Brush("DividerBrush");
        _search.ToolTip = Lang.T("Hledat v nastavení");
        var placeholder = new TextBlock
        {
            FontSize = 16,
            Foreground = UiHelpers.Brush("Text2Brush"),
            IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0)
        };
        void Placeholder() => placeholder.Text = _search.Text.Length == 0 ? Lang.T("🔍  Hledat v nastavení") : "🔍";
        Placeholder();
        _search.TextChanged += (_, _) =>
        {
            Placeholder();
            _query = _search.Text;
            ShowPage();
            _scroll.ScrollToTop();
        };
        _searchBox.Children.Add(_search);
        _searchBox.Children.Add(placeholder);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(_left);
        grid.ColumnDefinitions.Add(_right);
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_list, 1);
        grid.Children.Add(_searchBox);
        grid.Children.Add(_list);
        grid.Children.Add(_scroll);
        Content = grid;

        // Seznam vlevo je v širokém okně pořád vidět, proto se jeho stavy mění hned s přepínačem.
        AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler((_, _) => FillRows()));
        AddHandler(ToggleButton.UncheckedEvent, new RoutedEventHandler((_, _) => FillRows()));
        SizeChanged += (_, _) =>
        {
            if (_wide != ActualWidth >= WideFrom) ShowPage();
        };
        Loaded += (_, _) => _scroll.ScrollToVerticalOffset(_keepScroll);
        ShowPage();
    }

    private void ShowPage()
    {
        _wide = ActualWidth >= WideFrom;
        int page = _page == Home && _wide ? PageProfile : _page;
        // Název podstránky rozhoduje, až když nesedí žádný oddíl ani řádek; jinak by „logy“ ukázaly i smazání dat.
        bool any = Filter(false) || Filter(true);
        if (Finding) Headings(true);
        else
        {
            foreach (Part p in _parts)
                p.View.Visibility = Shown(p.Page == page && (p.Label == null || p.Hint || _parts.Count(x => x.Page == page && x.Label != null) > 1));
        }
        _none.Visibility = Shown(Finding && !any);

        _left.Width = _wide ? new GridLength(340) : new GridLength(1, GridUnitType.Star);
        _right.Width = _wide ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Grid.SetColumn(_scroll, _wide ? 1 : 0);
        Grid.SetRow(_scroll, _wide ? 0 : 1);
        Grid.SetRowSpan(_scroll, _wide ? 2 : 1);
        _searchBox.Visibility = Shown(_wide || _page == Home);
        _list.Visibility = Shown(_wide || (_page == Home && !Finding));
        _scroll.Visibility = Shown(_wide || _page != Home || Finding);
        FillRows();
        HeaderChanged?.Invoke();
    }

    private static Visibility Shown(bool on) => on ? Visibility.Visible : Visibility.Collapsed;

    private bool Filter(bool path)
    {
        Headings(path);
        // Filtr si pamatuje viditelnost z prvního dotyku, proto napřed ukázat všechno.
        foreach (Part p in _parts) p.View.Visibility = Visibility.Visible;
        return _filter.Apply(Finding ? _query : "");
    }

    /// <summary>Ve výsledcích hledání je vidět i podstránka: „Připojení › Síť“.</summary>
    private void Headings(bool path)
    {
        foreach (Part p in _parts)
        {
            if (p.Label == null) continue;
            string page = _pages[p.Page].Title;
            ((TextBlock)p.View).Text = (!path ? p.Label : page == p.Label ? page : page + " › " + p.Label) + (p.Hint ? "  ⓘ" : "");
        }
    }

    private void FillRows()
    {
        _rows.Children.Clear();
        for (int i = 0; i < _pages.Count; i++)
        {
            int at = i;
            if (i > 0) _rows.Children.Add(OtherUi.Divider());
            Border row = OtherUi.ActionRow(_pages[i].Title, _pages[i].State(), () => { if (at == PagePlugins) OpenPlugins(); else Open(at); });
            var grid = (Grid)row.Child;
            grid.ColumnDefinitions.Insert(0, new ColumnDefinition { Width = new GridLength(38) });
            foreach (UIElement c in grid.Children) Grid.SetColumn(c, Grid.GetColumn(c) + 1);
            grid.Children.Add(new TextBlock
            {
                Text = _pages[i].Glyph,
                FontFamily = MenuItems.IconFont,
                FontSize = 20,
                Foreground = UiHelpers.Brush("AccentBrush"),
                VerticalAlignment = VerticalAlignment.Center
            });
            row.Margin = new Thickness(-8, 0, -8, 0);
            row.Padding = new Thickness(8, 10, 8, 10);
            row.CornerRadius = new CornerRadius(8);
            if (_wide && !Finding && i == Math.Max(_page, 0)) row.Background = UiHelpers.Brush("GreenLightBrush");
            _rows.Children.Add(row);
        }
    }

    /// <summary>Otevře podstránku; hledání se tím ukončí.</summary>
    public void Open(int page)
    {
        _page = page;
        _query = "";
        if (_search.Text.Length > 0) _search.Text = "";   // sám překreslí
        else ShowPage();
        _scroll.ScrollToTop();
    }

    /// <summary>Zpět nebo Escape: z hledání a z podstránky na úvod; false = není kam.</summary>
    public bool GoBack()
    {
        if (_search.Text.Length > 0)
        {
            _search.Text = "";
            return true;
        }
        if (!CanGoBack) return false;
        _page = Home;
        ShowPage();
        return true;
    }
}
