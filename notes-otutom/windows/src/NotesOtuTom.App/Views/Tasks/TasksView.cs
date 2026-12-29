using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NotesOtuTom.App.Views.Notes;
using NotesOtuTom.Core;
using NotesOtuTom.Core.Engine;
using NotesOtuTom.Core.Tasks;

namespace NotesOtuTom.App.Views.Tasks;

/// <summary>
/// Sekce Úkoly: Agenda a osnovy projektů (TasksPanel.java). Místo přejetí prstem jsou ikony na řádku pod myší
/// a nabídka pravého tlačítka; vybrané úkoly posouvají šipky dole i Alt + šipky.
/// </summary>
internal sealed class TasksView : UserControl
{
    /// <summary>Záznam doplňku smí mít 180 kB, text s rezervou na UTF-8.</summary>
    private const int MaxSource = 40_000;

    private readonly Engine _engine;
    private readonly TaskStore _store;
    private readonly WrapPanel _tabs = new() { Margin = new Thickness(12, 8, 12, 8) };
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 4, 0, 90) };
    private readonly ScrollViewer _scroll;
    private readonly Border _toolsBar = new() { Padding = new Thickness(8, 4, 8, 4) };
    private readonly HashSet<string> _selected = new();
    private readonly HashSet<string> _folded;
    private List<TaskProject> _projects = new();
    private TaskTree _tree = new(Array.Empty<TaskItem>());
    /// <summary>Otevřený projekt, "" = Agenda.</summary>
    private string _space;
    private bool _pending;
    private DateTime _drawn;
    /// <summary>Kreslí se řádek Agendy pro den po dnešku: bez červené.</summary>
    private bool _noLate;

    public event Action? HeaderChanged;

    public TasksView(Engine engine)
    {
        _engine = engine;
        _store = new TaskStore(engine);
        _space = engine.Prefs.TasksProject();
        _folded = engine.Prefs.TasksFolded();
        _scroll = new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var root = new DockPanel();
        var top = new Border { Child = _tabs, Background = UiHelpers.Brush("CardBrush"), BorderBrush = UiHelpers.Brush("DividerBrush"), BorderThickness = new Thickness(0, 0, 0, 1) };
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        _toolsBar.Background = UiHelpers.Brush("CardBrush");
        _toolsBar.BorderBrush = UiHelpers.Brush("DividerBrush");
        _toolsBar.BorderThickness = new Thickness(0, 1, 0, 0);
        DockPanel.SetDock(_toolsBar, Dock.Bottom);
        root.Children.Add(_toolsBar);
        root.Children.Add(_scroll);
        Content = root;
        Focusable = true;
        FocusVisualStyle = null;
        Loaded += (_, _) =>
        {
            Bus.Event -= OnBus;
            Bus.Event += OnBus;
            Focus();
        };
        Unloaded += (_, _) => Bus.Event -= OnBus;
        PreviewKeyDown += OnKey;
        Refresh();
    }

    public bool InAgenda => _space.Length == 0;

    public string HeaderTitle => _projects.FirstOrDefault(p => p.Space == _space)?.Name ?? Lang.T("Úkoly");

    public bool Selecting => _selected.Count > 0;

    public IEnumerable<(string Glyph, string Label, Action Run)> HeaderActions()
    {
        if (InAgenda)
        {
            yield return (TaskUi.More, Lang.T("Nastavení úkolů"), Settings);
            yield break;
        }
        yield return (MainWindow.DeviceAddIcon, Lang.T("Sdílet se zařízeními"), ShareProject);
        yield return (TaskUi.Unfold, Lang.T("Sbalit nebo rozbalit vše"), FoldAll);
        yield return (TaskUi.More, Lang.T("Možnosti projektu"), () =>
        {
            if (_projects.FirstOrDefault(p => p.Space == _space) is { } p) ProjectMenu(p);
        });
    }

    private void OnBus(string kind, object? data)
    {
        // Synchronizace posílá změny po jedné, překreslí se až všechny.
        if (kind != Bus.REFRESH || _pending) return;
        _pending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _pending = false;
            Refresh();
        });
    }

    /// <summary>Po půlnoci se Agenda posune o den.</summary>
    public void Tick()
    {
        if (_drawn != DateTime.Today) Refresh();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (!Selecting) return;
        Key k = e.Key == Key.System ? e.SystemKey : e.Key;
        if (k == Key.Escape) Unselect();
        else if (Keyboard.Modifiers != ModifierKeys.Alt) return;
        else if (k == Key.Up) Move(TaskMove.UP);
        else if (k == Key.Down) Move(TaskMove.DOWN);
        else if (k == Key.Left) Move(TaskMove.LEFT);
        else if (k == Key.Right) Move(TaskMove.RIGHT);
        else return;
        e.Handled = true;
    }

    /// <summary>Otevře projekt s úkolem (klepnutí na upozornění).</summary>
    public void Reveal(string space, string id)
    {
        if (_store.Project(space) == null) return;
        TaskTree t = _store.Tree(space);
        for (string p = t.ParentOf(id); p.Length > 0; p = t.ParentOf(p)) _folded.Remove(p);
        Open(space);
        FrameworkElement? row = _list.Children.OfType<FrameworkElement>().FirstOrDefault(r => Equals(r.Tag, id));
        if (row != null) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => row.BringIntoView());
    }

    private void Open(string space)
    {
        _space = space;
        _engine.Prefs.SetTasksProject(space);
        if (space.Length > 0) _engine.Prefs.SetTasksLastProject(space);
        _selected.Clear();
        Refresh();
        _scroll.ScrollToTop();
    }

    private void Unselect()
    {
        _selected.Clear();
        Refresh();
    }

    // ------------------------------------------------------------------ kreslení

    private void Refresh()
    {
        _drawn = DateTime.Today;
        _projects = _store.Projects();
        if (_projects.All(p => p.Space != _space)) _space = "";
        _tabs.Children.Clear();
        Tab(Lang.T("Agenda"), InAgenda, () => Open(""));
        if (ShownProject() is { } p)
        {
            bool more = _projects.Count > 1;
            Button pill = Tab(p.Name, !InAgenda, () =>
            {
                if (more && !InAgenda) ChooseProject();
                else Open(p.Space);
            }, more);
            pill.MouseRightButtonUp += (_, _) => ProjectMenu(p);
        }
        if (_projects.Count < 2) _tabs.Children.Add(TaskUi.IconButton(TaskUi.Add, Lang.T("Nový projekt"), () => NewProject(), "AccentDarkBrush"));
        _list.Children.Clear();
        if (InAgenda) DrawAgenda();
        else DrawProject();
        DrawTools();
        // Klepnuté tlačítko překreslením zmizelo, Alt + šipky musí fungovat dál.
        if (Selecting) Focus();
        HeaderChanged?.Invoke();
    }

    /// <summary>Projekt v pilulce vedle Agendy: otevřený, v Agendě naposledy otevřený.</summary>
    private TaskProject? ShownProject()
    {
        string want = InAgenda ? _engine.Prefs.TasksLastProject() : _space;
        return _projects.FirstOrDefault(p => p.Space == want) ?? _projects.FirstOrDefault();
    }

    /// <summary>Okno se seznamem projektů, poslední řádek založí nový.</summary>
    private void ChooseProject()
    {
        List<TaskProject> all = _projects;
        int now = all.FindIndex(p => p.Space == ShownProject()?.Space);
        int i = NoteDialogs.Choose(Window.GetWindow(this), Lang.T("Projekty"), all.Select(p => p.Name).Append(Lang.T("+ Nový projekt")).ToArray(), now);
        if (i == all.Count) NewProject();
        else if (i >= 0) Open(all[i].Space);
    }

    /// <summary>choose = v pilulce je vpravo šipka pro výběr jiného projektu.</summary>
    private Button Tab(string name, bool on, Action run, bool choose = false)
    {
        Button b = UiHelpers.Button(name, on ? "PrimaryButton" : "OutlineButton", (_, _) => run());
        var text = new TextBlock { Text = name, FontSize = 16, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 260, VerticalAlignment = VerticalAlignment.Center };
        b.Content = text;
        if (choose)
        {
            Button arrow = TaskUi.IconButton(TaskUi.Expand, Lang.T("Vybrat jiný projekt"), ChooseProject);
            arrow.Content = TaskUi.Icon(TaskUi.Expand, 12, on ? System.Windows.Media.Brushes.White : UiHelpers.Brush("TextBrush"));
            arrow.MinWidth = 30;
            arrow.MinHeight = 24;
            arrow.Padding = new Thickness(4, 0, 4, 0);
            arrow.Margin = new Thickness(4, 0, -8, 0);
            arrow.VerticalAlignment = VerticalAlignment.Center;
            // Text už je obsahem tlačítka; bez odpojení by ho panel odmítl a sekce Úkoly by spadla.
            b.Content = null;
            b.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { text, arrow } };
        }
        b.Padding = new Thickness(14, 7, 14, 7);
        b.Margin = new Thickness(0, 2, 6, 2);
        System.Windows.Automation.AutomationProperties.SetName(b, name);
        _tabs.Children.Add(b);
        return b;
    }

    private void Empty(string text)
    {
        TextBlock t = TaskUi.Label(text, 16, "Text2Brush");
        t.HorizontalAlignment = HorizontalAlignment.Center;
        t.Margin = new Thickness(24, 48, 24, 0);
        _list.Children.Add(t);
    }

    private void DrawAgenda()
    {
        if (_projects.Count == 0)
        {
            Empty(Lang.T("Vytvořte projekt tlačítkem + a přidejte do něj úkoly."));
            return;
        }
        var all = new List<TaskItem>();
        var from = new Dictionary<TaskItem, (TaskProject Project, string Title)>(ReferenceEqualityComparer.Instance);
        foreach (TaskProject p in _projects)
        {
            TaskTree t = _store.Tree(p.Space);
            foreach (TaskRow r in t.Rows())
            {
                all.Add(r.Task);
                from[r.Task] = (p, t.ShownTitle(r.Task));
            }
        }
        foreach (AgendaRow r in Agenda.Of(all, DateOnly.FromDateTime(DateTime.Today)))
        {
            if (r.Task == null)
            {
                _list.Children.Add(new Border
                {
                    Background = UiHelpers.Brush("CardBrush"), Padding = new Thickness(16, 9, 16, 9), Margin = new Thickness(0, 4, 0, 0),
                    Child = TaskUi.Label(r.Day is { } d ? TaskUi.Day(d) : Lang.T("Po termínu"), 16, r.Day == null ? "DangerBrush" : "TextBrush", true)
                });
                continue;
            }
            (TaskProject p, string title) = from[r.Task];
            // Zpoždění svítí červeně jen „Po termínu“ a dnes, v dalších dnech už ne (uživatel 18. 12.).
            _noLate = r.Day is { } day && day > DateOnly.FromDateTime(DateTime.Today);
            Row(p.Space, r.Task, 0, false, title, p.Name, r.Remind);
            _noLate = false;
        }
    }

    private void DrawProject()
    {
        _tree = _store.Tree(_space);
        _selected.RemoveWhere(id => _tree.Get(id) == null);
        List<TaskRow> rows = _tree.Rows(_folded);
        if (rows.Count == 0) Empty(Lang.T("Projekt je prázdný. Úkol přidáte tlačítkem +."));
        foreach (TaskRow r in rows) Row(_space, r.Task, r.Level, r.Parent, _tree.ShownTitle(r.Task), null, false);
    }

    /// <summary>project != null = řádek Agendy: jen čas, kvůli kterému tu je, a název projektu.</summary>
    private void Row(string space, TaskItem t, int level, bool parent, string shown, string? project, bool remind)
    {
        bool dim = t.Done || t.Tags.Split(':').Contains("ARCHIVE"), fold = project == null && (parent || t.Text.Length > 0), closed = _folded.Contains(t.Id);
        bool selected = project == null && _selected.Contains(t.Id);
        var line = new DockPanel { LastChildFill = true };
        for (int i = 0; project == null && i < Math.Min(level, 12); i++)
        {
            var guide = new Border { Width = 24, BorderBrush = UiHelpers.Brush("DividerBrush"), BorderThickness = new Thickness(1, 0, 0, 0), Margin = new Thickness(i == 0 ? 11 : 0, 0, i == Math.Min(level, 12) - 1 ? -11 : 0, 0) };
            DockPanel.SetDock(guide, Dock.Left);
            line.Children.Add(guide);
        }
        if (project == null)
        {
            TextBlock dot = TaskUi.Label(closed && fold ? "◎" : "●", 12, dim ? "Text2Brush" : "TextBrush");
            dot.Width = 22;
            dot.TextAlignment = TextAlignment.Center;
            dot.VerticalAlignment = VerticalAlignment.Top;
            dot.Margin = new Thickness(0, 11, 0, 0);
            DockPanel.SetDock(dot, Dock.Left);
            line.Children.Add(dot);
        }
        if (fold)
        {
            Button f = UiHelpers.Button(closed ? "+" : "–", "IconButton", (_, e) =>
            {
                e.Handled = true;
                if (!_folded.Remove(t.Id)) _folded.Add(t.Id);
                SaveFolds();
            });
            f.FontSize = 18;
            f.MinWidth = 38;
            f.MinHeight = 38;
            f.VerticalAlignment = VerticalAlignment.Top;
            UiHelpers.A11y(f, closed ? Lang.T("Rozbalit (pravým tlačítkem vše uvnitř)") : Lang.T("Sbalit"));
            f.MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                foreach (TaskItem s in _tree.Subtree(t.Id)) _folded.Remove(s.Id);
                SaveFolds();
            };
            DockPanel.SetDock(f, Dock.Right);
            line.Children.Add(f);
        }
        var hover = new StackPanel { Orientation = Orientation.Horizontal, Visibility = Visibility.Hidden };
        foreach (TaskSwipe.Action x in TaskSwipe.Chosen(_engine.Prefs, project != null, false))
            hover.Children.Add(TaskSwipe.Button(x, () => Run(space, t, x.Id)));
        DockPanel.SetDock(hover, Dock.Right);
        line.Children.Add(hover);

        var col = new StackPanel { Margin = new Thickness(project == null ? 2 : 16, 7, 8, 7), Opacity = dim ? 0.5 : 1 };
        col.Children.Add(Title(t, shown));
        if (project != null) Meta(col, TaskUi.Folder, project, "Text2Brush");
        if (t.Due != null && (project == null || !remind)) Meta(col, TaskUi.Calendar, TaskUi.Format(t.Due), _noLate ? "Text2Brush" : Late(t, t.Due));
        if (t.Remind != null && (project == null || remind)) Meta(col, TaskUi.Alarm, TaskUi.Format(t.Remind), _noLate ? "Text2Brush" : Late(t, t.Remind));
        if (t.Closed != null) Meta(col, TaskUi.Check, TaskUi.Format(t.Closed), "Text2Brush");
        if (project == null && t.Text.Length > 0 && !closed)
        {
            TextBlock text = TaskUi.Label(t.Text, 15, "TextBrush");
            text.Margin = new Thickness(0, 3, 0, 0);
            col.Children.Add(text);
        }
        line.Children.Add(col);

        Brush normal = selected ? UiHelpers.Brush("AccentLightBrush") : Brushes.Transparent;
        var row = new Border { Child = line, Background = normal, Padding = new Thickness(6, 0, 6, 0), Cursor = Cursors.Hand, Tag = project == null ? t.Id : null };
        row.MouseEnter += (_, _) =>
        {
            hover.Visibility = Visibility.Visible;
            if (!selected) row.Background = UiHelpers.Brush("InputBgBrush");
        };
        row.MouseLeave += (_, _) =>
        {
            hover.Visibility = Visibility.Hidden;
            row.Background = normal;
        };
        row.MouseLeftButtonUp += (_, _) =>
        {
            Focus();
            if (project == null && (Selecting || Keyboard.Modifiers == ModifierKeys.Control)) Select(t.Id);
            else Edit(space, t);
        };
        row.MouseRightButtonUp += (_, e) =>
        {
            if (!e.Handled) RowMenu(row, space, t, project != null);
            e.Handled = true;
        };
        _list.Children.Add(row);
    }

    private static string Late(TaskItem t, TaskTime time)
        => !t.Done && (time.Time == null ? time.Date < DateOnly.FromDateTime(DateTime.Today) : time.Start() < DateTime.Now) ? "DangerBrush" : "Text2Brush";

    private static TextBlock Title(TaskItem t, string shown)
    {
        TextBlock b = TaskUi.Label("", 16, "TextBrush");
        if (t.State.Length > 0)
        {
            b.Inlines.Add(new Run(t.State + "  ")
            {
                FontWeight = FontWeights.Bold,
                Foreground = UiHelpers.Brush(t.Done ? "AccentDarkBrush" : t.State == TaskItem.StateNext ? "WarnBrush" : "DangerBrush")
            });
        }
        if (t.Priority.Length > 0) b.Inlines.Add(new Run($"#{t.Priority}  "));
        b.Inlines.Add(new Run(shown) { FontWeight = FontWeights.SemiBold });
        if (t.Tags.Length > 0) b.Inlines.Add(new Run("  " + t.Tags.Replace(':', ' ')) { FontSize = 14, Foreground = UiHelpers.Brush("Text2Brush") });
        return b;
    }

    private static void Meta(Panel col, string icon, string text, string brush)
    {
        var r = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
        r.Children.Add(TaskUi.Icon(icon, 14, UiHelpers.Brush(brush)));
        TextBlock t = TaskUi.Label(text, 14, brush);
        t.Margin = new Thickness(6, 0, 0, 0);
        r.Children.Add(t);
        col.Children.Add(r);
    }

    // ------------------------------------------------------------------ akce

    private void Select(string id)
    {
        if (!_selected.Remove(id)) _selected.Add(id);
        Refresh();
    }

    private void RowMenu(FrameworkElement anchor, string space, TaskItem t, bool agenda)
    {
        var menu = new ContextMenu { PlacementTarget = anchor };
        void Item(string label, Action run)
        {
            var i = new MenuItem { Header = label };
            i.Click += (_, _) => run();
            menu.Items.Add(i);
        }
        // Sada „doprava“, pak „doleva“ (TaskSwipe), bez opakování.
        var seen = new HashSet<string>();
        foreach (bool left in new[] { false, true })
        {
            List<TaskSwipe.Action> set = TaskSwipe.Chosen(_engine.Prefs, agenda, left).Where(x => seen.Add(x.Id)).ToList();
            if (set.Count > 0 && menu.Items.Count > 0) menu.Items.Add(new Separator());
            foreach (TaskSwipe.Action x in set) Item(x.Label, () => Run(space, t, x.Id));
        }
        if (!agenda)
        {
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            Item(_selected.Contains(t.Id) ? Lang.T("Zrušit výběr") : Lang.T("Vybrat a přesouvat"), () => Select(t.Id));
        }
        menu.Items.Add(new Separator());
        Item(Lang.T("Nastavení úkolů"), Settings);
        menu.IsOpen = true;
    }

    /// <summary>Akce z tlačítek po přejetí (TaskSwipe).</summary>
    private void Run(string space, TaskItem t, string action)
    {
        string[] one = { t.Id };
        switch (action)
        {
            case "done": Toggle(space, one); break;
            case "due": Time(space, one, false); break;
            case "remind": Time(space, one, true); break;
            case "postpone": Postpone(space, t); break;
            case "edit": Edit(space, t); break;
            case "show": Reveal(space, t.Id); break;
            case "new-above": Add(_tree.ParentOf(t.Id), t.Id, false); break;
            case "new-under": Add(t.Id, null, true); break;
            case "new-below": Add(_tree.ParentOf(t.Id), t.Id, true); break;
            case "move-up": MoveOne(space, t.Id, TaskMove.UP); break;
            case "move-down": MoveOne(space, t.Id, TaskMove.DOWN); break;
            case "move-left": MoveOne(space, t.Id, TaskMove.LEFT); break;
            case "move-right": MoveOne(space, t.Id, TaskMove.RIGHT); break;
            case "delete": Delete(space, one); break;
        }
    }

    private void MoveOne(string space, string id, TaskMove how)
    {
        List<TaskItem> changed = _store.Tree(space).Move(new HashSet<string> { id }, how);
        foreach (TaskItem x in changed)
            if (x.Id == id) _folded.Remove(x.Parent);
        _store.Save(space, changed);
        SaveFolds();
    }

    /// <summary>Odložit: upozornění i termín o stejný čas (TaskItem.Postponed), nebo vlastní čas upozornění.</summary>
    private void Postpone(string space, TaskItem t)
    {
        long[] minutes = { 15, 60, 180, 0, 0 };
        int[] days = { 0, 0, 0, 1, 7 };
        int w = NoteDialogs.Choose(Window.GetWindow(this), t.Title, new[] { Lang.T("O 15 minut"), Lang.T("O hodinu"), Lang.T("O 3 hodiny"), Lang.T("Na zítra"), Lang.T("O týden"), Lang.T("Vybrat čas…") });
        if (w < 0) return;
        if (w == 5)
        {
            Time(space, new[] { t.Id }, true);
            return;
        }
        if (_store.Get(space, t.Id) is not { } x) return;
        _store.Save(space, new[] { x.Postponed(minutes[w], days[w], DateTime.Now) });
        Refresh();
    }

    /// <summary>Nastavení Úkolů (⋮ v liště, menu projektu, Nastavení → Úkoly).</summary>
    public void Settings() => TaskSwipe.Settings(Window.GetWindow(this), _engine.Prefs, Refresh);

    /// <summary>Dolní lišta vybraných úkolů: posuny, splnění, časy a smazání.</summary>
    private void DrawTools()
    {
        _toolsBar.Visibility = Selecting ? Visibility.Visible : Visibility.Collapsed;
        if (!Selecting) return;
        var p = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
        p.Children.Add(TaskUi.IconButton(TaskUi.Left, Lang.T("O úroveň výš (Alt + ←)"), () => Move(TaskMove.LEFT)));
        p.Children.Add(TaskUi.IconButton(TaskUi.Up, Lang.T("Nahoru (Alt + ↑)"), () => Move(TaskMove.UP)));
        p.Children.Add(TaskUi.IconButton(TaskUi.Down, Lang.T("Dolů (Alt + ↓)"), () => Move(TaskMove.DOWN)));
        p.Children.Add(TaskUi.IconButton(TaskUi.Right, Lang.T("O úroveň níž (Alt + →)"), () => Move(TaskMove.RIGHT)));
        p.Children.Add(TaskUi.IconButton(TaskUi.Check, Lang.T("Splněno"), () => Toggle(_space, _selected.ToArray())));
        p.Children.Add(TaskUi.IconButton(TaskUi.Calendar, Lang.T("Termín"), () => Time(_space, _selected.ToArray(), false)));
        p.Children.Add(TaskUi.IconButton(TaskUi.Trash, Lang.T("Smazat"), () => Delete(_space, _selected.ToArray()), "DangerBrush"));
        p.Children.Add(TaskUi.IconButton(TaskUi.Close, Lang.T("Zrušit výběr (Esc)"), Unselect));
        _toolsBar.Child = p;
    }

    private void Move(TaskMove how)
    {
        List<TaskItem> changed = _tree.Move(_selected, how);
        // Nový rodič se rozbalí, aby přesunutý úkol nezmizel.
        foreach (TaskItem t in changed)
            if (_selected.Contains(t.Id)) _folded.Remove(t.Parent);
        _store.Save(_space, changed);
        SaveFolds();
    }

    private void Toggle(string space, IReadOnlyList<string> ids)
    {
        _store.Save(space, _store.Tree(space).Toggle(ids, DateTime.Now));
        Refresh();
    }

    private void Time(string space, IReadOnlyList<string> ids, bool remind)
    {
        if (_store.Get(space, ids[0]) is not { } first) return;
        if (!TaskTimeDialog.Show(Window.GetWindow(this), remind, remind ? first.Remind : first.Due, out TaskTime? t)) return;
        _store.Save(space, ids.Select(id => _store.Get(space, id)).OfType<TaskItem>().Select(x => remind ? x with { Remind = t } : x with { Due = t }).ToList());
        Refresh();
    }

    private void Delete(string space, IReadOnlyList<string> ids)
    {
        TaskTree tree = space == _space ? _tree : _store.Tree(space);
        List<TaskItem> all = tree.Top(ids).SelectMany(t => tree.Subtree(t.Id)).ToList();
        if (all.Count == 0 || !Dialogs.Confirm(Window.GetWindow(this), Lang.T("Smazat úkol"),
                all.Count == 1 ? Lang.T("Smazat „{0}“?", all[0].Title) : Lang.T("Smazat úkoly i s podúkoly (celkem {0})?", all.Count), Lang.T("Smazat"))) return;
        _store.Delete(space, all);
        Unselect();
    }

    private void SaveFolds()
    {
        _engine.Prefs.SetTasksFolded(_folded);
        Refresh();
    }

    /// <summary>Vše sbalit, nebo vše rozbalit, je-li už něco sbalené.</summary>
    private void FoldAll()
    {
        List<string> can = _tree.Rows().Where(r => r.Parent || r.Task.Text.Length > 0).Select(r => r.Task.Id).ToList();
        if (can.Any(_folded.Contains)) _folded.ExceptWith(can);
        else _folded.UnionWith(can);
        SaveFolds();
    }

    // ------------------------------------------------------------------ zápis úkolu

    /// <summary>Tlačítko +: v projektu na konec, v Agendě na dnešek do zvoleného projektu.</summary>
    public void AddNew()
    {
        if (!InAgenda)
        {
            Add("", null, true);
            return;
        }
        if (_projects.Count == 0)
        {
            if (NewProject()) AddNew();
            return;
        }
        int i = _projects.Count == 1 ? 0 : NoteDialogs.Choose(Window.GetWindow(this), Lang.T("Do kterého projektu?"), _projects.Select(p => p.Name).ToArray());
        if (i < 0 || i >= _projects.Count) return;
        string space = _projects[i].Space;
        Edit(space, new TaskItem(TaskStore.NewId(), Due: new TaskTime(DateOnly.FromDateTime(DateTime.Today))),
            n => _store.Save(space, _store.Tree(space).Place(new[] { n }, "", null, true)));
    }

    private void Add(string parent, string? next, bool after)
    {
        string space = _space;
        // Výchozí termín Dnes (od 0.9.28, jako Android); v dialogu Termín ho jde změnit nebo zrušit.
        Edit(space, new TaskItem(TaskStore.NewId(), Due: new TaskTime(DateOnly.FromDateTime(DateTime.Today))), n =>
        {
            _folded.Remove(parent);
            _store.Save(space, _store.Tree(space).Place(new[] { n }, parent, next, after));
        });
    }

    /// <summary>Jedno pole jako v Org: první řádek je stav a název, další řádky text. create = nový úkol.</summary>
    private void Edit(string space, TaskItem t, Action<TaskItem>? create = null)
    {
        var body = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        var box = new TextBox
        {
            Style = (Style)Application.Current.FindResource("InputBox"), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 150,
            VerticalContentAlignment = VerticalAlignment.Top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontSize = 16, MaxLength = MaxSource,
            Text = t.Source()
        };
        System.Windows.Automation.AutomationProperties.SetName(box, Lang.T("Název úkolu, na dalších řádcích text"));
        body.Children.Add(box);
        var states = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Margin = new Thickness(0, 8, 0, 8) };
        // Nový úkol (od 0.9.25): bez voleb stavu, pod textem jen Termín a Upozornění.
        TaskTime?[] times = { t.Due, t.Remind };
        if (create != null)
        {
            foreach (bool remind in new[] { false, true })
            {
                int k = remind ? 1 : 0;
                string Label() => (remind ? Lang.T("Upozornění") : Lang.T("Termín")) + (times[k] is { } x ? ": " + TaskUi.Format(x) : "");
                Button b = UiHelpers.Button(Label(), "SecondaryButton", null);
                b.Click += (_, _) =>
                {
                    if (!TaskTimeDialog.Show(Window.GetWindow(body), remind, times[k], out TaskTime? picked)) return;
                    times[k] = picked;
                    b.Content = Label();
                };
                b.Padding = new Thickness(4, 8, 4, 8);
                b.Margin = new Thickness(2, 0, 2, 0);
                states.Children.Add(b);
            }
        }
        foreach (string s in create != null ? Array.Empty<string>() : new[] { "", TaskItem.StateTodo, TaskItem.StateNext, TaskItem.StateDone })
        {
            Button b = UiHelpers.Button(s.Length == 0 ? Lang.T("bez stavu") : s, "SecondaryButton", (_, _) =>
            {
                string now = System.Text.RegularExpressions.Regex.Replace(box.Text, @"\A(TODO|NEXT|DONE)(?:[ \t]+|(?=\r?\n)|\z)", "");
                box.Text = s.Length == 0 ? now : s + " " + now;
                int end = box.Text.IndexOfAny(new[] { '\r', '\n' });
                box.CaretIndex = end < 0 ? box.Text.Length : end;
                box.Focus();
            });
            b.Padding = new Thickness(4, 8, 4, 8);
            b.Margin = new Thickness(2, 0, 2, 0);
            states.Children.Add(b);
        }
        body.Children.Add(states);
        body.Children.Add(TaskUi.Label(Lang.T("Na prvním řádku název, pod ním text. Priorita [#A] před názvem, štítky :doma:nákup: za ním. [/] nebo [%] v názvu počítá hotové podúkoly. Uložit: Ctrl + Enter."), 13, "Text2Brush"));
        if (Dialogs.Form(Window.GetWindow(this), create == null ? Lang.T("Upravit úkol") : Lang.T("Nový úkol"), body, Lang.T("Uložit"), null, box) != 1) return;
        // Mezitím mohla přijít změna z jiného zařízení: upravuje se aktuální záznam.
        TaskItem current = create == null ? _store.Get(space, t.Id) ?? t : t;
        TaskItem n = current.WithSource(box.Text, DateTime.Now);
        if (create != null) n = n with { Due = times[0], Remind = times[1] };
        if (n.Title.Length == 0)
        {
            Bus.Toast(Lang.T("Zadejte název."));
            return;
        }
        if (create != null) create(n);
        else if (n.ToJson() != current.ToJson()) _store.Save(space, new[] { n });
        Refresh();
    }

    // ------------------------------------------------------------------ projekty

    private bool NewProject()
    {
        string? name = Dialogs.Prompt(Window.GetWindow(this), Lang.T("Nový projekt"), Lang.T("Název projektu"))?.Trim();
        if (string.IsNullOrEmpty(name)) return false;
        Open(_store.Create(name));
        return true;
    }

    private void ShareProject()
    {
        if (InAgenda) return;
        Window? win = Window.GetWindow(this);
        if (_engine.Db.GetGroup(_space) == null)
        {
            if (_engine.Db.GetContacts().Count == 0)
            {
                Dialogs.Info(win, HeaderTitle, Lang.T("Nejdřív přidejte alespoň jedno zařízení."));
                return;
            }
            _engine.SharePluginSpace(_space, HeaderTitle, null);
        }
        MembersDialogWindow.Show(win, _engine, _space);
    }

    private void ProjectMenu(TaskProject p)
    {
        Window? win = Window.GetWindow(this);
        bool shared = _engine.Db.GetGroup(p.Space) != null;
        string remove = shared ? Lang.T("Opustit projekt") : Lang.T("Smazat projekt");
        switch (NoteDialogs.Choose(win, p.Name, new[] { Lang.T("Přejmenovat projekt"), Lang.T("Sdílet se zařízeními"), remove, Lang.T("Nastavení úkolů") }))
        {
            case 0:
                string? name = Dialogs.Prompt(win, Lang.T("Přejmenovat projekt"), Lang.T("Název projektu"), p.Name)?.Trim();
                if (!string.IsNullOrEmpty(name)) _store.Rename(p.Space, name);
                Refresh();
                break;
            case 1:
                Open(p.Space);
                ShareProject();
                break;
            case 2:
                if (!Dialogs.Confirm(win, remove, shared ? Lang.T("Smazat projekt {0} z tohoto zařízení? Ostatním zůstane.", p.Name)
                        : Lang.T("Smazat projekt {0} i se všemi úkoly?", p.Name), Lang.T("Smazat"))) return;
                _engine.DeletePluginSpace(p.Space);
                Open("");
                break;
            case 3:
                Settings();
                break;
        }
    }
}
