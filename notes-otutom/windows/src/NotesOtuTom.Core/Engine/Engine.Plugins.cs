using System.IO;
using NotesOtuTom.Core.Net;
using NotesOtuTom.Core.Plugins;
using DataContact = NotesOtuTom.Core.Data.Contact;
using DataDb = NotesOtuTom.Core.Data.Db;
using DataGroup = NotesOtuTom.Core.Data.Group;
using DataMember = NotesOtuTom.Core.Data.Member;

namespace NotesOtuTom.Core.Engine;

// Data doplňků: ukládání, sdílení prostoru a synchronizace (vzor: Engine.java, oddíl „doplňky“).
public sealed partial class Engine
{
    private const long PluginMaxAhead = 24L * 3600 * 1000;
    private readonly object _pluginLock = new();
    /// <summary>Nainstalované doplňky.</summary>
    public NotesOtuTom.Core.Plugins.PluginStore Plugins { get; }
    /// <summary>Upozornění úkolů; zapojí je okno aplikace.</summary>
    public NotesOtuTom.Core.Tasks.TaskReminders? Reminders { get; set; }
    /// <summary>Server publikací (JwServerWork); zapojí ho okno aplikace.</summary>
    public JwServerJob? Publications { get; set; }
    /// <summary>První verze, která umí data doplňků.</summary>
    private const string PluginsSince = "0.9.10";

    /// <summary>Umí druhé zařízení doplňky? Dokud se neohlásí jeho verze, odpověď je ne.</summary>
    public bool SupportsPlugins(string peerId)
        => !AppInfo.VersionOlder(_db.GetContactAppVersion(peerId), PluginsSince);

    private void SendPluginInvites(string peerId)
    {
        foreach (DataGroup g in _db.GetGroups(2))
        {
            if (_db.GetMember(g.Id, peerId)?.Status == Protocol.MemberInvited)
                SendGroupInvite(g.Id, peerId);
        }
    }

    /// <summary>
    /// Začne sdílet prostor doplňku. Dosud místní záznamy zůstanou platné (id prostoru se nemění)
    /// a členové je dostanou po přijetí pozvánky.
    /// </summary>
    public DataGroup SharePluginSpace(string spaceId, string? name, List<string>? contactIds)
    {
        spaceId = _db.PluginSpace(spaceId);
        string n = name == null ? "" : name.Trim();
        if (n.Length == 0 || !CodecUtil.IsHex32(spaceId))
            throw new ArgumentException(Lang.T("Neplatný prostor doplňku"));
        if (_db.GetGroup(spaceId) != null)
            throw new InvalidOperationException(Lang.T("Prostor už se sdílí"));
        if (n.Length > Protocol.MaxGroupName)
            n = n[..Protocol.MaxGroupName];
        IdentityStore.Identity id = EnsureIdentity();
        long now = NowMillis();
        _db.UpsertGroup(new DataGroup(spaceId, n, Crypto.Random(32), id.Id, _prefs.Name(),
            now, null, 0, 0, 1, now, 2));
        _db.UpsertMember(new DataMember(spaceId, id.Id, _prefs.Name(), id.Pub, Protocol.MemberJoined, now));
        foreach (string pid in contactIds ?? new List<string>())
        {
            DataContact? ct = _db.GetContact(pid);
            if (ct == null || !ct.Accepted())
                continue;
            _db.UpsertMember(new DataMember(spaceId, pid, ct.Name, ct.Pub, Protocol.MemberInvited, now));
            SendGroupInvite(spaceId, pid);
        }
        Bus.Post(Bus.REFRESH, null);
        return _db.GetGroup(spaceId)!;
    }

    /// <summary>
    /// Uloží (nebo smaže) záznam doplňku a rozešle ho členům prostoru.
    /// Prostor bez skupiny je jen místní a nikam se neposílá.
    /// </summary>
    public PluginRecord SavePluginRecord(string spaceId, string pluginId, string collection,
        string key, string? json, bool deleted = false)
    {
        PluginRecord r = StorePluginRecord(spaceId, pluginId, collection, key, json, deleted, false)!;
        Bus.Post(Bus.REFRESH, null);
        return r;
    }

