using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NotesOtuTom.Core;
using NotesOtuTom.Core.Data;
using NotesOtuTom.Core.Engine;
using DataGroup = NotesOtuTom.Core.Data.Group;
using DataMember = NotesOtuTom.Core.Data.Member;

namespace NotesOtuTom.App.Views.Chat;

/// <summary>
/// „Přístupy“ zařízení (obdoba Android AccessDialog.java): na jednom místě všechny
/// skupiny a sešity se zaškrtávátky. Zaškrtnout = pozvat, odškrtnout = odebrat.
/// </summary>
public static class AccessDialog
{
    public static void Show(Window? owner, Engine engine, string peerId)
    {
        Contact? ct = engine.Db.GetContact(peerId);
        if (ct == null) return;
        var win = new AccessDialogWindow(owner, engine, peerId, ct);
        win.ShowDialog();
    }
}

internal sealed class AccessDialogWindow : Window
{
    private sealed class Item
    {
        public DataGroup Group { get; }
        public bool Was { get; }
        public CheckBox Box { get; }

        public Item(DataGroup group, bool was, CheckBox box)
        {
            Group = group;
            Was = was;
            Box = box;
        }
    }

    private readonly Engine _engine;
    private readonly string _peerId;
    private readonly string _selfId;
    private readonly List<Item> _items = new();

    public AccessDialogWindow(Window? owner, Engine engine, string peerId, Contact contact)
    {
        _engine = engine;
        _peerId = peerId;
        _selfId = IdentityStore.Get(engine.Prefs).Id;

        Title = $"Přístupy – {contact.Name}";
        Width = 460;
        SizeToContent = SizeToContent.Height;
        MaxHeight = 720;
        MinWidth = 340;
        WindowStartupLocation = owner != null && owner.IsLoaded
            ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.CanResizeWithGrip;
        ShowInTaskbar = false;
        Background = UiHelpers.Brush("BgBrush");
        if (owner != null && owner.IsLoaded) Owner = owner;

        bool canEdit = contact.Accepted() && !contact.Removed();

        var root = new DockPanel { Margin = new Thickness(18, 12, 18, 14) };

        var bottom = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        if (canEdit)
        {
            var cancel = UiHelpers.Button("Zrušit", "TextButton", (_, _) => Close());
            cancel.IsCancel = true;
            var save = UiHelpers.Button("Uložit", "PrimaryButton", (_, _) => SaveChanges());
            save.IsDefault = true;
            save.Margin = new Thickness(8, 0, 0, 0);
            bottom.Children.Add(cancel);
            bottom.Children.Add(save);
        }
        else
        {
            var close = UiHelpers.Button("Zavřít", "TextButton", (_, _) => Close());
            close.IsCancel = true;
            bottom.Children.Add(close);
        }
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);

        var content = new StackPanel();
        for (int kind = 0; kind <= 1; kind++)
        {
            string heading = kind == 0 ? "Skupiny" : "Sešity poznámek";
            var rows = new List<(DataGroup Group, DataMember? Member, bool IsMember)>();
            foreach (DataGroup g in _engine.Db.GetGroups(kind))
            {
                DataMember? me = _engine.Db.GetMember(g.Id, _selfId);
                if (me == null || me.Status != Protocol.MemberJoined) continue;
                DataMember? m = _engine.Db.GetMember(g.Id, _peerId);
                bool member = m != null
                    && (m.Status == Protocol.MemberJoined || m.Status == Protocol.MemberInvited);
                rows.Add((g, m, member));
            }
            if (rows.Count == 0) continue;

            content.Children.Add(new TextBlock
            {
                Text = heading,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = UiHelpers.Brush("AccentDarkBrush"),
                Margin = new Thickness(0, kind == 0 ? 4 : 16, 0, 4)
            });
            foreach (var (g, m, member) in rows)
            {
                var col = new StackPanel();
                col.Children.Add(new Emoji.Wpf.TextBlock
                {
                    Text = g.Name,
                    FontSize = 16,
                    Foreground = UiHelpers.Brush("TextBrush"),
                    TextWrapping = TextWrapping.Wrap
                });
                if (m != null && m.Status == Protocol.MemberInvited)
                {
                    col.Children.Add(new TextBlock
                    {
                        Text = "pozváno – čeká na připojení",
                        FontSize = 13,
                        Foreground = UiHelpers.Brush("WarnBrush"),
                        TextWrapping = TextWrapping.Wrap
                    });
                }
                var box = new CheckBox
                {
                    Content = col,
                    IsChecked = member,
                    IsEnabled = canEdit,
                    IsHitTestVisible = canEdit,
                    MinHeight = 40,
                    Margin = new Thickness(0, 4, 0, 4),
                    VerticalContentAlignment = VerticalAlignment.Center
                };
                content.Children.Add(box);
                _items.Add(new Item(g, member, box));
            }
        }

        if (_items.Count == 0)
        {
            content.Children.Add(new TextBlock
            {
                Text = "Zatím žádné skupiny ani sešity.",
                FontSize = 16,
                Foreground = UiHelpers.Brush("Text2Brush"),
                Margin = new Thickness(0, 8, 0, 8)
            });
        }

        root.Children.Add(new ScrollViewer
        {
            Content = content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = 480
        });
        Content = root;
    }

    private void SaveChanges()
    {
        int changed = 0;
        foreach (Item it in _items)
        {
            bool now = it.Box.IsChecked == true;
            if (now == it.Was) continue;
            if (now) _engine.InviteToGroup(it.Group.Id, _peerId);
            else _engine.KickFromGroup(it.Group.Id, _peerId);
            changed++;
        }
        if (changed > 0)
            Bus.Toast($"Změněno přístupů: {changed}");
        Close();
    }
}
