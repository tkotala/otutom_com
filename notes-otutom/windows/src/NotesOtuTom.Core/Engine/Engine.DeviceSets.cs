using NotesOtuTom.Core.Net;
using DataContact = NotesOtuTom.Core.Data.Contact;
using DataGroup = NotesOtuTom.Core.Data.Group;
using DataMember = NotesOtuTom.Core.Data.Member;

namespace NotesOtuTom.Core.Engine;

// Sady zařízení (0.9.45), vzor: Engine.java, oddíl „sady zařízení“; popis spec/09-sady-zarizeni.md.
public sealed partial class Engine
{
    /// <summary>První verze se sadami zařízení.</summary>
    private const string SetsSince = "0.9.45";
    /// <summary>Od této verze zná i přímý přístup vedle sady (DeviceSets.Direct).</summary>
    private const string DirectSince = "0.9.54";

    /// <summary>Sada pro obrazovku: Devices = ID → název zařízení (může tu být i zařízení, které zná jen jiné moje).</summary>
    public sealed record SetInfo(string Id, string Name, SortedDictionary<string, string> Devices, SortedSet<string> Shares);

    private bool SharesSets(string? peerId) =>
        peerId != null && OwnDevice(peerId) && !AppInfo.VersionOlder(_db.GetContactAppVersion(peerId), SetsSince);

    private Dictionary<string, long> MineSince() =>
        _db.MyDevicesSince().Where(d => _db.GetContact(d.Key)?.Accepted() == true).ToDictionary(d => d.Key, d => d.Value, StringComparer.Ordinal);

    /// <summary>Řádky s prostory doplňků převedenými na ty, do kterých se sloučily.</summary>
    private List<DeviceSets.Row> Resolve(IEnumerable<DeviceSets.Row> rows) => rows.Select(r =>
        r.Kind == DeviceSets.Share ? r with { Id = _db.PluginSpace(r.Id) }
        : r.Kind is DeviceSets.Except or DeviceSets.Direct && r.Id.Split('/', 2) is [var group, var peer] ? r with { Id = _db.PluginSpace(group) + "/" + peer } : r).ToList();

    /// <summary>Sdílené skupiny, kde jsem členem, a kdo v nich je nebo je pozvaný.</summary>
    private Dictionary<string, HashSet<string>> SetMembers(IEnumerable<DeviceSets.Row> rows)
    {
        string selfId = EnsureIdentity().Id;
        var members = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (string g in rows.Where(r => r.Kind == DeviceSets.Share).Select(r => r.Id).Distinct())
            if (_db.GetMember(g, selfId)?.Status == Protocol.MemberJoined && _db.GetGroup(g) != null)
                members[g] = _db.GetActiveMembers(g).Select(m => m.PeerId).ToHashSet(StringComparer.Ordinal);
        return members;
    }

    /// <summary>Všechny sady, první je Moje zařízení.</summary>
    public List<SetInfo> GetDeviceSets()
    {
        List<DeviceSets.Row> rows = Resolve(_db.DeviceSetRows());
        Dictionary<string, long> mine = MineSince();
        var names = rows.Where(r => r.Kind == DeviceSets.Device).GroupBy(r => r.Id).ToDictionary(g => g.Key, g => g.First().Name);
        SetInfo Info(string id, string name) => new(id, name, new SortedDictionary<string, string>(DeviceSets.Devices(rows, id, mine).Keys
            .ToDictionary(p => p, p => _db.GetContact(p)?.Name ?? names.GetValueOrDefault(p, "")), StringComparer.Ordinal), DeviceSets.Shares(rows, id));
        var all = new List<SetInfo> { Info(DeviceSets.Mine, Lang.T("Moje zařízení")) };
        all.AddRange(rows.Where(r => r.Kind == DeviceSets.Set && !r.Deleted).OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(r => Info(r.SetId, r.Name)));
        return all;
    }

