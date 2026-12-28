using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using NotesOtuTom.App.Views.Notes;
using NotesOtuTom.App.Views.Other;

namespace NotesOtuTom.App.Views.Plugins;

/// <summary>
/// Nativní vykreslení popisu obrazovky doplňku (vzor: PluginScreen.java, spec 05 „Prvky obrazovky“).
/// Při překreslení zůstávají prvky, které se nezměnily, aby pole neztratilo fokus ani rozepsaný text.
/// Posluchače proto čtou funkce až při klepnutí z aktuálního popisu.
/// </summary>
internal sealed class PluginScreen
{
    private sealed class Node
    {
        public JsonElement Spec;
        public FrameworkElement View = null!;
        public Panel? Box;
        public List<Node> Children = new();
        public TextBox? Edit;
        public int LastSent;
        public bool Setting;
        public List<Cell>? Cells;
    }

    /// <summary>Buňka tabulky; Base = hodnota, o které doplněk už ví.</summary>
    private sealed class Cell
    {
        public TextBlock? Text;
        public TextBox? Edit;
        public string Row = "", Column = "";
        public string? Base;
        public Cell? Above, Below;
    }

    private readonly Panel _root;
    private readonly Func<int, object?, int> _fire;
    private readonly NoteStyle _noteStyle;
    private List<Node> _nodes = new();
    private int _answered;

    /// <param name="fire">Pošle událost doplňku a vrátí její pořadí.</param>
    public PluginScreen(Panel root, NoteStyle noteStyle, Func<int, object?, int> fire)
        => (_root, _noteStyle, _fire) = (root, noteStyle, fire);

    /// <summary>answered = pořadí události, na kterou popis odpovídá; fresh = jiná obrazovka, nic se nepřebírá.</summary>
    public void Show(JsonElement content, int answered, bool fresh)
    {
        _answered = answered;
        if (fresh)
        {
            _root.Children.Clear();
            _nodes = new List<Node>();
        }
        _nodes = Reconcile(_root, _nodes, content, false);
    }

    // ------------------------------------------------------------------ čtení popisu

    public static JsonElement Get(JsonElement m, string key)
        => m.ValueKind == JsonValueKind.Object && m.TryGetProperty(key, out JsonElement v) ? v : default;

