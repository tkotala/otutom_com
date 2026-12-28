using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using NotesOtuTom.Core.Data;
using NotesOtuTom.Core.Engine;

namespace NotesOtuTom.App.Views;

/// <summary>
/// Okno štítků pro celou aplikaci (0.9.32), stejné jako v doplňku Čtení Bible (Android ui/TagPicker.java):
/// hledání bez diakritiky, založení Enterem nebo plusem, všechny štítky se zaškrtnutím a počtem, nabídka ⋮
/// (i pravým tlačítkem) přejmenovat / sloučit / smazat. Změny se zapíšou až tlačítkem Hotovo (TagEdit), při zavření
/// jinak se okno zeptá. Seznam je společný celé aplikaci.
/// </summary>
public sealed class TagPicker
{
    private readonly Db _db;
    private readonly string _scope;
    private readonly List<string>? _ids;    // zprávy nebo poznámky; null = výběr v _chosen
    private readonly List<string>? _chosen; // filtr, nebo štítky ještě neuložené poznámky
    private readonly bool _filter, _notes;
    private readonly string[]? _words;      // jak se počítají záznamy doplňku; null = zprávy nebo poznámky
    private readonly Window _win;

    private readonly TextBlock _info = Small(""), _shown = Small("");
    private readonly TextBox _search;
    private readonly StackPanel _rowsPanel = new();
    private readonly TagEdit _edit;
    private readonly List<string> _top;
    private readonly int _untagged;
    private string? _only;
    private bool _confirmed;

    /// <summary>Štítky zpráv nebo poznámek; true = zavřeno tlačítkem Hotovo.</summary>
    public static bool Edit(Window? owner, Db db, string scope, IEnumerable<string> ids, string? preview) =>
        new TagPicker(owner, db, scope, ids.ToList(), null, false, preview).Run();

    /// <summary>Štítky poznámky, která ještě není uložená; mění přímo seznam chosen.</summary>
    public static bool Draft(Window? owner, Db db, string scope, List<string> chosen) =>
        new TagPicker(owner, db, scope, null, chosen, false, null).Run();

    /// <summary>Filtr podle štítků (musí mít všechny vybrané); mění přímo seznam chosen.</summary>
    public static bool Filter(Window? owner, Db db, string scope, List<string> chosen) =>
        new TagPicker(owner, db, scope, null, chosen, true, null).Run();

    /// <summary>Štítky záznamů doplňku; words = tvary „poznámka, poznámky, poznámek“. true = zavřeno tlačítkem Hotovo.</summary>
    public static bool Plugin(Window? owner, Db db, string scope, List<string> keys, List<string> words, string? preview) =>
        new TagPicker(owner, db, scope, keys, null, false, preview, words).Run();

    public static bool PluginFilter(Window? owner, Db db, string scope, List<string> chosen, List<string> words) =>
        new TagPicker(owner, db, scope, null, chosen, true, null, words).Run();

    private TagPicker(Window? owner, Db db, string scope, List<string>? ids, List<string>? chosen, bool filter, string? preview,
        List<string>? words = null)
    {
        bool plugin = words != null;
        _words = words == null ? null : words.Count == 3 ? words.ToArray() : new[] { "záznam", "záznamy", "záznamů" };
        _db = db;
        _scope = scope;
        _ids = ids;
        _chosen = chosen;
        _filter = filter;
        _notes = scope == Db.NoteTagScope;
        Dictionary<string, List<string>>? map = ids == null || _notes ? null : plugin ? db.GetPluginTags(scope) : db.GetTagsForMessages(ids);
        IEnumerable<List<string>> items = ids == null ? new[] { chosen! }
            : ids.Select(id => map == null ? db.GetNoteTags(id) : map.GetValueOrDefault(id) ?? new());
        _edit = new TagEdit(db.TagEntries(scope), items, filter, Db.MaxTags);
        _top = _edit.All.Where(e => _edit.On(e.Name)).Select(e => e.Name).ToList();
        if (filter) _untagged = db.CountUntagged(scope);

        var shell = Dialogs.CreateShell(owner, filter ? Lang.T("Filtr podle štítků") : Lang.T("Štítky"), 480);
        _win = shell.Window;
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(_shown, Dock.Right);
        head.Children.Add(_shown);
        head.Children.Add(_info);
        shell.Body.Children.Add(head);

        _search = new TextBox
        {
            Style = (Style)Application.Current.FindResource("InputBox"),
            Tag = Lang.T("Hledat nebo nový štítek")
        };
        AutomationProperties.SetName(_search, (string)_search.Tag);
        _search.TextChanged += (_, _) =>
        {
            _only = null;
            Refresh();
        };
        _search.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            Pick();
        };
        Button plus = UiHelpers.Button("\uE710", "IconButton", (_, _) => Pick());
        plus.FontFamily = UiHelpers.IconFont;
        plus.ToolTip = Lang.T("Přidat štítek");
        UiHelpers.A11y(plus, Lang.T("Přidat štítek"));
        var line = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(plus, Dock.Right);
        line.Children.Add(plus);
        line.Children.Add(_search);
        shell.Body.Children.Add(line);

