using System.Windows;
using System.Windows.Controls;
using NotesOtuTom.Core;
using NotesOtuTom.Core.Data;
using NotesOtuTom.Core.Engine;
using NotesOtuTom.Core.Net;
using DataGroup = NotesOtuTom.Core.Data.Group;

namespace NotesOtuTom.App.Views.Chat;

/// <summary>Detail sady (ui/SetActivity.java): která zařízení v ní jsou a co všechna mají. Platí až po Uložit.</summary>
public static class SetDialog
{
    public static void Create(Window? owner, Engine engine)
    {
        string? name = Dialogs.Prompt(owner, Lang.T("Nová sada"), Lang.T("Název sady"))?.Trim();
        if (!string.IsNullOrEmpty(name)) new SetWindow(owner, engine, Engine.NewDeviceSetId(), name).ShowDialog();
    }

    public static void Show(Window? owner, Engine engine, string setId)
    {
        if (engine.GetDeviceSets().Any(s => s.Id == setId)) new SetWindow(owner, engine, setId, null).ShowDialog();
    }
}

internal sealed class SetWindow : SaveWindow
{
    private readonly string _setId, _selfId;
    private readonly bool _mine;
    private readonly TextBox? _name;
    private readonly StackPanel _list = new();
    private string? _newName;
    private string _savedName = "";
    private readonly List<(string Id, string Name)> _devices = new();
    private readonly List<(DataGroup Group, string Head, string Who)> _items = new();
    private Engine.RosterInfo? _roster;
    private HashSet<string> _waiting = new();
    private HashSet<string> _inside = new(), _shares = new(), _newDevices = new(), _newShares = new();
    /// <summary>Zařízení → položky vypnuté jen jemu / které se mu po uložení vrátí.</summary>
    private readonly Dictionary<string, HashSet<string>> _off = new(), _restore = new();

    /// <summary>newName = sada teprve vzniká.</summary>
    public SetWindow(Window? owner, Engine engine, string setId, string? newName) : base(owner, engine)
    {
        _setId = setId;
        _newName = newName;
        _mine = setId == DeviceSets.Mine;
        _selfId = IdentityStore.Get(engine.Prefs).Id;
        if (!_mine)
        {
            _name = new TextBox { FontSize = 16, Padding = new Thickness(8, 6, 8, 6), MaxLength = DeviceSets.MaxName };
            System.Windows.Automation.AutomationProperties.SetName(_name, Lang.T("Název sady"));
            _name.TextChanged += (_, _) => ShowState();
            Box.Children.Add(_name);
        }
        Box.Children.Add(_list);
        Reload();
    }

    private string NameNow => string.IsNullOrWhiteSpace(_name?.Text) ? _savedName : _name.Text.Trim();

    protected override bool Dirty => _newName != null || NameNow != _savedName || !_newDevices.SetEquals(_inside) || !_newShares.SetEquals(_shares) || _restore.Count > 0;

    private bool Member(string group, string peer) => Engine.Db.GetMember(group, peer)?.Status is Protocol.MemberJoined or Protocol.MemberInvited;

    protected override bool Load()
    {
        Engine.SetInfo? set = Engine.GetDeviceSets().FirstOrDefault(s => s.Id == _setId);
        if (set != null) _newName = null;
        else if (_newName == null) return false;
        Title = _savedName = set?.Name ?? _newName!;
        _inside = _mine ? ShareItems.Marked(Engine) : set?.Devices.Keys.ToHashSet() ?? new HashSet<string>();
        _roster = set?.Roster;
        _waiting = set?.Waiting ?? new HashSet<string>();
        _shares = set?.Shares.ToHashSet() ?? new HashSet<string>();
        _newDevices = _inside.ToHashSet();
        if (set == null) _newDevices.Add(_selfId);
        _newShares = _shares.ToHashSet();
        _restore.Clear();
        _off.Clear();
        foreach (string d in _inside.Where(d => d != _selfId)) _off[d] = Engine.SetMarks(d, DeviceSets.Except);

        _devices.Clear();
        if (!_mine) _devices.Add((_selfId, Lang.T("{0} (toto zařízení)", Engine.Prefs.Name())));
        _devices.AddRange(Engine.Db.GetContacts().Where(c => !c.Removed()).Select(c => (c.Id, ShareItems.Name(c))));
        // Zařízení, které zná jen jiné moje zařízení.
        if (set != null) _devices.AddRange(set.Devices.Where(d => _devices.All(x => x.Id != d.Key)).Select(d => (d.Key, d.Value)).ToList());

        HashSet<string> sharedPlugins = _shares.Where(g => Engine.Db.GetGroup(g) != null).SelectMany(Engine.Db.GetPluginIds).ToHashSet();
        _items.Clear();
        foreach ((string head, List<DataGroup> groups) in ShareItems.Sections(Engine, sharedPlugins.Contains, id => _shares.Contains(id)))
            _items.AddRange(groups.Select(g => (g, head, ShareItems.Who(Engine, g, groups))));
        if (_name != null && _name.Text != _savedName) _name.Text = _savedName;
        return true;
    }

