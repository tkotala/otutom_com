using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NotesOtuTom.App.Views;
using NotesOtuTom.Core;
using NotesOtuTom.Core.Data;
using NotesOtuTom.Core.Engine;
using NotesOtuTom.Core.Net;
using DataContact = NotesOtuTom.Core.Data.Contact;
using DataGroup = NotesOtuTom.Core.Data.Group;
using DataMessage = NotesOtuTom.Core.Data.Message;

namespace NotesOtuTom.App.Views.Other;

/// <summary>
/// Fronta čekajících odchozích zpráv a příloh (obdoba QueueActivity.java).
/// Zobrazuje i čekající žádosti o přidání zařízení, které lze zrušit.
/// </summary>
public sealed class QueueView : UserControl
{
    private readonly Engine _engine;
    private readonly Db _db;
    private readonly StackPanel _list = new();
    private readonly Border _empty;
    private readonly TextBlock _summary = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private string _lastSignature = "";
    private bool _subscribed;
    private bool _started;

    /// <summary>Klik na řádek otevře konverzaci (jako Android setOnItemClickListener): id, skupina.</summary>
    public Action<string, bool>? OpenConversation { get; set; }

    public QueueView(Engine engine)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _db = _engine.Db;

        Background = UiHelpers.Brush("BgBrush");
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 16;

        _summary.FontSize = 13;
        _summary.Foreground = UiHelpers.Brush("Text2Brush");
        _summary.Margin = new Thickness(4, 0, 4, 8);

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        _list.Margin = new Thickness(18, 14, 18, 24);
        scroll.Content = _list;

        _empty = OtherUi.EmptyState("⇄", Lang.T("Fronta je prázdná"),
            Lang.T("Všechny zprávy jsou odeslané nebo doručené."));
        _empty.Visibility = Visibility.Collapsed;

        var root = new Grid();
        root.Children.Add(scroll);
        root.Children.Add(_empty);
        Content = root;

