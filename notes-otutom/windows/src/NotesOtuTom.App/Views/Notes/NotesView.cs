using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NotesOtuTom.Core;
using NotesOtuTom.Core.Data;
using DataGroup = NotesOtuTom.Core.Data.Group;
using DataMember = NotesOtuTom.Core.Data.Member;
using NotesOtuTom.Core.Engine;
using DataNote = NotesOtuTom.Core.Data.Note;

namespace NotesOtuTom.App.Views.Notes;

/// <summary>Seznam poznámek a sešitů (obdoba sekce Poznámky v MainActivity.java).</summary>
public sealed class NotesView : UserControl
{
    private readonly Engine _engine;
    private readonly StackPanel _notesPanel = new();
    private readonly ScrollViewer _scroll;
    private readonly Grid _listRoot = new();
    private readonly Grid _editorLayer = new();
    private readonly TextBox _searchBox = new();
    private readonly Border _searchRow;
    private readonly StackPanel _tagRow = new() { Orientation = Orientation.Horizontal };
    private NoteEditor? _currentEditor;
    private List<DataGroup> _notebooks = new();
    private string? _selectedNotebookId;
    private bool _subscribed;
    private bool _searchOpen;
    private string _query = "";
    private string? _tagFilter;
    private int _noteCount;
    private int _gridColumns;

    /// <summary>Žádost o otevření poznámky v samostatném editoru (pokud je odebrána).</summary>
    public event Action<string, string?>? OpenNoteRequested;

    /// <summary>Titulek, počet nebo ikony lišty se změnily – hlavní okno lištu překreslí.</summary>
    public event Action? HeaderChanged;

    /// <summary>Editor poznámky se otevřel (true) nebo zavřel (false) – má vlastní lištu, hlavní lišta a + se skryjí.</summary>
    public event Action<bool>? EditorVisibleChanged;

    /// <summary>Když není nikdo přihlášený k OpenNoteRequested, otevře editor přímo v této view.</summary>
    public bool OpenEditorInline { get; set; } = true;

    public NoteEditor? CurrentEditor => _currentEditor;
    public string? SelectedNotebookId => _selectedNotebookId;
    public bool EditorOpen => _editorLayer.Visibility == Visibility.Visible;

    public NotesView(Engine engine)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        Background = NoteUi.Bg;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 16;