    /// <summary>Řádky, které uvedou sadu do nového stavu; null = beze změny.</summary>
    private List<DeviceSets.Row> SetChanges(List<DeviceSets.Row> raw, string set, string? name, ICollection<string>? devices, ICollection<string>? shares, bool delete)
    {
        long at = NextSetTime(raw);
        var changes = new List<DeviceSets.Row>();
        DeviceSets.Row? old = raw.FirstOrDefault(r => r.Kind == DeviceSets.Set && r.SetId == set);
        if (delete)
        {
            if (old != null) changes.Add(old with { Updated = at, Deleted = true });
            return changes;
        }
        name = name?.Trim();
        if (name?.Length > DeviceSets.MaxName) name = name[..DeviceSets.MaxName];
        if (set != DeviceSets.Mine && !string.IsNullOrEmpty(name) && (old == null || old.Deleted || old.Name != name))
            changes.Add(new DeviceSets.Row(DeviceSets.Set, set, "", name, at, false));
        if (set != DeviceSets.Mine && devices != null)
        {
            List<DeviceSets.Row> now = raw.Where(r => r.Kind == DeviceSets.Device && r.SetId == set && !r.Deleted).ToList();
            changes.AddRange(now.Where(r => !devices.Contains(r.Id)).Select(r => r with { Updated = at, Deleted = true }));
            string selfId = EnsureIdentity().Id;
            changes.AddRange(devices.Where(d => now.All(r => r.Id != d)).Select(d => new DeviceSets.Row(DeviceSets.Device, set, d,
                d == selfId ? _prefs.Name() : _db.GetContact(d)?.Name ?? "", at, false)));
        }
        if (shares != null)
        {
            List<DeviceSets.Row> now = raw.Where(r => r.Kind == DeviceSets.Share && r.SetId == set && !r.Deleted).ToList();
            changes.AddRange(now.Where(r => !shares.Contains(_db.PluginSpace(r.Id))).Select(r => r with { Updated = at, Deleted = true }));
            changes.AddRange(shares.Where(g => now.All(r => _db.PluginSpace(r.Id) != g))
                .Select(g => new DeviceSets.Row(DeviceSets.Share, set, g, _db.GetGroup(g)?.Name ?? "", at, false)));
        }
        return changes;
    }

    /// <summary>Novější než cokoli dosud, aby poslední slovo mělo i zařízení s opožděnými hodinami.</summary>
    private static long NextSetTime(List<DeviceSets.Row> raw) => Math.Max(NowMillis(), raw.Count == 0 ? 0 : raw.Max(r => r.Updated) + 1);

    private static List<DeviceSets.Row> Merged(List<DeviceSets.Row> raw, List<DeviceSets.Row> changes)
    {
        Dictionary<string, DeviceSets.Row> after = raw.ToDictionary(r => r.Pos(), StringComparer.Ordinal);
        foreach (DeviceSets.Row r in changes) after[r.Pos()] = r;
        return after.Values.ToList();
    }

    /// <summary>Kdo měl dosud přístup jen přímo a teď ho kryje i sada, tomu se zapíše, aby mu po odebrání ze sady zůstal.</summary>
    private List<DeviceSets.Row> DirectRows(List<DeviceSets.Row> raw, Dictionary<string, long> mineBefore, List<DeviceSets.Row> after, Dictionary<string, long> mineAfter)
    {
        List<DeviceSets.Row> rows = Resolve(after);
        HashSet<string> has = DeviceSets.Marks(rows, DeviceSets.Direct);
        long at = NextSetTime(after);
        return DeviceSets.Directs(Resolve(raw), mineBefore, rows, mineAfter, EnsureIdentity().Id, SetMembers(rows)).Select(p => p.Group + "/" + p.Peer)
            .Where(id => !has.Contains(id)).Select(id => new DeviceSets.Row(DeviceSets.Direct, "", id, "", at, false)).ToList();
    }

    /// <summary>Zařízení právě začalo být moje: co mělo přímo, zapíše se vedle sady Moje zařízení.</summary>
    private void KeepDirect(Dictionary<string, long> mineBefore)
    {
        Dictionary<string, long> mine = MineSince();
        if (mine.Keys.ToHashSet().SetEquals(mineBefore.Keys)) return;
        List<DeviceSets.Row> raw = _db.DeviceSetRows();
        ShareSetRows(_db.PutDeviceSetRows(DirectRows(raw, mineBefore, raw, mine)), null);
    }

