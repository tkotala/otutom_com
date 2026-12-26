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
/// skupiny, sešity a doplňky se zaškrtávátky. Zaškrtnout = pozvat, odškrtnout = odebrat.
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
    private readonly string _peerName;
    private readonly string _selfId;
    private readonly List<Item> _items = new();
    private readonly HashSet<string> _taskSpaces;

    public AccessDialogWindow(Window? owner, Engine engine, string peerId, Contact contact)
    {
        _engine = engine;
        _peerId = peerId;
        _peerName = contact.Name;
        _selfId = IdentityStore.Get(engine.Prefs).Id;
        _taskSpaces = new HashSet<string>(engine.Db.GetPluginSpaces(NotesOtuTom.Core.Tasks.TaskItem.Plugin));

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
        for (int kind = 0; kind <= 3; kind++)
        {
            string heading = kind == 0 ? "Skupiny" : kind == 1 ? "Sešity poznámek" : kind == 2 ? "Doplňky" : "Úkoly";
            var rows = new List<(DataGroup Group, DataMember? Member, bool IsMember)>();
            foreach (DataGroup g in _engine.Db.GetGroups(Math.Min(kind, 2)))
            {
                if (kind >= 2 && (_taskSpaces.Contains(g.Id) != (kind == 3) || _engine.Db.PluginSpaceMerged(g.Id))) continue;
                DataMember? me = _engine.Db.GetMember(g.Id, _selfId);
                if (me == null || me.Status != Protocol.MemberJoined) continue;
                DataMember? m = _engine.Db.GetMember(g.Id, _peerId);
                bool member = m != null
                    && (m.Status == Protocol.MemberJoined || m.Status == Protocol.MemberInvited);
                rows.Add((g, m, member));
            }
            if (kind == 2)
            {
                // Doplněk, který se zatím s nikým nesdílí: skupina vznikne až zaškrtnutím.
                foreach (NotesOtuTom.Core.Plugins.InstalledPlugin p in _engine.Plugins.List())
                {
                    string space = _engine.Db.PluginSpace(p.SpaceId);
                    if (p.Package.Permissions.Contains("data") && _engine.Db.GetGroup(space) == null)
                        rows.Add((new DataGroup(space, p.Package.Name, null, _selfId, "", 0, null, 0, 0, 0, 0, 2), null, false));
                }
            }
            if (kind == 3)
            {
                foreach (NotesOtuTom.Core.Tasks.TaskProject p in new NotesOtuTom.Core.Tasks.TaskStore(_engine).Projects())
                {
                    if (_engine.Db.GetGroup(p.Space) == null)
                        rows.Add((new DataGroup(p.Space, p.Name, null, _selfId, "", 0, null, 0, 0, 0, 0, 2), null, false));
                }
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
                bool invited = m != null && m.Status == Protocol.MemberInvited;
                if (member)
                {
                    col.Children.Add(new TextBlock
                    {
                        Text = invited ? "pozváno – čeká na připojení" : "přijato",
                        FontSize = 13,
                        Foreground = UiHelpers.Brush(invited ? "WarnBrush" : "AccentDarkBrush"),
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
                var line = new DockPanel();
                if (invited && canEdit)
                {
                    Button resend = NotesOtuTom.App.MainWindow.HeaderIcon("\uE724", "Odeslat pozvánku znovu",
                        () => _engine.ResendInvite(g.Id, _peerId));
                    DockPanel.SetDock(resend, Dock.Right);
                    line.Children.Add(resend);
                }
                line.Children.Add(box);
                content.Children.Add(line);
                _items.Add(new Item(g, member, box));
            }
        }

        if (_items.Count == 0)
        {
            content.Children.Add(new TextBlock
            {
                Text = "Zatím žádné skupiny, sešity ani doplňky.",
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
        string plugins = string.Join(", ", _items.Where(i => i.Group.PluginSpace() && !_taskSpaces.Contains(i.Group.Id) && !i.Was && i.Box.IsChecked == true)
            .Select(i => i.Group.Name));
        if (plugins.Length > 0 && !Plugins.PluginSharing.ConfirmShare(this, plugins, _peerName)) return;
        int changed = 0;
        foreach (Item it in _items)
        {
            bool now = it.Box.IsChecked == true;
            if (now == it.Was) continue;
            if (now)
            {
                if (it.Group.PluginSpace() && _engine.Db.GetGroup(it.Group.Id) == null)
                    _engine.SharePluginSpace(it.Group.Id, it.Group.Name, null);
                _engine.InviteToGroup(it.Group.Id, _peerId);
            }
            else _engine.KickFromGroup(it.Group.Id, _peerId);
            changed++;
        }
        if (changed > 0)
            Bus.Toast($"Změněno přístupů: {changed}");
        Close();
    }
}
