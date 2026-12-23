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
/// (i pravým tlačítkem) přejmenovat / sloučit / smazat. Změny platí hned.
/// </summary>
public sealed class TagPicker
{
    private readonly Db _db;
    private readonly string _scope;
    private readonly List<string>? _ids;    // zprávy nebo poznámky; null = výběr v _chosen
    private readonly List<string>? _chosen; // filtr, nebo štítky ještě neuložené poznámky
    private readonly bool _filter, _manage, _notes;
    private readonly Window _win;

    private readonly TextBlock _info = Small(""), _shown = Small("");
    private readonly TextBox _search;
    private readonly StackPanel _rowsPanel = new();
    private readonly HashSet<string> _seen = new(); // odškrtnutý štítek nezmizí, dokud je okno otevřené
    private List<List<string>> _ticks = new();
    private List<string>? _top;
    private List<TagList.Entry> _all = new();
    private int _untagged;
    private string? _only;
    private bool _confirmed, _changed;

    /// <summary>Štítky zpráv nebo poznámek; true = zavřeno tlačítkem Hotovo.</summary>
    public static bool Edit(Window? owner, Db db, string scope, IEnumerable<string> ids, string? preview) =>
        new TagPicker(owner, db, scope, ids.ToList(), null, false, preview).Run();

    /// <summary>Štítky poznámky, která ještě není uložená; mění přímo seznam chosen.</summary>
    public static bool Draft(Window? owner, Db db, string scope, List<string> chosen) =>
        new TagPicker(owner, db, scope, null, chosen, false, null).Run();

    /// <summary>Filtr podle štítků (musí mít všechny vybrané); mění přímo seznam chosen.</summary>
    public static bool Filter(Window? owner, Db db, string scope, List<string> chosen) =>
        new TagPicker(owner, db, scope, null, chosen, true, null).Run();