    /// <summary>
    /// Uloží už ověřené záznamy ze souboru, stejný klíč přepíše. Shodné záznamy vynechá,
    /// aby je opakované načtení znovu neposílalo. Vrací počet změněných.
    /// </summary>
    public int ImportPluginRecords(string spaceId, string pluginId, IEnumerable<NotesOtuTom.Core.Plugins.PluginImportRow> rows)
    {
        int changed = 0;
        try
        {
            foreach (NotesOtuTom.Core.Plugins.PluginImportRow x in rows)
                if (StorePluginRecord(spaceId, pluginId, x.Collection, x.Key, x.Json, false, true) != null) changed++;
        }
        finally
        {
            if (changed > 0) Bus.Post(Bus.REFRESH, null);
        }
        return changed;
    }

    /// <summary>null = skipSame a uložený záznam je stejný.</summary>
    private PluginRecord? StorePluginRecord(string spaceId, string pluginId, string collection,
        string key, string? json, bool deleted, bool skipSame)
    {
        spaceId = _db.PluginSpace(spaceId); // okno otevřené před sloučením zná ještě starý prostor
        IdentityStore.Identity id = EnsureIdentity();
        DataGroup? g = _db.GetGroup(spaceId);
        if (g != null)
        {
            DataMember? me = _db.GetMember(spaceId, id.Id);
            if (!g.PluginSpace() || me == null || me.Status != Protocol.MemberJoined)
                throw new InvalidOperationException(Lang.T("Nejste členem prostoru doplňku"));
        }
        PluginRecord r;
        byte[] payload;
        try
        {
            lock (_pluginLock)
            {
                DataDb.PluginRow? old = _db.GetPluginRecord(spaceId, pluginId, collection + "/" + key);
                if (skipSame && old is { Record.Deleted: false } && old.Record.Json == json) return null;
                long updated = Math.Max(NowMillis(), old == null ? 0 : old.Record.Updated + 1);
                payload = PluginCodec.Encode(new PluginRecord(spaceId, pluginId, collection, key,
                    json, updated, deleted, id.Id, _prefs.Name()), id.Priv);
                // Ukládá se přesně to, co uvidí ostatní (zkrácené jméno, UTF-8).
                PluginData d = PluginCodec.Decode(payload);
                r = d.Record;
                _db.PutPluginRecord(r, PluginCodec.Digest(r), d.Signature);
            }
        }
        catch (Exception e)
        {
            throw new InvalidOperationException(Lang.T("Záznam doplňku nelze uložit"), e);
        }
        if (g != null)
        {
            foreach (DataMember m in _db.GetMembers(spaceId))
            {
                if (m.Status == Protocol.MemberJoined && m.PeerId != id.Id)
                    SendEverywhere(m.PeerId, Protocol.PluginData, payload);
            }
        }
        return r;
    }

    /// <summary>Smaže data doplňku v tomto zařízení; ze sdíleného prostoru zároveň odejde, ostatním data zůstanou.</summary>
    public void DeletePluginSpace(string spaceId)
    {
        spaceId = _db.PluginSpace(spaceId);
        // I sloučené prostory: jinak by se smazaná data vrátila ze zálohy.
        foreach (string s in _db.PluginSpacesIn(spaceId).Append(spaceId))
        {
            if (_db.GetGroup(s) != null) LeaveGroup(s);
            else _db.DeleteGroup(s);
        }
    }

    /// <summary>Data nainstalovaného doplňku v jeho prostoru (podklad pro PluginRuntime).</summary>
    public NotesOtuTom.Core.Plugins.IPluginData PluginData(NotesOtuTom.Core.Plugins.InstalledPlugin p) => new PluginSpaceData(this, p);

    /// <summary>Podklad přehledu Doplňky: záznamy a štítky všech zapnutých doplňků.</summary>
    public NotesOtuTom.Core.Plugins.IPluginOverview PluginOverview() => new OverviewData(this);

    private sealed record OverviewData(Engine Owner) : NotesOtuTom.Core.Plugins.IPluginOverview
    {
        public IReadOnlyList<NotesOtuTom.Core.Plugins.InstalledPlugin> Plugins() => Owner.Plugins.List();
        public NotesOtuTom.Core.Plugins.IPluginData Data(NotesOtuTom.Core.Plugins.InstalledPlugin p) => Owner.PluginData(p);
        public string Revision() => Owner._db.PluginRevision();
    }

    private sealed record PluginSpaceData(Engine Owner, NotesOtuTom.Core.Plugins.InstalledPlugin P) : NotesOtuTom.Core.Plugins.IPluginData
    {
        private string Space => Owner._db.PluginSpace(P.SpaceId);

