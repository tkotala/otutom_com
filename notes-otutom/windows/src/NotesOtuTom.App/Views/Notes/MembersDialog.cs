using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NotesOtuTom.App.Views;
using NotesOtuTom.Core;
using NotesOtuTom.Core.Data;
using DataGroup = NotesOtuTom.Core.Data.Group;
using DataMember = NotesOtuTom.Core.Data.Member;
using NotesOtuTom.Core.Engine;
using NotesOtuTom.Core.Net;

namespace NotesOtuTom.App.Views.Notes;

/// <summary>Členové sešitu, skupiny, doplňku nebo projektu: sady, zařízení s košem a přidání dalšího (MembersDialog.java).</summary>
internal sealed class MembersDialogWindow : Window
{
    private readonly Engine _engine;
    private readonly string _groupId;
    private readonly string _selfId;

    private MembersDialogWindow(Window? owner, Engine engine, string groupId)
    {
        _engine = engine;
        _groupId = groupId;
        _selfId = IdentityStore.Get(engine.Prefs).Id;

        DataGroup? g = engine.Db.GetGroup(groupId);
        Title = TitleOf(g);
        Width = 460;
        SizeToContent = SizeToContent.Height;
        MaxHeight = 680;
        MinWidth = 340;
        WindowStartupLocation = owner != null && owner.IsLoaded
            ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.CanResizeWithGrip;
        ShowInTaskbar = false;
        Background = NoteUi.Card;
        FontFamily = new FontFamily("Segoe UI");
        if (owner != null && owner.IsLoaded) Owner = owner;
        Rebuild();
    }

    public static void Show(Window? owner, Engine engine, string groupId)
    {
        DataGroup? g = engine.Db.GetGroup(groupId);
        if (g == null) return;
        var win = new MembersDialogWindow(owner, engine, groupId);
        win.ShowDialog();
    }

    private static string TitleOf(DataGroup? g) => g == null ? Lang.T("Členové")
        : g.PluginSpace() ? Lang.T("Sdíleno se zařízeními") : g.Notebook() ? Lang.T("Členové sešitu") : Lang.T("Členové");

    private void Rebuild()
    {
        DataGroup? g = _engine.Db.GetGroup(_groupId);
        if (g == null)
        {
            Close();
            return;
        }
        Title = TitleOf(g);

        var root = new DockPanel { Margin = new Thickness(18, 12, 18, 14) };

        var bottom = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        var close = UiHelpers.Button(Lang.T("Zavřít"), "TextButton", (_, _) => Close());
        close.IsCancel = true;
        bottom.Children.Add(close);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);

        var content = new StackPanel();
        content.Children.Add(Chat.ShareItems.Head(Lang.T("Sady"), true));
        foreach (Engine.SetInfo set in _engine.GetDeviceSets())
        {
            bool on = set.Shares.Contains(_groupId);
            var row = new Chat.ShareItems.Row(set.Name, on, () =>
            {
                Chat.ShareItems.Toggle(this, _engine, set, g, !on);
                Rebuild();
            });
            row.Sub(string.Join(", ", set.Devices.Where(d => d.Key != _selfId).Select(d => d.Value)), "Text2Brush");
            content.Children.Add(row.Line);
        }
        content.Children.Add(Chat.ShareItems.Head(Lang.T("Zařízení"), false));
        List<DataMember> members = _engine.Db.GetActiveMembers(_groupId);
        foreach (DataMember m in members)
            content.Children.Add(BuildMemberRow(m, g));

        List<Contact> candidates = Candidates(members);
        if (candidates.Count > 0)
        {
            string addLabel = g.PluginSpace() ? Lang.T("Přidat zařízení") : Lang.T("Přidat člena");
            var add = UiHelpers.Button(addLabel, "TextButton", (_, _) =>
            {
                string[] names = new string[candidates.Count];
                for (int i = 0; i < candidates.Count; i++)
                    names[i] = string.IsNullOrWhiteSpace(candidates[i].Name)
                        ? NetInfo.ShortId(candidates[i].Id) : candidates[i].Name;
                int idx = NoteDialogs.Choose(this, addLabel, names);
                if (idx >= 0 && idx < candidates.Count
                    && (!g.PluginSpace() || _engine.Db.GetPluginIds(_groupId).Contains(NotesOtuTom.Core.Tasks.TaskItem.Plugin) || Plugins.PluginSharing.ConfirmShare(this, Chat.ShareItems.Title(_engine, g), names[idx])))
                {
                    _engine.InviteToGroup(_groupId, candidates[idx].Id);
                    Rebuild();
                }
            });
            add.HorizontalAlignment = HorizontalAlignment.Stretch;
            add.Margin = new Thickness(0, 10, 0, 0);
            content.Children.Add(add);
        }

