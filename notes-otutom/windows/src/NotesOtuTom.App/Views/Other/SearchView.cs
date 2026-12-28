using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NotesOtuTom.App.Views;
using NotesOtuTom.App.Views.Notes;
using NotesOtuTom.Core;
using NotesOtuTom.Core.Data;
using NotesOtuTom.Core.Engine;
using NotesOtuTom.Core.Net;
using DataGroup = NotesOtuTom.Core.Data.Group;
using DataMessage = NotesOtuTom.Core.Data.Message;
using DataNote = NotesOtuTom.Core.Data.Note;

namespace NotesOtuTom.App.Views.Other;

/// <summary>
/// Fulltextové hledání ve zprávách a poznámkách (obdoba SearchActivity.java).
/// Volitelně lze omezit na skupinu/chat a předvyplnit filtr štítku.
/// </summary>
public sealed class SearchView : UserControl
{
    /// <summary>
    /// Uživatel klikl na výsledek. Právě jeden parametr je ne-null:
    /// peerId (přímý chat), groupId (skupina/poznámkový sešit), noteId (poznámka).
    /// </summary>
    public event Action<string?, string?, string?, string?>? OpenRequested;

    private sealed class SearchHit
    {
        public DataMessage? Message { get; init; }
        public DataNote? Note { get; init; }
        public string Title { get; init; } = "";
        public string Meta { get; init; } = "";
        public string Body { get; init; } = "";
        public List<string> Tags { get; init; } = new();
        public long Time { get; init; }
        public bool IsNote => Note is not null;
    }

    private readonly Engine _engine;
    private readonly Db _db;
    private readonly string? _groupId;
    private readonly string? _peerId;
    private readonly bool _groupIsNotebook;
    private readonly bool _notesEnabled;
    private readonly List<string> _filter;

