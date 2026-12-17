using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NotesOtuTom.App.Views;
using NotesOtuTom.Core;
using NotesOtuTom.Core.Data;
using DataGroup = NotesOtuTom.Core.Data.Group;
using DataMember = NotesOtuTom.Core.Data.Member;
using NotesOtuTom.Core.Engine;
using Microsoft.Win32;
using DataNote = NotesOtuTom.Core.Data.Note;

namespace NotesOtuTom.App.Views.Notes;

/// <summary>
/// Editor poznámky (obdoba NoteActivity.java a ui/NoteMarkup.java).
/// Ukládá stejný textový formát značek jako Android, takže se poznámky
/// mezi zařízeními synchronizují beze změny.
/// </summary>
public sealed class NoteEditor : UserControl
{
    /// <summary>Popisky vedle ikon (Zpět, Přílohy, Obrázky, Obrázek, Příloha) – pod 760 px jen ikony jako na mobilu.</summary>
    private readonly List<FrameworkElement> _iconLabels = new();

    private FrameworkElement Labeled(string glyph, string label)
    {
        var el = NoteUi.IconLabel(glyph, label);
        _iconLabels.Add(el);
        return el;
    }

    private void UpdateIconLabels()
    {
        bool narrow = ActualWidth > 0 && ActualWidth < 760;
        foreach (FrameworkElement el in _iconLabels)
            if (el is Panel p && p.Children.Count > 1)
                p.Children[1].Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
    }

    private readonly Engine _engine;
    private readonly string _notebookId;
    private readonly NoteStyle _style;

    private string? _noteId;
    private DataNote? _note;
    private List<string>? _pendingTags;
    private string _initialTitle = "";
    private string _initialContent = "";
    private long _lastSavedUpdated;
    private bool _loading;
    private bool _dirty;
    private bool _subscribed;
    private DispatcherTimer _autosave = null!;

    private TextBox _titleBox = null!;
    private TextBlock _titleHint = null!;
    private RichTextBox _body = null!;
    private TextBlock _bodyHint = null!;
    private TextBlock _status = null!;
    private TextBlock _headerSubtitle = null!;
    private TextBlock _headerNotebook = null!;
    private Border _conflictBanner = null!;

    private enum UnsavedChoice { Cancel, Save, Discard }

    /// <summary>Editor chce zavřít (tlačítko Zpět nebo po uložení/zahojení změn).</summary>
    public event Action? CloseRequested;

    /// <summary>Poznámka byla úspěšně uložena.</summary>
    public event Action? Saved;

    public string NotebookId => _notebookId;
    public string? NoteId => _noteId;
    public bool HasUnsavedChanges => _dirty;

    public NoteEditor(Engine engine, string notebookId, string? noteId = null)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _notebookId = notebookId ?? throw new ArgumentNullException(nameof(notebookId));
        _noteId = noteId;
        SizeChanged += (_, _) => UpdateIconLabels();
        _style = NoteStyle.FromPrefs(engine.Prefs);
        _note = noteId != null ? engine.Db.GetNote(noteId) : null;

