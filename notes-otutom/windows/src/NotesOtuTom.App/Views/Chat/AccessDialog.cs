using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NotesOtuTom.Core;
using NotesOtuTom.Core.Data;
using NotesOtuTom.Core.Engine;
using DataGroup = NotesOtuTom.Core.Data.Group;

namespace NotesOtuTom.App.Views.Chat;

/// <summary>
/// „Přístupy“ zařízení (obdoba Android AccessDialog.java): na jednom místě sady, ve kterých je, a všechny skupiny, sešity,
/// doplňky a projekty. Zaškrtnout = pozvat, odškrtnout = odebrat. Co zařízení dostává ze sady, se mění jen se sadou.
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
        public required DataGroup Group { get; init; }
        public required bool Member { get; init; }
        public required bool Invited { get; init; }
        public required ShareItems.Row Row { get; init; }
        public required string Who { get; init; }
        public required bool Left { get; init; }
        public bool FromSet { get; set; }
    }

    private readonly Engine _engine;
    private readonly string _peerId;
    private readonly string _peerName;
    private readonly List<Item> _items = new();
    private readonly List<(Engine.SetInfo Set, ShareItems.Row Row)> _sets = new();
    private readonly bool _canEdit;

    public AccessDialogWindow(Window? owner, Engine engine, string peerId, Contact contact)
    {
        _engine = engine;
        _peerId = peerId;
        _peerName = contact.Name;

        Title = Lang.T("Přístupy – {0}", contact.Name);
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

        bool canEdit = _canEdit = contact.Accepted() && !contact.Removed();

        var root = new DockPanel { Margin = new Thickness(18, 12, 18, 14) };

        var bottom = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        if (canEdit)
        {
            var cancel = UiHelpers.Button(Lang.T("Zrušit"), "TextButton", (_, _) => Close());
            cancel.IsCancel = true;
            var save = UiHelpers.Button(Lang.T("Uložit"), "PrimaryButton", (_, _) => SaveChanges());
            save.IsDefault = true;
            save.Margin = new Thickness(8, 0, 0, 0);
            bottom.Children.Add(cancel);
            bottom.Children.Add(save);
        }
        else
        {
            var close = UiHelpers.Button(Lang.T("Zavřít"), "TextButton", (_, _) => Close());
            close.IsCancel = true;
            bottom.Children.Add(close);
        }
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);

        var content = new StackPanel();
        content.Children.Add(ShareItems.Head(Lang.T("Sady"), true));
        foreach (Engine.SetInfo set in engine.GetDeviceSets())
        {
            var row = new ShareItems.Row(set.Name, ShareItems.InSet(engine, set, peerId), RefreshItems);
            if (set.Id == DeviceSets.Mine && engine.Db.MyDevice(peerId) == 1 && !engine.Db.MarkedByPeer(peerId)) row.Sub(ShareItems.WaitText, "WarnBrush");
            row.Box.IsEnabled = canEdit;
            content.Children.Add(row.Line);
            _sets.Add((set, row));
        }
        // Co se se zařízením už sdílí, se podruhé nenabízí.
        foreach ((string head, List<DataGroup> groups) in ShareItems.Sections(engine, id => engine.PluginSharedWith(id, peerId),
            id => engine.Db.GetMember(id, peerId)?.Status is Protocol.MemberInvited or Protocol.MemberJoined || _sets.Any(s => s.Set.Shares.Contains(id))))
        {
            content.Children.Add(ShareItems.Head(head, false));
            bool left = head == ShareItems.Uninstalled;
            foreach (DataGroup g in groups)
            {
                int? status = engine.Db.GetMember(g.Id, peerId)?.Status;
                bool invited = status == Protocol.MemberInvited, member = invited || status == Protocol.MemberJoined;
                var row = new ShareItems.Row(g.Name, member);
                if (invited && canEdit)
                    row.AddRight(NotesOtuTom.App.MainWindow.HeaderIcon("\uE724", Lang.T("Odeslat pozvánku znovu"), () => _engine.ResendInvite(g.Id, _peerId)));
                content.Children.Add(row.Line);
                _items.Add(new Item { Group = g, Member = member, Invited = invited, Row = row, Left = left, Who = left ? ShareItems.UninstalledSub : ShareItems.Who(engine, g, groups) });
            }
        }
        RefreshItems();

        root.Children.Add(new ScrollViewer
        {
            Content = content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = 480
        });
        Content = root;
    }

    /// <summary>Položky ze zaškrtnutých sad jsou zaškrtnuté a zamčené; po odškrtnutí sady jde přístup nechat ručně.</summary>
    private void RefreshItems()
    {
        foreach (Item it in _items)
        {
            var sets = _sets.Where(s => s.Set.Shares.Contains(it.Group.Id))
                .Select(s => (s.Set.Name, s.Row.Checked, Was: ShareItems.InSet(_engine, s.Set, _peerId))).ToList();
            var from = sets.Where(s => s.Checked).ToList();
            bool before = it.FromSet;
            // Ručně odebrané zařízení v sadě zůstává bez přístupu, dokud se sada nezmění.
            it.FromSet = from.Count > 0 && (it.Member || from.Any(s => !s.Was));
            if (it.FromSet) it.Row.Box.IsChecked = true;
            else if (before) it.Row.Box.IsChecked = it.Member && !sets.Any(s => s.Was);
            it.Row.Box.IsEnabled = _canEdit && !it.FromSet && (it.Member || !it.Left);
            string state = !it.Member ? "" : it.Invited ? Lang.T("pozváno – čeká na připojení") : Lang.T("přijato");
            if (it.FromSet) state += (state.Length == 0 ? "" : " · ") + "ze sady " + string.Join(", ", from.Select(s => s.Name));
            if (it.Who.Length > 0) state += (state.Length == 0 ? "" : " · ") + it.Who;
            it.Row.Sub(state, it.Invited ? "WarnBrush" : "AccentDarkBrush");
        }
    }

    private void SaveChanges()
    {
        List<string> stopped = _items.Where(i => i.Left && i.Member && !i.Row.Checked).Select(i => i.Group.Name).ToList();
        if (stopped.Count > 0 && !Dialogs.Confirm(this, Lang.T("Ukončit sdílení?"), Lang.T("{0} už nebude mít přístup k datům: {1}.\n\nV tomto zařízení data zůstanou, v druhém mohou zmizet.", _peerName, string.Join(", ", stopped)), Lang.T("Ukončit sdílení"))) return;
        if (!ShareItems.ConfirmPlugins(this, _items.Where(i => i.Row.Checked && !i.Member && ShareItems.IsPlugin(_engine, i.Group))
                .Select(i => i.Group.Name).ToList(), _peerName)) return;
        int changed = 0;
        foreach ((Engine.SetInfo set, ShareItems.Row row) in _sets)
        {
            if (row.Checked == ShareItems.InSet(_engine, set, _peerId)) continue;
            HashSet<string> devices = set.Id == DeviceSets.Mine ? ShareItems.Marked(_engine) : set.Devices.Keys.ToHashSet();
            if (row.Checked) devices.Add(_peerId);
            else devices.Remove(_peerId);
            // Odebrání řeší zaškrtávátka položek níže.
            _engine.SaveDeviceSet(set.Id, null, devices, null, false);
            changed++;
        }
        foreach (Item it in _items.Where(i => !i.FromSet && i.Row.Checked != i.Member))
        {
            if (it.Row.Checked)
            {
                ShareItems.EnsureShared(_engine, it.Group);
                _engine.InviteToGroup(it.Group.Id, _peerId);
            }
            else _engine.KickFromGroup(it.Group.Id, _peerId);
            changed++;
        }
        if (changed > 0)
            Bus.Toast(Lang.T("Změněno přístupů: {0}", changed));
        Close();
    }
}
