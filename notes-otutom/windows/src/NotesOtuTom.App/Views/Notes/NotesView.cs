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
    private sealed class NotebookChoice
    {
        public string? Id { get; }
        public string Name { get; }

        public NotebookChoice(string? id, string name)
        {
            Id = id;
            Name = name;
        }

        public override string ToString() => Name;
    }

    private readonly Engine _engine;
    private readonly ComboBox _notebookCombo = new();
    private readonly TextBlock _countLabel = new();
    private readonly Button _renameNotebookButton;
    private readonly Button _membersButton;
    private readonly StackPanel _notesPanel = new();
    private readonly Grid _listRoot = new();
    private readonly Grid _editorLayer = new();
    private NoteEditor? _currentEditor;
    private List<DataGroup> _notebooks = new();
    private string? _selectedNotebookId;
    private bool _loadingNotebooks;
    private bool _subscribed;

    /// <summary>Žádost o otevření poznámky v samostatném editoru (pokud je odebrána).</summary>
    public event Action<string, string?>? OpenNoteRequested;

    /// <summary>Když není nikdo přihlášený k OpenNoteRequested, otevře editor přímo v této view.</summary>
    public bool OpenEditorInline { get; set; } = true;

    public NoteEditor? CurrentEditor => _currentEditor;
    public string? SelectedNotebookId => _selectedNotebookId;

    public NotesView(Engine engine)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        Background = NoteUi.Bg;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 16;

        _renameNotebookButton = NoteUi.Button("Přejmenovat sešit");
        _membersButton = NoteUi.Button("Členové sešitu");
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
        _listRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Horní lišta.
        var header = new Border
        {
            Background = NoteUi.Card,
            BorderBrush = NoteUi.Divider,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(12, 8, 12, 8)
        };
        var headerGrid = new Grid();
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        left.Children.Add(new TextBlock
        {
            Text = "Sešity",
            FontSize = 13,
            Foreground = NoteUi.Text2,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0)
        });
        _notebookCombo.Width = 220;
        _notebookCombo.FontSize = 15;
        _notebookCombo.VerticalAlignment = VerticalAlignment.Center;
        _notebookCombo.SelectionChanged += OnNotebookSelectionChanged;
        left.Children.Add(_notebookCombo);
        Grid.SetColumn(left, 0);
        headerGrid.Children.Add(left);

        _countLabel.FontSize = 13;
        _countLabel.Foreground = NoteUi.Text2;
        _countLabel.VerticalAlignment = VerticalAlignment.Center;
        _countLabel.HorizontalAlignment = HorizontalAlignment.Center;
        _countLabel.Margin = new Thickness(10, 0, 10, 0);
        Grid.SetColumn(_countLabel, 1);
        headerGrid.Children.Add(_countLabel);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        var newNotebook = NoteUi.Button("Nový sešit");
        newNotebook.Click += (_, _) => CreateNotebookFlow();
        var newNote = NoteUi.Button("Nová poznámka", true);
        newNote.Click += (_, _) => NewNoteFlow();
        _renameNotebookButton.ToolTip = "Přejmenovat sešit";
        _renameNotebookButton.Click += (_, _) => RenameNotebookFlow();
        _membersButton.ToolTip = "Členové sešitu";
        _membersButton.Click += (_, _) => OpenMembersDialog();
        actions.Children.Add(newNotebook);
        actions.Children.Add(newNote);
        actions.Children.Add(_renameNotebookButton);
        actions.Children.Add(_membersButton);
        Grid.SetColumn(actions, 2);
        headerGrid.Children.Add(actions);
        header.Child = headerGrid;
        Grid.SetRow(header, 0);
        _listRoot.Children.Add(header);

        // Seznam poznámek.
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(12, 10, 12, 24)
        };
        _notesPanel.Margin = new Thickness(0);
        scroll.Content = _notesPanel;
        Grid.SetRow(scroll, 1);
        _listRoot.Children.Add(scroll);

        _editorLayer.Visibility = Visibility.Collapsed;
        _editorLayer.Background = NoteUi.Bg;
        root.Children.Add(_listRoot);
        root.Children.Add(_editorLayer);
        Content = root;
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
        _loadingNotebooks = true;
        try
        {
            _notebooks = _engine.Db.GetGroups(1);
            string? current = _selectedNotebookId;
            if (_notebooks.All(g => g.Id != current)) current = null;
            if (preferId != null && _notebooks.Any(g => g.Id == preferId))
                current = preferId;

            var choices = new List<NotebookChoice>
            {
                new(null, "— všechny sešity —")
            };
            foreach (DataGroup g in _notebooks)
                choices.Add(new NotebookChoice(g.Id, g.Name));

            _notebookCombo.ItemsSource = choices;
            NotebookChoice selectedChoice = choices.FirstOrDefault(c => c.Id == current)
                ?? choices[0];
            _notebookCombo.SelectedItem = selectedChoice;
            _selectedNotebookId = selectedChoice.Id;
            if (preferId == null && current == null && _selectedNotebookId == null)
            {
                string? stored = _engine.Prefs.LastNotebook();
                if (stored != null) _engine.Prefs.SetLastNotebook(null);
            }
        }
        finally
        {
            _loadingNotebooks = false;
        }
        UpdateMembersButton();
    }

    private void OnNotebookSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingNotebooks) return;
        var choice = _notebookCombo.SelectedItem as NotebookChoice;
        _selectedNotebookId = choice?.Id;
        _engine.Prefs.SetLastNotebook(_selectedNotebookId);
        UpdateMembersButton();
        RefreshNotes();
    }

    private void UpdateMembersButton()
    {
        _membersButton.IsEnabled = _selectedNotebookId != null;
        _renameNotebookButton.IsEnabled = _selectedNotebookId != null;
    }

    private DataGroup? CurrentNotebook()
    {
        if (_selectedNotebookId == null) return null;
        DataGroup? g = _engine.Db.GetGroup(_selectedNotebookId);
        return g != null && g.Notebook() ? g : null;
    }

    // ------------------------------------------------------------------ seznam poznámek

    private void RefreshNotes()
    {
        _notesPanel.Children.Clear();
        string? notebookId = _selectedNotebookId;
        List<DataNote> notes = _engine.Db.GetNotes(notebookId, null, null,
            _engine.Prefs.NotesAlphabetical(), 400);
        _countLabel.Text = notes.Count + " poznámek";

        if (notes.Count == 0)
        {
            BuildEmptyState();
            return;
        }

        var notebookNames = new Dictionary<string, string>();
        foreach (DataGroup g in _notebooks) notebookNames[g.Id] = g.Name;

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
        titleBlock.TextTrimming = TextTrimming.CharacterEllipsis;
        titleRow.Children.Add(titleBlock);
        stack.Children.Add(titleRow);

        string preview = NoteMarkup.Plain(n.Content);
        if (preview.Length > 0)
        {
            if (preview.Length > 220) preview = preview.Substring(0, 220) + "…";
            var p = NoteUi.Label(preview, 13, false, NoteUi.Text2);
            p.TextTrimming = TextTrimming.CharacterEllipsis;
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

    private void RenameNotebookFlow()
    {
        DataGroup? nb = CurrentNotebook();
        if (nb == null)
        {
            Bus.Toast(_notebooks.Count == 0 ? "Nejprve vytvořte sešit." : "Vyberte sešit.");
            return;
        }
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
    }

    private void CloseInlineEditor()
    {
        NoteEditor? editor = _currentEditor;
        _currentEditor = null;
        _editorLayer.Children.Clear();
        _editorLayer.Visibility = Visibility.Collapsed;
        _listRoot.Visibility = Visibility.Visible;
        if (editor != null)
        {
            // Uvolnění odběru Bus událostí a timeru.
            GC.KeepAlive(editor);
        }
        ReloadNotebooks(_selectedNotebookId);
        RefreshNotes();
    }
}
