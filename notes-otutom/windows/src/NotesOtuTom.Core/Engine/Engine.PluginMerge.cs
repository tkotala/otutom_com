using NotesOtuTom.Core.Net;
using NotesOtuTom.Core.Plugins;
using DataDb = NotesOtuTom.Core.Data.Db;
using DataGroup = NotesOtuTom.Core.Data.Group;
using DataMember = NotesOtuTom.Core.Data.Member;

namespace NotesOtuTom.Core.Engine;

// Jeden společný prostor doplňku mezi mými zařízeními (0.9.43) i se stejnými členy (0.9.45), vzor: Engine.java, oddíl „slučování prostorů“; popis spec/05-doplnky.md.
public sealed partial class Engine
{
    /// <summary>První verze, která prostory slučuje. Dokud ji nemají všechna zařízení prostoru, nic se nemění.</summary>
    private const string PluginMergeSince = "0.9.43";
    /// <summary>První verze, která slučuje i prostory s ostatními, když v nich jsou titíž členové.</summary>
    private const string PluginMergeAnySince = "0.9.45";
    /// <summary>Příznak: do sdíleného prostoru se převedla i zdejší data, po odebrání tu proto zůstane kopie.</summary>
    private const string OwnDataIn = "plugin_own_in:";
    private const int PluginMergeDelayMs = 1500;
    private readonly object _mergeLock = new();
    private int _mergePlanned;
    /// <summary>Prostory, u kterých nová data slučování nevyžadují (společné a cizí).</summary>
    private volatile HashSet<string> _settledSpaces = new();

    /// <summary>Moje zařízení: označili jsme se navzájem.</summary>
    private bool OwnDevice(string peerId) =>
        _db.GetContact(peerId)?.Accepted() == true && _db.MyDevice(peerId) == 1 && _db.MarkedByPeer(peerId);

    /// <summary>Naplánuje kontrolu prostorů; víc podnětů za sebou proběhne jednou.</summary>
    private void SchedulePluginMerge()
    {
        if (Interlocked.Exchange(ref _mergePlanned, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(PluginMergeDelayMs).ConfigureAwait(false);
            Interlocked.Exchange(ref _mergePlanned, 0);
            if (!_running) return;
            try { ApplyDeviceSets(); }
            catch (Exception t) { LogStore.Warn(TAG, "sady zařízení", t); }
            try { MergePluginSpaces(); }
            catch (Exception t) { LogStore.Warn(TAG, "slučování doplňků", t); }
        });
    }

    /// <summary>Každý doplněk převede do jednoho prostoru mezi mými zařízeními a do jednoho s každou stejnou skupinou členů. Jde opakovat.</summary>
    internal void MergePluginSpaces()
    {
        var changed = new HashSet<string>();
        var tags = new List<TagSync.Row>();
        lock (_mergeLock)
        {
            string selfId = EnsureIdentity().Id;
            Dictionary<string, InstalledPlugin> installed = Plugins.List().Where(p => p.Package.Permissions.Contains("data"))
                .ToDictionary(p => p.Package.Id, StringComparer.Ordinal);
            var spaces = new List<(DataGroup Group, List<string> Plugins, List<DataMember> Others)>();
            foreach (DataGroup g in _db.GetGroups(2))
            {
                if (_db.GetMember(g.Id, selfId)?.Status != Protocol.MemberJoined) continue;
                spaces.Add((g, _db.GetPluginIds(g.Id), _db.GetActiveMembers(g.Id).Where(m => m.PeerId != selfId).ToList()));
            }
            // Úkoly ne: každý projekt je samostatný prostor schválně.
            foreach (string plugin in installed.Keys.Concat(spaces.SelectMany(s => s.Plugins)).Distinct()
                .Where(p => p != Tasks.TaskItem.Plugin).OrderBy(p => p, StringComparer.Ordinal).ToList())
            {
                installed.TryGetValue(plugin, out InstalledPlugin? p);
                string? current = p == null ? null : _db.PluginSpace(p.SpaceId);
                // Přijatý prostor, kam data teprve dorazí, se pozná podle názvu doplňku.
                var infos = spaces.Where(s => s.Group.Id == current || s.Plugins.Contains(plugin)
                        || s.Plugins.Count == 0 && s.Group.Name == p?.Package.Name)
                    .Select(s => new PluginSpaces.Space(s.Group.Id, s.Others.Select(m => new PluginSpaces.Peer(m.PeerId, m.Status == Protocol.MemberJoined,
                        OwnDevice(m.PeerId), !AppInfo.VersionOlder(_db.GetContactAppVersion(m.PeerId), PluginMergeSince),
                        !AppInfo.VersionOlder(_db.GetContactAppVersion(m.PeerId), PluginMergeAnySince))).ToList())).ToList();
                foreach ((string target, string source) in PluginSpaces.Plan(current, infos).SelectMany(x => x.Sources.Select(s => (x.Target, s))))
                {
                    if (MovePluginData(source, target, plugin, tags) > 0) changed.Add(target);
                    // Moje zařízení, které zná jen slučovaný prostor, patří do společného také. Kdo z něj odešel nebo byl odebrán, se nezve.
                    foreach (DataMember m in spaces.FirstOrDefault(s => s.Group.Id == source).Others ?? new List<DataMember>())
                        if (_db.GetMember(target, m.PeerId) == null) InviteToGroup(target, m.PeerId, false);
                }
                if (p != null && _db.PluginSpaceMerged(p.SpaceId)) Plugins.SetSpace(plugin, _db.PluginSpace(p.SpaceId));
            }
            _settledSpaces = spaces.Where(s => s.Plugins.Count > 0 && !_db.PluginSpaceMerged(s.Group.Id)).Select(s => s.Group.Id).ToHashSet();
        }
        SendMerged(changed, tags);
    }