    public static string Str(JsonElement m, string key)
    {
        JsonElement v = Get(m, key);
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString()!,
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => v.GetRawText(),
            _ => ""
        };
    }

    public static bool Yes(JsonElement m, string key) => Get(m, key).ValueKind == JsonValueKind.True;

    /// <summary>Číslo funkce, -1 = popis ji nemá.</summary>
    public static int Fn(JsonElement m, string key)
        => Get(Get(m, key), "$f") is { ValueKind: JsonValueKind.Number } id ? id.GetInt32() : -1;

    /// <summary>Objekty ze seznamu; co objekt není, se přeskočí.</summary>
    public static List<JsonElement> Maps(JsonElement list)
        => list.ValueKind != JsonValueKind.Array ? new List<JsonElement>()
            : list.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).ToList();

    /// <summary>Stejný popis bez ohledu na čísla funkcí (ta jsou při každém vykreslení nová).</summary>
    internal static bool Same(JsonElement x, JsonElement y)
    {
        if (x.ValueKind != y.ValueKind) return false;
        switch (x.ValueKind)
        {
            case JsonValueKind.Object:
                if (x.TryGetProperty("$f", out _) && y.TryGetProperty("$f", out _)) return true;
                return x.EnumerateObject().Count() == y.EnumerateObject().Count()
                    && x.EnumerateObject().All(p => y.TryGetProperty(p.Name, out JsonElement v) && Same(p.Value, v));
            case JsonValueKind.Array:
                return x.GetArrayLength() == y.GetArrayLength()
                    && x.EnumerateArray().Zip(y.EnumerateArray()).All(p => Same(p.First, p.Second));
            case JsonValueKind.String:
                return x.GetString() == y.GetString();
            case JsonValueKind.Undefined:
                return true;
            default:
                return x.GetRawText() == y.GetRawText();
        }
    }

    /// <summary>Ikony ze Segoe Fluent Icons / MDL2 (stejné kódy v obou).</summary>
    public static string Icon(string name) => name switch
    {
        "pridat" => "\uE710",
        "hledat" => "\uE721",
        "stitek" => "\uE8EC",
        "osoba" => "\uE77B",
        "lide" => "\uE716",
        "upravit" => "\uE70F",
        "smazat" => "\uE74D",
        "hotovo" => "\uE73E",
        "zavrit" => "\uE711",
        "ulozit" => "\uE74E",
        "razeni" => "\uE8CB",
        "ukoly" => "\uE9D5",
        "poznamka" => "\uE70B",
        "kalendar" => "\uE787",
        "pripnout" => "\uE718",
        "dalsi" => "\uE76C",
        "sdilet" => "\uE72D",
        "varovani" => "\uE7BA",
        "kniha" => "\uE82D",
        "odkaz" => "\uE71B",
        "nastaveni" => "\uE713",
        "zpet" => "\uE7A7",
        "kopirovat" => "\uE8C8",
        "obnovit" => "\uE72C",
        "odeslat" => "\uE724",
        _ => "\uE946"
    };

    // ------------------------------------------------------------------ překreslení

    private List<Node> Reconcile(Panel parent, List<Node> old, JsonElement specs, bool row)
    {
        var known = new Dictionary<string, Node>();
        var count = new Dictionary<string, int>();
        foreach (Node n in old) known[Identity(n.Spec, count)] = n;
        count.Clear();
        var result = new List<Node>();
        foreach (JsonElement spec in Maps(specs))
        {
            string id = Identity(spec, count);
            if (!known.Remove(id, out Node? n) || !Update(n, spec))
            {
                n = new Node { Spec = spec };
                Build(n, row);
            }
            result.Add(n);
        }
        for (int i = parent.Children.Count - 1; i >= 0; i--)
            if (result.All(n => !ReferenceEquals(n.View, parent.Children[i]))) parent.Children.RemoveAt(i);
        for (int i = 0; i < result.Count; i++)
        {
            FrameworkElement v = result[i].View;
            if (i < parent.Children.Count && ReferenceEquals(parent.Children[i], v)) continue;
            parent.Children.Remove(v);
            parent.Children.Insert(i, v);
        }
        if (parent is Grid g)
        {
            g.ColumnDefinitions.Clear();
            for (int i = 0; i < result.Count; i++)
            {
                bool wide = Str(result[i].Spec, "typ") is not ("tlacitko" or "nadpis")
                    && !(Str(result[i].Spec, "typ") == "text" && Yes(result[i].Spec, "vpravo"));
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = wide ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
                Grid.SetColumn(result[i].View, i);
            }
        }
        return result;
    }

    /// <summary>Klíč z popisu, jinak pořadí mezi prvky stejného typu.</summary>
    private static string Identity(JsonElement spec, Dictionary<string, int> count)
    {
        string type = Str(spec, "typ"), key = Str(spec, "klic");
        if (Get(spec, "klic").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)) return type + "=" + key;
        return type + "#" + (count[type] = count.GetValueOrDefault(type) + 1);
    }

    /// <summary>Převezme nový popis do stávajícího prvku; false = prvek se musí postavit znovu.</summary>
    private bool Update(Node n, JsonElement spec)
    {
        if (n.Box != null)
        {
            if (Fn(n.Spec, "onClick") >= 0 != Fn(spec, "onClick") >= 0 || Fn(n.Spec, "onDvojklik") >= 0 != Fn(spec, "onDvojklik") >= 0 || Yes(n.Spec, "zvyraznit") != Yes(spec, "zvyraznit")) return false;
            n.Spec = spec;
            n.Children = Reconcile(n.Box, n.Children, Get(spec, "obsah"), Str(spec, "typ") == "radek");
            return true;
        }
        if (n.Edit != null)
        {
            foreach (string k in new[] { "popisek", "napoveda", "vice", "nizke", "ikona" })
                if (!Same(Get(n.Spec, k), Get(spec, k))) return false;
            n.Spec = spec;
            string value = Str(spec, "hodnota");
            // Hodnota z doplňku platí vždy, jen ne dřív, než odpoví na poslední napsaný znak.
            if (_answered >= n.LastSent && Lines(n.Edit.Text) != Lines(value))
            {
                n.Setting = true;
                n.Edit.Text = value;
                n.Edit.CaretIndex = n.Edit.Text.Length;
                n.Setting = false;
            }
            return true;
        }
        if (n.Cells != null)
        {
            if (!SameTable(n.Spec, spec)) return false;
            n.Spec = spec;
            int i = 0;
            foreach (JsonElement row in Maps(Get(spec, "radky")))
                foreach (JsonElement v in Values(row)) Fill(n, n.Cells[i++], v);
            return true;
        }
        if (!Same(n.Spec, spec)) return false;
        n.Spec = spec;
        return true;
    }

    /// <summary>WPF vkládá konce řádků \r\n, doplněk pracuje s \n jako na Androidu.</summary>
    private static string Lines(string s) => s.Replace("\r\n", "\n");

    private void Fire(JsonElement spec, string name, object? value = null)
    {
        int id = Fn(spec, name);
        if (id >= 0) _fire(id, value);
    }

    private static JsonElement Item(Node n, int i) => Maps(Get(n.Spec, "polozky")).ElementAtOrDefault(i);

    // ------------------------------------------------------------------ prvky

    private void Build(Node n, bool row)
    {
        JsonElement s = n.Spec;
        string type = Str(s, "typ");
        switch (type)
        {
            case "nadpis": n.View = OtherUi.Section(Str(s, "text")); return;
            case "text": n.View = TextElement(n); break;
            case "tlacitko": n.View = ButtonElement(n); break;
            case "pole": n.View = Field(n); break;
            case "datum": n.View = DateElement(n); break;
            case "vyber": n.View = ChoiceElement(n); break;
            case "zaskrtnuti": n.View = Check(n); break;
            case "stitky": n.View = Chips(n); break;
            case "zalozky": n.View = Tabs(n); break;
            case "seznam": n.View = ListElement(n); break;
            case "prubeh": n.View = Progress(s); break;
            case "prazdno": n.View = Empty(s); break;
            case "tabulka": n.View = Table(n); break;
            case "oddelovac": n.View = OtherUi.Divider(); return;
            case "karta":
            {
                n.Box = new StackPanel();
                Border card = UiHelpers.Card(n.Box);
                if (Yes(s, "zvyraznit"))
                {
                    card.Background = UiHelpers.Brush("ReplyBgBrush");
                    card.BorderBrush = UiHelpers.Brush("AccentBrush");
                }
                if (Fn(s, "onClick") >= 0) Click(card, () => Fire(n.Spec, "onClick"));
                else if (Fn(s, "onDvojklik") >= 0) DoubleClick(card, () => Fire(n.Spec, "onDvojklik"));
                if (Fn(s, "onPodrzeni") >= 0) Hold(card, () => Fire(n.Spec, "onPodrzeni"));
                n.Children = Reconcile(n.Box, n.Children, Get(s, "obsah"), false);
                n.View = card;
                return;
            }
            case "radek":
                n.Box = new Grid { Background = Brushes.Transparent };
                if (Fn(s, "onClick") >= 0) Click(n.Box, () => Fire(n.Spec, "onClick"));
                n.Children = Reconcile(n.Box, n.Children, Get(s, "obsah"), true);
                n.View = n.Box;
                break;
            default:
                // Novější prvek, který tato verze nezná.
                n.View = Label(Lang.T("Prvek „{0}“ potřebuje novější verzi aplikace", type), 14, "WarnBrush");
                break;
        }
        n.View.Margin = row ? new Thickness(0, 0, 6, 0) : new Thickness(0, 0, 0, 10);
        if (row) n.View.VerticalAlignment = VerticalAlignment.Center;
    }

    private static string Tone(JsonElement s, string normal) => Str(s, "barva") switch
    {
        "tlumena" => "Text2Brush",
        "varovani" => "WarnBrush",
        "nebezpeci" => "DangerBrush",
        "zelena" => "GreenDarkBrush",
        _ => normal
    };

    private static TextBlock Label(string text, double size, string brush, bool bold = false) => new Emoji.Wpf.TextBlock
    {
        Text = text,
        FontSize = size,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        Foreground = UiHelpers.Brush(brush),
        TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center
    };

    private static TextBlock Glyph(string name, double size, string brush) => new()
    {
        Text = Icon(name),
        FontFamily = UiHelpers.IconFont,
        FontSize = size,
        Foreground = UiHelpers.Brush(brush),
        VerticalAlignment = VerticalAlignment.Center
    };

    private static void Click(FrameworkElement e, Action run)
    {
        e.Cursor = Cursors.Hand;
        e.MouseLeftButtonUp += (_, ev) => { ev.Handled = true; run(); };
    }

    /// <summary>onDvojklik (od 0.9.37): i nad textem uvnitř karty, jen ne nad jejími tlačítky.</summary>
    private static void DoubleClick(FrameworkElement e, Action run) => e.PreviewMouseLeftButtonDown += (_, ev) =>
    {
        if (ev.ClickCount != 2) return;
        for (DependencyObject? x = ev.OriginalSource as DependencyObject; x != null && x != e;
             x = x is Visual ? VisualTreeHelper.GetParent(x) : LogicalTreeHelper.GetParent(x))
            if (x is System.Windows.Controls.Primitives.ButtonBase) return;
        ev.Handled = true;
        run();
    };

    /// <summary>Podržení prstu; myší pravé tlačítko (dotykové podržení ho ve Windows posílá také).</summary>
    private static void Hold(FrameworkElement e, Action run)
        => e.MouseRightButtonUp += (_, ev) => { ev.Handled = true; run(); };

    private FrameworkElement TextElement(Node n)
    {
        JsonElement s = n.Spec;
        string style = Str(s, "styl");
        FrameworkElement v = Yes(s, "znacky") ? Markup(n)
            : Label(Str(s, "text"), style == "drobny" ? 14 : style == "velky" ? 20 : 16, Tone(s, "TextBrush"), style is "tucny" or "velky");
        // odkazy (od 0.9.39): adresy http(s) v textu jdou otevřít klepnutím.
        if (Yes(s, "odkazy") && v is TextBlock web) UiHelpers.WebLinks(web, Str(s, "text"), UiHelpers.Brush("LinkBrush"));
        if (Yes(s, "vpravo") && v is TextBlock tb) { tb.TextAlignment = TextAlignment.Right; tb.HorizontalAlignment = HorizontalAlignment.Right; }
        // radku (od 0.9.26): nejvýš tolik řádků, zbytek „…“.
        if (Get(s, "radku") is { ValueKind: JsonValueKind.Number } lines && lines.GetDouble() >= 1 && v is TextBlock lt)
        {
            lt.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            lt.LineHeight = Math.Round(lt.FontSize * 1.4);
            double height = lt.LineHeight * Math.Floor(lines.GetDouble());
            // posuv (od 0.9.33): celý text, vidět je jen tolik řádků a zbytek se posune.
            if (Yes(s, "posuv"))
            {
                v = new ScrollViewer
                {
                    Content = lt,
                    MaxHeight = height,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    PanningMode = PanningMode.VerticalOnly
                };
            }
            else
            {
                lt.MaxHeight = height;
                lt.TextTrimming = TextTrimming.WordEllipsis;
            }
        }
        if (style == "citat")
        {
            // Svislý pruh vlevo jako u citované zprávy.
            v = new Border { Child = v, BorderBrush = UiHelpers.Brush("AccentBrush"), BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(10, 2, 0, 2) };
        }
        if (Fn(s, "onClick") >= 0) Click(v, () => Fire(n.Spec, "onClick"));
        else if (Fn(s, "onDvojklik") >= 0) DoubleClick(v, () => Fire(n.Spec, "onDvojklik"));
        if (Fn(s, "onPodrzeni") >= 0) Hold(v, () => Fire(n.Spec, "onPodrzeni"));
        return v;
    }

    private RichTextBox Markup(Node n)
    {
        var box = new RichTextBox
        {
            IsReadOnly = true,
            IsDocumentEnabled = true,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            Foreground = UiHelpers.Brush("TextBrush"),
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Document = NoteMarkup.Parse(Str(n.Spec, "text"), _noteStyle, data => new Run(data.Name))
        };
        ForwardWheel(box);
        box.AddHandler(Hyperlink.RequestNavigateEvent, new System.Windows.Navigation.RequestNavigateEventHandler((_, e) =>
        {
            e.Handled = true;
            if (e.Uri is { IsAbsoluteUri: true } u && u.Scheme is "http" or "https")
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }));
        box.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (Fn(n.Spec, "onUkol") < 0) return;
            TextPointer? pos = box.GetPositionFromPoint(e.GetPosition(box), true);
            if (pos?.Paragraph is not { } p || !NoteMarkup.IsTaskStart(NoteMarkup.ParagraphPlainText(p), 0)
                || new TextRange(p.ContentStart, pos).Text.Length > 1) return;
            e.Handled = true;
            // Jeden odstavec = jeden řádek zápisu.
            Fire(n.Spec, "onUkol", box.Document.Blocks.ToList().IndexOf(p));
        };
        return box;
    }

    /// <summary>Textová pole si kolečko myši nechávají, i když nemají co posouvat.</summary>
    private static void ForwardWheel(UIElement e) => e.PreviewMouseWheel += (_, ev) =>
    {
        if (VisualTreeHelper.GetParent(e) is not UIElement parent) return;
        ev.Handled = true;
        parent.RaiseEvent(new MouseWheelEventArgs(ev.MouseDevice, ev.Timestamp, ev.Delta) { RoutedEvent = UIElement.MouseWheelEvent });
    };

    private FrameworkElement ButtonElement(Node n)
    {
        JsonElement s = n.Spec;
        string text = Str(s, "text"), icon = Str(s, "ikona");
        if (text.Length == 0) return IconButton(icon, Str(s, "popisek"), Tone(s, "GreenDarkBrush"), () => Fire(n.Spec, "onClick"));
        Button b = UiHelpers.Button(text, Str(s, "styl") switch { "hlavni" => "PrimaryButton", "nebezpecne" => "DangerButton", _ => "OutlineButton" },
            (_, _) => Fire(n.Spec, "onClick"));
        if (icon.Length > 0)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock { Text = Icon(icon), FontFamily = UiHelpers.IconFont, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            b.Content = row;
            System.Windows.Automation.AutomationProperties.SetName(b, text);
        }
        return b;
    }

    private static Button IconButton(string icon, string label, string brush, Action run)
    {
        var b = new Button
        {
            Style = (Style)Application.Current.FindResource("IconButton"),
            Content = Glyph(icon, 18, brush),
            MinWidth = 40,
            MinHeight = 40,
            VerticalAlignment = VerticalAlignment.Center
        };
        UiHelpers.A11y(b, label);
        b.Click += (_, _) => run();
        return b;
    }

    /// <summary>Popisek nad prvkem formuláře.</summary>
    private static FrameworkElement Labelled(JsonElement s, FrameworkElement v)
    {
        string label = Str(s, "popisek");
        if (label.Length == 0) return v;
        System.Windows.Automation.AutomationProperties.SetName(v, label);
        var box = new StackPanel();
        TextBlock t = Label(label, 14, "Text2Brush");
        t.Margin = new Thickness(2, 0, 0, 5);
        box.Children.Add(t);
        box.Children.Add(v);
        return box;
    }

    private FrameworkElement Field(Node n)
    {
        JsonElement s = n.Spec;
        bool multi = Yes(s, "vice");
        var e = new TextBox
        {
            Style = (Style)Application.Current.FindResource("InputBox"),
            Tag = Str(s, "napoveda"),
            AcceptsReturn = multi,
            TextWrapping = multi ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalContentAlignment = multi ? VerticalAlignment.Top : VerticalAlignment.Center,
            MinHeight = multi && !Yes(s, "nizke") ? 92 : 42,
            MaxHeight = Yes(s, "nizke") ? 180 : double.PositiveInfinity,
            VerticalScrollBarVisibility = Yes(s, "nizke") ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden,
            Text = Str(s, "hodnota")
        };
        if (multi) ForwardWheel(e);
        e.TextChanged += (_, _) =>
        {
            int id = Fn(n.Spec, "onChange");
            if (!n.Setting && id >= 0) n.LastSent = _fire(id, Lines(e.Text));
        };
        e.PreviewKeyDown += (_, ev) =>
        {
            // Ve víceřádkovém poli Enter dělá nový řádek, odešle Ctrl + Enter.
            if (ev.Key != Key.Enter || multi && Keyboard.Modifiers != ModifierKeys.Control || Fn(n.Spec, "onHotovo") < 0) return;
            ev.Handled = true;
            Fire(n.Spec, "onHotovo", Lines(e.Text));
        };
        n.Edit = e;
        if (multi || Str(s, "ikona") != "hledat") return Labelled(s, e);
        // Hledání (od 0.9.37): křížek na konci pole ho vymaže.
        Button clear = IconButton("zavrit", Lang.T("Vymazat hledání"), "Text2Brush", () => { e.Clear(); e.Focus(); });
        clear.ToolTip = Lang.T("Vymazat hledání");
        clear.HorizontalAlignment = HorizontalAlignment.Right;
        e.Padding = new Thickness(e.Padding.Left, e.Padding.Top, 44, e.Padding.Bottom);
        void Show() => clear.Visibility = e.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        e.TextChanged += (_, _) => Show();
        Show();
        return Labelled(s, new Grid { Children = { e, clear } });
    }

    private static Button FormValue(string value, string icon, Action run)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        TextBlock g = Glyph(icon, 16, "Text2Brush");
        g.Margin = new Thickness(0, 0, 10, 0);
        row.Children.Add(g);
        row.Children.Add(Label(value, 16, "TextBrush"));
        var b = new Button
        {
            Style = (Style)Application.Current.FindResource("OutlineButton"),
            HorizontalContentAlignment = HorizontalAlignment.Left,
            MinHeight = 42,
            Content = row
        };
        b.Click += (_, _) => run();
        return b;
    }

    private FrameworkElement DateElement(Node n)
    {
        JsonElement s = n.Spec;
        string value = Str(s, "hodnota");
        Button b = FormValue(value.Length == 0 ? Lang.T("Bez data") : DateText(value), "kalendar", () =>
        {
            if (PickDate(Window.GetWindow(_root), Str(n.Spec, "popisek"), Str(n.Spec, "hodnota")) is { } d) Fire(n.Spec, "onChange", d);
        });
        if (value.Length == 0 || !Yes(s, "mazat")) return Labelled(s, b);
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(b);
        Button x = IconButton("zavrit", Lang.T("Zrušit datum"), "Text2Brush", () => Fire(n.Spec, "onChange", ""));
        Grid.SetColumn(x, 1);
        row.Children.Add(x);
        return Labelled(s, row);
    }

    private static DateTime? ParseDate(string iso)
        => DateTime.TryParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime d) ? d : null;

    private static string DateText(string iso) => ParseDate(iso) is { } d ? $"{d.Day}. {d.Month}. {d.Year}" : iso;

    /// <summary>Výběr data; prázdná nebo neplatná hodnota začíná dneškem. null = zrušeno.</summary>
    public static string? PickDate(Window? owner, string title, string iso)
    {
        DateTime start = ParseDate(iso) ?? DateTime.Today;
        Window win = NoteDialogs.CreateWindow(owner, title.Length == 0 ? Lang.T("Datum") : title, 320, false);
        var calendar = new System.Windows.Controls.Calendar { SelectedDate = start, DisplayDate = start, HorizontalAlignment = HorizontalAlignment.Center };
        // Kalendář si po klepnutí drží myš, první klepnutí na tlačítko by propadlo.
        calendar.PreviewMouseUp += (_, _) => { if (Mouse.Captured is System.Windows.Controls.Primitives.CalendarItem) Mouse.Capture(null); };
        var ok = UiHelpers.Button(Lang.T("Nastavit"), "PrimaryButton", (_, _) => win.DialogResult = true);
        ok.IsDefault = true;
        var cancel = UiHelpers.Button(Lang.T("Zrušit"), "TextButton", (_, _) => win.DialogResult = false);
        cancel.IsCancel = true;
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        row.Children.Add(cancel);
        row.Children.Add(ok);
        var body = new StackPanel { Margin = new Thickness(16) };
        body.Children.Add(calendar);
        body.Children.Add(row);
        win.Content = body;
        return win.ShowDialog() == true && calendar.SelectedDate is { } d ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
    }

    private FrameworkElement ChoiceElement(Node n)
    {
        JsonElement s = n.Spec;
        JsonElement now = Maps(Get(s, "moznosti")).FirstOrDefault(o => Same(Get(o, "hodnota"), Get(s, "hodnota")));
        return Labelled(s, FormValue(Str(now, "text"), "razeni", () =>
        {
            List<JsonElement> options = Maps(Get(n.Spec, "moznosti"));
            int i = Dialogs.Pick(Window.GetWindow(_root), Str(n.Spec, "popisek"), options.Select(o => Str(o, "text")).ToList(),
                options.FindIndex(o => Same(Get(o, "hodnota"), Get(n.Spec, "hodnota"))));
            if (i >= 0) Fire(n.Spec, "onChange", Get(options[i], "hodnota") is { ValueKind: not JsonValueKind.Undefined } v ? v : null);
        }));
    }

    private FrameworkElement Check(Node n)
    {
        bool on = Yes(n.Spec, "hodnota");
        var c = new CheckBox { IsChecked = on, MinHeight = 40, VerticalContentAlignment = VerticalAlignment.Center, Content = Label(Str(n.Spec, "text"), 16, "TextBrush") };
        c.Click += (_, _) =>
        {
            // Stav určuje doplněk: prvek ukazuje popis, dokud nepřijde nový.
            c.IsChecked = on;
            Fire(n.Spec, "onChange", !on);
        };
        return c;
    }

    private static Border Pill(JsonElement s, double size, Thickness padding, bool selected)
    {
        string brush = selected ? "" : Tone(s, "GreenDarkBrush");
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        if (Str(s, "ikona").Length > 0)
        {
            TextBlock g = Glyph(Str(s, "ikona"), size, "TextBrush");
            g.Margin = new Thickness(0, 0, 5, 0);
            row.Children.Add(g);
        }
        TextBlock t = Label(Str(s, "text"), size, "TextBrush", selected);
        t.TextWrapping = TextWrapping.NoWrap;
        t.TextTrimming = TextTrimming.CharacterEllipsis;
        row.Children.Add(t);
        foreach (TextBlock x in row.Children) x.Foreground = selected ? Brushes.White : UiHelpers.Brush(brush);
        return new Border
        {
            Background = UiHelpers.Brush(selected ? "AccentBrush" : Str(s, "barva").Length == 0 ? "GreenLightBrush" : "InputBgBrush"),
            CornerRadius = new CornerRadius(16),
            Padding = padding,
            Margin = new Thickness(0, 0, 8, 6),
            Child = row
        };
    }

    private FrameworkElement Chips(Node n)
    {
        // Vodorovný posun prstem (posun) se myší ovládá špatně, proto se na počítači vždy zalomí.
        var box = new WrapPanel();
        List<JsonElement> items = Maps(Get(n.Spec, "polozky"));
        for (int i = 0; i < items.Count; i++)
        {
            int index = i;
            Border b = Pill(items[i], 15, new Thickness(14, 7, 14, 7), Yes(items[i], "vybrano"));
            if (Fn(items[i], "onClick") >= 0) Click(b, () => Fire(Item(n, index), "onClick"));
            box.Children.Add(b);
        }
        return box;
    }

    // ------------------------------------------------------------------ tabulka

    private static List<JsonElement> Values(JsonElement row)
        => Get(row, "bunky") is { ValueKind: JsonValueKind.Array } l ? l.EnumerateArray().ToList() : new List<JsonElement>();

    /// <summary>Stejné sloupce a řádky, liší se jen hodnoty.</summary>
    private static bool SameTable(JsonElement x, JsonElement y)
    {
        List<JsonElement> l = Maps(Get(x, "radky")), r = Maps(Get(y, "radky"));
        return new[] { "sloupce", "popisek", "zahlavi", "sirkaPopisu" }.All(k => Same(Get(x, k), Get(y, k)))
            && l.Count == r.Count && Fn(x, "onChange") >= 0 == Fn(y, "onChange") >= 0
            && l.Zip(r).All(p => new[] { "klic", "popis", "styl" }.All(k => Same(Get(p.First, k), Get(p.Second, k)))
                && Values(p.First).Count == Values(p.Second).Count);
    }

    private static GridLength Star(JsonElement v)
        => new(v.ValueKind == JsonValueKind.Number && v.GetDouble() > 0 ? v.GetDouble() : 1, GridUnitType.Star);

    private FrameworkElement Table(Node n)
    {
        JsonElement s = n.Spec;
        List<JsonElement> columns = Maps(Get(s, "sloupce"));
        n.Cells = new List<Cell>();
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = Star(Get(s, "sirkaPopisu")) });
        foreach (JsonElement c in columns) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = Star(Get(c, "sirka")) });
        int rows = 0;
        int AddRow(double height)
        {
            grid.RowDefinitions.Add(new RowDefinition { MinHeight = height });
            return rows++;
        }
        void Add(FrameworkElement v, int row, int column, string style)
        {
            var b = new Border
            {
                Child = v, BorderBrush = UiHelpers.Brush("DividerBrush"), BorderThickness = new Thickness(column > 0 ? 1 : 0, row > 0 ? 1 : 0, 0, 0)
            };
            if (style == "dnes") b.Background = UiHelpers.Brush("GreenLightBrush");
            else if (style == "sedy" && UiHelpers.Brush("DividerBrush") is SolidColorBrush grey) b.Background = new SolidColorBrush(grey.Color) { Opacity = 0.55 };
            Grid.SetRow(b, row);
            Grid.SetColumn(b, column);
            grid.Children.Add(b);
        }
        if (Yes(s, "zahlavi"))
        {
            int row = AddRow(30);
            Add(CellText(Str(s, "popisek"), 14, "Text2Brush"), row, 0, "sedy");
            for (int i = 0; i < columns.Count; i++) Add(CellText(Str(columns[i], "nazev"), 14, "Text2Brush"), row, i + 1, "sedy");
        }
        var above = new Cell?[columns.Count];
        foreach (JsonElement r in Maps(Get(s, "radky")))
        {
            int row = AddRow(38);
            string style = Str(r, "styl");
            TextBlock label = CellText(Str(r, "popis"), 16, "TextBrush");
            if (style == "dnes") label.FontWeight = FontWeights.Bold;
            Add(label, row, 0, style);
            List<JsonElement> values = Values(r);
            for (int i = 0; i < values.Count && i < columns.Count; i++)
            {
                var c = new Cell { Row = Str(r, "klic"), Column = Str(columns[i], "klic") };
                if (Fn(s, "onChange") >= 0) c.Edit = Editor(n, c, Str(columns[i], "druh") == "cislo", Str(r, "popis") + ", " + Str(columns[i], "nazev"));
                else c.Text = CellText("", 16, "TextBrush");
                Fill(n, c, values[i]);
                Add((FrameworkElement?)c.Edit ?? c.Text!, row, i + 1, style);
                n.Cells.Add(c);
                if ((c.Above = above[i]) != null) above[i]!.Below = c;
                above[i] = c;
            }
            if (Str(s, "kRadku") is { Length: > 0 } to && to == Str(r, "klic"))
                label.Loaded += (_, _) => label.Dispatcher.BeginInvoke(() => label.BringIntoView(new Rect(0, -160, 1, 400)), System.Windows.Threading.DispatcherPriority.Background);
        }
        return new Border
        {
            Child = grid, Background = UiHelpers.Brush("CardBrush"), BorderBrush = UiHelpers.Brush("DividerBrush"), BorderThickness = new Thickness(1)
        };
    }

    private static TextBlock CellText(string text, double size, string brush)
    {
        TextBlock t = Label(text, size, brush);
        t.HorizontalAlignment = HorizontalAlignment.Center;
        t.VerticalAlignment = VerticalAlignment.Center;
        t.TextAlignment = TextAlignment.Center;
        t.Margin = new Thickness(4, 3, 4, 3);
        return t;
    }

    private TextBox Editor(Node n, Cell c, bool number, string name)
    {
        var e = new TextBox
        {
            Style = (Style)Application.Current.FindResource("InputBox"),
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), MinHeight = 36,
            Padding = new Thickness(6, 4, 6, 4),
            TextAlignment = number ? TextAlignment.Center : TextAlignment.Left,
            TextWrapping = number ? TextWrapping.NoWrap : TextWrapping.Wrap
        };
        System.Windows.Automation.AutomationProperties.SetName(e, name);
        ForwardWheel(e);
        e.GotKeyboardFocus += (_, _) => { if (number) e.SelectAll(); };
        e.LostKeyboardFocus += (_, _) => Commit(n, c, _fire);
        e.PreviewKeyDown += (_, ev) =>
        {
            // Jako v tabulce: Enter a šipka dolů o řádek níž, Shift + Enter a šipka nahoru výš.
            bool up = ev.Key == Key.Up || ev.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Shift;
            if (!up && ev.Key is not (Key.Enter or Key.Down)) return;
            ev.Handled = true;
            if ((up ? c.Above : c.Below)?.Edit is { } to) to.Focus();
            else if (ev.Key == Key.Enter) Commit(n, c, _fire);
        };
        return e;
    }

    /// <summary>Hodnota z doplňku; rozepsanou buňku nemění.</summary>
    private void Fill(Node n, Cell c, JsonElement value)
    {
        string text = value.ValueKind == JsonValueKind.Object ? Str(value, "text") : value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
        if (c.Text != null)
        {
            c.Text.Text = text;
            c.Text.Foreground = UiHelpers.Brush(Tone(value, "TextBrush"));
            c.Text.FontWeight = Yes(value, "tucne") ? FontWeights.Bold : FontWeights.Normal;
            return;
        }
        TextBox e = c.Edit!;
        if (c.Base != null && (e.Text != c.Base || _answered < n.LastSent)) return;
        c.Base = text;
        if (e.Text != text) e.Text = text;
    }

    private static void Commit(Node n, Cell c, Func<int, object?, int> to)
    {
        int id = Fn(n.Spec, "onChange");
        if (c.Edit == null || id < 0 || c.Edit.Text == c.Base) return;
        c.Base = c.Edit.Text;
        n.LastSent = to(id, new[] { c.Row, c.Column, c.Base });
    }

    /// <summary>Odešle rozepsanou buňku, než přijde jiná událost.</summary>
    public void Commit(Func<int, object?, int> to) => Commit(_nodes, to);

    private static void Commit(List<Node> nodes, Func<int, object?, int> to)
    {
        foreach (Node n in nodes)
        {
            foreach (Cell c in n.Cells ?? new List<Cell>()) Commit(n, c, to);
            Commit(n.Children, to);
        }
    }

    private FrameworkElement Tabs(Node n)
    {
        List<JsonElement> items = Maps(Get(n.Spec, "polozky"));
        var box = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1 };
        for (int i = 0; i < items.Count; i++)
        {
            int index = i;
            bool on = Yes(items[i], "vybrano");
            TextBlock t = Label(Str(items[i], "text"), 16, "TextBrush", on);
            if (on) t.Foreground = Brushes.White;
            t.HorizontalAlignment = HorizontalAlignment.Center;
            var b = new Border
            {
                Background = on ? UiHelpers.Brush("AccentBrush") : Brushes.Transparent,
                CornerRadius = new CornerRadius(11),
                MinHeight = 40,
                Child = t
            };
            Click(b, () => Fire(Item(n, index), "onClick"));
            box.Children.Add(b);
        }
        return new Border
        {
            Background = UiHelpers.Brush("CardBrush"),
            BorderBrush = UiHelpers.Brush("DividerBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Child = box
        };
    }

    private FrameworkElement ListElement(Node n)
    {
        var box = new StackPanel();
        List<JsonElement> items = Maps(Get(n.Spec, "polozky"));
        for (int i = 0; i < items.Count; i++)
        {
            if (i > 0) box.Children.Add(new Border { Height = 1, Background = UiHelpers.Brush("DividerBrush") });
            box.Children.Add(ListRow(n, i, items[i]));
        }
        return UiHelpers.Card(box, new Thickness(2));
    }

    private FrameworkElement ListRow(Node n, int i, JsonElement s)
    {
        var grid = new Grid { MinHeight = 44 };
        for (int c = 0; c < 4; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = c == 2 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        void Put(FrameworkElement e, int column)
        {
            Grid.SetColumn(e, column);
            grid.Children.Add(e);
        }

        if (Get(s, "zaskrtnuto").ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            bool on = Yes(s, "zaskrtnuto");
            var c = new CheckBox { IsChecked = on, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            System.Windows.Automation.AutomationProperties.SetName(c, Str(s, "text"));
            c.Click += (_, _) =>
            {
                c.IsChecked = on;
                Fire(Item(n, i), "onZaskrtnout", !on);
            };
            Put(c, 0);
        }
        if (Str(s, "avatar").Length > 0)
        {
            Border av = UiHelpers.Avatar(Str(s, "avatar"), 40);
            av.Margin = new Thickness(0, 0, 12, 0);
            Put(av, 1);
        }
        else if (Str(s, "ikona").Length > 0)
        {
            TextBlock g = Glyph(Str(s, "ikona"), 20, "GreenDarkBrush");
            g.Margin = new Thickness(2, 0, 14, 0);
            Put(g, 1);
        }
        var col = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        bool done = Yes(s, "preskrtnuto");
        TextBlock title = Label(Str(s, "text"), 16, done ? "Text2Brush" : Tone(s, "TextBrush"), true);
        if (done) title.TextDecorations = TextDecorations.Strikethrough;
        col.Children.Add(title);
        if (Str(s, "popis").Length > 0)
        {
            TextBlock sub = Label(Str(s, "popis"), 14, "Text2Brush");
            sub.TextTrimming = TextTrimming.CharacterEllipsis;
            sub.MaxHeight = 40;
            sub.Margin = new Thickness(0, 3, 0, 0);
            col.Children.Add(sub);
        }
        List<JsonElement> tags = Maps(Get(s, "znacky"));
        if (tags.Count > 0)
        {
            var wrap = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            for (int k = 0; k < tags.Count; k++)
            {
                int index = k;
                Border p = Pill(tags[k], 13, new Thickness(8, 3, 8, 3), false);
                p.Margin = new Thickness(0, 0, 6, 4);
                if (Fn(tags[k], "onClick") >= 0)
                    Click(p, () => Fire(Maps(Get(Item(n, i), "znacky")).ElementAtOrDefault(index), "onClick"));
                wrap.Children.Add(p);
            }
            col.Children.Add(wrap);
        }
        Put(col, 2);
        JsonElement act = Get(s, "akce");
        if (act.ValueKind == JsonValueKind.Object)
            Put(IconButton(Str(act, "ikona"), Str(act, "text"), Tone(act, "Text2Brush"), () => Fire(Get(Item(n, i), "akce"), "onClick")), 3);

        var row = new Border
        {
            Background = Yes(s, "vybrano") ? UiHelpers.Brush("GreenLightBrush") : Brushes.Transparent,
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 8, 8, 8),
            Child = grid
        };
        if (Fn(s, "onClick") >= 0) Click(row, () => Fire(Item(n, i), "onClick"));
        if (Fn(s, "onPodrzeni") >= 0) Hold(row, () => Fire(Item(n, i), "onPodrzeni"));
        return row;
    }

    private static FrameworkElement Progress(JsonElement s) => new ProgressBar
    {
        Height = 6,
        Maximum = 1,
        Value = Get(s, "hodnota") is { ValueKind: JsonValueKind.Number } v ? Math.Clamp(v.GetDouble(), 0, 1) : 0,
        Foreground = UiHelpers.Brush("AccentBrush"),
        Background = UiHelpers.Brush("DividerBrush"),
        BorderThickness = new Thickness(0)
    };

    private static FrameworkElement Empty(JsonElement s)
    {
        var box = new StackPanel { Margin = new Thickness(24, 48, 24, 24) };
        TextBlock g = Glyph(Str(s, "ikona"), 44, "Text2Brush");
        TextBlock t = Label(Str(s, "text"), 17, "TextBrush", true);
        TextBlock d = Label(Str(s, "popis"), 16, "Text2Brush");
        t.Margin = new Thickness(0, 10, 0, 6);
        foreach (TextBlock x in new[] { g, t, d })
        {
            x.HorizontalAlignment = HorizontalAlignment.Center;
            x.TextAlignment = TextAlignment.Center;
            box.Children.Add(x);
        }
        return box;
    }
}