        _timer.Tick += (_, _) => Refresh(false);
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
            Refresh(false);
        else if (kind == Bus.CONNECTION || kind == Bus.TRANSFER)
            Refresh(false);
    }

    private void Refresh(bool force)
    {
        if (!_started && !force) return;
        List<DataMessage> messages;
        List<DataContact> pending;
        try
        {
            messages = _db.GetOutgoingQueueAll(300);
            // Čekající žádosti o přidání jsou jako v Androidu jen v seznamu Zařízení (dřív tu byly podruhé).
            pending = new List<DataContact>();
            // Odeslané zprávy, jejichž příloha si příjemce právě stahuje, patří do fronty taky.
            var known = new HashSet<string>(messages.Select(m => m.Id));
            var sending = new List<DataMessage>();
            foreach (Engine.TransferProgress p in _engine.OutgoingTransfers())
            {
                if (!known.Add(p.MessageId)) continue;
                DataMessage? sm = _db.GetMessage(p.MessageId);
                if (sm != null) sending.Add(sm);
            }
            messages.InsertRange(0, sending);
        }
        catch (Exception ex)
        {
            Bus.Toast(Lang.T("Chyba: {0}", ex.Message));
            return;
        }

        string signature = _db.QueueRevision() + "|";
        foreach (DataContact c in pending)
            signature += c.Id + ":" + c.Name + ";";
        foreach (DataMessage m in messages)
            signature += m.Id + ":" + m.State + ":" + m.Timestamp + ";";
        foreach (Engine.TransferProgress p in _engine.OutgoingTransfers())
            signature += p.MessageId + ":" + p.PeerId + ":" + p.Done + ";";

        if (!force && signature == _lastSignature)
            return;
        _lastSignature = signature;
        Rebuild(messages, pending);
    }

    private void Rebuild(List<DataMessage> messages, List<DataContact> pending)
    {
        _list.Children.Clear();

        bool empty = messages.Count == 0 && pending.Count == 0;
        _empty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;

        if (!empty)
            _list.Children.Add(_summary);

        int waiting = 0;
        foreach (DataMessage m in messages)
        {
            if (m.State == Protocol.StateQueued || m.State == Protocol.StateFailed)
                waiting++;
        }
        _summary.Text = waiting > 0 ? Lang.T("Ve frontě: {0}", waiting) : Lang.T("Fronta je prázdná");

        if (pending.Count > 0)
        {
            _list.Children.Add(new TextBlock
            {
                Text = Lang.T("Čekající žádosti o přidání ({0})", pending.Count),
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = UiHelpers.Brush("GreenDarkBrush"),
                Margin = new Thickness(2, 0, 0, 8)
            });
            foreach (DataContact c in pending)
                _list.Children.Add(BuildPendingCard(c));
        }

        if (messages.Count > 0)
        {
            if (pending.Count > 0)
            {
                _list.Children.Add(new TextBlock
                {
                    Text = Lang.T("Zprávy a přílohy"),
                    FontSize = 15,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = UiHelpers.Brush("Text2Brush"),
                    Margin = new Thickness(2, 8, 0, 8)
                });
            }
            foreach (DataMessage m in messages)
            {
                if (m.State == Protocol.StateQueued || m.State == Protocol.StateFailed
                    || Transferring(m))
                    _list.Children.Add(BuildMessageCard(m));
            }
        }
    }

    private Border BuildMessageCard(DataMessage m)
    {
        var col = new StackPanel();

        var head = new StackPanel { Orientation = Orientation.Horizontal };
        string state;
        Brush stateBrush;
        if (Transferring(m))
        {
            state = Lang.T("Odesílá se soubor");
            stateBrush = UiHelpers.Brush("SentBrush");
        }
        else if (m.State == Protocol.StateFailed)
        {
            state = Lang.T("Odeslání se nezdařilo");
            stateBrush = UiHelpers.Brush("DangerBrush");
        }
        else if (m.State == Protocol.StateQueued)
        {
            state = Lang.T("Čeká na spojení");
            stateBrush = UiHelpers.Brush("WarnBrush");
        }
        else
        {
            state = Lang.T("Odesláno");
            stateBrush = UiHelpers.Brush("GreenDarkBrush");
        }
        head.Children.Add(new TextBlock
        {
            Text = state,
            FontSize = 12,
            FontWeight = FontWeights.Bold,
            Foreground = stateBrush,
            TextWrapping = TextWrapping.NoWrap
        });
        head.Children.Add(new TextBlock
        {
            Text = " · " + UiHelpers.DateTimeText(m.Timestamp),
            FontSize = 11,
            Foreground = UiHelpers.Brush("Text2Brush"),
            TextWrapping = TextWrapping.NoWrap
        });
        col.Children.Add(head);

        string convName = ConversationName(m);
        if (!string.IsNullOrWhiteSpace(convName))
        {
            col.Children.Add(new TextBlock
            {
                Text = Lang.T("Komu: {0}", convName),
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = UiHelpers.Brush("Text2Brush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
                Margin = new Thickness(0, 2, 0, 0)
            });
        }

        string? hint = _engine.QueueHint(m);
        if (!string.IsNullOrEmpty(hint))
        {
            col.Children.Add(new TextBlock
            {
                Text = hint,
                FontSize = 14,
                Foreground = UiHelpers.Brush("TextBrush"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 3, 0, 0)
            });
        }

        string preview = Db.Preview(m);
        if (string.IsNullOrWhiteSpace(preview))
            preview = Lang.T("Soubor");
        col.Children.Add(new TextBlock
        {
            Text = preview,
            FontSize = 14,
            Foreground = UiHelpers.Brush("TextBrush"),
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxHeight = 64,
            Margin = new Thickness(0, 3, 0, 0)
        });

        if (!string.IsNullOrWhiteSpace(m.AttachmentName))
        {
            col.Children.Add(new TextBlock
            {
                Text = "📎 " + m.AttachmentName,
                FontSize = 11,
                Foreground = UiHelpers.Brush("Text2Brush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
                Margin = new Thickness(0, 2, 0, 0)
            });
        }

        foreach (Engine.TransferProgress p in _engine.OutgoingTransfers())
        {
            if (p.MessageId != m.Id) continue;
            string label = $"{p.Percent()} % · {AttachmentStore.HumanSize(p.Done)} z {AttachmentStore.HumanSize(p.Total)}";
            if (m.Group) label = PeerName(p.PeerId) + " · " + label;
            col.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 13,
                Foreground = UiHelpers.Brush("TextBrush"),
                Margin = new Thickness(0, 6, 0, 0)
            });
            col.Children.Add(new ProgressBar
            {
                Minimum = 0,
                Maximum = 1000,
                Value = Math.Max(0, Math.Min(1000, 1000L * p.Done / Math.Max(1L, p.Total))),
                Height = 10,
                Foreground = UiHelpers.Brush("AccentBrush"),
                Background = UiHelpers.Brush("DividerBrush"),
                BorderThickness = new Thickness(0),
                Margin = new Thickness(0, 2, 8, 0)
            });
        }

        var retry = new Button
        {
            Content = "↻",
            Style = (Style)Application.Current.FindResource("IconButton"),
            Foreground = UiHelpers.Brush("GreenDarkBrush"),
            ToolTip = Lang.T("Znovu odeslat"),
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 20,
            Margin = new Thickness(4, 0, 0, 0)
        };
        System.Windows.Automation.AutomationProperties.SetName(retry, Lang.T("Znovu odeslat"));
        retry.Click += (_, _) =>
        {
            try
            {
                _engine.RetryMessage(m.Id);
                Bus.Toast(Lang.T("Zpráva byla znovu zařazena do fronty."));
            }
            catch (Exception ex)
            {
                Bus.Toast(Lang.T("Chyba: {0}", ex.Message));
            }
            Refresh(true);
        };

        var delete = new Button
        {
            Content = "🗑",
            Style = (Style)Application.Current.FindResource("IconButton"),
            Foreground = UiHelpers.Brush("Text2Brush"),
            ToolTip = Lang.T("Smazat zprávu"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 0)
        };
        System.Windows.Automation.AutomationProperties.SetName(delete, Lang.T("Smazat zprávu"));
        delete.Click += (_, _) =>
        {
            if (!Dialogs.Confirm(Window.GetWindow(this), Lang.T("Smazat zprávu"),
                    Lang.T("Smazat tuto zprávu z fronty i z tohoto zařízení?"), Lang.T("Smazat")))
                return;
            try
            {
                _engine.DeleteMessageEverywhere(m);
            }
            catch (Exception ex)
            {
                Bus.Toast(Lang.T("Chyba: {0}", ex.Message));
            }
            Refresh(true);
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(col, 0);
        Grid.SetColumn(retry, 1);
        Grid.SetColumn(delete, 2);
        grid.Children.Add(col);
        grid.Children.Add(retry);
        grid.Children.Add(delete);

        var card = OtherUi.Card(grid, margin: new Thickness(0, 0, 0, 8),
            padding: new Thickness(14, 10, 4, 10));
        card.Cursor = Cursors.Hand;
        card.MouseLeftButtonUp += (_, e) =>
        {
            if (e.Handled) return;
            if (m.Group && m.GroupId != null) OpenConversation?.Invoke(m.GroupId, true);
            else if (m.PeerId != null) OpenConversation?.Invoke(m.PeerId, false);
        };
        return card;
    }

    private Border BuildPendingCard(DataContact c)
    {
        var avatar = UiHelpers.Avatar(c.Name, 40);
        var col = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        col.Children.Add(new Emoji.Wpf.TextBlock
        {
            Text = c.Name,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiHelpers.Brush("TextBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap
        });
        col.Children.Add(new TextBlock
        {
            Text = Lang.T("Čeká se na potvrzení protějškem."),
            FontSize = 12,
            Foreground = UiHelpers.Brush("Text2Brush"),
            TextWrapping = TextWrapping.Wrap
        });

        var cancel = new Button
        {
            Content = Lang.T("Zrušit"),
            Style = (Style)Application.Current.FindResource("DangerTextButton"),
            FontSize = 14,
            Padding = new Thickness(10, 6, 10, 6),
            VerticalAlignment = VerticalAlignment.Center
        };
        cancel.Click += (_, _) =>
        {
            if (!Dialogs.Confirm(Window.GetWindow(this), Lang.T("Zrušit"),
                    Lang.T("Zrušit čekající zařízení „{0}“?", c.Name), Lang.T("Zrušit")))
                return;
            try
            {
                _engine.DeleteContact(c.Id);
            }
            catch (Exception ex)
            {
                Bus.Toast(Lang.T("Chyba: {0}", ex.Message));
            }
            Refresh(true);
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(avatar, 0);
        Grid.SetColumn(col, 1);
        Grid.SetColumn(cancel, 2);
        col.Margin = new Thickness(10, 0, 8, 0);
        grid.Children.Add(avatar);
        grid.Children.Add(col);
        grid.Children.Add(cancel);

        return OtherUi.Card(grid, margin: new Thickness(0, 0, 0, 8),
            padding: new Thickness(12, 10, 8, 10));
    }

    private bool Transferring(DataMessage m) =>
        _engine.OutgoingTransfers().Any(p => p.MessageId == m.Id);

    private string PeerName(string? peerId)
    {
        if (peerId is null) return "";
        DataContact? c = _db.GetContact(peerId);
        return c?.Name ?? NetInfo.ShortId(peerId);
    }

    private string ConversationName(DataMessage m)
    {
        if (m.Group)
        {
            DataGroup? g = m.GroupId is null ? null : _db.GetGroup(m.GroupId);
            if (m.GroupId is null) return "";
            int others = Math.Max(0, _db.GetMembers(m.GroupId).Count(x => x.Status == Protocol.MemberJoined) - 1);
            return Lang.T("{0} ({1} členů)", g?.Name ?? Lang.T("Skupiny"), others);
        }
        DataContact? c = m.PeerId is null ? null : _db.GetContact(m.PeerId);
        return c?.Name ?? "";
    }
}
