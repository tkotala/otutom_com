using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NotesOtuTom.App.Views;
using NotesOtuTom.Core.Engine;
using DataContact = NotesOtuTom.Core.Data.Contact;
using DataGroup = NotesOtuTom.Core.Data.Group;

namespace NotesOtuTom.App.Views.Other;

/// <summary>
/// Štítky jednoho chatu (obdoba TagsActivity.java). Bez zadaného chatu
/// zobrazí souhrn štítků ze všech zařízení a skupin.
/// </summary>
public sealed class TagsView : UserControl
{
    /// <summary>
    /// Uživatel chce vyhledat zprávy s daným štítkem.
    /// group == true znamená skupinu/sešit, false přímý chat, null globální hledání.
    /// </summary>
    public event Action<string, bool?, string?>? SearchRequested;

    private readonly Engine _engine;
    private readonly NotesOtuTom.Core.Data.Db _db;
    private readonly bool? _group;
    private readonly string? _convId;
    private readonly StackPanel _listPanel = new();
    private readonly Border _empty;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private string _lastSignature = "";
    private string _lastRevision = "";
    private bool _subscribed;
    private bool _started;

    public TagsView(Engine engine) : this(engine, null, null)
    {
    }

    public TagsView(Engine engine, bool? group, string? convId)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _db = _engine.Db;
        _group = convId is null ? null : group;
        _convId = convId;

        Background = UiHelpers.Brush("BgBrush");
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 16;

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        scroll.Content = _listPanel;

        _empty = OtherUi.EmptyState("🏷", "Zatím žádné štítky",
            "Klikněte pravým tlačítkem na zprávu v chatu a zvolte Upravit štítky.");
        _empty.Visibility = Visibility.Collapsed;

        var root = new Grid();
        root.Children.Add(scroll);
        root.Children.Add(_empty);
        Content = root;

        _timer.Tick += (_, _) => OnTick();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;

        Refresh(true);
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
        Refresh(true);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _started = false;
        _timer.Stop();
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
            Refresh(true);
    }

    private void OnTick()
    {
        if (!_started) return;
        string rev;
        try { rev = CurrentRevision(); }
        catch { return; }
        if (rev != _lastRevision)
            Refresh(true);
    }

    private string CurrentRevision()
    {
        if (_group.HasValue && _convId is not null)
            return _db.ConversationRevision(_group.Value, _convId);
        return _db.UiRevision() + "|" + _db.NotesRevision();
    }

    private void Refresh(bool force)
    {
        if (!_started && !force) return;
        List<(string Tag, int Count)> items;
        try
        {
            items = LoadCounts();
            _lastRevision = CurrentRevision();
        }
        catch (Exception ex)
        {
            Bus.Toast("Chyba: " + ex.Message);
            return;
        }

        var sig = new System.Text.StringBuilder();
        foreach ((string tag, int count) in items)
            sig.Append(tag).Append(':').Append(count).Append(';');
        string signature = sig.ToString();
        if (!force && signature == _lastSignature)
            return;
        _lastSignature = signature;
        Rebuild(items);
    }

    private List<(string Tag, int Count)> LoadCounts()
    {
        var totals = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (_group.HasValue && _convId is not null)
        {
            Dictionary<string, int> counts = _db.GetConversationTagCounts(_group.Value, _convId);
            foreach (KeyValuePair<string, int> item in counts)
                totals[item.Key] = item.Value;
        }
        else
        {
            foreach (DataContact c in _db.GetContacts())
            {
                Dictionary<string, int> counts = _db.GetConversationTagCounts(false, c.Id);
                AddCounts(totals, counts);
            }
            foreach (DataGroup g in _db.GetGroups(0))
            {
                Dictionary<string, int> counts = _db.GetConversationTagCounts(true, g.Id);
                AddCounts(totals, counts);
            }
        }

        var list = new List<(string Tag, int Count)>(totals.Count);
        foreach (KeyValuePair<string, int> item in totals)
            list.Add((item.Key, item.Value));
        return list;
    }

    private static void AddCounts(SortedDictionary<string, int> totals, Dictionary<string, int> counts)
    {
        foreach (KeyValuePair<string, int> item in counts)
        {
            if (totals.TryGetValue(item.Key, out int old))
                totals[item.Key] = old + item.Value;
            else
                totals[item.Key] = item.Value;
        }
    }

    private void Rebuild(List<(string Tag, int Count)> items)
    {
        _listPanel.Children.Clear();
        if (items.Count == 0)
        {
            _empty.Visibility = Visibility.Visible;
            return;
        }
        _empty.Visibility = Visibility.Collapsed;
        foreach ((string tag, int count) in items)
            _listPanel.Children.Add(BuildRow(tag, count));
    }

    private Border BuildRow(string tag, int count)
    {
        var icon = new TextBlock
        {
            Text = "🏷",
            FontSize = 18,
            Foreground = UiHelpers.Brush("GreenDarkBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0),
            TextWrapping = TextWrapping.NoWrap
        };

        var col = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        col.Children.Add(new TextBlock
        {
            Text = tag,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiHelpers.Brush("TextBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap
        });
        col.Children.Add(new TextBlock
        {
            Text = $"zpráv: {count}",
            FontSize = 12,
            Foreground = UiHelpers.Brush("Text2Brush"),
            TextWrapping = TextWrapping.NoWrap
        });

        var search = new Button
        {
            Content = "🔍",
            Style = (Style)Application.Current.FindResource("IconButton"),
            Foreground = UiHelpers.Brush("GreenDarkBrush"),
            FontSize = 16,
            ToolTip = "Hledat",
            VerticalAlignment = VerticalAlignment.Center
        };
        System.Windows.Automation.AutomationProperties.SetName(search, "Hledat");
        search.Click += (_, e) =>
        {
            e.Handled = true;
            RaiseSearch(tag);
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(icon, 0);
        Grid.SetColumn(col, 1);
        Grid.SetColumn(search, 2);
        grid.Children.Add(icon);
        grid.Children.Add(col);
        grid.Children.Add(search);

        var row = new Border
        {
            Background = UiHelpers.Brush("CardBrush"),
            BorderBrush = UiHelpers.Brush("DividerBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(16, 12, 6, 12),
            Cursor = Cursors.Hand,
            Child = grid
        };
        row.MouseLeftButtonUp += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left) return;
            RaiseSearch(tag);
            e.Handled = true;
        };
        return row;
    }

    private void RaiseSearch(string tag)
    {
        SearchRequested?.Invoke(tag, _group, _convId);
    }
}