    /// <summary>Skupiny, které má zařízení zapsané přímo (Direct) nebo se mu ze sady vypnuly či je samo opustilo (Except).</summary>
    public HashSet<string> SetMarks(string peerId, char kind) => DeviceSets.Marks(Resolve(_db.DeviceSetRows()), kind)
        .Select(id => id.Split('/', 2)).Where(p => p[1] == peerId).Select(p => p[0]).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// Přístupy jednoho zařízení: on = pozvat, i když se mu dřív ze sady vypnuly; off = odebrat a ze sady už nedávat.
    /// Místní prostory v on musí být napřed sdílené.
    /// </summary>
    public void SetAccess(string peerId, IEnumerable<string> on, IEnumerable<string> off)
    {
        foreach (string g in off)
        {
            if (_db.GetMember(g, peerId)?.Status is Protocol.MemberJoined or Protocol.MemberInvited) KickFromGroupInternal(g, peerId, false);
            else ExceptFromSets(g, peerId);
        }
        foreach (string g in on)
        {
            ClearMark(DeviceSets.Except, g, peerId);
            InviteToGroup(g, peerId, false);
        }
    }

    private void ClearMark(char kind, string groupId, string peerId)
    {
        List<DeviceSets.Row> raw = _db.DeviceSetRows();
        string group = _db.PluginSpace(groupId);
        long at = NextSetTime(raw);
        ShareSetRows(_db.PutDeviceSetRows(raw.Where(r => r.Kind == kind && !r.Deleted && r.Id.Split('/', 2) is [var g, var p] && p == peerId && _db.PluginSpace(g) == group)
            .Select(r => r with { Updated = at, Deleted = true }).ToList()), null);
    }

    private List<DeviceSets.Pair> Losses(List<DeviceSets.Row> raw, List<DeviceSets.Row> changes, string set, ICollection<string>? devices)
    {
        List<DeviceSets.Row> before = Resolve(raw);
        Dictionary<string, long> mine = MineSince();
        var mineAfter = set == DeviceSets.Mine && devices != null
            ? mine.Where(d => devices.Contains(d.Key)).ToDictionary(d => d.Key, d => d.Value) : mine;
        return DeviceSets.Losses(before, mine, Resolve(Merged(raw, changes)), mineAfter, EnsureIdentity().Id, SetMembers(before));
    }

    /// <summary>Kdo by změnou sady ztratil přístup (pro dotaz před uložením).</summary>
    public List<DeviceSets.Pair> DeviceSetLosses(string set, ICollection<string>? devices, ICollection<string>? shares, bool delete = false)
    {
        List<DeviceSets.Row> raw = _db.DeviceSetRows();
        return Losses(raw, SetChanges(raw, set, null, devices, shares, delete), set, devices);
    }

    /// <summary>
    /// Uloží sadu; null = beze změny. kick = kdo tím přístup ztratí, toho hned odebrat, jinak mu přístup zůstane.
    /// Pozvánky nových odejdou samy (ApplyDeviceSets). Místní doplněk musí být napřed sdílený (SharePluginSpace).
    /// </summary>
    public void SaveDeviceSet(string set, string? name, ICollection<string>? devices, ICollection<string>? shares, bool kick, bool delete = false)
    {
        List<DeviceSets.Row> raw = _db.DeviceSetRows(), changes = SetChanges(raw, set, name, devices, shares, delete);
        List<DeviceSets.Pair> losses = kick ? Losses(raw, changes, set, devices) : new List<DeviceSets.Pair>();
        Dictionary<string, long> mine = MineSince();
        changes.AddRange(DirectRows(raw, mine, Merged(raw, changes), mine));
        List<DeviceSets.Row> changed = _db.PutDeviceSetRows(changes);
        if (set == DeviceSets.Mine && devices != null)
            foreach (DataContact c in _db.GetContacts())
                if (devices.Contains(c.Id) != (_db.MyDevice(c.Id) == 1)) SetMyDevice(c.Id, devices.Contains(c.Id));
        ShareSetRows(changed, null);
        foreach (DeviceSets.Pair p in losses) KickFromGroupInternal(p.Group, p.Peer, false);
        SchedulePluginMerge();
        Bus.Post(Bus.REFRESH, null);
    }

    public static string NewDeviceSetId() => RandomId();

    /// <summary>Podle sad pozve, kdo chybí, a přijme pozvánky do toho, co mi sdílí moje jiné zařízení. Jde opakovat.</summary>
    internal void ApplyDeviceSets()
    {
        List<DeviceSets.Row> rows = Resolve(_db.DeviceSetRows());
        if (rows.Count == 0) return;
        Dictionary<string, long> mine = MineSince();
        foreach (DeviceSets.Pair p in DeviceSets.Invites(rows, mine, EnsureIdentity().Id, SetMembers(rows))) InviteToGroup(p.Group, p.Peer, false);
        foreach (string peer in mine.Keys)
            foreach (NotesOtuTom.Core.Data.GroupInvite i in _db.GetGroupInvitesFor(peer).Values)
                if (i.State == InvitePending && SetGivesMe(rows, i.GroupId)) AnswerGroupInvite(i.GroupId, true);
    }

