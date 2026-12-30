using System.Windows;
using System.Windows.Controls;
using NotesOtuTom.Core;
using NotesOtuTom.Core.Data;
using NotesOtuTom.Core.Engine;
using NotesOtuTom.Core.Net;
using DataGroup = NotesOtuTom.Core.Data.Group;

namespace NotesOtuTom.App.Views.Chat;

/// <summary>Detail zařízení (ui/DeviceActivity.java): ve kterých je sadách, co má z které sady a co přímo. Položku ze sady jde vypnout jen tady.</summary>
public static class AccessDialog
{
    public static void Show(Window? owner, Engine engine, string peerId)
    {
        if (engine.Db.GetContact(peerId) != null) new AccessWindow(owner, engine, peerId).ShowDialog();
    }
}

internal sealed class AccessWindow : SaveWindow
{
    private sealed record Info(DataGroup Group, string Head, string Who, bool Invited);

    private readonly string _peerId;
    private Contact _contact = null!;
    private bool _canEdit;
    private DeviceAccess _access = null!;
    private Dictionary<string, Engine.SetInfo> _sets = new();
    private readonly Dictionary<string, Info> _info = new();

    public AccessWindow(Window? owner, Engine engine, string peerId) : base(owner, engine)
    {
        _peerId = peerId;
        Reload();
    }

    protected override bool Dirty => _canEdit && _access.Dirty;

    protected override bool Load()
    {
        if (Engine.Db.GetContact(_peerId) is not { } contact) return false;
        _contact = contact;
        _canEdit = contact.Accepted() && !contact.Removed();
        Title = ShareItems.Name(contact);
        List<Engine.SetInfo> sets = Engine.GetDeviceSets();
        _sets = sets.ToDictionary(s => s.Id);
        _access = new DeviceAccess(sets.Select(s => new DeviceAccess.SetRef(s.Id, s.Name, s.Shares, ShareItems.InSet(Engine, s, _peerId),
            !s.Waiting.Contains(_peerId) && (s.Id != DeviceSets.Mine || Engine.Db.MarkedByPeer(_peerId)))).ToList());
        _info.Clear();
        HashSet<string> direct = Engine.SetMarks(_peerId, DeviceSets.Direct), off = Engine.SetMarks(_peerId, DeviceSets.Except);
        int? Status(string id) => Engine.Db.GetMember(id, _peerId)?.Status;
        // Co se se zařízením už sdílí, se podruhé nenabízí.
        foreach ((string head, List<DataGroup> groups) in ShareItems.Sections(Engine, id => Engine.PluginSharedWith(id, _peerId),
            id => Status(id) is Protocol.MemberInvited or Protocol.MemberJoined || sets.Any(s => s.Shares.Contains(id))))
            foreach (DataGroup g in groups)
            {
                if (_info.ContainsKey(g.Id)) continue;
                int? status = Status(g.Id);
                _info[g.Id] = new Info(g, head, ShareItems.Who(Engine, g, groups), status == Protocol.MemberInvited);
                _access.Add(g.Id, status is Protocol.MemberInvited or Protocol.MemberJoined, direct.Contains(g.Id), off.Contains(g.Id));
            }
        return true;
    }

    protected override void Render()
    {
        Box.Children.Clear();
        var pills = new StackPanel { Orientation = Orientation.Horizontal };
        if (_contact.Removed()) pills.Children.Add(UiHelpers.PillCustom(Lang.T("Odebráno"), UiHelpers.Brush("DangerFillBrush"), System.Windows.Media.Brushes.White));
        else
        {
            string? ip = Engine.IpTransport(_peerId);
            pills.Children.Add(UiHelpers.Pill(ip ?? "IP", ip != null));
            pills.Children.Add(UiHelpers.Pill("BT", Engine.HasBleConnection(_peerId)));
        }
        Box.Children.Add(pills);

        StackPanel card = Card(Box, Lang.T("Sady"));
        foreach (DeviceAccess.SetRef s in _access.Sets)
        {
            var r = new ShareItems.Row(s.Name, s.On, () =>
            {
                _access.Toggle(s);
                ShowAll();
            });
            bool wait = s.On && !s.Gives;
            r.Sub(wait ? s.Id == DeviceSets.Mine && !Engine.Db.MarkedByPeer(_peerId) ? ShareItems.WaitText : RosterCard.WaitingText : string.Join(", ", _info.Values.Where(i => s.Shares.Contains(i.Group.Id)).Select(i => i.Group.Name)), wait ? "WarnBrush" : "Text2Brush");
            if (s.On && !s.Was && !wait) r.Sub(Lang.T("po uložení se zeptá všech zařízení v sadě"), "WarnBrush");
            r.Box.IsEnabled = _canEdit;
            r.AddRight(NotesOtuTom.App.MainWindow.HeaderIcon("\uE76C", s.Name, () =>
            {
                if (!Leave()) return;
                SetDialog.Show(this, Engine, s.Id);
                Reload();
            }));
            card.Children.Add(r.Line);
        }

        var from = _access.Items.Select(i => (Item: i, From: _access.From(i))).ToList();
        foreach (DeviceAccess.SetRef s in _access.Sets)
        {
            var mine = from.Where(x => x.From.Count > 0 && x.From[0] == s).ToList();
            if (mine.Count == 0) continue;
            card = Card(Box, Lang.T("Ze sady {0}", s.Name));
            foreach (var x in mine) card.Children.Add(Line(x.Item, x.From));
        }
        var rest = from.Where(x => x.From.Count == 0 && (x.Item.Member || x.Item.Want || x.Item.Changed)).ToList();
        if (rest.Count > 0)
        {
            card = Card(Box, Lang.T("Přímo"));
            foreach (var x in rest) card.Children.Add(Line(x.Item, x.From));
        }
        if (_canEdit) Wide(Box, "+ " + Lang.T("Přidat přístup"), Add);
    }