        public IEnumerable<NotesOtuTom.Core.Plugins.PluginEntry> All(string collection)
            => Owner._db.GetPluginCollection(Space, P.Package.Id, collection).Select(r =>
                new NotesOtuTom.Core.Plugins.PluginEntry(r.Record.Key, r.Record.Json, r.Record.Updated, r.Record.AuthorName));

        public string? Get(string collection, string key)
            => Owner._db.GetPluginRecord(Space, P.Package.Id, collection + "/" + key)?.Record is { Deleted: false } r ? r.Json : null;

        public void Put(string collection, string key, string? json)
            => Owner.SavePluginRecord(Space, P.Package.Id, collection, key, json, json == null);

        private string Scope(string collection) => NotesOtuTom.Core.Data.Db.PluginTagScope(Space, P.Package.Id, collection);

        public IReadOnlyDictionary<string, List<string>> Tags(string collection) => Owner._db.GetPluginTags(Scope(collection));

        public IReadOnlyList<TagList.Entry> TagEntries(string collection) => Owner._db.TagEntries(Scope(collection));

        public bool SetTag(string collection, IReadOnlyList<string> keys, string tag, bool on) => Owner._db.SetTag(Scope(collection), keys, tag, on);

        public void RenameTag(string from, string to) => Owner._db.ReplaceTag(from, to);

        public void AdoptTags(string collection, IReadOnlyDictionary<string, List<string>> tags, IReadOnlyList<string> names)
            => Owner._db.AdoptPluginTags(Scope(collection), tags, names);

        public string? Local(string key) => Owner.Plugins.GetLocal(P.Package.Id, key);

        public void SetLocal(string key, string? json)
        {
            Owner.Plugins.SetLocal(P.Package.Id, key, json);
            if (key == JwServer.LocalKey) Owner.Publications?.Changed();
        }

        public string Device() => Owner.Prefs.Name();
    }

    private bool PluginPeerAllowed(string spaceId, string? peerId)
    {
        DataGroup? g = _db.GetGroup(spaceId);
        if (g == null || peerId == null || !g.PluginSpace())
            return false;
        DataMember? me = _db.GetMember(spaceId, EnsureIdentity().Id);
        DataMember? peer = _db.GetMember(spaceId, peerId);
        return me != null && peer != null && me.Status == Protocol.MemberJoined
            && peer.Status == Protocol.MemberJoined;
    }

    private void SyncPlugins(Connection c)
    {
        foreach (DataGroup g in _db.GetGroups(2))
        {
            if (!PluginPeerAllowed(g.Id, c.PeerId)) continue;
            SyncPluginSpace(c, g.Id);
            SendPluginVersions(c, g.Id);
        }
        SchedulePluginMerge();
    }

    // ---------------- stejná verze doplňku na obou stranách ----------------

    private const int MaxPluginVersions = 50;

    /// <summary>Týká se doplněk prostoru? Cizí doplňky se protistraně neprozrazují.</summary>
    private bool PluginInSpace(InstalledPlugin p, string spaceId)
        => p.SpaceId == spaceId || _db.GetPluginIds(spaceId).Contains(p.Package.Id);

    private void SendPluginVersions(Connection c, string spaceId)
    {
        try
        {
            List<InstalledPlugin> here = Plugins.List().Where(p => PluginInSpace(p, spaceId)).Take(MaxPluginVersions).ToList();
            if (here.Count == 0) return;
            BufOut b = new BufOut(0).U8(1).Str(spaceId, 64).U16(here.Count);
            foreach (InstalledPlugin p in here)
                b.Str(p.Package.Id, Protocol.MaxPluginId).Str(p.Package.Version, 32);
            c.Send(Protocol.PluginVersions, CodecUtil.DropType(b.Finish()));
        }
        catch (Exception t)
        {
            LogStore.Warn(TAG, "verze doplňků", t);
        }
    }

    /// <summary>Po instalaci nebo aktualizaci doplňku: ať si o novější verzi řeknou i ostatní.</summary>
    public void AnnouncePlugins() => _ = Task.Run(() =>
    {
        SchedulePluginMerge();
        foreach (DataGroup g in _db.GetGroups(2))
        {
            foreach (DataMember m in _db.GetMembers(g.Id))
            {
                if (PluginPeerAllowed(g.Id, m.PeerId) && AnyConnection(m.PeerId) is { } c)
                    SendPluginVersions(c, g.Id);
            }
        }
    });