    protected override void Render()
    {
        _list.Children.Clear();
        if (_roster != null) _list.Children.Add(RosterCard.State(Engine, _roster, Dirty ? null : () => { if (!Dirty) Reload(); }));
        ILookup<string, string> loses = Engine.DeviceSetLosses(_setId, _newDevices, _newShares).Where(p => Engine.Db.GetGroup(p.Group) != null)
            .ToLookup(p => p.Peer, p => ShareItems.Title(Engine, Engine.Db.GetGroup(p.Group)!));
        StackPanel card = Card(_list, Lang.T("Zařízení v sadě"));
        foreach ((string id, string name) in _devices) card.Children.Add(Device(id, name, loses[id].ToList()));
        var shown = _items.Where(i => _shares.Contains(i.Group.Id) || _newShares.Contains(i.Group.Id)).ToList();
        if (shown.Count > 0)
        {
            card = Card(_list, Lang.T("Co všechna mají"));
            foreach (var i in shown) card.Children.Add(Share(i.Group, i.Head, i.Who));
        }
        Wide(_list, "+ " + Lang.T("Přidat přístup"), Add);
        if (_mine || _newName != null) return;
        Button delete = UiHelpers.Button(Lang.T("Smazat sadu"), "DangerTextButton", (_, _) => Delete());
        delete.HorizontalAlignment = HorizontalAlignment.Center;
        delete.Margin = new Thickness(0, 14, 0, 0);
        _list.Children.Add(delete);
    }

    private UIElement Device(string id, string name, List<string> loses)
    {
        bool on = _newDevices.Contains(id), was = _inside.Contains(id);
        var r = new ShareItems.Row(name, on, () =>
        {
            if (!_newDevices.Remove(id)) _newDevices.Add(id);
            _restore.Remove(id);
            ShowAll();
        });
        if (id == _selfId) return r.Line;
        var lines = new List<string>();
        // Dokud nepotvrdí všichni, zařízení ze sady nic nemá.
        bool marks = _mine && on && !Engine.Db.MarkedByPeer(id), waits = marks || on && _waiting.Contains(id);
        if (marks) lines.Add(ShareItems.WaitText);
        else if (on && !was) lines.Add(Lang.T("po uložení se zeptá všech zařízení v sadě"));
        if (on && was && !marks && _roster is { Step: not Engine.SetStep.Valid } && _roster.Members.FirstOrDefault(m => m.Id == id) is { } member)
            lines.Add(RosterCard.Text(member.Step));
        List<DataGroup> missing = on && !waits ? _items.Select(i => i.Group).Where(g => _newShares.Contains(g.Id) && !Member(g.Id, id)).ToList() : new();
        HashSet<string> back = _restore.GetValueOrDefault(id) ?? new();
        List<DataGroup> gets = missing.Where(g => !was || !_shares.Contains(g.Id) || back.Contains(g.Id)).ToList();
        List<DataGroup> lacks = missing.Except(gets).Where(g => _off.TryGetValue(id, out HashSet<string>? off) && off.Contains(g.Id)).ToList();
        string Names(IEnumerable<DataGroup> groups) => string.Join(", ", groups.Select(g => g.Name));
        if (gets.Count > 0) lines.Add(was ? Lang.T("po uložení dostane: {0}", Names(gets)) : Lang.T("po potvrzení dostane: {0}", Names(gets)));
        if (loses.Count > 0) lines.Add(Lang.T("po uložení přijde o: {0}", string.Join(", ", loses)));
        if (lacks.Count > 0) lines.Add(Lang.T("nemá: {0}", Names(lacks)));
        r.Sub(string.Join("\n", lines), lines is [var only] && only == RosterCard.Text(Engine.MemberStep.Confirmed) ? "Text2Brush" : "WarnBrush");
        if (lacks.Count > 0)
        {
            Button b = UiHelpers.Button(Lang.T("Vrátit"), "TextButton", (_, _) =>
            {
                back.UnionWith(lacks.Select(g => g.Id));
                _restore[id] = back;
                ShowAll();
            });
            r.AddRight(b);
        }
        return r.Line;
    }