    private TagPicker(Window? owner, Db db, string scope, List<string>? ids, List<string>? chosen, bool filter, string? preview)
    {
        _db = db;
        _scope = scope;
        _ids = ids;
        _chosen = chosen;
        _filter = filter;
        _notes = scope == Db.NoteTagScope;
        _manage = _notes || scope.StartsWith("g:", StringComparison.Ordinal) || scope.StartsWith("p:", StringComparison.Ordinal);

        var shell = Dialogs.CreateShell(owner, filter ? "Filtr podle štítků" : "Štítky", 480);
        _win = shell.Window;
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(_shown, Dock.Right);
        head.Children.Add(_shown);
        head.Children.Add(_info);
        shell.Body.Children.Add(head);

        _search = new TextBox
        {
            Style = (Style)Application.Current.FindResource("InputBox"),
            Tag = _manage ? "Hledat nebo nový štítek" : "Hledat štítek"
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
        plus.ToolTip = "Přidat štítek";
        UiHelpers.A11y(plus, "Přidat štítek");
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
            shell.Body.Children.Add(new Border
            {
                BorderBrush = UiHelpers.Brush("DividerBrush"),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(0, 8, 0, 0),
                Child = new TextBlock
                {
                    Text = preview.Trim(),
                    FontSize = 14,
                    MaxHeight = 58,
                    Foreground = UiHelpers.Brush("Text2Brush"),
                    TextWrapping = TextWrapping.Wrap,
                    TextTrimming = TextTrimming.CharacterEllipsis
                }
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
            buttons.Children.Add(UiHelpers.Button("Zrušit filtr", "OutlineButton", (_, _) =>
            {
                chosen.Clear();
                _changed = true;
                Finish();
            }));
        }
        Button ok = UiHelpers.Button("Hotovo", "PrimaryButton", (_, _) => Finish());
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
        Reload();
    }

    private bool Run()
    {
        _win.ShowDialog();
        if (_changed) Bus.Post(Bus.REFRESH, null);
        return _confirmed;
    }

    private void Finish()
    {
        _confirmed = true;
        _win.Close();
    }

    private static TextBlock Small(string text) => new()
    {
        Text = text,
        FontSize = 13,
        Foreground = UiHelpers.Brush("Text2Brush"),
        TextWrapping = TextWrapping.NoWrap,
        TextTrimming = TextTrimming.CharacterEllipsis
    };

    // ------------------------------------------------------------------ data

    /// <summary>Znovu načte štítky a jejich počty (po změně).</summary>
    private void Reload()
    {
        IEnumerable<string> extra = _seen.Concat((_chosen ?? new()).Where(t => t != TagList.None));
        _all = TagList.Merge(_db.TagEntries(_scope).Concat(extra.Select(t => new TagList.Entry(t, 0))));
        foreach (TagList.Entry e in _all) _seen.Add(e.Name);
        if (_ids != null)
        {
            Dictionary<string, List<string>>? map = _notes ? null : _db.GetTagsForMessages(_ids);
            _ticks = _ids.Select(id => map == null ? _db.GetNoteTags(id) : map.GetValueOrDefault(id) ?? new()).ToList();
        }
        _top ??= _all.Where(e => On(e.Name)).Select(e => e.Name).ToList();
        if (_filter) _untagged = _db.CountUntagged(_scope);
        Refresh();
    }

    private bool On(string name) => _ids == null ? TagList.Has(_chosen, name)
        : _ticks.Count > 0 && _ticks.All(t => TagList.Has(t, name));

    private string CountText(int n) => _notes ? TagList.Count(n, "poznámka", "poznámky", "poznámek")
        : _manage ? TagList.Count(n, "zpráva", "zprávy", "zpráv") : TagList.Count(n, "položka", "položky", "položek");

    private void Refresh()
    {
        string text = _search.Text;
        List<TagList.Entry> rows = TagList.Show(_all, text, _top!, _only);
        _info.Text = (_ids is { Count: > 1 } ? CountText(_ids.Count) + " · " : "")
            + $"vybráno {_all.Count(e => On(e.Name))} z {_all.Count}";
        _shown.Text = $"Zobrazeno: {rows.Count} / {_all.Count}";

        _rowsPanel.Children.Clear();
        string? name = TagList.Clean(text);
        bool create = _manage && name != null && TagList.Find(_all, name) == null;
        if (create)
        {
            Button b = UiHelpers.Button($"+ Založit „{name}“", "TextButton", (_, _) => Pick());
            b.HorizontalAlignment = HorizontalAlignment.Left;
            _rowsPanel.Children.Add(b);
        }
        if (_filter && TagList.Query(text).Length == 0) _rowsPanel.Children.Add(Row(new TagList.Entry(TagList.None, _untagged)));
        foreach (TagList.Entry e in rows) _rowsPanel.Children.Add(Row(e));
        if (rows.Count == 0 && !create)
        {
            _rowsPanel.Children.Add(new TextBlock
            {
                Text = _all.Count > 0 ? "Takový štítek tu není"
                    : "Zatím žádné štítky" + (_manage ? "\nNapište nahoře název a potvrďte Enterem nebo plusem." : ""),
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
        bool none = e.Name == TagList.None, on = On(e.Name);
        var col = new StackPanel { Margin = new Thickness(6, 0, 0, 0) };
        col.Children.Add(new TextBlock
        {
            Text = Label(e.Name),
            FontSize = 16,
            FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = UiHelpers.Brush("TextBrush"),
            TextWrapping = TextWrapping.Wrap
        });
        col.Children.Add(Small(e.Count > 0 || none ? CountText(e.Count) : _notes ? "zatím bez poznámky" : "zatím bez zprávy"));
        var box = new CheckBox { Content = col, IsChecked = on, VerticalContentAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand };
        AutomationProperties.SetName(box, Label(e.Name));
        box.Click += (_, _) => Set(e.Name, box.IsChecked == true);
        var row = new DockPanel { Margin = new Thickness(0, 0, 8, 0), Background = System.Windows.Media.Brushes.Transparent };
        if (_manage && !none)
        {
            var menu = new ContextMenu();
            var rename = new MenuItem { Header = "Přejmenovat" };
            rename.Click += (_, _) => Rename(e);
            var delete = new MenuItem { Header = "Smazat štítek" };
            delete.Click += (_, _) => Delete(e);
            menu.Items.Add(rename);
            menu.Items.Add(delete);
            row.ContextMenu = menu;
            Button more = UiHelpers.Button("\uE712", "IconButton");
            more.FontFamily = UiHelpers.IconFont;
            more.ToolTip = "Přejmenovat, smazat";
            UiHelpers.A11y(more, "Možnosti štítku " + e.Name);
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
        _changed = true;
        if (_ids == null) TagList.Toggle(_chosen!, name, on);
        else if (!_db.SetTag(_scope, _ids, name, on))
            Bus.Toast($"Jedna zpráva nebo poznámka může mít nejvýš {Db.MaxTags} štítků");
        Reload();
    }

    /// <summary>Enter nebo plus: vybere přesně takový štítek, a když není, založí ho.</summary>
    private void Pick()
    {
        string? name = TagList.Clean(_search.Text);
        if (name == null) return;
        TagList.Entry? e = TagList.Find(_all, name);
        if (e == null)
        {
            if (!_manage) return;
            _db.AddTagName(_scope, name);
        }
        // Název zůstane v poli a seznam ukáže jen tento štítek, dokud se text nezmění.
        _only = e?.Name ?? name;
        Set(_only, true);
    }

    private void Delete(TagList.Entry e)
    {
        string text = e.Count == 0 ? "Zatím ho nic nemá."
            : _notes ? $"Odebere se z poznámek ({e.Count}), poznámky zůstanou." : $"Odebere se ze zpráv ({e.Count}), zprávy zůstanou.";
        if (Dialogs.Confirm(_win, $"Smazat štítek „{e.Name}“?", text, "Smazat", danger: true)) Replace(e.Name, null);
    }

    private void Rename(TagList.Entry e)
    {
        string? name = TagList.Clean(Dialogs.Prompt(_win, "Přejmenovat", "Název štítku", e.Name));
        if (name == null || name == e.Name) return;
        TagList.Entry? other = TagList.Find(_all, name, e.Name);
        if (other != null && !Dialogs.Confirm(_win, "Sloučit štítky?",
                $"Štítek „{other.Name}“ už existuje. {(_notes ? "Poznámky" : "Zprávy")} se štítkem „{e.Name}“ dostanou ten.", "Sloučit")) return;
        Replace(e.Name, other?.Name ?? name);
    }

    private void Replace(string name, string? to)
    {
        _changed = true;
        _db.ReplaceTag(_scope, name, to);
        _seen.RemoveWhere(t => TagList.Same(t, name));
        if (to != null) _seen.Add(to);
        if (_chosen != null && TagList.Has(_chosen, name))
        {
            TagList.Toggle(_chosen, name, false);
            if (to != null) TagList.Toggle(_chosen, to, true);
        }
        if (to != null && TagList.Has(_top, name)) _top!.Add(to);
        _only = null;
        Reload();
    }

    // ------------------------------------------------------------------ řádek filtru

    public static string Label(string name) => name == TagList.None ? "Bez štítku" : name;

    /// <summary>Tlačítko Štítky (otevře okno) a vybrané štítky, kliknutím se odeberou.</summary>
    public static void FillFilterRow(Panel row, Db db, string scope, List<string> filter, Action changed)
    {
        row.Children.Clear();
        row.Children.Add(Chip("🏷 Štítky", "Filtr podle štítků", () =>
        {
            Filter(Window.GetWindow(row), db, scope, filter);
            changed();
        }));
        foreach (string t in filter.ToList())
            row.Children.Add(Chip(Label(t) + "  ✕", "Odebrat z filtru: " + Label(t), () =>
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