        shell.Body.Children.Add(new ScrollViewer
        {
            Content = _rowsPanel,
            Height = 380,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });

        if (!string.IsNullOrWhiteSpace(preview))
        {
            (string place, string text) = TagList.Preview(preview);
            var box = new StackPanel();
            if (place.Length > 0)
                box.Children.Add(new TextBlock
                {
                    Text = place, FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
                    Foreground = UiHelpers.Brush("TextBrush"), Margin = new Thickness(0, 0, 0, 4)
                });
            // Celý text: místo (📖) stojí nad ním, vidět jsou tři řádky a zbytek se posune.
            box.Children.Add(new ScrollViewer
                {
                    MaxHeight = 60,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    PanningMode = PanningMode.VerticalOnly,
                    Content = new TextBlock
                    {
                        Text = text,
                        FontSize = 14,
                        LineHeight = 20,
                        LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                        Foreground = UiHelpers.Brush("Text2Brush"),
                        TextWrapping = TextWrapping.Wrap
                    }
                });
            shell.Body.Children.Add(new Border
            {
                BorderBrush = UiHelpers.Brush("DividerBrush"),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(0, 8, 0, 0),
                Child = box
            });
        }

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        if (filter && chosen is { Count: > 0 })
        {
            buttons.Children.Add(UiHelpers.Button(Lang.T("Zrušit filtr"), "OutlineButton", (_, _) =>
            {
                _edit.Item(0).Clear();
                Finish();
            }));
        }
        Button ok = UiHelpers.Button(Lang.T("Hotovo"), "PrimaryButton", (_, _) => Finish());
        ok.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(ok);
        shell.Body.Children.Add(buttons);