    private void HandlePluginVersions(Connection c, byte[] payload)
    {
        var input = new BufIn(payload);
        if (input.U8() != 1) return;
        string spaceId = input.Str(64);
        int n = input.U16();
        if (n > MaxPluginVersions || !PluginPeerAllowed(spaceId, c.PeerId)) return;
        for (int i = 0; i < n; i++)
        {
            string id = input.Str(Protocol.MaxPluginId), version = input.Str(32);
            InstalledPlugin? mine = Plugins.Get(id);
            if (mine != null && PluginPackage.CompareVersions(mine.Package.Version, version) >= 0) continue;
            c.Send(Protocol.PluginWant, CodecUtil.DropType(new BufOut(0).U8(1).Str(spaceId, 64)
                .Str(id, Protocol.MaxPluginId).Str(mine?.Package.Version ?? "", 32).Finish()));
        }
    }

    private void HandlePluginWant(Connection c, byte[] payload)
    {
        var input = new BufIn(payload);
        if (input.U8() != 1) return;
        string spaceId = input.Str(64), id = input.Str(Protocol.MaxPluginId), theirs = input.Str(32);
        input.RequireEnd();
        string? peerId = c.PeerId;
        if (peerId == null || !PluginPeerAllowed(spaceId, peerId)) return;
        InstalledPlugin? p = Plugins.Get(id);
        if (p == null || !PluginInSpace(p, spaceId)) return;
        string version = p.Package.Version, name = p.Package.Name;
        if (theirs.Length > 0 && PluginPackage.CompareVersions(theirs, version) >= 0) return;
        // Jednou pro každou verzi: kdo doplněk nechce, nedostává ho při každém spojení znovu.
        lock (_pluginLock)
        {
            string key = "plugin_sent:" + peerId + ":" + id + ":" + version;
            if (_prefs.Flag(key)) return;
            _prefs.SetFlag(key);
        }
        LogStore.Log(TAG, "doplněk " + id + ": " + NetInfo.ShortId(peerId) + " má "
            + (theirs.Length == 0 ? "nic" : theirs) + ", posílám " + version);
        _ = Task.Run(() =>
        {
            try
            {
                string tmp = TempFilePath("notesotutom-plugin-");
                byte[] zip = Plugins.PackageBytes(id);
                File.WriteAllBytes(tmp, zip);
                string file = string.Concat(name.Select(ch => "\\/:*?\"<>|".Contains(ch) ? '_' : ch))
                    + " " + version + PluginPackage.Extension;
                SendText(peerId, Lang.T("Doplněk {0} {1} ke sdíleným datům. Nainstalujete ho klepnutím na přílohu.", name, version), null,
                    new PreparedAttachment(tmp, file, "application/octet-stream", zip.Length));
            }
            catch (Exception t)
            {
                LogStore.Warn(TAG, "odeslání doplňku", t);
            }
        });
    }

    /// <summary>Pošle přehled známých verzí; protistrana doplní novější a o chybějící si řekne.</summary>
    private void SyncPluginSpace(Connection c, string spaceId)
    {
        try
        {
            foreach (string plugin in _db.GetPluginIds(spaceId))
            {
                string after = "";
                while (true)
                {
                    List<DataDb.PluginRow> page = _db.GetPluginPage(spaceId, plugin, after, Protocol.MaxPluginSync);
                    bool last = page.Count < Protocol.MaxPluginSync;
                    string until = last ? "" : page[^1].Record.Position;
                    var known = page.Select(r => new PluginKnown(r.Record.Position, r.Record.Updated, r.Digest)).ToList();
                    if (!c.Send(Protocol.PluginSyncRequest, PluginCodec.EncodeSync(
                            new PluginSync(spaceId, plugin, after, until, known))) || last)
                        break;
                    after = until;
                }
            }
        }
        catch (Exception t)
        {
            LogStore.Warn(TAG, "sync doplňků", t);
        }
    }