        _scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            // Dole místo pro plovoucí tlačítko +, ať nezakrývá poslední poznámku.
            Padding = new Thickness(12, 10, 12, 92)
        };
        _searchRow = new Border { Padding = new Thickness(12, 10, 12, 0), Visibility = Visibility.Collapsed };
        BuildUi();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;

        ReloadNotebooks(_engine.Prefs.LastNotebook());
        RefreshNotes();
    }

    private void BuildUi()
    {
        var root = new Grid();
        _listRoot.Background = NoteUi.Bg;
        _listRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _listRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _listRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Hledání v poznámkách (lupa v liště), jako Android.
        _searchBox.Style = (Style)Application.Current.FindResource("InputBox");
        _searchBox.ToolTip = "Hledat v poznámkách…";
        _searchBox.Tag = "Hledat v poznámkách…";
        System.Windows.Automation.AutomationProperties.SetName(_searchBox, "Hledat v poznámkách");
        _searchBox.TextChanged += (_, _) =>
        {
            _query = _searchBox.Text.Trim();
            RefreshNotes();
        };
        _searchBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; ToggleSearch(); }
        };
        _searchRow.Child = _searchBox;
        Grid.SetRow(_searchRow, 0);
        _listRoot.Children.Add(_searchRow);

        // Aktivní filtr štítku: čip s ✕.
        _tagRow.Margin = new Thickness(14, 10, 14, 0);
        _tagRow.Visibility = Visibility.Collapsed;
        Grid.SetRow(_tagRow, 1);
        _listRoot.Children.Add(_tagRow);

        _notesPanel.Margin = new Thickness(0);
        _scroll.Content = _notesPanel;
        _scroll.SizeChanged += (_, _) =>
        {
            if (_engine.Prefs.NotesGrid() && GridColumns() != _gridColumns) RefreshNotes();
        };
        Grid.SetRow(_scroll, 2);
        _listRoot.Children.Add(_scroll);

        _editorLayer.Visibility = Visibility.Collapsed;
        _editorLayer.Background = NoteUi.Bg;
        root.Children.Add(_listRoot);
        root.Children.Add(_editorLayer);
        Content = root;
    }

    // ------------------------------------------------------------------ lišta (vykresluje hlavní okno)

    /// <summary>„Sešit ▾“ nebo „Poznámky ▾“ – klik otevře výběr sešitu.</summary>
    public string HeaderTitle
    {
        get
        {
            DataGroup? nb = CurrentNotebook();
            return (nb == null ? "Poznámky" : nb.Name) + " ▾";
        }
    }

    public string HeaderSubtitle => _noteCount + " poznámek";

    /// <summary>Ikony lišty v pořadí Androidu: řazení, mřížka/seznam, štítek, lupa, ⋮.</summary>
    public List<(string Glyph, string Tip, Action<FrameworkElement> Run)> HeaderActions()
    {
        bool grid = _engine.Prefs.NotesGrid();
        return new()
        {
            ("\uE8CB", "Řazení", ShowSortMenu),
            (grid ? "\uE8FD" : "\uF0E2", grid ? "Rozvržení: seznam" : "Rozvržení: mřížka", _ => ToggleLayout()),
            ("\uE8EC", "Filtr štítku", ShowTagMenu),
            ("\uE721", "Hledat", _ => ToggleSearch()),
            ("\uE712", "Další možnosti", ShowNotebookMenu)
        };
    }

    /// <summary>Výběr sešitu: nahoře všechny a přidání, u každého sešitu úprava.</summary>
    public void ShowNotebookChooser(FrameworkElement anchor)
    {
        Action? then = null;
        Dialogs.Sheet(Window.GetWindow(this), "Sešity", close =>
        {
            void Run(Action a)
            {
                then = a;
                close();
            }
            var list = new StackPanel();
            list.Children.Add(NotebookRow("\uE8F1", "Všechny sešity", _selectedNotebookId == null, () => Run(() => SelectNotebook(null)),
                "\uE710", "Přidat", () => Run(CreateNotebookFlow)));
            list.Children.Add(new Border { Height = 1, Background = UiHelpers.Brush("DividerBrush"), Margin = new Thickness(0, 4, 0, 4) });
            foreach (DataGroup g in _notebooks)
            {
                list.Children.Add(NotebookRow("\uE70B", g.Name, _selectedNotebookId == g.Id, () => Run(() => SelectNotebook(g.Id)),
                    "\uE70F", "Upravit", () => Run(() => EditNotebookFlow(g))));
            }
            return new ScrollViewer { Content = list, MaxHeight = 460, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        });
        then?.Invoke();
    }

    private static UIElement NotebookRow(string icon, string name, bool on, Action open, string linkIcon, string link, Action run)
    {
        Button Cell(string glyph, double glyphSize, string text, bool bold, string brush, Action click)
        {
            var d = new DockPanel();
            var i = new TextBlock
            {
                Text = glyph, FontFamily = UiHelpers.IconFont, FontSize = glyphSize, Foreground = UiHelpers.Brush(brush),
                Margin = new Thickness(0, 0, glyphSize > 16 ? 12 : 6, 0), VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(i, Dock.Left);
            d.Children.Add(i);
            d.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = text, FontSize = 16, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, Foreground = UiHelpers.Brush(brush),
                TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
            });
            var b = new Button
            {
                Content = d, Style = (Style)Application.Current.FindResource("NavItemButton"), HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(10, 10, 10, 10)
            };
            UiHelpers.A11y(b, text);
            b.Click += (_, _) => click();
            return b;
        }
        var row = new DockPanel();
        Button l = Cell(linkIcon, 15, link, true, "AccentDarkBrush", run);
        System.Windows.Automation.AutomationProperties.SetName(l, link + " – " + name);
        DockPanel.SetDock(l, Dock.Right);
        row.Children.Add(l);
        row.Children.Add(Cell(icon, 19, name, on, on ? "AccentDarkBrush" : "TextBrush", open));
        return row;
    }

    public void NewNote() => NewNoteFlow();

    private static void AddItem(ItemsControl menu, string header, Action action, bool check = false)
    {
        var item = new MenuItem { Header = new Emoji.Wpf.TextBlock { Text = header } };
        if (check)
        {
            // Zvolená možnost: zelená fajfka (šablona MenuItem IsChecked nekreslí).
            item.Icon = new TextBlock
            {
                Text = "\uE73E",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 14,
                Foreground = UiHelpers.Brush("AccentDarkBrush")
            };
            item.FontWeight = FontWeights.SemiBold;
        }
        item.Click += (_, _) => action();
        menu.Items.Add(item);
    }

    private static void Open(ContextMenu menu, FrameworkElement anchor)
    {
        menu.PlacementTarget = anchor;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void SelectNotebook(string? id)
    {
        _selectedNotebookId = id;
        _engine.Prefs.SetLastNotebook(id);
        RefreshNotes();
    }

    private void ShowSortMenu(FrameworkElement anchor)
    {
        bool alpha = _engine.Prefs.NotesAlphabetical();
        var menu = new ContextMenu();
        AddItem(menu, "Poslední upravené", () => { _engine.Prefs.SetNotesAlphabetical(false); RefreshNotes(); }, !alpha);
        AddItem(menu, "Abecedně", () => { _engine.Prefs.SetNotesAlphabetical(true); RefreshNotes(); }, alpha);
        Open(menu, anchor);
    }

    private void ToggleLayout()
    {
        _engine.Prefs.SetNotesGrid(!_engine.Prefs.NotesGrid());
        RefreshNotes();
    }

    private void ShowTagMenu(FrameworkElement anchor)
    {
        List<string> tags = _engine.Db.GetAllNoteTags();
        if (tags.Count == 0)
        {
            Bus.Toast("Zatím žádné poznámky se štítkem");
            return;
        }
        var menu = new ContextMenu();
        AddItem(menu, "Všechny štítky", () => SetTagFilter(null), _tagFilter == null);
        foreach (string t in tags)
        {
            string tag = t;
            AddItem(menu, tag, () => SetTagFilter(tag), tag == _tagFilter);
        }
        Open(menu, anchor);
    }

    private void SetTagFilter(string? tag)
    {
        _tagFilter = string.IsNullOrWhiteSpace(tag) ? null : tag;
        _tagRow.Children.Clear();
        if (_tagFilter != null)
        {
            _tagRow.Children.Add(new Border
            {
                Background = UiHelpers.Brush("AccentLightBrush"),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(10, 3, 10, 3),
                Child = new TextBlock { Text = "🏷 " + _tagFilter, FontSize = 14, Foreground = UiHelpers.Brush("AccentDarkBrush") }
            });
            var clear = UiHelpers.Button("✕", "IconButton", (_, _) => SetTagFilter(null));
            UiHelpers.A11y(clear, "Zrušit filtr štítku");
            clear.FontSize = 14;
            _tagRow.Children.Add(clear);
        }
        _tagRow.Visibility = _tagFilter == null ? Visibility.Collapsed : Visibility.Visible;
        RefreshNotes();
    }

    private void ToggleSearch()
    {
        _searchOpen = !_searchOpen;
        _searchRow.Visibility = _searchOpen ? Visibility.Visible : Visibility.Collapsed;
        if (_searchOpen)
        {
            Dispatcher.BeginInvoke(new Action(() => _searchBox.Focus()), System.Windows.Threading.DispatcherPriority.Input);
        }
        else
        {
            _searchBox.Text = "";
            _query = "";
            RefreshNotes();
        }
    }

    /// <summary>⋮ jako Android: Členové sešitu, Pozvat člena, Opustit sešit.</summary>
    private void ShowNotebookMenu(FrameworkElement anchor)
    {
        var menu = new ContextMenu();
        AddItem(menu, "Členové sešitu", OpenMembersDialog);
        AddItem(menu, "Pozvat člena", InviteMemberFlow);
        AddItem(menu, "Opustit sešit", LeaveNotebookFlow);
        Open(menu, anchor);
    }

    private DataGroup? RequireNotebook()
    {
        DataGroup? nb = CurrentNotebook();
        if (nb == null) Bus.Toast(_notebooks.Count == 0 ? "Nejprve vytvořte sešit." : "Nejprve vyberte sešit v nabídce názvu.");
        return nb;
    }

    private void InviteMemberFlow()
    {
        DataGroup? nb = RequireNotebook();
        if (nb == null) return;
        var present = new HashSet<string>(_engine.Db.GetActiveMembers(nb.Id).Select(m => m.PeerId));
        List<Contact> candidates = _engine.Db.GetContacts().Where(c => !present.Contains(c.Id)).ToList();
        if (candidates.Count == 0)
        {
            Dialogs.Info(Window.GetWindow(this), "Pozvat člena", "Všechna zařízení už jsou ve skupině.");
            return;
        }
        int idx = NoteDialogs.Choose(Window.GetWindow(this), "Pozvat člena", candidates.Select(c => c.Name).ToArray());
        if (idx < 0 || idx >= candidates.Count) return;
        _engine.InviteToGroup(nb.Id, candidates[idx].Id);
    }

    private void LeaveNotebookFlow()
    {
        DataGroup? nb = RequireNotebook();
        if (nb == null) return;
        if (!Dialogs.Confirm(Window.GetWindow(this), "Opustit sešit",
                $"Opustit sešit {nb.Name}? Poznámky z něj zmizí z tohoto zařízení.", "Opustit sešit"))
            return;
        _engine.LeaveGroup(nb.Id);
        _selectedNotebookId = null;
        _engine.Prefs.SetLastNotebook(null);
        ReloadNotebooks(null);
        RefreshNotes();
    }

    /// <summary>Přejmenovat nebo smazat sešit (jako Android).</summary>
    private void EditNotebookFlow(DataGroup nb)
    {
        int idx = NoteDialogs.Choose(Window.GetWindow(this), nb.Name, new[] { "Přejmenovat sešit", "Smazat sešit" });
        if (idx == 0) RenameNotebookFlow(nb);
        else if (idx == 1 && Dialogs.Confirm(Window.GetWindow(this), "Smazat sešit",
                     $"Smazat sešit {nb.Name} i s poznámkami z tohoto zařízení?", "Smazat"))
        {
            _engine.LeaveGroup(nb.Id);
            ReloadNotebooks(_selectedNotebookId);
            RefreshNotes();
        }
    }

    /// <summary>Otevře poznámku (např. z výsledků hledání).</summary>
    public void OpenNoteById(string noteId)
    {
        DataNote? n = _engine.Db.GetNote(noteId);
        if (n != null) OpenEditor(n.NotebookId, n.Id);
    }

    // ------------------------------------------------------------------ Bus a životní cyklus

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed)
        {
            Bus.Event += OnBus;
            _subscribed = true;
        }
        ReloadNotebooks(_selectedNotebookId ?? _engine.Prefs.LastNotebook());
        RefreshNotes();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed)
        {
            Bus.Event -= OnBus;
            _subscribed = false;
        }
    }

    private void OnBus(string kind, object? data)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => OnBus(kind, data)));
            return;
        }
        if (kind == Bus.REFRESH)
        {
            if (_editorLayer.Visibility == Visibility.Visible) return;
            ReloadNotebooks(_selectedNotebookId);
            RefreshNotes();
        }
        else if (kind == Bus.CONNECTION || kind == Bus.TRANSFER)
        {
            if (_editorLayer.Visibility == Visibility.Visible) return;
            RefreshNotes();
        }
    }

    // ------------------------------------------------------------------ sešity

    private void ReloadNotebooks(string? preferId)
    {
        _notebooks = _engine.Db.GetGroups(1);
        string? current = _selectedNotebookId;
        if (_notebooks.All(g => g.Id != current)) current = null;
        if (preferId != null && _notebooks.Any(g => g.Id == preferId))
            current = preferId;
        _selectedNotebookId = current;
        if (current == null && _engine.Prefs.LastNotebook() != null)
            _engine.Prefs.SetLastNotebook(null);
    }

    private DataGroup? CurrentNotebook()
    {
        if (_selectedNotebookId == null) return null;
        DataGroup? g = _engine.Db.GetGroup(_selectedNotebookId);
        return g != null && g.Notebook() ? g : null;
    }

    // ------------------------------------------------------------------ seznam poznámek

    private int GridColumns() => Math.Max(2, (int)((_scroll.ActualWidth - 24) / 260));

    private void RefreshNotes()
    {
        _notesPanel.Children.Clear();
        string? notebookId = _selectedNotebookId;
        List<DataNote> notes = _engine.Db.GetNotes(notebookId,
            string.IsNullOrEmpty(_query) ? null : _query, _tagFilter,
            _engine.Prefs.NotesAlphabetical(), 400);
        // Jako Android: podtitul = celkový počet poznámek sešitu (ne jen výsledek hledání/filtru).
        _noteCount = _engine.Db.CountNotes(notebookId);
        HeaderChanged?.Invoke();

        if (notes.Count == 0)
        {
            BuildEmptyState();
            return;
        }

        var notebookNames = new Dictionary<string, string>();
        foreach (DataGroup g in _notebooks) notebookNames[g.Id] = g.Name;

        if (_engine.Prefs.NotesGrid())
        {
            // Mřížka jako Android: karty vedle sebe, počet sloupců podle šířky.
            _gridColumns = GridColumns();
            var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = _gridColumns };
            foreach (DataNote n in notes)
            {
                Border card = BuildNoteCard(n, notebookId == null, notebookNames);
                card.Margin = new Thickness(0, 0, 8, 8);
                grid.Children.Add(card);
            }
            _notesPanel.Children.Add(grid);
            return;
        }
        foreach (DataNote n in notes)
        {
            _notesPanel.Children.Add(BuildNoteCard(n, notebookId == null, notebookNames));
        }
    }

    private void BuildEmptyState()
    {
        var panel = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(20, 50, 20, 20),
            MaxWidth = 460
        };
        // Jako Android: ikona sešitu nad nadpisem.
        panel.Children.Add(new TextBlock
        {
            Text = "\uE70B",
            FontFamily = UiHelpers.IconFont,
            FontSize = 56,
            Foreground = NoteUi.Text2,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 12)
        });
        var title = NoteUi.Label("Zatím žádné poznámky", 18, true);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        panel.Children.Add(title);
        var hint = NoteUi.Label(
            "Vytvořte sešit a začněte psát. Poznámky se synchronizují stejně jako skupiny.",
            14, false, NoteUi.Text2);
        hint.TextAlignment = TextAlignment.Center;
        hint.Margin = new Thickness(0, 6, 0, 14);
        panel.Children.Add(hint);
        var action = NoteUi.Button(_notebooks.Count == 0 ? "Vytvořit sešit" : "Nová poznámka",
            true);
        action.HorizontalAlignment = HorizontalAlignment.Center;
        action.Click += (_, _) =>
        {
            if (_notebooks.Count == 0) CreateNotebookFlow();
            else NewNoteFlow();
        };
        panel.Children.Add(action);
        _notesPanel.Children.Add(panel);
    }

    /// <summary>Omezí TextBlock na daný počet řádků se třemi tečkami (obdoba setMaxLines).</summary>
    private static void MaxLines(TextBlock t, int lines, double lineHeight)
    {
        t.TextWrapping = TextWrapping.Wrap;
        t.TextTrimming = TextTrimming.CharacterEllipsis;
        t.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        t.LineHeight = lineHeight;
        t.MaxHeight = lines * lineHeight + 0.5;
    }

    private Border BuildNoteCard(DataNote n, bool showNotebook, Dictionary<string, string> names)
    {
        var stack = new StackPanel();

        bool conflict = !string.IsNullOrEmpty(n.Title)
            && n.Title.Contains("(souběžná úprava", StringComparison.OrdinalIgnoreCase);

        var titleRow = new DockPanel { LastChildFill = true };
        if (conflict)
        {
            var badge = new Border
            {
                Background = NoteUi.AccentBg,
                BorderBrush = NoteUi.Divider,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 1, 5, 1),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = NoteUi.Label("konfliktní kopie", 11, false, NoteUi.GreenDark)
            };
            DockPanel.SetDock(badge, Dock.Right);
            titleRow.Children.Add(badge);
        }
        string titleText = string.IsNullOrWhiteSpace(n.Title) ? "Bez názvu" : n.Title;
        var titleBlock = NoteUi.Label(titleText, 16, true,
            conflict ? NoteUi.Warn : NoteUi.Text);
        bool grid = _engine.Prefs.NotesGrid();
        // Jako Android: titulek 1 řádek (mřížka 2), náhled 2 řádky (mřížka 3).
        MaxLines(titleBlock, grid ? 2 : 1, 22);
        titleRow.Children.Add(titleBlock);
        stack.Children.Add(titleRow);

        string preview = NoteMarkup.Plain(n.Content);
        if (preview.Length > 0)
        {
            if (preview.Length > 220) preview = preview.Substring(0, 220) + "…";
            var p = NoteUi.Label(preview, 13, false, NoteUi.Text2);
            MaxLines(p, grid ? 3 : 2, 18);
            p.Margin = new Thickness(0, 5, 0, 0);
            stack.Children.Add(p);
        }

        List<string> tags = _engine.Db.GetNoteTags(n.Id);
        if (tags != null && tags.Count > 0)
        {
            var tag = NoteUi.Label("🏷 " + string.Join(", ", tags), 11, false,
                NoteUi.GreenDark);
            tag.TextTrimming = TextTrimming.CharacterEllipsis;
            tag.Margin = new Thickness(0, 6, 0, 0);
            stack.Children.Add(tag);
        }

        var meta = new System.Text.StringBuilder();
        if (showNotebook)
        {
            names.TryGetValue(n.NotebookId, out string? nbName);
            if (!string.IsNullOrEmpty(nbName)) meta.Append(nbName).Append(" · ");
        }
        string author = string.IsNullOrEmpty(n.AuthorName) ? "Vy" : n.AuthorName;
        meta.Append(author).Append(" · ").Append(NoteUi.ListTime(n.Updated));
        var metaBlock = NoteUi.Label(meta.ToString(), 11, false, NoteUi.Text2);
        metaBlock.Margin = new Thickness(0, 7, 0, 0);
        metaBlock.TextTrimming = TextTrimming.CharacterEllipsis;
        stack.Children.Add(metaBlock);

        Border card = NoteUi.CardBorder(stack);
        card.Margin = new Thickness(0, 0, 0, 8);
        card.Cursor = Cursors.Hand;
        card.MouseLeftButtonUp += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left) return;
            OpenEditor(n.NotebookId, n.Id);
            e.Handled = true;
        };

        var menu = new ContextMenu();
        var editTags = new MenuItem { Header = "Upravit štítky poznámky" };
        editTags.Click += (_, _) => EditTags(n);
        var delete = new MenuItem { Header = "Smazat" };
        delete.Click += (_, _) => DeleteNote(n);
        menu.Items.Add(editTags);
        menu.Items.Add(delete);
        card.ContextMenu = menu;
        card.ToolTip = "Pravým tlačítkem další možnosti";

        // Pravé tlačítko nesmí otevřít editor.
        card.PreviewMouseRightButtonUp += (_, e) => e.Handled = false;
        return card;
    }

    private void EditTags(DataNote n)
    {
        List<string> tags = _engine.Db.GetNoteTags(n.Id);
        string? text = NoteDialogs.Prompt(Window.GetWindow(this), "Štítky poznámky",
            "Štítky oddělte čárkou, např. práce, nápady", string.Join(", ", tags));
        if (text == null) return;
        var parsed = new List<string>();
        foreach (string part in text.Split(','))
        {
            string tag = part.Trim();
            if (tag.Length > 0 && !parsed.Contains(tag)) parsed.Add(tag);
        }
        _engine.Db.SetNoteTags(n.Id, parsed);
        RefreshNotes();
    }

    private void DeleteNote(DataNote n)
    {
        if (!NoteDialogs.Confirm(Window.GetWindow(this), "Smazat",
                "Smazat tuto poznámku na všech zařízeních?", "Smazat"))
            return;
        _engine.DeleteNote(n);
        RefreshNotes();
    }

    // ------------------------------------------------------------------ akce

    private void CreateNotebookFlow()
    {
        List<Contact> contacts = _engine.Db.GetContacts();
        var result = NoteDialogs.NewNotebook(Window.GetWindow(this), contacts);
        if (result == null) return;
        try
        {
            DataGroup g = _engine.CreateNotebook(result.Value.Name, result.Value.ContactIds);
            ReloadNotebooks(g?.Id);
            if (g != null) _engine.Prefs.SetLastNotebook(g.Id);
            RefreshNotes();
            Bus.Toast("Sešit vytvořen");
        }
        catch (Exception ex)
        {
            Bus.Toast("Chyba: " + ex.Message);
        }
    }

    private void NewNoteFlow()
    {
        List<DataGroup> notebooks = _engine.Db.GetGroups(1);
        if (notebooks.Count == 0)
        {
            CreateNotebookFlow();
            return;
        }
        DataGroup? selected = CurrentNotebook();
        if (selected != null)
        {
            OpenEditor(selected.Id, null);
            return;
        }
        if (notebooks.Count == 1)
        {
            OpenEditor(notebooks[0].Id, null);
            return;
        }
        string[] names = notebooks.Select(g => g.Name).ToArray();
        int idx = NoteDialogs.Choose(Window.GetWindow(this), "Sešity", names);
        if (idx >= 0 && idx < notebooks.Count)
            OpenEditor(notebooks[idx].Id, null);
    }

    private void RenameNotebookFlow(DataGroup nb)
    {
        string? text = Dialogs.Prompt(Window.GetWindow(this), "Přejmenovat sešit",
            "Název sešitu", nb.Name);
        if (text == null) return;
        try
        {
            _engine.RenameNotebook(nb.Id, text);
            Bus.Toast("Sešit přejmenován");
            ReloadNotebooks(nb.Id);
            RefreshNotes();
        }
        catch (Exception ex)
        {
            Bus.Toast(string.IsNullOrWhiteSpace(ex.Message) ? "Chyba" : ex.Message);
        }
    }

    private void OpenMembersDialog()
    {
        DataGroup? nb = CurrentNotebook();
        if (nb == null)
        {
            Bus.Toast(_notebooks.Count == 0 ? "Nejprve vytvořte sešit." : "Vyberte sešit.");
            return;
        }
        MembersDialogWindow.Show(Window.GetWindow(this), _engine, nb.Id);
        RefreshNotes();
    }

    private void OpenEditor(string notebookId, string? noteId)
    {
        OpenNoteRequested?.Invoke(notebookId, noteId);
        if (!OpenEditorInline || OpenNoteRequested != null) return;

        var editor = new NoteEditor(_engine, notebookId, noteId);
        editor.CloseRequested += () => CloseInlineEditor();
        editor.Saved += () => { /* seznam se obnoví při Bus.REFRESH */ };
        _currentEditor = editor;
        _editorLayer.Children.Clear();
        _editorLayer.Children.Add(editor);
        _listRoot.Visibility = Visibility.Collapsed;
        _editorLayer.Visibility = Visibility.Visible;
        EditorVisibleChanged?.Invoke(true);
    }

    private void CloseInlineEditor()
    {
        NoteEditor? editor = _currentEditor;
        _currentEditor = null;
        _editorLayer.Children.Clear();
        _editorLayer.Visibility = Visibility.Collapsed;
        _listRoot.Visibility = Visibility.Visible;
        EditorVisibleChanged?.Invoke(false);
        if (editor != null)
        {
            // Uvolnění odběru Bus událostí a timeru.
            GC.KeepAlive(editor);
        }
        ReloadNotebooks(_selectedNotebookId);
        RefreshNotes();
    }
}