    /// <summary>Sdílí tuto skupinu nějaká sada i tomuto zařízení?</summary>
    private bool SetGivesMe(List<DeviceSets.Row> rows, string groupId)
    {
        string g = _db.PluginSpace(groupId);
        return DeviceSets.Shares(rows, DeviceSets.Mine).Contains(g) || DeviceSets.Covers(rows, new Dictionary<string, long>(), g, EnsureIdentity().Id);
    }

    /// <summary>Zařízení odešlo nebo ho někdo odebral: sada ho nevrátí, dokud ji uživatel znovu nezmění.</summary>
    private void ExceptFromSets(string groupId, string peerId)
    {
        ClearMark(DeviceSets.Direct, groupId, peerId);
        List<DeviceSets.Row> raw = _db.DeviceSetRows(), rows = Resolve(raw);
        bool covered = peerId == EnsureIdentity().Id ? SetGivesMe(rows, groupId) : DeviceSets.Covers(rows, MineSince(), _db.PluginSpace(groupId), peerId);
        if (covered) ShareSetRows(_db.PutDeviceSetRows(new[] { new DeviceSets.Row(DeviceSets.Except, "", groupId + "/" + peerId, "", NextSetTime(raw), false) }), null);
    }

    /// <summary>Odebraný kontakt zmizí i z pojmenovaných sad.</summary>
    private void RemoveFromSets(string peerId)
    {
        List<DeviceSets.Row> raw = _db.DeviceSetRows();
        long at = NextSetTime(raw);
        ShareSetRows(_db.PutDeviceSetRows(raw.Where(r => r.Kind == DeviceSets.Device && r.Id == peerId && !r.Deleted)
            .Select(r => r with { Updated = at, Deleted = true }).ToList()), null);
    }

    // ---------------- synchronizace mezi mými zařízeními ----------------

    /// <summary>Obě strany pošlou součet; komu nesedí, pošle všechny své řádky.</summary>
    private void StartSetSync(Connection c)
    {
        if (SharesSets(c.PeerId)) c.Send(Protocol.DeviceSets, DeviceSets.EncodeSum(DeviceSets.Sum(SetRowsFor(c.PeerId!, _db.DeviceSetRows()))));
    }

    private List<DeviceSets.Row> SetRowsFor(string peerId, List<DeviceSets.Row> rows) =>
        DeviceSets.Known(rows, !AppInfo.VersionOlder(_db.GetContactAppVersion(peerId), DirectSince));

    private void HandleDeviceSets(Connection c, byte[] payload)
    {
        if (!SharesSets(c.PeerId)) return;
        DeviceSets.Frame f = DeviceSets.Decode(payload);
        if (f.Rows == null)
        {
            List<DeviceSets.Row> all = SetRowsFor(c.PeerId!, _db.DeviceSetRows());
            if (DeviceSets.Sum(all) != f.Sum) SendSetRows(c, all);
            return;
        }
        List<DeviceSets.Row> changed = _db.PutDeviceSetRows(f.Rows);
        if (changed.Count == 0) return;
        ShareSetRows(changed, c.PeerId);
        SchedulePluginMerge();
        Bus.Post(Bus.REFRESH, null);
    }

    private static void SendSetRows(Connection c, List<DeviceSets.Row> rows)
    {
        foreach (DeviceSets.Row[] part in rows.Chunk(DeviceSets.DataRows))
            if (!c.Send(Protocol.DeviceSets, DeviceSets.EncodeRows(part))) return;
    }

    /// <summary>Změny pošle ostatním mým připojeným zařízením; nepřipojená je dostanou při spojení.</summary>
    private void ShareSetRows(List<DeviceSets.Row> rows, string? except)
    {
        if (rows.Count == 0) return;
        foreach (DataContact ct in _db.GetContacts())
            if (ct.Id != except && SharesSets(ct.Id) && AnyConnection(ct.Id) is { } c) SendSetRows(c, SetRowsFor(ct.Id, rows));
    }
}