    private void HandlePluginSync(Connection c, byte[] payload)
    {
        PluginSync s = PluginCodec.DecodeSync(payload);
        DataMember? peer = _db.GetMember(s.SpaceId, c.PeerId ?? "");
        if (peer != null && peer.Status == Protocol.MemberLeft)
        {
            NoticeLeftMember(s.SpaceId, c.PeerId);
            return;
        }
        if (!PluginPeerAllowed(s.SpaceId, c.PeerId))
            return;
        var missing = s.Known.ToDictionary(k => k.Position, StringComparer.Ordinal);
        var mine = new List<PluginKnown>();
        bool want = false, whole = true, inside = true;
        string after = s.After;
        while (inside)
        {
            List<DataDb.PluginRow> page = _db.GetPluginPage(s.SpaceId, s.PluginId, after, Protocol.MaxPluginSync);
            foreach (DataDb.PluginRow r in page)
            {
                string pos = r.Record.Position;
                if (!s.Covers(pos))
                {
                    inside = false;
                    break;
                }
                if (mine.Count < Protocol.MaxPluginSync)
                    mine.Add(new PluginKnown(pos, r.Record.Updated, r.Digest));
                else
                    whole = false;
                int cmp = missing.Remove(pos, out PluginKnown? k)
                    ? PluginCodec.Compare(r.Record.Updated, r.Digest, k.Updated, k.Digest)
                    : 1;
                if (cmp > 0 && !c.Send(Protocol.PluginData, PluginCodec.EncodePayload(r.Record, r.Signature)))
                    return;
                if (cmp < 0)
                    want = true;
            }
            if (page.Count < Protocol.MaxPluginSync)
                break;
            after = page[^1].Record.Position;
        }
        // Protistrana má něco novějšího: pošleme jí svůj stav téhož úseku.
        // Ta už novější data od nás nečeká (odešla výše), takže výměna skončí.
        if (want || missing.Count > 0)
        {
            string until = whole ? s.Until : mine[^1].Position;
            c.Send(Protocol.PluginSyncRequest, PluginCodec.EncodeSync(
                new PluginSync(s.SpaceId, s.PluginId, s.After, until, mine)));
            if (!whole)
                SyncPluginSpace(c, s.SpaceId);
        }
    }

    /// <summary>
    /// Sdílený prostor s daty doplňku, když doplněk ukazuje jiný a ten s nikým nesdílí (nebo je prázdný).
    /// Přijetím pozvánky data dorazí, ale doplněk by dál ukazoval svůj dosavadní prostor. null = nic.
    /// </summary>
    public DataGroup? OtherPluginSpace(string spaceId, string pluginId)
    {
        spaceId = _db.PluginSpace(spaceId);
        string selfId = EnsureIdentity().Id;
        if (_db.HasPluginData(spaceId, pluginId) && _db.GetGroup(spaceId) != null
            && _db.GetMembers(spaceId).Any(m => m.PeerId != selfId && m.Status == Protocol.MemberJoined))
            return null;
        return _db.GetGroups(2).FirstOrDefault(g => g.Id != spaceId && !_db.PluginSpaceMerged(g.Id)
            && _db.GetMember(g.Id, selfId)?.Status == Protocol.MemberJoined
            && _db.HasPluginData(g.Id, pluginId));
    }

    private void HandlePluginData(Connection c, byte[] payload)
    {
        PluginData d = PluginCodec.Decode(payload);
        PluginRecord r = d.Record;
        if (!PluginPeerAllowed(r.SpaceId, c.PeerId))
            return;
        // Záznamy člena, který odešel, platí dál – předává je některý ze zbylých členů.
        DataMember? author = _db.GetMember(r.SpaceId, r.AuthorId);
        if (author?.Pub == null || author.Status == Protocol.MemberInvited)
            return;
        using var pub = Crypto.DecodePublic(author.Pub);
        if (!PluginCodec.Verify(d, pub))
        {
            LogStore.Log(TAG, "neplatný podpis záznamu doplňku od " + NetInfo.ShortId(c.PeerId));
            return;
        }
        // Čas daleko v budoucnosti by navždy přebil všechny další úpravy.
        if (r.Updated > NowMillis() + PluginMaxAhead)
        {
            LogStore.Log(TAG, "záznam doplňku s časem v budoucnosti od " + NetInfo.ShortId(c.PeerId));
            return;
        }
        bool changed;
        lock (_pluginLock)
            changed = _db.PutPluginRecord(r, PluginCodec.Digest(r), d.Signature);
        if (!changed) return;
        if (!_settledSpaces.Contains(r.SpaceId)) SchedulePluginMerge();
        Bus.Post(Bus.REFRESH, null);
    }
}