        _win.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            _win.Close();
        };
        _win.Loaded += (_, _) => _search.Focus();
        _win.Closing += (_, e) =>
        {
            if (_confirmed) return;
            // Bez Hotovo: když je co ztratit, zeptá se; výběr filtru platí i tak.
            int c = _edit.Changed() ? Dialogs.Choice(_win, Lang.T("Uložit změny štítků?"), Lang.T("Změny se zatím nezapsaly."), Lang.T("Hotovo"), Lang.T("Zahodit změny"), danger: false) : 1;
            if (c < 0) e.Cancel = true;
            else if (c == 1) Save();
        };
        Refresh();
    }

    private bool Run()
    {
        _win.ShowDialog();
        return _confirmed;
    }

    private void Finish()
    {
        _confirmed = true;
        Save();
        _win.Close();
    }

    private sealed record Target(Db Db, string Scope, List<string>? Ids) : TagEdit.ITarget
    {
        public void Create(string name) => Db.AddTagName(name);
        public void Set(string name, bool on) { if (Ids != null) Db.SetTag(Scope, Ids, name, on); }
        public void Replace(string name, string? to) => Db.ReplaceTag(name, to);
    }

    private void Save()
    {
        bool refresh = _edit.Changed();
        _edit.Save(new Target(_db, _scope, _ids));
        if (_chosen != null)
        {
            _chosen.Clear();
            _chosen.AddRange(_edit.Item(0));
        }
        if (refresh) Bus.Post(Bus.REFRESH, null);
    }

    private static TextBlock Small(string text) => new()
    {
        Text = text,
        FontSize = 13,
        Foreground = UiHelpers.Brush("Text2Brush"),
        TextWrapping = TextWrapping.NoWrap,
        TextTrimming = TextTrimming.CharacterEllipsis
    };

    private string CountText(int n) => _words != null ? Lang.N(n, _words[0], _words[1], _words[2]) : _notes ? Lang.N(n, "poznámka", "poznámky", "poznámek")
        : _scope.StartsWith("g:", StringComparison.Ordinal) || _scope.StartsWith("p:", StringComparison.Ordinal)
            ? Lang.N(n, "zpráva", "zprávy", "zpráv") : Lang.N(n, "položka", "položky", "položek");

    private void Refresh()
    {
        string text = _search.Text;
        List<TagList.Entry> all = _edit.All, rows = TagList.Show(all, text, _top, _only);
        _info.Text = Lang.T("{0}vybráno {1} z {2}", (_ids is { Count: > 1 } ? CountText(_ids.Count) + " · " : ""), all.Count(e => _edit.On(e.Name)), all.Count);
        _shown.Text = Lang.T("Zobrazeno: {0} / {1}", rows.Count, all.Count);

        _rowsPanel.Children.Clear();
        string? name = TagList.Clean(text);
        bool create = name != null && TagList.Find(all, name) == null;
        if (create)
        {
            Button b = UiHelpers.Button(Lang.T("+ Založit „{0}“", name), "TextButton", (_, _) => Pick());
            b.HorizontalAlignment = HorizontalAlignment.Left;
            _rowsPanel.Children.Add(b);
        }
        if (_filter && TagList.Query(text).Length == 0) _rowsPanel.Children.Add(Row(new TagList.Entry(TagList.None, _untagged)));
        foreach (TagList.Entry e in rows) _rowsPanel.Children.Add(Row(e));
        if (rows.Count == 0 && !create)
        {
            _rowsPanel.Children.Add(new TextBlock
            {
                Text = Lang.T("Zatím žádné štítky\nNapište nahoře název a potvrďte Enterem nebo plusem."),
                Foreground = UiHelpers.Brush("Text2Brush"),
                FontSize = 16,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(16, 32, 16, 16)
            });
        }
    }

    private UIElement Row(TagList.Entry e)
    {
        bool none = e.Name == TagList.None, on = _edit.On(e.Name);
        var col = new StackPanel { Margin = new Thickness(6, 0, 0, 0) };
        col.Children.Add(new TextBlock
        {
            Text = Label(e.Name),
            FontSize = 16,
            FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = UiHelpers.Brush("TextBrush"),
            TextWrapping = TextWrapping.Wrap
        });
        col.Children.Add(Small(e.Count > 0 || none ? CountText(e.Count) : _words != null ? Lang.T("zatím nepoužitý") : _notes ? Lang.T("zatím bez poznámky") : Lang.T("zatím bez zprávy")));
        var box = new CheckBox { Content = col, IsChecked = on, VerticalContentAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand };
        AutomationProperties.SetName(box, Label(e.Name));
        box.Click += (_, _) => Tick(e.Name, box.IsChecked == true);
        var row = new DockPanel { Margin = new Thickness(0, 0, 8, 0), Background = System.Windows.Media.Brushes.Transparent };
        if (!none)
        {
            var menu = new ContextMenu();
            var rename = new MenuItem { Header = Lang.T("Přejmenovat") };
            rename.Click += (_, _) => Rename(e);
            var delete = new MenuItem { Header = Lang.T("Smazat štítek") };
            delete.Click += (_, _) => Delete(e);
            menu.Items.Add(rename);
            menu.Items.Add(delete);
            row.ContextMenu = menu;
            Button more = UiHelpers.Button("\uE712", "IconButton");
            more.FontFamily = UiHelpers.IconFont;
            more.ToolTip = Lang.T("Přejmenovat, smazat");
            UiHelpers.A11y(more, Lang.T("Možnosti štítku {0}", e.Name));
            more.Click += (_, _) =>
            {
                menu.PlacementTarget = more;
                menu.IsOpen = true;
            };
            DockPanel.SetDock(more, Dock.Right);
            row.Children.Add(more);
        }
        row.Children.Add(box);
        return row;
    }

    // ------------------------------------------------------------------ akce

    private void Set(string name, bool on)
    {
        if (!_edit.Set(name, on)) Bus.Toast(Lang.T("Jedna zpráva nebo poznámka může mít nejvýš {0} štítků", Db.MaxTags));
        Refresh();
    }

    /// <summary>Zaškrtnutí v seznamu: přiřazený štítek se po hledání přenese do pole a zůstane v seznamu sám.</summary>
    private void Tick(string name, bool on)
    {
        if (on && !_filter && TagList.Query(_search.Text).Length > 0)
        {
            _search.Text = name;
            _search.CaretIndex = name.Length;
            _only = name;
        }
        Set(name, on);
    }

    /// <summary>Enter nebo plus: vybere přesně takový štítek, a když není, založí ho.</summary>
    private void Pick()
    {
        string? name = TagList.Clean(_search.Text);
        if (name == null) return;
        TagList.Entry? e = TagList.Find(_edit.All, name);
        if (e == null) _edit.Create(name);
        // Název zůstane v poli a seznam ukáže jen tento štítek, dokud se text nezmění.
        _only = e?.Name ?? name;
        Set(_only, true);
    }

    private void Delete(TagList.Entry e)
    {
        (int messages, int notes, int plugins) = _db.TagUse(e.Name);
        string text = messages + notes + plugins == 0 ? Lang.T("Zatím ho nic nemá.")
            : Lang.T("Odebere se v celé aplikaci: zprávy {0}, poznámky {1}, záznamy v doplňcích {2}. Samotné zprávy, poznámky ani záznamy se nesmažou.", messages, notes, plugins);
        if (Dialogs.Confirm(_win, Lang.T("Smazat štítek „{0}“?", e.Name), text, Lang.T("Smazat"), danger: true)) Replace(e.Name, null);
    }

    private void Rename(TagList.Entry e)
    {
        string? name = TagList.Clean(Dialogs.Prompt(_win, Lang.T("Přejmenovat"), Lang.T("Název štítku"), e.Name));
        if (name == null || name == e.Name) return;
        TagList.Entry? other = TagList.Find(_edit.All, name, e.Name);
        if (other != null && !Dialogs.Confirm(_win, Lang.T("Sloučit štítky?"),
                Lang.T("Štítek „{0}“ už existuje. Vše se štítkem „{1}“ dostane ten.", other.Name, e.Name), Lang.T("Sloučit"))) return;
        Replace(e.Name, other?.Name ?? name);
    }

    private void Replace(string name, string? to)
    {
        _edit.Replace(name, to);
        if (to != null && TagList.Has(_top, name)) _top.Add(to);
        _only = null;
        Refresh();
    }

    // ------------------------------------------------------------------ řádek filtru

    public static string Label(string name) => name == TagList.None ? Lang.T("Bez štítku") : name;

    /// <summary>Tlačítko Štítky (otevře okno) a vybrané štítky, kliknutím se odeberou.</summary>
    public static void FillFilterRow(Panel row, Db db, string scope, List<string> filter, Action changed)
    {
        row.Children.Clear();
        row.Children.Add(Chip(Lang.T("🏷 Štítky"), Lang.T("Filtr podle štítků"), () =>
        {
            Filter(Window.GetWindow(row), db, scope, filter);
            changed();
        }));
        foreach (string t in filter.ToList())
            row.Children.Add(Chip(Label(t) + "  ✕", Lang.T("Odebrat z filtru: {0}", Label(t)), () =>
            {
                filter.Remove(t);
                changed();
            }));
    }

    private static Button Chip(string text, string name, Action click)
    {
        Button b = UiHelpers.Button(text, "OutlineButton", (_, _) => click());
        b.Padding = new Thickness(12, 4, 12, 4);
        b.Margin = new Thickness(0, 0, 6, 4);
        b.FontSize = 14;
        b.ToolTip = name;
        AutomationProperties.SetName(b, name);
        return b;
    }
}