    private UIElement Share(DataGroup g, string head, string who)
    {
        bool on = _newShares.Contains(g.Id);
        var r = new ShareItems.Row(g.Name, on, () =>
        {
            if (!_newShares.Remove(g.Id)) _newShares.Add(g.Id);
            ShowAll();
        });
        var state = new List<string> { ShareItems.Kind(head) };
        if (who.Length > 0) state.Add(who);
        if (on && !_shares.Contains(g.Id))
        {
            string has = string.Join(", ", _devices.Where(d => d.Id != _selfId && _newDevices.Contains(d.Id) && Member(g.Id, d.Id)).Select(d => d.Name));
            if (has.Length > 0) state.Add(Lang.T("už má: {0}", has));
        }
        r.Sub(string.Join(" · ", state), "Text2Brush");
        return r.Line;
    }

    private void Add()
    {
        var offer = _items.Where(i => !_newShares.Contains(i.Group.Id) && !_shares.Contains(i.Group.Id) && i.Head != ShareItems.Uninstalled).Select(i => (i.Head, i.Group)).ToList();
        List<DataGroup> picked = ShareItems.Pick(this, Engine, Lang.T("Co přidat pro {0}?", NameNow), offer, new());
        if (picked.Count == 0) return;
        _newShares.UnionWith(picked.Select(g => g.Id));
        ShowAll();
    }

    protected override bool Save()
    {
        List<DataGroup> added = _items.Select(i => i.Group).Where(g => _newShares.Contains(g.Id) && !_shares.Contains(g.Id)).ToList();
        if (!ShareItems.ConfirmPlugins(this, added.Where(g => ShareItems.IsPlugin(Engine, g)).Select(g => g.Name).ToList(), NameNow)) return false;
        List<string> gone = _mine ? _devices.Where(d => _inside.Contains(d.Id) && !_newDevices.Contains(d.Id)).Select(d => d.Name).ToList() : new();
        if (gone.Count > 0 && !RosterCard.ConfirmUnmark(this, string.Join(", ", gone))) return false;
        if (ShareItems.ConfirmLosses(this, Engine, Engine.DeviceSetLosses(_setId, _newDevices, _newShares)) is not { } kick) return false;
        foreach (DataGroup g in added) ShareItems.EnsureShared(Engine, g);
        Engine.SaveDeviceSet(_setId, NameNow, _newDevices.ToHashSet(), _newShares.ToHashSet(), kick);
        _newName = null;
        foreach ((string peer, HashSet<string> back) in _restore.Where(x => _newDevices.Contains(x.Key))) Engine.SetAccess(peer, back.ToList(), Array.Empty<string>());
        return true;
    }

    private void Delete()
    {
        if (!Dialogs.Confirm(this, Lang.T("Smazat sadu"), Lang.T("Smazat sadu „{0}“? Skupiny, sešity ani data se nesmažou.", _savedName), Lang.T("Smazat"))) return;
        if (ShareItems.ConfirmLosses(this, Engine, Engine.DeviceSetLosses(_setId, null, null, true)) is not { } drop) return;
        Engine.SaveDeviceSet(_setId, null, null, null, drop, true);
        CloseNow();
    }
}