        BuildUi();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        LoadNote();
    }

    // ------------------------------------------------------------------ UI

    private void BuildUi()
    {
        Background = NoteUi.Bg;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = _style.FontPx;

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Horní lišta.
        var header = new Border
        {
            Background = NoteUi.Card,
            BorderBrush = NoteUi.Divider,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(10, 7, 10, 7)
        };
        var headerRow = new DockPanel { LastChildFill = true };
        var back = NoteUi.Button("Zpět");
        back.Content = Labeled("\uE72B", "Zpět");
        back.ToolTip = "Zpět";
        back.Click += (_, _) => RequestClose();
        DockPanel.SetDock(back, Dock.Left);
        headerRow.Children.Add(back);
        Button menu = MainWindow.MenuIcon();
        DockPanel.SetDock(menu, Dock.Left);
        headerRow.Children.Add(menu);

        var headerActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        var tags = NoteUi.Button("🏷");
        UiHelpers.A11y(tags, "Štítky poznámky");
        tags.ToolTip = "Štítky poznámky";
        tags.Click += (_, _) => EditTags();
        headerActions.Children.Add(tags);
        var allAttachments = NoteUi.Button("Přílohy");
        allAttachments.Content = Labeled("\uE723", "Přílohy");
        allAttachments.ToolTip = "Všechny přílohy";
        allAttachments.Click += (_, _) => ShowObjects(false);
        var allImages = NoteUi.Button("Obrázky");
        allImages.Content = Labeled("\uEB9F", "Obrázky");
        allImages.ToolTip = "Všechny obrázky";
        allImages.Click += (_, _) => ShowObjects(true);
        var save = NoteUi.Button("Uložit", true);
        save.Content = Labeled("\uE74E", "Uložit");
        save.ToolTip = "Uložit poznámku";
        save.Click += (_, _) => SaveCore(false, true);
        headerActions.Children.Add(allAttachments);
        headerActions.Children.Add(allImages);
        headerActions.Children.Add(save);
        DockPanel.SetDock(headerActions, Dock.Right);
        headerRow.Children.Add(headerActions);

        _headerSubtitle = new Emoji.Wpf.TextBlock
        {
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = NoteUi.Text,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        // Jako Android appBar: nahoře název poznámky, pod ním sešit.
        _headerNotebook = new Emoji.Wpf.TextBlock
        {
            FontSize = 12,
            Foreground = NoteUi.Text2,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var headerTitles = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) };
        headerTitles.Children.Add(_headerSubtitle);
        headerTitles.Children.Add(_headerNotebook);
        headerRow.Children.Add(headerTitles);
        header.Child = headerRow;
        Grid.SetRow(header, 0);
        grid.Children.Add(header);

        // Nadpis poznámky.
        var titleBorder = new Border
        {
            Background = NoteUi.Card,
            Padding = new Thickness(14, 10, 14, 6)
        };
        var titleGrid = new Grid();
        _titleBox = new TextBox
        {
            FontSize = _style.HeadingPx(1),
            FontWeight = FontWeights.Bold,
            Foreground = NoteUi.Text,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            AcceptsReturn = false,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 3,
            FontFamily = new FontFamily("Segoe UI")
        };
        _titleBox.TextChanged += (_, _) =>
        {
            UpdateTitleHint();
            UpdateConflictBanner();
            UpdateHeader();
            if (!_loading) MarkDirty();
        };
        _titleBox.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                _body.Focus();
            }
        };
        titleGrid.Children.Add(_titleBox);
        _titleHint = new TextBlock
        {
            Text = "Název poznámky",
            FontSize = _style.HeadingPx(1),
            FontWeight = FontWeights.Bold,
            Foreground = NoteUi.Text2,
            IsHitTestVisible = false,
            Margin = new Thickness(1, 0, 0, 0)
        };
        titleGrid.Children.Add(_titleHint);
        titleBorder.Child = titleGrid;
        Grid.SetRow(titleBorder, 1);
        grid.Children.Add(titleBorder);

        // Formátovací lišta.
        var toolbarBorder = new Border
        {
            Background = NoteUi.Card,
            BorderBrush = NoteUi.Divider,
            BorderThickness = new Thickness(0, 1, 0, 1)
        };
        var toolbarScroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(6, 2, 6, 2)
        };
        var toolbar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        Button headingButton = NoteUi.ToolButton(NoteUi.Glyph("H", FontWeights.Bold, size: 17), "Nadpis", () => { });
        headingButton.Click += (_, _) => ShowHeadingMenu(headingButton);
        toolbar.Children.Add(headingButton);
        toolbar.Children.Add(NoteUi.ToolButton(NoteUi.Glyph("B", FontWeights.Bold), "Tučné", ToggleBold));
        toolbar.Children.Add(NoteUi.ToolButton(NoteUi.Glyph("I", style: FontStyles.Italic), "Kurzíva", ToggleItalic));
        toolbar.Children.Add(NoteUi.ToolButton(NoteUi.Glyph("S", strike: true), "Přeškrtnuté", ToggleStrike));
        toolbar.Children.Add(new Border { Margin = new Thickness(6, 8, 6, 8), Width = 1, Background = NoteUi.Divider });
        toolbar.Children.Add(NoteUi.ToolButton(NoteUi.IconLabel("\uE8FD"), "Odrážkový seznam", () => ApplyList(1)));
        toolbar.Children.Add(NoteUi.ToolButton(NoteUi.Glyph("1.", FontWeights.SemiBold), "Číslovaný seznam", () => ApplyList(2)));
        toolbar.Children.Add(NoteUi.ToolButton(NoteUi.IconLabel("\uE73A"), "Úkoly (zaškrtávací seznam)", () => ApplyList(3)));
        toolbar.Children.Add(new Border { Margin = new Thickness(6, 8, 6, 8), Width = 1, Background = NoteUi.Divider });
        toolbar.Children.Add(NoteUi.ToolButton(Labeled("\uEB9F", "Obrázek"), "Vložit obrázek", () => PickFile(true)));
        toolbar.Children.Add(NoteUi.ToolButton(Labeled("\uE723", "Příloha"), "Vložit přílohu", () => PickFile(false)));
        toolbarScroll.Content = toolbar;
        toolbarBorder.Child = toolbarScroll;
        Grid.SetRow(toolbarBorder, 2);
        grid.Children.Add(toolbarBorder);

        // Upozornění na konfliktní kopii.
        _conflictBanner = new Border
        {
            Background = NoteUi.AccentBg,
            BorderBrush = NoteUi.Divider,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(14, 6, 14, 6),
            Visibility = Visibility.Collapsed,
            Child = NoteUi.Label("Toto je konfliktní kopie poznámky – zachovává souběžnou úpravu.",
                13, false, NoteUi.GreenDark)
        };
        Grid.SetRow(_conflictBanner, 3);
        grid.Children.Add(_conflictBanner);

        // Tělo poznámky.
        var bodyBorder = new Border
        {
            Background = NoteUi.Card,
            Margin = new Thickness(10, 8, 10, 8),
            BorderBrush = NoteUi.Divider,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8)
        };
        var bodyGrid = new Grid();
        _body = new RichTextBox
        {
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Foreground = NoteUi.Text,
            FontSize = _style.FontPx,
            FontFamily = new FontFamily("Segoe UI"),
            Padding = new Thickness(14, 10, 14, 28),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            AcceptsReturn = true,
            AcceptsTab = true,
            IsDocumentEnabled = true,
            SpellCheck = { IsEnabled = false }
        };
        _body.TextChanged += OnBodyTextChanged;
        _body.PreviewKeyDown += OnBodyPreviewKeyDown;
        _body.PreviewMouseLeftButtonDown += OnBodyPreviewMouseLeftButtonDown;
        bodyGrid.Children.Add(_body);
        _bodyHint = new TextBlock
        {
            Text = "Pište poznámku…",
            FontSize = _style.FontPx,
            Foreground = NoteUi.Text2,
            IsHitTestVisible = false,
            Margin = new Thickness(18, 12, 0, 0),
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        bodyGrid.Children.Add(_bodyHint);
        bodyBorder.Child = bodyGrid;
        Grid.SetRow(bodyBorder, 4);
        grid.Children.Add(bodyBorder);

        // Stavový řádek.
        var statusBorder = new Border
        {
            Background = NoteUi.Card,
            BorderBrush = NoteUi.Divider,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(14, 4, 14, 4)
        };
        _status = NoteUi.Label("", 12, false, NoteUi.Text2);
        statusBorder.Child = _status;
        Grid.SetRow(statusBorder, 5);
        grid.Children.Add(statusBorder);

        Content = grid;

        _autosave = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1.5)
        };
        _autosave.Tick += (_, _) =>
        {
            _autosave.Stop();
            if (_dirty && !_loading)
                SaveCore(false, false);
        };
    }

    // ------------------------------------------------------------------ načítání a ukládání

    private void LoadNote()
    {
        _loading = true;
        _initialTitle = _note?.Title ?? "";
        _initialContent = _note?.Content ?? "";
        _titleBox.Text = _initialTitle;
        _body.Document = ParseDocument(_initialContent);
        _lastSavedUpdated = _note?.Updated ?? 0;
        _dirty = false;
        _loading = false;
        UpdateTitleHint();
        UpdateBodyHint();
        UpdateHeader();
        UpdateConflictBanner();
        UpdateStatus("Uloženo");
        RequestMissingAttachments();
    }

    private FlowDocument ParseDocument(string content)
    {
        FlowDocument doc = NoteMarkup.Parse(content, _style, data =>
        {
            var container = new InlineUIContainer { Tag = data };
            container.Child = BuildObjectChild(data);
            container.ContextMenu = BuildObjectMenu(data, container);
            return container;
        });
        HookHyperlinks(doc.Blocks);
        return doc;
    }

    private void ReloadFromNote(DataNote n)
    {
        _note = n;
        _noteId = n.Id;
        _initialTitle = n.Title;
        _initialContent = n.Content;
        _lastSavedUpdated = n.Updated;
        _loading = true;
        _titleBox.Text = n.Title;
        _body.Document = ParseDocument(n.Content);
        _dirty = false;
        _loading = false;
        UpdateTitleHint();
        UpdateBodyHint();
        UpdateHeader();
        UpdateConflictBanner();
        UpdateStatus("Uloženo");
        RequestMissingAttachments();
    }

    private bool SaveCore(bool finishAfter, bool toast)
    {
        if (_loading) return false;
        string title = _titleBox.Text.Trim();
        string content = NoteMarkup.Serialize(_body.Document);
        try
        {
            DataNote saved = _engine.SaveNote(_noteId, _notebookId, title, content);
            _note = saved;
            _noteId = saved.Id;
            if (_pendingTags != null)
            {
                _engine.Db.SetNoteTags(saved.Id, _pendingTags);
                _pendingTags = null;
            }
            _lastSavedUpdated = saved.Updated;
            _initialTitle = saved.Title;
            _initialContent = saved.Content;
            _dirty = false;
            _autosave.Stop();
            UpdateHeader();
            UpdateConflictBanner();
            UpdateStatus("Uloženo");
            if (toast) Bus.Toast("Poznámka uložena");
            Saved?.Invoke();
            if (finishAfter) CloseRequested?.Invoke();
            return true;
        }
        catch (Exception e)
        {
            UpdateStatus("Uložení se nepovedlo.");
            Bus.Toast(string.IsNullOrWhiteSpace(e.Message) ? "Chyba" : e.Message);
            if (_dirty) _autosave.Start();
            return false;
        }
    }

    /// <summary>Okamžitě uloží poznámku (např. po stisku Ctrl+S).</summary>
    public bool SaveNow() => SaveCore(false, true);

    /// <summary>Zeptá se na neuložené změny a případně editor zavře.</summary>
    public bool RequestClose()
    {
        if (_dirty)
        {
            string curTitle = _titleBox.Text.Trim();
            string curContent = NoteMarkup.Serialize(_body.Document);
            if (curTitle == _initialTitle.Trim() && curContent == _initialContent)
            {
                _dirty = false;
                _autosave.Stop();
            }
        }
        if (!_dirty)
        {
            CloseRequested?.Invoke();
            return true;
        }
        UnsavedChoice choice = PromptUnsaved();
        if (choice == UnsavedChoice.Cancel) return false;
        if (choice == UnsavedChoice.Save)
        {
            if (!SaveCore(false, false)) return false;
        }
        else
        {
            _dirty = false;
        }
        _autosave.Stop();
        CloseRequested?.Invoke();
        return true;
    }

    private UnsavedChoice PromptUnsaved()
    {
        UnsavedChoice result = UnsavedChoice.Cancel;
        Window? owner = Window.GetWindow(this);
        Window win = NoteDialogs.CreateWindow(owner, "Neuložené změny", 420, false);
        var root = new StackPanel { Margin = new Thickness(20, 16, 20, 16) };
        root.Children.Add(NoteUi.Label("Chcete uložit změny poznámky?", 15));
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0)
        };
        var discard = UiHelpers.Button("Zahodit", "DangerButton", (_, _) =>
        {
            result = UnsavedChoice.Discard;
            win.Close();
        });
        var cancel = UiHelpers.Button("Zrušit", "TextButton", (_, _) =>
        {
            result = UnsavedChoice.Cancel;
            win.Close();
        });
        cancel.IsCancel = true;
        cancel.Margin = new Thickness(8, 0, 0, 0);
        var save = UiHelpers.Button("Uložit", "PrimaryButton", (_, _) =>
        {
            result = UnsavedChoice.Save;
            win.Close();
        });
        save.IsDefault = true;
        save.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(discard);
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        root.Children.Add(buttons);
        win.Content = root;
        win.ShowDialog();
        return result;
    }

    private void MarkDirty()
    {
        if (_loading) return;
        _dirty = true;
        UpdateStatus("Neuložené změny");
        _autosave.Stop();
        _autosave.Start();
    }

    private void UpdateStatus(string text)
    {
        if (_status != null) _status.Text = text;
    }

    private void UpdateTitleHint()
    {
        if (_titleHint != null)
            _titleHint.Visibility = string.IsNullOrEmpty(_titleBox.Text)
                ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateBodyHint()
    {
        if (_bodyHint == null) return;
        bool empty = true;
        if (_body.Document != null)
        {
            foreach (Block b in _body.Document.Blocks)
            {
                if (b is Paragraph p)
                {
                    if (NoteMarkup.ParagraphPlainText(p).Length > 0)
                    {
                        empty = false;
                        break;
                    }
                }
            }
        }
        _bodyHint.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateHeader()
    {
        if (_headerSubtitle == null) return;
        DataGroup? g = _engine.Db.GetGroup(_notebookId);
        string t = _titleBox?.Text.Trim() ?? "";
        _headerSubtitle.Text = t.Length > 0 ? t : (_noteId == null ? "Nová poznámka" : "Bez názvu");
        if (_headerNotebook != null) _headerNotebook.Text = g?.Name ?? "Sešit";
    }

    private void UpdateConflictBanner()
    {
        if (_conflictBanner == null) return;
        string title = _titleBox?.Text ?? "";
        bool conflict = title.Contains("(souběžná úprava", StringComparison.OrdinalIgnoreCase);
        _conflictBanner.Visibility = conflict ? Visibility.Visible : Visibility.Collapsed;
    }

    // ------------------------------------------------------------------ Bus

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed)
        {
            Bus.Event += OnBus;
            _subscribed = true;
        }
        RefreshObjectVisuals();
        RequestMissingAttachments();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed)
        {
            Bus.Event -= OnBus;
            _subscribed = false;
        }
        _autosave.Stop();
        if (_dirty && !_loading)
            SaveCore(false, false);
    }

    private void OnBus(string kind, object? data)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => OnBus(kind, data)));
            return;
        }
        if (kind == Bus.TRANSFER)
        {
            RefreshObjectVisuals();
            RequestMissingAttachments();
        }
        else if (kind == Bus.CONNECTION)
        {
            RequestMissingAttachments();
            RefreshObjectVisuals();
        }
        else if (kind == Bus.REFRESH)
        {
            UpdateHeader();
            if (_noteId == null) return;
            DataNote? n = _engine.Db.GetNote(_noteId);
            if (n == null) return;
            if (n.Updated > _lastSavedUpdated)
            {
                if (!_dirty)
                {
                    ReloadFromNote(n);
                }
                else
                {
                    UpdateStatus("Poznámka byla upravena jinde – uložte prosím změny.");
                }
            }
        }
    }

    // ------------------------------------------------------------------ text a objekty

    private void OnBodyTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        UpdateBodyHint();
        MarkDirty();
    }

    private void HookHyperlinks(BlockCollection blocks)
    {
        foreach (Block b in blocks)
        {
            if (b is Paragraph p) HookHyperlinks(p.Inlines);
            else if (b is Section s) HookHyperlinks(s.Blocks);
        }
    }

    private void HookHyperlinks(InlineCollection inlines)
    {
        foreach (Inline i in inlines)
        {
            if (i is Hyperlink h)
                h.RequestNavigate += OnHyperlinkNavigate;
            if (i is Span span) HookHyperlinks(span.Inlines);
        }
    }

    private void OnHyperlinkNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        e.Handled = true;
        string url = e.Uri?.OriginalString ?? (sender as Hyperlink)?.Tag as string ?? "";
        OpenUrl(url);
    }

    private void OpenUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            Bus.Toast("Odkaz nelze otevřít.");
        }
    }

    private UIElement BuildObjectChild(NoteObjectData data)
    {
        if (data.Image())
        {
            if (AttachmentStore.Exists(data.Id))
            {
                try
                {
                    string path = AttachmentStore.FileFor(data.Id);
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.UriSource = new Uri(path, UriKind.Absolute);
                    bmp.EndInit();
                    bmp.Freeze();
                    var img = new Image
                    {
                        Source = bmp,
                        MaxWidth = 420,
                        MaxHeight = 260,
                        Stretch = Stretch.Uniform,
                        HorizontalAlignment = HorizontalAlignment.Left,
                        Cursor = Cursors.Hand,
                        ToolTip = string.IsNullOrEmpty(data.Name) ? "Obrázek" : data.Name
                    };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                    img.MouseLeftButtonUp += (_, ev) =>
                    {
                        OpenObject(data);
                        ev.Handled = true;
                    };
                    return img;
                }
                catch
                {
                    // Poškozený náhled → zobrazit jako soubor.
                }
            }
            else
            {
                var placeholder = new Border
                {
                    Background = NoteUi.InputBg,
                    BorderBrush = NoteUi.Divider,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10, 8, 10, 8),
                    Margin = new Thickness(0, 2, 0, 2),
                    Cursor = Cursors.Hand,
                    ToolTip = data.Name
                };
                var phRow = new StackPanel { Orientation = Orientation.Horizontal };
                phRow.Children.Add(NoteUi.Label("🖼", 16, false, NoteUi.Text2));
                phRow.Children.Add(NoteUi.Label(
                    (string.IsNullOrEmpty(data.Name) ? "Obrázek" : data.Name)
                    + "  (stahuji…)", 14, false, NoteUi.Text2));
                placeholder.Child = phRow;
                placeholder.MouseLeftButtonUp += (_, ev) =>
                {
                    OpenObject(data);
                    ev.Handled = true;
                };
                return placeholder;
            }
        }

        var fileBorder = new Border
        {
            Background = NoteUi.InputBg,
            BorderBrush = NoteUi.Divider,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 5, 10, 5),
            Margin = new Thickness(0, 2, 0, 2),
            Cursor = Cursors.Hand,
            ToolTip = data.Name,
            MaxWidth = 320
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(NoteUi.Label("📄", 14, false, NoteUi.Text2));
        var text = NoteUi.Label(
            (string.IsNullOrEmpty(data.Name) ? "soubor" : data.Name) + "  "
            + AttachmentStore.HumanSize(data.Size), 14);
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        text.Margin = new Thickness(6, 0, 0, 0);
        row.Children.Add(text);
        fileBorder.Child = row;
        fileBorder.MouseLeftButtonUp += (_, ev) =>
        {
            OpenObject(data);
            ev.Handled = true;
        };
        return fileBorder;
    }

    private ContextMenu BuildObjectMenu(NoteObjectData data, InlineUIContainer container)
    {
        var menu = new ContextMenu();
        var open = new MenuItem { Header = "Otevřít" };
        open.Click += (_, _) => OpenObject(data);
        var del = new MenuItem { Header = "Smazat objekt" };
        del.Click += (_, _) =>
        {
            if (!NoteDialogs.Confirm(Window.GetWindow(this), "Smazat objekt",
                    "Smazat tento objekt z poznámky?", "Smazat"))
                return;
            container.SiblingInlines?.Remove(container);
            MarkDirty();
            UpdateBodyHint();
        };
        menu.Items.Add(open);
        menu.Items.Add(del);
        return menu;
    }

    private void OpenObject(NoteObjectData data)
    {
        if (!AttachmentStore.Exists(data.Id))
        {
            _engine.RequestNoteAttachment(data.Id, _notebookId);
            Bus.Toast("Stahuji přílohu…");
            return;
        }
        if (data.Image())
        {
            string path = AttachmentStore.FileFor(data.Id);
            ImageZoomWindow.Show(Window.GetWindow(this), path,
                string.IsNullOrWhiteSpace(data.Name) ? "Obrázek" : data.Name);
        }
        else
        {
            try
            {
                AttachmentStore.Open(data.Id, data.Name, data.Mime);
            }
            catch
            {
                Bus.Toast("Soubor nelze otevřít.");
            }
        }
    }

    private void EditTags()
    {
        List<string> current = _noteId != null
            ? _engine.Db.GetNoteTags(_noteId)
            : (_pendingTags != null ? new List<string>(_pendingTags) : new List<string>());
        string? text = Dialogs.Prompt(Window.GetWindow(this), "Štítky poznámky",
            "Štítky oddělte čárkou, např. práce, nápady", string.Join(", ", current));
        if (text == null) return;
        var parsed = new List<string>();
        foreach (string part in text.Split(','))
        {
            string tag = part.Trim();
            if (tag.Length > 0 && !parsed.Contains(tag)) parsed.Add(tag);
        }
        if (_noteId != null)
        {
            _engine.Db.SetNoteTags(_noteId, parsed);
            Bus.Post(Bus.REFRESH, null);
        }
        else
        {
            _pendingTags = parsed;
        }
        Bus.Toast("Štítky uloženy");
    }

    private void RequestMissingAttachments()
    {
        if (_body?.Document == null) return;
        string markup = NoteMarkup.Serialize(_body.Document);
        foreach (NoteObjectData o in NoteMarkup.ObjectsIn(markup))
        {
            if (!AttachmentStore.Exists(o.Id))
                _engine.RequestNoteAttachment(o.Id, _notebookId);
        }
    }

    private void RefreshObjectVisuals()
    {
        if (_body?.Document == null) return;
        foreach (Block b in _body.Document.Blocks)
        {
            if (b is Paragraph p)
                RefreshObjectVisuals(p.Inlines);
            else if (b is Section section)
                RefreshObjectVisuals(section.Blocks);
        }
    }

    private void RefreshObjectVisuals(BlockCollection blocks)
    {
        foreach (Block b in blocks)
        {
            if (b is Paragraph p) RefreshObjectVisuals(p.Inlines);
            else if (b is Section s) RefreshObjectVisuals(s.Blocks);
        }
    }

    private void RefreshObjectVisuals(InlineCollection inlines)
    {
        foreach (Inline inline in inlines.ToList())
        {
            if (inline is InlineUIContainer container
                && container.Tag is NoteObjectData data)
            {
                container.Child = BuildObjectChild(data);
            }
            else if (inline is Span span)
            {
                RefreshObjectVisuals(span.Inlines);
            }
        }
    }

    private void ShowObjects(bool imagesOnly)
    {
        List<NoteObjectData> all = NoteMarkup.ObjectsIn(NoteMarkup.Serialize(_body.Document));
        var filtered = new List<NoteObjectData>();
        foreach (NoteObjectData o in all)
        {
            if (!imagesOnly || o.Image()) filtered.Add(o);
        }
        if (filtered.Count == 0)
        {
            Bus.Toast(imagesOnly
                ? "Poznámka neobsahuje žádné obrázky."
                : "Poznámka neobsahuje žádné přílohy.");
            return;
        }
        string[] items = new string[filtered.Count];
        for (int i = 0; i < filtered.Count; i++)
        {
            NoteObjectData o = filtered[i];
            items[i] = o.Name + " · " + AttachmentStore.HumanSize(o.Size);
        }
        int idx = NoteDialogs.Choose(Window.GetWindow(this),
            imagesOnly ? "Všechny obrázky" : "Všechny přílohy", items);
        if (idx >= 0 && idx < filtered.Count)
            OpenObject(filtered[idx]);
    }

    // ------------------------------------------------------------------ vkládání souborů

    private void PickFile(bool imageOnly)
    {
        if (!_body.Selection.IsEmpty)
        {
            TextPointer start = _body.Selection.Start;
            _body.Selection.Select(start, start);
        }
        TextPointer insertAt = _body.CaretPosition;

        var dialog = new OpenFileDialog
        {
            Title = imageOnly ? "Vložit obrázek" : "Vložit přílohu",
            Multiselect = false,
            Filter = imageOnly
                ? "Obrázky|*.jpg;*.jpeg;*.png;*.gif;*.bmp;*.webp;*.heic;*.heif;*.avif;*.tif;*.tiff|Všechny soubory|*.*"
                : "Všechny soubory|*.*"
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;

        try
        {
            Bus.Toast("Načítání…");
            PreparedAttachment prep;
            try
            {
                prep = NoteAttachments.Prepare(dialog.FileName, imageOnly, _engine.Prefs);
            }
            catch (NoteAttachments.TooLargeException e) when (e.CanOverride)
            {
                if (!Dialogs.Confirm(Window.GetWindow(this), "Příloha je větší než limit",
                        $"Soubor má {AttachmentStore.HumanSize(e.Size)}, limit v Nastavení je "
                        + $"{AttachmentStore.HumanSize(e.Limit)}.\n\nVelký soubor se může přenášet "
                        + "dlouho (přes Bluetooth i desítky minut) a příjemci zabere místo. Vložit i tak?",
                        "Vložit i tak"))
                    return;
                prep = NoteAttachments.Prepare(dialog.FileName, imageOnly, _engine.Prefs, force: true);
            }
            string id = _engine.StoreNoteAttachment(prep);
            var data = new NoteObjectData(id, prep.Name, prep.Mime, prep.Size);
            InsertObjectAt(insertAt, data);
        }
        catch (NoteAttachments.TooLargeException)
        {
            Bus.Toast("Příloha je příliš velká.");
        }
        catch (NoteAttachments.UnsupportedImageException)
        {
            Bus.Toast("Tento typ obrázku nelze zpracovat.");
        }
        catch (NoteAttachments.CompressFailedException)
        {
            Bus.Toast("Obrázek se nepodařilo zmenšit pod nastavený limit.");
        }
        catch (IOException)
        {
            Bus.Toast("Soubor se nepodařilo přečíst.");
        }
        catch (Exception ex)
        {
            Bus.Toast(string.IsNullOrWhiteSpace(ex.Message)
                ? "Přílohu se nepodařilo vložit." : ex.Message);
        }
    }

    private void InsertObjectAt(TextPointer at, NoteObjectData data)
    {
        InlineUIContainer? container = null;
        UIElement child = BuildObjectChild(data);
        container = new InlineUIContainer(child, at) { Tag = data };
        container.ContextMenu = BuildObjectMenu(data, container);
        _body.CaretPosition = container.ContentEnd;
        _body.Focus();
        MarkDirty();
        UpdateBodyHint();
    }

    // ------------------------------------------------------------------ formátování

    private void ShowHeadingMenu(Button anchor)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = anchor,
            Placement = PlacementMode.Bottom
        };
        string[] items = { "Text", "Nadpis 1", "Nadpis 2", "Nadpis 3", "Nadpis 4" };
        for (int i = 0; i < items.Length; i++)
        {
            int level = i;
            var mi = new MenuItem { Header = items[i] };
            mi.Click += (_, _) =>
            {
                ApplyHeading(level);
                _body.Focus();
            };
            menu.Items.Add(mi);
        }
        menu.IsOpen = true;
    }

    private void ApplyHeading(int level)
    {
        foreach (Paragraph p in SelectedParagraphs())
        {
            NoteMarkup.ApplyParagraphPaper(p, level, _style);
        }
        MarkDirty();
        _body.Focus();
    }

    private void ToggleBold()
    {
        if (RequireSelection())
        {
            object value = _body.Selection.GetPropertyValue(TextElement.FontWeightProperty);
            bool bold = value is FontWeight w && w.ToOpenTypeWeight() >= 600;
            _body.Selection.ApplyPropertyValue(TextElement.FontWeightProperty,
                bold ? FontWeights.Normal : FontWeights.Bold);
            MarkDirty();
        }
        _body.Focus();
    }

    private void ToggleItalic()
    {
        if (RequireSelection())
        {
            object value = _body.Selection.GetPropertyValue(TextElement.FontStyleProperty);
            bool italic = value is FontStyle s && s == FontStyles.Italic;
            _body.Selection.ApplyPropertyValue(TextElement.FontStyleProperty,
                italic ? FontStyles.Normal : FontStyles.Italic);
            MarkDirty();
        }
        _body.Focus();
    }

    private void ToggleStrike()
    {
        if (RequireSelection())
        {
            object value = _body.Selection.GetPropertyValue(Inline.TextDecorationsProperty);
            bool strike = false;
            if (value is TextDecorationCollection tdc)
            {
                foreach (TextDecoration d in tdc)
                {
                    if (d.Location == TextDecorationLocation.Strikethrough)
                    {
                        strike = true;
                        break;
                    }
                }
            }
            _body.Selection.ApplyPropertyValue(Inline.TextDecorationsProperty,
                strike ? new TextDecorationCollection() : TextDecorations.Strikethrough);
            MarkDirty();
        }
        _body.Focus();
    }

    private bool RequireSelection()
    {
        if (_body.Selection.IsEmpty)
        {
            Bus.Toast("Nejprve vyberte text.");
            return false;
        }
        return true;
    }

    private List<Paragraph> SelectedParagraphs()
    {
        var result = new List<Paragraph>();
        if (_body.Selection.IsEmpty)
        {
            Paragraph? only = _body.CaretPosition.Paragraph;
            if (only != null) result.Add(only);
            return result;
        }
        Paragraph? start = _body.Selection.Start.Paragraph;
        Paragraph? end = _body.Selection.End.Paragraph;
        if (start == null) return result;
        if (end == null || ReferenceEquals(start, end))
        {
            result.Add(start);
            return result;
        }
        Block? cur = start;
        while (cur != null)
        {
            if (cur is Paragraph p) result.Add(p);
            if (ReferenceEquals(cur, end)) break;
            cur = cur.NextBlock;
        }
        return result;
    }

    private void ApplyList(int type)
    {
        List<Paragraph> paragraphs = SelectedParagraphs();
        if (paragraphs.Count == 0) return;
        var texts = paragraphs.Select(NoteMarkup.ParagraphPlainText).ToList();
        bool any = false;
        bool all = true;
        foreach (string line in texts)
        {
            if (line.Length == 0) continue;
            any = true;
            if (NoteMarkup.ListType(line) != type) all = false;
        }
        bool remove = any && all;
        bool single = paragraphs.Count == 1;
        int number = 0;
        for (int i = 0; i < paragraphs.Count; i++)
        {
            Paragraph p = paragraphs[i];
            string line = texts[i];
            if (line.Length == 0 && !single) continue;
            int oldType = NoteMarkup.ListType(line);
            int oldPrefix = NoteMarkup.PrefixLength(line);
            string add;
            if (remove)
            {
                add = "";
            }
            else if (type == 1)
            {
                add = "• ";
            }
            else if (type == 2)
            {
                number++;
                add = number + ". ";
            }
            else
            {
                add = oldType == 3 && line.Length >= 2
                    ? line.Substring(0, 2)
                    : NoteMarkup.TaskOpen + " ";
            }
            int count = oldPrefix;
            RemoveLeading(p.Inlines, ref count);
            if (add.Length > 0)
            {
                var prefixRun = new Run(add);
                if (p.Inlines.FirstInline != null)
                    p.Inlines.InsertBefore(p.Inlines.FirstInline, prefixRun);
                else
                    p.Inlines.Add(prefixRun);
            }
            NoteMarkup.RefreshTaskVisual(p);
        }
        MarkDirty();
        _body.Focus();
    }

    private static void RemoveLeading(InlineCollection inlines, ref int count)
    {
        while (count > 0 && inlines.Count > 0)
        {
            Inline? first = inlines.FirstInline;
            if (first == null) break;
            if (first is Run run)
            {
                if (run.Text.Length <= count)
                {
                    count -= run.Text.Length;
                    inlines.Remove(run);
                }
                else
                {
                    run.Text = run.Text.Substring(count);
                    count = 0;
                }
            }
            else if (first is Span span)
            {
                RemoveLeading(span.Inlines, ref count);
                if (span.Inlines.Count == 0) inlines.Remove(span);
            }
            else if (first is InlineUIContainer || first is LineBreak)
            {
                inlines.Remove(first);
                count--;
            }
            else
            {
                break;
            }
        }
    }

    // ------------------------------------------------------------------ klávesnice a klikání

    private void OnBodyPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.S)
        {
            SaveNow();
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.B)
        {
            ToggleBold();
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.I)
        {
            ToggleItalic();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
        {
            if (!_body.Selection.IsEmpty) return;
            Paragraph? p = _body.CaretPosition.Paragraph;
            if (p == null) return;
            string before = new TextRange(p.ContentStart, _body.CaretPosition).Text
                .Replace("\r", "");
            int type = NoteMarkup.ListType(before);
            if (type == 0) return;
            int prefix = NoteMarkup.PrefixLength(before);
            if (prefix <= 0) return;
            if (before.Length <= prefix)
            {
                string full = NoteMarkup.ParagraphPlainText(p);
                int fullPrefix = NoteMarkup.PrefixLength(full);
                if (fullPrefix > 0)
                {
                    int c = fullPrefix;
                    RemoveLeading(p.Inlines, ref c);
                }
                NoteMarkup.RefreshTaskVisual(p);
                _body.CaretPosition = p.ContentStart;
                MarkDirty();
                UpdateBodyHint();
                e.Handled = true;
                return;
            }
            string next;
            if (type == 1) next = "• ";
            else if (type == 3) next = NoteMarkup.TaskOpen + " ";
            else next = NoteMarkup.NextNumber(before) + ". ";
            TextPointer caret = _body.CaretPosition;
            TextPointer newPos = caret.InsertParagraphBreak();
            Paragraph? np = newPos.Paragraph;
            if (np != null)
            {
                NoteMarkup.ApplyParagraphPaper(np, 0, _style);
                var prefixRun = new Run(next);
                if (np.Inlines.FirstInline != null)
                    np.Inlines.InsertBefore(np.Inlines.FirstInline, prefixRun);
                else
                    np.Inlines.Add(prefixRun);
                if (type == 3) NoteMarkup.RefreshTaskVisual(np);
                _body.CaretPosition = prefixRun.ContentEnd;
            }
            else
            {
                _body.CaretPosition = newPos;
            }
            MarkDirty();
            UpdateBodyHint();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None
            && _body.Selection.IsEmpty)
        {
            // Normální Enter: po vložení odstavce nesmí nový řádek dědit nadpis.
            Paragraph? old = _body.CaretPosition.Paragraph;
            int oldLevel = NoteMarkup.HeadingLevel(old);
            if (old != null && oldLevel > 0)
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    Paragraph? np = _body.CaretPosition.Paragraph;
                    if (np != null && !ReferenceEquals(np, old)
                        && NoteMarkup.HeadingLevel(np) > 0)
                    {
                        NoteMarkup.ApplyParagraphPaper(np, 0, _style);
                    }
                    else if (np != null && !ReferenceEquals(np, old))
                    {
                        // Některé verze WPF přenesou velikost písma i bez Tag.
                        if (np.FontSize > _style.FontPx + 0.1)
                            NoteMarkup.ApplyParagraphPaper(np, 0, _style);
                    }
                }), DispatcherPriority.Background);
            }
            return;
        }
        if (e.Key == Key.Back && Keyboard.Modifiers == ModifierKeys.None
            && _body.Selection.IsEmpty)
        {
            Paragraph? p = _body.CaretPosition.Paragraph;
            if (p == null) return;
            string full = NoteMarkup.ParagraphPlainText(p);
            int prefix = NoteMarkup.PrefixLength(full);
            if (prefix > 0)
            {
                string before = new TextRange(p.ContentStart, _body.CaretPosition).Text
                    .Replace("\r", "");
                if (before.Length == prefix && before == full.Substring(0, prefix))
                {
                    int c = prefix;
                    RemoveLeading(p.Inlines, ref c);
                    NoteMarkup.RefreshTaskVisual(p);
                    MarkDirty();
                    UpdateBodyHint();
                    e.Handled = true;
                }
            }
        }
    }

    private void OnBodyPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        TextPointer? pos = _body.GetPositionFromPoint(e.GetPosition(_body), snapToText: true);
        if (pos == null) return;
        Paragraph? p = pos.Paragraph;
        if (p == null) return;
        string text = NoteMarkup.ParagraphPlainText(p);
        if (text.Length < 2 || text[1] != ' '
            || (text[0] != NoteMarkup.TaskOpen && text[0] != NoteMarkup.TaskDone))
            return;
        string before = new TextRange(p.ContentStart, pos).Text;
        if (before.Length > 1) return;
        if (NoteMarkup.ToggleTask(p))
        {
            MarkDirty();
            _body.Focus();
            e.Handled = true;
        }
    }
}