    /// <summary>Až mimo zámek: odesílání může čekat na protistranu, která právě slučuje také.</summary>
    private void SendMerged(IEnumerable<string> spaces, List<TagSync.Row> tags)
    {
        bool any = tags.Count > 0;
        foreach (string space in spaces)
        {
            any = true;
            foreach (DataMember m in _db.GetMembers(space))
                if (PluginPeerAllowed(space, m.PeerId) && AnyConnection(m.PeerId) is { } c) SyncPluginSpace(c, space);
        }
        if (tags.Count > 0) ShareTags(tags, null);
        if (any) Bus.Post(Bus.REFRESH, null);
    }

    /// <summary>
    /// Přidá data doplňku ze source do target: u stejného klíče platí novější, přepsaný záznam se odloží do zálohy.
    /// Source zůstane celý, jen se přestane ukazovat. Čas a autor se zachovají, podepisuje toto zařízení. Vrací počet převedených.
    /// </summary>
    private int MovePluginData(string source, string target, string plugin, List<TagSync.Row> tags)
    {
        IdentityStore.Identity id = EnsureIdentity();
        int moved = 0;
        lock (_pluginLock)
        {
            foreach (DataDb.PluginRow row in _db.NewerPluginRows(source, target, plugin))
            {
                PluginRecord r = row.Record;
                if (_db.GetPluginRecord(target, plugin, r.Position)?.Record is { Deleted: false } old && old.Json != r.Json)
                    _db.BackupPluginRecord(old);
                PluginData d = PluginCodec.Decode(PluginCodec.Encode(new PluginRecord(target, plugin, r.Collection, r.Key,
                    r.Json, r.Updated, r.Deleted, id.Id, r.AuthorName), id.Priv));
                if (_db.PutPluginRecord(d.Record, PluginCodec.Digest(d.Record), d.Signature)) moved++;
            }
            tags.AddRange(_db.ApplyTags(_db.PluginTagState(source, plugin)
                .Select(t => new TagSync.Row(TagSync.Plugin, target + t.Id[32..], t.Tag, "", t.Updated, t.Deleted)).ToList()));
            _db.SetPluginMerged(source, target);
            if (_db.GetGroup(target) != null) Prefs.SetFlag(OwnDataIn + target);
        }
        if (moved > 0)
            LogStore.Log(TAG, "doplněk " + plugin + ": " + NetInfo.ShortId(source) + " → " + NetInfo.ShortId(target) + ", převedeno " + moved);
        return moved;
    }