        root.Children.Add(new ScrollViewer
        {
            Content = content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = 460
        });
        Content = root;
    }

    /// <summary>Sady, ze kterých to zařízení dostává.</summary>
    private string SetsWith(string peerId) => string.Join(", ", _engine.GetDeviceSets()
        .Where(s => s.Shares.Contains(_groupId) && s.Devices.ContainsKey(peerId) && !s.Waiting.Contains(peerId)).Select(s => s.Name));

    private FrameworkElement BuildMemberRow(DataMember m, DataGroup g)
    {
        string name = string.IsNullOrWhiteSpace(m.Name) ? NetInfo.ShortId(m.PeerId) : m.Name;
        bool self = m.PeerId == _selfId;

        var row = new DockPanel
        {
            Margin = new Thickness(0, 5, 0, 5),
            LastChildFill = true
        };

        var avatar = new Border
        {
            Width = 38,
            Height = 38,
            CornerRadius = new CornerRadius(19),
            Background = AvatarBrush(name),
            VerticalAlignment = VerticalAlignment.Center
        };
        avatar.Child = new TextBlock
        {
            Text = Initial(name),
            Foreground = Brushes.White,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(avatar, Dock.Left);
        row.Children.Add(avatar);

        if (!self)
        {
            string targetId = m.PeerId;
            string targetName = name;
            string from = SetsWith(targetId);
            var trash = UiHelpers.Button("🗑", "IconButton", (_, _) =>
            {
                if (!NoteDialogs.Confirm(this, Lang.T("Odebrat člena"),
                        from.Length == 0 ? Lang.T("Odebrat {0}? Ztratí přístup na všech zařízeních, znovu ho lze přidat.", targetName)
                            : Lang.T("{0} to má ze sady {1}. Vypne se to jen tomuto zařízení, v sadě zůstane.", targetName, from),
                        Lang.T("Odebrat člena")))
                    return;
                _engine.KickFromGroup(_groupId, targetId);
                Rebuild();
            });
            UiHelpers.A11y(trash, Lang.T("Odebrat člena"));
            trash.Width = 38;
            trash.Height = 38;
            trash.FontSize = 17;
            trash.Foreground = UiHelpers.Brush("DangerBrush");
            trash.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(trash, Dock.Right);
            row.Children.Add(trash);
        }

        var col = new StackPanel
        {
            Margin = new Thickness(10, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        var nameBlock = NoteUi.Label(self ? Lang.T("{0} (Vy)", name) : name, 16, true);
        nameBlock.TextTrimming = TextTrimming.CharacterEllipsis;
        col.Children.Add(nameBlock);
        if (!self)
        {
            bool invited = m.Status == Protocol.MemberInvited;
            bool online = _engine.IsOnline(m.PeerId);
            string status = invited ? Lang.T("pozváno – čeká na připojení")
                : online ? "online" : "offline";
            Brush color = invited ? NoteUi.Warn : online ? NoteUi.GreenDark : NoteUi.Text2;
            string from = SetsWith(m.PeerId);
            col.Children.Add(NoteUi.Label(status + " · " + (from.Length == 0 ? Lang.T("přímo") : Lang.T("ze sady {0}", from)), 13, false, color));
        }
        row.Children.Add(col);
        return row;
    }

    private List<Contact> Candidates(List<DataMember> members)
    {
        var result = new List<Contact>();
        foreach (Contact c in _engine.Db.GetContacts())
        {
            bool present = false;
            foreach (DataMember m in members)
            {
                if (m.PeerId == c.Id)
                {
                    present = true;
                    break;
                }
            }
            if (!present) result.Add(c);
        }
        return result;
    }

    private static string Initial(string name)
    {
        string t = name.Trim();
        return t.Length == 0 ? "?" : t.Substring(0, 1).ToUpperInvariant();
    }

    private static Brush AvatarBrush(string name)
    {
        int hash = 0;
        foreach (char c in name) hash = (hash * 31 + c) & 0x7FFFFFFF;
        byte r = (byte)(60 + (hash & 0x7F));
        byte g = (byte)(80 + ((hash >> 8) & 0x7F));
        byte b = (byte)(100 + ((hash >> 16) & 0x7F));
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