    private UIElement Line(DeviceAccess.Item i, List<DeviceAccess.SetRef> from)
    {
        Info info = _info[i.Id];
        var r = new ShareItems.Row(info.Group.Name, i.Want, () =>
        {
            i.Want = !i.Want;
            ShowAll();
        });
        r.Box.IsEnabled = _canEdit && (i.Member || info.Head != ShareItems.Uninstalled || i.Want);
        var state = new List<string> { ShareItems.Kind(info.Head) };
        if (from.Count > 1) state.Add(Lang.T("i ze sady {0}", string.Join(", ", from.Skip(1).Select(s => s.Name))));
        if (from.Count > 0 && i.Direct && i.Want) state.Add(Lang.T("i přímo"));
        if (info.Who.Length > 0) state.Add(info.Who);
        bool off = !i.Want && !i.Changed && from.Count > 0;
        if (i.Changed) state.Add(i.Want ? from.Count > 0 && from.All(s => !s.Was) ? Lang.T("dostane po potvrzení sady") : Lang.T("po uložení dostane") : Lang.T("po uložení nebude mít"));
        else if (off) state.Add(Lang.T("vypnuto jen tady"));
        else if (i.Want && (info.Invited || !i.Member)) state.Add(Lang.T("pozváno – čeká na připojení"));
        r.Sub(string.Join(" · ", state), i.Changed || off || info.Invited ? "WarnBrush" : "Text2Brush");
        if (info.Invited && _canEdit && i.Want)
            r.AddRight(NotesOtuTom.App.MainWindow.HeaderIcon("\uE724", Lang.T("Odeslat pozvánku znovu"), () => Engine.ResendInvite(i.Id, _peerId)));
        return r.Line;
    }

    /// <summary>Výběr dalšího přímého přístupu; co už zařízení má, je pod ním i s tím odkud.</summary>
    private void Add()
    {
        var offer = _access.Items.Where(i => !i.Want && _info[i.Id].Head != ShareItems.Uninstalled).Select(i => (_info[i.Id].Head, _info[i.Id].Group)).ToList();
        var has = _access.Items.Where(i => i.Want).Select(i => (_info[i.Id].Group.Name, _access.From(i) is { Count: > 0 } f
            ? Lang.T("ze sady {0}", string.Join(", ", f.Select(s => s.Name))) : Lang.T("přímo"))).ToList();
        List<DataGroup> picked = ShareItems.Pick(this, Engine, Lang.T("Co přidat pro {0}?", ShareItems.Name(_contact)), offer, has);
        if (picked.Count == 0) return;
        foreach (DeviceAccess.Item i in _access.Items) if (picked.Any(g => g.Id == i.Id)) i.Want = true;
        ShowAll();
    }

    protected override bool Save()
    {
        List<string> stopped = _access.Items.Where(i => !i.Want && i.Member && _info[i.Id].Head == ShareItems.Uninstalled).Select(i => _info[i.Id].Group.Name).ToList();
        if (stopped.Count > 0 && !Dialogs.Confirm(this, Lang.T("Ukončit sdílení?"), Lang.T("{0} už nebude mít přístup k datům: {1}.\n\nV tomto zařízení data zůstanou, v druhém mohou zmizet.",
            ShareItems.Name(_contact), string.Join(", ", stopped)), Lang.T("Ukončit sdílení"))) return false;
        if (!ShareItems.ConfirmPlugins(this, _access.Items.Where(i => i.Want && !i.Member && i.Changed && ShareItems.IsPlugin(Engine, _info[i.Id].Group))
            .Select(i => _info[i.Id].Group.Name).ToList(), ShareItems.Name(_contact))) return false;
        if (_access.Sets.Any(s => s.Id == DeviceSets.Mine && s.Changed && !s.On) && !RosterCard.ConfirmUnmark(this, ShareItems.Name(_contact))) return false;
        List<string> on = _access.TurnOn(), off = _access.TurnOff();
        foreach (string g in on) ShareItems.EnsureShared(Engine, _info[g].Group);
        foreach (DeviceAccess.SetRef s in _access.Sets.Where(s => s.Changed))
        {
            HashSet<string> devices = s.Id == DeviceSets.Mine ? ShareItems.Marked(Engine) : _sets[s.Id].Devices.Keys.ToHashSet();
            if (s.On) devices.Add(_peerId);
            else devices.Remove(_peerId);
            // O jednotlivé přístupy se postará SetAccess.
            Engine.SaveDeviceSet(s.Id, null, devices, null, false);
        }
        Engine.SetAccess(_peerId, on, off);
        return true;
    }
}