    private readonly TextBox _queryBox = new();
    private readonly WrapPanel _tagPanel = new();
    private readonly Border _tagRow;
    private readonly StackPanel _resultsPanel = new();
    private readonly Border _emptyState;
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(220) };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    private volatile int _generation;
    private long _lastSearchStartMs;
    private string _lastRevision = "";
    private bool _subscribed;
    private bool _started;

    public SearchView(Engine engine) : this(engine, null, null, null)
    {
    }

    public SearchView(Engine engine, bool? group, string? convId, List<string>? filter = null)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _db = _engine.Db;

        if (!string.IsNullOrWhiteSpace(convId))
        {
            if (group == true)
            {
                _groupId = convId;
                DataGroup? g = _db.GetGroup(convId!);
                _groupIsNotebook = g?.Notebook() == true;
                _notesEnabled = _groupIsNotebook;
            }
            else
            {
                _peerId = convId;
                _notesEnabled = false;
            }
        }
        else
        {
            _notesEnabled = true;
        }
        _filter = filter ?? new List<string>();

        Background = UiHelpers.Brush("BgBrush");
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 16;

        // Horní vyhledávací lišta.
        var searchBar = new Border
        {
            Background = UiHelpers.Brush("CardBrush"),
            BorderBrush = UiHelpers.Brush("DividerBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(12, 8, 8, 8)
        };
        var searchGrid = new Grid();
        searchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        searchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _queryBox.Style = (Style)Application.Current.FindResource("InputBox");
        _queryBox.FontSize = 16;
        _queryBox.Margin = new Thickness(0, 0, 8, 0);
        _queryBox.ToolTip = HintText();
        _queryBox.Tag = HintText();
        _queryBox.TextChanged += (_, _) => Schedule();
        _queryBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                RunSearch();
            }
        };
        Grid.SetColumn(_queryBox, 0);
        searchGrid.Children.Add(_queryBox);

        searchBar.Child = searchGrid;

        // Řada štítků.
        _tagRow = new Border
        {
            Background = UiHelpers.Brush("CardBrush"),
            BorderBrush = UiHelpers.Brush("DividerBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(12, 6, 10, 4)
        };
        _tagRow.Child = _tagPanel;
        BuildTags();

        // Výsledky.
        var resultsScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        _resultsPanel.Margin = new Thickness(16, 12, 16, 24);
        resultsScroll.Content = _resultsPanel;

        _emptyState = OtherUi.EmptyState("🔍", Lang.T("Nic nenalezeno"),
            Lang.T("Zkuste jiná slova nebo jiný štítek."));
        _emptyState.Visibility = Visibility.Collapsed;

        var resultsArea = new Grid();
        resultsArea.Children.Add(resultsScroll);
        resultsArea.Children.Add(_emptyState);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(searchBar, 0);
        Grid.SetRow(_tagRow, 1);
        Grid.SetRow(resultsArea, 2);
        root.Children.Add(searchBar);
        root.Children.Add(_tagRow);
        root.Children.Add(resultsArea);
        Content = root;

        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            RunSearch();
        };
        _timer.Tick += (_, _) => OnTick();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;

        RunSearch();
    }

    private string HintText()
    {
        if (_groupId != null)
            return _groupIsNotebook ? Lang.T("Hledat v tomto sešitě…") : Lang.T("Hledat v této skupině…");
        if (_peerId != null)
            return Lang.T("Hledat v tomto chatu…");
        return _notesEnabled ? Lang.T("Hledat ve zprávách a poznámkách…") : Lang.T("Hledat ve všech skupinách…");
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _started = true;
        if (!_subscribed)
        {
            Bus.Event += OnBus;
            _subscribed = true;
        }
        _timer.Start();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _started = false;
        _timer.Stop();
        _debounce.Stop();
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
            BuildTags();
            RunSearch();
        }
    }

    private void OnTick()
    {
        if (!_started) return;
        string rev;
        try { rev = Revision(); }
        catch { return; }
        if (rev != _lastRevision
            && Environment.TickCount64 - _lastSearchStartMs >= 5000)
        {
            _lastRevision = rev;
            BuildTags();
            RunSearch();
        }
    }

    private string Revision()
    {
        return _db.UiRevision() + "|" + _db.NotesRevision();
    }

    private void Schedule()
    {
        _debounce.Stop();
        _debounce.Start();
    }

    // ------------------------------------------------------------------ štítky

    private void BuildTags()
    {
        string scope = _groupId != null ? _groupIsNotebook ? Db.NotebookTagScope(_groupId) : Db.TagScope(true, _groupId)
            : _peerId != null ? Db.TagScope(false, _peerId) : Db.AllTagScope;
        TagPicker.FillFilterRow(_tagPanel, _db, scope, _filter, () =>
        {
            BuildTags();
            RunSearch();
        });
    }

    // ------------------------------------------------------------------ hledání

    private void RunSearch()
    {
        _debounce.Stop();
        string q = _queryBox.Text.Trim();
        var tags = new List<string>(_filter);
        int gen = ++_generation;
        _lastRevision = Revision();
        _lastSearchStartMs = Environment.TickCount64;

        string? groupId = _groupId;
        string? peerId = _peerId;
        bool notesEnabled = _notesEnabled;
        bool notebook = _groupIsNotebook;
        Db db = _db;

        _ = Task.Run(() =>
        {
            var messages = new List<SearchResult>();
            var notes = new List<DataNote>();
            try
            {
                Func<bool> stale = () => _generation != gen;
                if (stale()) return;
                if (groupId != null)
                {
                    messages = db.SearchConversationMessages(true, groupId, q, tags, 300, stale);
                }
                else if (peerId != null)
                {
                    messages = db.SearchConversationMessages(false, peerId, q, tags, 300, stale);
                }
                else
                {
                    messages = db.SearchAllGroupMessages(q, tags, 300, stale);
                }
                if (stale()) return;
                if (notesEnabled)
                    notes = db.GetNotes(notebook ? groupId : null, q, tags, false, 100);
            }
            catch
            {
                messages = new List<SearchResult>();
                notes = new List<DataNote>();
            }

            List<SearchHit> hits;
            try
            {
                hits = BuildHits(messages, notes);
            }
            catch
            {
                hits = new List<SearchHit>();
            }

            try
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (gen != _generation) return;
                    ApplyHits(hits);
                }));
            }
            catch
            {
                // Kontrola se mezitím uvolnila.
            }
        });
    }

    private List<SearchHit> BuildHits(List<SearchResult> messages, List<DataNote> notes)
    {
        var hits = new List<SearchHit>();
        Dictionary<string, string>? groupNames = null;

        if (notes.Count > 0)
        {
            groupNames = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (DataGroup g in _db.GetGroups())
                groupNames[g.Id] = g.Name;
        }

        foreach (SearchResult r in messages)
        {
            DataMessage m = r.Message;
            string title = r.GroupName
                ?? (_groupId != null ? ConvName() : (_peerId != null ? ConvName() : Lang.T("Skupina")));
            if (string.IsNullOrWhiteSpace(title))
                title = Lang.T("Skupina");
            string author = string.IsNullOrWhiteSpace(m.AuthorName)
                ? NetInfo.ShortId(m.AuthorId) : m.AuthorName!;
            string text = m.Text ?? "";
            if (string.IsNullOrWhiteSpace(text) && m.HasAttachment())
            {
                text = "📎 " + (string.IsNullOrWhiteSpace(m.AttachmentName)
                    ? "Soubor" : m.AttachmentName!);
            }
            text = text.Trim();
            if (text.Length > 260) text = text[..260] + "…";
            hits.Add(new SearchHit
            {
                Message = m,
                Title = title,
                Meta = author + " · " + UiHelpers.ListTime(m.Timestamp),
                Body = text,
                Tags = r.Tags is null ? new List<string>() : new List<string>(r.Tags),
                Time = m.Timestamp
            });
        }

        foreach (DataNote n in notes)
        {
            string nb = groupNames is not null && groupNames.TryGetValue(n.NotebookId, out string? name)
                ? name : Lang.T("Poznámka");
            string author = string.IsNullOrWhiteSpace(n.AuthorName) ? Lang.T("Vy") : n.AuthorName!;
            string body = NoteMarkup.Plain(n.Content).Trim();
            if (body.Length > 260) body = body[..260] + "…";
            List<string> tags;
            try { tags = _db.GetNoteTags(n.Id); }
            catch { tags = new List<string>(); }
            hits.Add(new SearchHit
            {
                Note = n,
                Title = string.IsNullOrWhiteSpace(n.Title) ? Lang.T("Bez názvu") : n.Title!,
                Meta = nb + " · " + author + " · " + UiHelpers.ListTime(n.Updated),
                Body = body,
                Tags = tags,
                Time = n.Updated
            });
        }

        hits.Sort((a, b) => b.Time.CompareTo(a.Time));
        return hits;
    }

    private string ConvName()
    {
        try
        {
            if (_groupId != null)
                return _db.GetGroup(_groupId)?.Name ?? "";
            if (_peerId != null)
                return _db.GetContact(_peerId)?.Name ?? "";
        }
        catch { }
        return "";
    }

    private void ApplyHits(List<SearchHit> hits)
    {
        _resultsPanel.Children.Clear();
        if (hits.Count == 0)
        {
            _emptyState.Visibility = Visibility.Visible;
            return;
        }
        _emptyState.Visibility = Visibility.Collapsed;
        foreach (SearchHit hit in hits)
            _resultsPanel.Children.Add(BuildResultCard(hit));
    }

    private Border BuildResultCard(SearchHit hit)
    {
        var stack = new StackPanel();

        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var title = new TextBlock
        {
            Text = hit.IsNote ? "✎ " + hit.Title : hit.Title,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiHelpers.Brush("GreenDarkBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap
        };
        Grid.SetColumn(title, 0);
        top.Children.Add(title);

        var meta = new TextBlock
        {
            Text = hit.Meta,
            FontSize = 11,
            Foreground = UiHelpers.Brush("Text2Brush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
            TextWrapping = TextWrapping.NoWrap
        };
        Grid.SetColumn(meta, 1);
        top.Children.Add(meta);
        stack.Children.Add(top);

        if (!string.IsNullOrEmpty(hit.Body))
        {
            stack.Children.Add(new TextBlock
            {
                Text = hit.Body,
                FontSize = 14,
                Foreground = UiHelpers.Brush("TextBrush"),
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxHeight = 72,
                Margin = new Thickness(0, 3, 0, 0)
            });
        }

        if (hit.Tags.Count > 0)
        {
            var chips = new WrapPanel { Margin = new Thickness(0, 5, 0, 0) };
            int shown = 0;
            foreach (string t in hit.Tags)
            {
                if (shown++ >= 4) break;
                chips.Children.Add(new Border
                {
                    Background = UiHelpers.Brush("GreenLightBrush"),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(8, 2, 8, 2),
                    Margin = new Thickness(0, 0, 4, 4),
                    Child = new TextBlock
                    {
                        Text = t,
                        FontSize = 11,
                        FontWeight = FontWeights.Bold,
                        Foreground = UiHelpers.Brush("GreenDarkBrush"),
                        TextWrapping = TextWrapping.NoWrap
                    }
                });
            }
            stack.Children.Add(chips);
        }

        var open = new TextBlock
        {
            Text = hit.IsNote ? Lang.T("› Otevřít poznámku") : Lang.T("› Zobrazit v chatu"),
            FontSize = 12,
            FontWeight = FontWeights.Bold,
            Foreground = UiHelpers.Brush("GreenDarkBrush"),
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 4, 2, 0),
            TextWrapping = TextWrapping.NoWrap
        };
        stack.Children.Add(open);

        return OtherUi.SelectableCard(stack, () => OpenHit(hit));
    }

    private void OpenHit(SearchHit hit)
    {
        if (hit.Message is not null)
        {
            DataMessage m = hit.Message;
            if (m.Group)
                OpenRequested?.Invoke(null, m.GroupId, null, m.Id);
            else
                OpenRequested?.Invoke(m.PeerId, null, null, m.Id);
        }
        else if (hit.Note is not null)
        {
            OpenRequested?.Invoke(null, null, hit.Note.Id, null);
        }
    }
}