    /// <summary>Má už zařízení s tímto nějakou sadu dat doplňku? Pak se mu místní data nenabízejí jako druhá sada.</summary>
    public bool PluginSharedWith(string pluginId, string peerId) => _db.GetGroups(2).Any(g =>
        PluginPeerAllowed(g.Id, peerId) && !_db.PluginSpaceMerged(g.Id) && _db.GetPluginIds(g.Id).Contains(pluginId));

    /// <summary>Uživatel souhlasil: dosavadní data doplňku se sloučí se sdíleným prostorem a doplněk ho začne používat.</summary>
    public void JoinPluginSpace(string pluginId, string spaceId)
    {
        var tags = new List<TagSync.Row>();
        lock (_mergeLock)
        {
            InstalledPlugin p = Plugins.Get(pluginId) ?? throw new InvalidOperationException(Lang.T("Doplněk není nainstalovaný"));
            string current = _db.PluginSpace(p.SpaceId);
            if (current != spaceId) MovePluginData(current, spaceId, pluginId, tags);
            Plugins.SetSpace(pluginId, spaceId);
        }
        SendMerged(new[] { spaceId }, tags);
        SchedulePluginMerge();
    }

    /// <summary>
    /// Pozvánka od mého zařízení se přijme sama, když je do prostoru doplňku jen mezi mými zařízeními, nebo do čehokoli,
    /// co tomuto zařízení dává sada. false = nabídnout v chatu
    /// (je tam někdo cizí, nebo ji uživatel už odmítl či z prostoru odešel).
    /// </summary>
    private bool AcceptOwnPluginInvite(Connection c, string sender, InviteData data, byte[] payload)
    {
        if (!OwnDevice(sender)) return false;
        string selfId = EnsureIdentity().Id;
        if (!SetGivesMe(Resolve(_db.DeviceSetRows()), data.Group.Id) && (data.Group.Kind != 2 || data.Members.Any(m => m.PeerId != selfId && m.Status != Protocol.MemberLeft && !OwnDevice(m.PeerId)))) return false;
        NotesOtuTom.Core.Data.GroupInvite? old = _db.GetGroupInvite(data.Group.Id);
        if (old != null && (old.State == InviteDeclined || old.State == InviteAccepted && data.Updated <= old.Updated)) return false;
        _db.PutGroupInvite(data.Group.Id, sender, old?.MsgId ?? "", data.Group.Name, data.Group.Kind, payload, data.Updated);
        _db.SetGroupInviteState(data.Group.Id, InviteAccepted);
        LogStore.Log(TAG, "pozvánka " + NetInfo.ShortId(data.Group.Id) + " od mého zařízení přijata");
        ApplyGroupInvite(data, c);
        return true;
    }

    /// <summary>
    /// Někdo nás odebral. Data skupiny zmizí, ale když doplněk odebralo jiné moje zařízení nebo se do prostoru sloučila i zdejší data,
    /// zůstane tu jejich samostatná kopie: jsou v nich i záznamy, které vznikly tady.
    /// </summary>
    private void DropGroup(DataGroup g, string? byPeer)
    {
        if (!g.PluginSpace())
        {
            _db.DeleteGroup(g.Id);
            return;
        }
        var tags = new List<TagSync.Row>();
        List<string> merged;
        lock (_mergeLock)
        {
            merged = _db.PluginSpacesIn(g.Id);
            string? copy = null;
            if (byPeer != null && (_db.MyDevice(byPeer) == 1 || Prefs.Flag(OwnDataIn + g.Id)) && !_db.PluginSpaceMerged(g.Id))
            {
                foreach (string plugin in _db.GetPluginIds(g.Id))
                {
                    if (Plugins.Get(plugin) is not { } p || _db.PluginSpace(p.SpaceId) != g.Id) continue;
                    copy = RandomId();
                    MovePluginData(g.Id, copy, plugin, tags);
                    Plugins.SetSpace(plugin, copy);
                }
            }
            _db.DeleteGroup(g.Id);
            if (copy != null) _db.SetPluginMerged(g.Id, copy); // otevřené okno zná ještě starý prostor
        }
        foreach (string s in merged)
        {
            if (_db.GetGroup(s) != null) LeaveGroup(s);
            else _db.DeleteGroup(s);
        }
        if (tags.Count > 0) ShareTags(tags, null);
    }
}
