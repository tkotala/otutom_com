using NotesOtuTom.Core.Net;
using DataContact = NotesOtuTom.Core.Data.Contact;

namespace NotesOtuTom.Core.Engine;

// Společné potvrzení sestavy sady (0.9.55), vzor: Engine.java, oddíl „sestava sady“; popis spec/09-sady-zarizeni.md.
// Řádky device_sets jsou jen potvrzený stav; co se teprve navrhuje, je jen v záznamech SetRoster.
public sealed partial class Engine
{
    /// <summary>První verze, která umí sestavu potvrdit.</summary>
    public const string RosterSince = "0.9.55";
    private readonly object _rosterLock = new();

    /// <summary>Kde sada je: platí, čeká na ostatní, čeká na toto zařízení, někdo odmítl, můj návrh přebil jiný.</summary>
    public enum SetStep { Valid, Waiting, NeedsMe, Declined, Lost }

    /// <summary>Stav člena sestavy.</summary>
    public enum MemberStep { Confirmed, Waiting, Declined, NeedsUpdate }

    /// <summary>Added = nově ho přidává návrh.</summary>
    public sealed record RosterMember(string Id, string Name, MemberStep Step, bool Added);

    /// <summary>Sestava sady pro obrazovku. Own = smím ji měnit; cizí sadu jde jen potvrdit nebo opustit. Inside = toto zařízení v ní už je, nebo s ní souhlasilo.</summary>
    public sealed record RosterInfo(string Set, string Name, bool Own, SetStep Step, List<RosterMember> Members, List<string> Shares, bool Inside)
    {
        /// <summary>Patří na kartu nahoře: něco se čeká. Odmítnutý návrh cizí sady řeší jen ten, kdo ji spravuje.</summary>
        public bool Open => Step != SetStep.Valid && (Own || Step != SetStep.Declined);
    }

    private bool SharesRoster(string? peerId) => peerId != null && _db.GetContact(peerId)?.Accepted() == true
        && !AppInfo.VersionOlder(_db.GetContactAppVersion(peerId), RosterSince);

    /// <summary>Zařízení, která smějí měnit moje sady: toto, označená navzájem a potvrzená v Moje zařízení.</summary>
    private HashSet<string> TrustedMine()
    {
        string self = EnsureIdentity().Id;
        var mine = new HashSet<string>(MineSince().Keys, StringComparer.Ordinal) { self };
        SetRoster.State s = SetRoster.Evaluate(_db.RosterItems(DeviceSets.Mine));
        if (s.Members.Contains(self)) mine.UnionWith(s.Members);
        return mine;
    }

    private bool HasSetRow(string set) => _db.DeviceSetRows().Any(r => r.Kind == DeviceSets.Set && r.SetId == set && !r.Deleted);

    /// <summary>Moje sada (cizí je jen ta, kterou založil někdo jiný a jsem v ní členem).</summary>
    private bool OwnSet(string set, IReadOnlyCollection<SetRoster.Item> items)
    {
        if (set == DeviceSets.Mine || HasSetRow(set)) return true;
        string self = EnsureIdentity().Id;
        HashSet<string> trusted = TrustedMine();
        return items.Any(i => i.Type == SetRoster.Doc && (i.Owns(self) || trusted.Contains(i.Signer)));
    }

    /// <summary>Potvrzení členové sad: sada → zařízení. Co tu není, nikoho nezve.</summary>
    private Dictionary<string, SortedSet<string>> ConfirmedSets() => _db.RosterSets()
        .Select(s => (Set: s, State: SetRoster.Evaluate(_db.RosterItems(s))))
        .Where(s => s.State.Valid != null && (s.Set != DeviceSets.Mine || s.State.Members.Contains(EnsureIdentity().Id)))
        .ToDictionary(s => s.Set, s => s.State.Members, StringComparer.Ordinal);

    private SetRoster.Item SignItem(SetRoster.Item i)
    {
        IdentityStore.Identity me = EnsureIdentity();
        return SetRoster.Signed(i, data => Crypto.Sign(me.Priv, data));
    }

    private SetRoster.Item AnswerItem(SetRoster.Item doc, bool yes)
    {
        IdentityStore.Identity me = EnsureIdentity();
        return SignItem(new SetRoster.Item { Type = yes ? SetRoster.Yes : SetRoster.No, Set = doc.Set, Rev = doc.Rev, Hash = doc.Hash, Signer = me.Id, Pub = me.Pub });
    }

    private SetRoster.Item OutItem(string set, string target, long rev)
    {
        IdentityStore.Identity me = EnsureIdentity();
        return SignItem(new SetRoster.Item { Type = SetRoster.Out, Set = set, Rev = rev, Target = target, Signer = me.Id, Pub = me.Pub });
    }

    private SetRoster.Item InfoItem(string set, string name)
    {
        IdentityStore.Identity me = EnsureIdentity();
        long last = _db.RosterItems(set).Where(i => i.Type == SetRoster.Info).Select(i => i.Rev).DefaultIfEmpty(0).Max();
        List<string> shares = Resolve(_db.DeviceSetRows()).Where(r => r.Kind == DeviceSets.Share && r.SetId == set && !r.Deleted)
            .Select(r => r.Id).Distinct().Select(g => _db.GetGroup(g)?.Name ?? "").Where(n => n.Length > 0)
            .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).Take(SetRoster.MaxShares).ToList();
        return SignItem(new SetRoster.Item { Type = SetRoster.Info, Set = set, Rev = Math.Max(NowMillis(), last + 1), Name = name, Shares = shares, Signer = me.Id, Pub = me.Pub });
    }

    /// <summary>Zapíše návrh sestavy; koho neznám klíč, toho navrhnout nejde. yes = uživatel ho tu právě uložil.</summary>
    private bool Propose(string set, string name, IEnumerable<string> ids, bool yes, long at)
    {
        IdentityStore.Identity me = EnsureIdentity();
        List<SetRoster.Item> items = _db.RosterItems(set);
        SetRoster.State s = SetRoster.Evaluate(items);
        var known = new Dictionary<string, SetRoster.Device>(StringComparer.Ordinal);
        foreach (SetRoster.Item d in items) foreach (SetRoster.Device m in d.Members) known[m.Id] = m;
        var members = new List<SetRoster.Device>();
        foreach (string id in ids.Distinct().OrderBy(i => i, StringComparer.Ordinal))
        {
            DataContact? ct = _db.GetContact(id);
            byte[]? pub = id == me.Id ? me.Pub : ct?.Pub ?? known.GetValueOrDefault(id)?.Pub;
            if (pub == null) return false;
            string name1 = id == me.Id ? _prefs.Name() : ct?.Name ?? known.GetValueOrDefault(id)?.Name ?? "";
            members.Add(new SetRoster.Device(id, name1, pub, !s.Members.Contains(id)));
        }
        if (members.Count is 0 or > SetRoster.MaxMembers) return false;
        SetRoster.Item doc = SignItem(new SetRoster.Item
        {
            Type = SetRoster.Doc, Set = set, Rev = s.Top + 1, Base = s.Valid?.Rev ?? 0, Name = name, At = at, Members = members,
            Owners = set == DeviceSets.Mine ? new() : TrustedMine().OrderBy(i => i, StringComparer.Ordinal).Take(SetRoster.MaxMembers).ToList(),
            Signer = me.Id, Pub = me.Pub,
        });
        var add = new List<SetRoster.Item> { doc };
        if (yes && doc.Has(me.Id)) add.Add(AnswerItem(doc, true));
        if (set != DeviceSets.Mine) add.Add(InfoItem(set, name));
        LogStore.Log(TAG, "sestava " + set[..4] + ": návrh " + doc.Rev + ", členů " + members.Count);
        return PutItems(set, add);
    }

    /// <summary>Přidá záznamy a zahodí překonané; true = něco se změnilo.</summary>
    private bool PutItems(string set, IEnumerable<SetRoster.Item> add)
    {
        List<SetRoster.Item> old = _db.RosterItems(set);
        Dictionary<string, SetRoster.Item> all = old.ToDictionary(i => i.Pos(), StringComparer.Ordinal);
        foreach (SetRoster.Item i in add) if (!all.TryGetValue(i.Pos(), out SetRoster.Item? o) || SetRoster.Beats(i, o)) all[i.Pos()] = i;
        List<SetRoster.Item> now = SetRoster.Prune(all.Values.ToList());
        if (now.Count > SetRoster.MaxItems || SetRoster.Sum(now) == SetRoster.Sum(old) && now.Count == old.Count) return false;
        _db.ReplaceRosterItems(set, now);
        return true;
    }

    // ---------------- pro obrazovku ----------------

    private string RosterName(string set, IReadOnlyCollection<SetRoster.Item> items, SetRoster.State s) => set == DeviceSets.Mine ? Lang.T("Moje zařízení")
        : _db.DeviceSetRows().FirstOrDefault(r => r.Kind == DeviceSets.Set && r.SetId == set && !r.Deleted)?.Name
            ?? items.FirstOrDefault(i => i.Type == SetRoster.Info)?.Name ?? (s.Pending ?? s.Valid)?.Name ?? "";

    /// <summary>Sestavy, kterých se toto zařízení týká; cizí i ty, které ještě neplatí.</summary>
    public List<RosterInfo> GetRosters()
    {
        string self = EnsureIdentity().Id;
        var all = new List<RosterInfo>();
        foreach (string set in _db.RosterSets())
        {
            List<SetRoster.Item> items = _db.RosterItems(set);
            SetRoster.State s = SetRoster.Evaluate(items);
            bool own = OwnSet(set, items);
            if (s.Ended || s.Valid == null && s.Pending == null || !(own && set != DeviceSets.Mine) && !s.Members.Contains(self) && !s.Proposed.Contains(self)) continue;
            SortedSet<string>? lost = SetRoster.Lost(items, s, self);
            SetStep step = s.Pending == null ? lost != null ? SetStep.Lost : SetStep.Valid : s.Declined ? SetStep.Declined
                : s.Proposed.Contains(self) && !s.Answers.ContainsKey(self) ? SetStep.NeedsMe : SetStep.Waiting;
            SetRoster.Item doc = (s.Pending ?? s.Valid)!;
            List<RosterMember> members = (s.Pending != null ? s.Proposed : s.Members).Select(id => new RosterMember(id,
                id == self ? _prefs.Name() : _db.GetContact(id)?.Name ?? doc.Members.First(m => m.Id == id).Name,
                s.Pending == null ? MemberStep.Confirmed : s.Answers.TryGetValue(id, out bool yes) ? yes ? MemberStep.Confirmed : MemberStep.Declined
                    : id != self && _db.GetContact(id) != null && _db.GetContactAppVersion(id) is { Length: > 0 } v && AppInfo.VersionOlder(v, RosterSince)
                        ? MemberStep.NeedsUpdate : MemberStep.Waiting,
                s.Pending != null && !s.Members.Contains(id))).ToList();
            all.Add(new RosterInfo(set, RosterName(set, items, s), own, step, members, items.FirstOrDefault(i => i.Type == SetRoster.Info)?.Shares ?? new(),
                s.Members.Contains(self) || s.Answers.TryGetValue(self, out bool agreed) && agreed));
        }
        return all;
    }

    /// <summary>Mění se s každou změnou sad i jejich potvrzení; pro překreslení otevřené obrazovky.</summary>
    public string SetsRevision()
    {
        long sum = DeviceSets.Sum(_db.DeviceSetRows());
        foreach (string set in _db.RosterSets()) sum = unchecked(sum * 31 + SetRoster.Sum(_db.RosterItems(set)));
        return sum.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Čeká některá sada na krok na tomto zařízení?</summary>
    public bool SetNeedsMe() => GetRosters().Any(r => r.Step is SetStep.NeedsMe or SetStep.Lost || r.Step == SetStep.Declined && r.Own);

    /// <summary>Zařízení sady i s těmi, která teprve čekají na potvrzení.</summary>
    private HashSet<string> Shown(string set)
    {
        SetRoster.State s = SetRoster.Evaluate(_db.RosterItems(set));
        var ids = new HashSet<string>(s.Members.Concat(s.Proposed), StringComparer.Ordinal);
        if (set == DeviceSets.Mine) ids.UnionWith(MineSince().Keys);
        else ids.UnionWith(_db.DeviceSetRows().Where(r => r.Kind == DeviceSets.Device && r.SetId == set && !r.Deleted).Select(r => r.Id));
        return ids;
    }

    private RosterInfo? RosterOf(string set) => GetRosters().FirstOrDefault(r => r.Set == set);

    /// <summary>
    /// Uložená sada: odebraná zařízení hned pryč, nová se navrhnou všem. shown = co uživatel viděl před úpravou.
    /// V Moje zařízení se nové navrhne, až si ho obě strany označí (ProposeMissing).
    /// </summary>
    private void SaveRoster(string set, string name, ICollection<string>? devices, HashSet<string> shown, bool info, bool delete)
    {
        lock (_rosterLock)
        {
            bool known = _db.RosterItems(set).Any(i => i.Type == SetRoster.Doc);
            if (delete)
            {
                if (known) PutItems(set, new[] { OutItem(set, SetRoster.Everyone, SetRoster.Evaluate(_db.RosterItems(set)).Top) });
            }
            else
            {
                if (devices != null) RemoveFromRoster(set, shown.Where(id => !devices.Contains(id) && (set != DeviceSets.Mine || id != EnsureIdentity().Id)).ToList());
                if (set != DeviceSets.Mine && devices != null && (devices.Any(id => !shown.Contains(id)) || !known && devices.Count > 0))
                    Propose(set, name, devices, true, NextSetTime(_db.DeviceSetRows()));
                else if (known && info && set != DeviceSets.Mine) PutItems(set, new[] { InfoItem(set, name) });
            }
            SettleRoster(set);
        }
        AfterRoster(new[] { set }, null);
    }

    /// <summary>Odpověď uživatele na čekající návrh.</summary>
    public void AnswerSet(string set, bool yes)
    {
        lock (_rosterLock)
        {
            SetRoster.State s = SetRoster.Evaluate(_db.RosterItems(set));
            string self = EnsureIdentity().Id;
            if (s.Pending == null || !s.Proposed.Contains(self) || s.Answers.ContainsKey(self)) return;
            PutItems(set, new[] { AnswerItem(s.Pending, yes) });
            SettleRoster(set);
        }
        AfterRoster(new[] { set }, null);
    }

    /// <summary>Odmítnutý nebo přebitý návrh znovu všem.</summary>
    public void ProposeSetAgain(string set)
    {
        lock (_rosterLock)
        {
            List<SetRoster.Item> items = _db.RosterItems(set);
            SetRoster.State s = SetRoster.Evaluate(items);
            IEnumerable<string> ids = s.Members.Concat(s.Proposed).Concat(SetRoster.Lost(items, s, EnsureIdentity().Id) ?? new());
            if (!Propose(set, RosterName(set, items, s), ids, true, NextSetTime(_db.DeviceSetRows()))) return;
            SettleRoster(set);
        }
        AfterRoster(new[] { set }, null);
    }

    /// <summary>Zahodí návrh: koho přidával, ten v sadě nebude.</summary>
    public void DropProposal(string set)
    {
        lock (_rosterLock)
        {
            List<SetRoster.Item> items = _db.RosterItems(set);
            SetRoster.State s = SetRoster.Evaluate(items);
            IEnumerable<string> lost = SetRoster.Lost(items, s, EnsureIdentity().Id) ?? new();
            RemoveFromRoster(set, s.Proposed.Except(s.Members).ToList());
            PutItems(set, lost.Select(id => OutItem(set, id, s.Top)));
            SettleRoster(set);
        }
        AfterRoster(new[] { set }, null);
    }

    /// <summary>Toto zařízení ze sady odejde. Co už má sdílené, mu zůstane.</summary>
    public void LeaveSet(string set)
    {
        lock (_rosterLock)
        {
            RemoveFromRoster(set, new[] { EnsureIdentity().Id });
            SettleRoster(set);
        }
        AfterRoster(new[] { set }, null);
    }

    /// <summary>Odebrání platí hned a žádné potvrzení nepotřebuje, ani toho odebraného.</summary>
    private void RemoveFromRoster(string set, IReadOnlyCollection<string> ids)
    {
        SetRoster.State s = SetRoster.Evaluate(_db.RosterItems(set));
        List<SetRoster.Item> outs = ids.Where(id => s.Members.Contains(id) || s.Proposed.Contains(id)).Select(id => OutItem(set, id, s.Top)).ToList();
        if (outs.Count == 0) return;
        PutItems(set, outs);
        if (set == DeviceSets.Mine) Unmark(outs.Select(o => o.Target));
    }

    /// <summary>Kdo z Moje zařízení vypadl, přestane být označený i tady; vypadlo-li toto, zruší se všechna označení ze sestavy.</summary>
    private void Unmark(IEnumerable<string> gone)
    {
        HashSet<string> ids = gone.ToHashSet(StringComparer.Ordinal);
        if (ids.Contains(EnsureIdentity().Id))
            foreach (SetRoster.Item d in _db.RosterItems(DeviceSets.Mine)) ids.UnionWith(d.Members.Select(m => m.Id));
        foreach (string id in ids)
        {
            if (_db.GetContact(id) == null || _db.MyDevice(id) != 1) continue;
            _db.SetMyDevice(id, false);
            foreach (Connection c in AllConnections(id)) SendMyDevice(c);
        }
    }

    // ---------------- přijetí a důsledky ----------------

    private void StartSetRoster(Connection c)
    {
        if (SharesRoster(c.PeerId)) c.Send(Protocol.SetRoster, SetRoster.EncodeSum(SetRoster.Sum(RosterFor(c.PeerId!))));
    }

    private List<SetRoster.Item> RosterFor(string peerId) => _db.RosterSets().SelectMany(s => RosterFor(s, peerId)).ToList();

    /// <summary>Moje další zařízení zná pojmenované sady celé, i když v nich není; ostatní jen sestavy, kterých se týkají.</summary>
    private List<SetRoster.Item> RosterFor(string set, string peerId)
    {
        List<SetRoster.Item> items = _db.RosterItems(set);
        return set != DeviceSets.Mine && OwnDevice(peerId) && OwnSet(set, items) ? items : SetRoster.For(items, peerId);
    }

    private static void SendRoster(Connection c, List<SetRoster.Item> items)
    {
        foreach (IGrouping<string, SetRoster.Item> set in items.GroupBy(i => i.Set))
            if (!c.Send(Protocol.SetRoster, SetRoster.EncodeItems(set.ToList()))) return;
    }

    private void HandleSetRoster(Connection c, byte[] payload)
    {
        if (!SharesRoster(c.PeerId)) return;
        string peer = c.PeerId!;
        (long sum, List<SetRoster.Item>? got) = SetRoster.Decode(payload);
        if (got == null)
        {
            List<SetRoster.Item> all = RosterFor(peer);
            if (SetRoster.Sum(all) != sum) SendRoster(c, all);
            return;
        }
        var changed = new List<string>();
        foreach (IGrouping<string, SetRoster.Item> set in got.Where(SetRoster.Verify).GroupBy(i => i.Set))
            lock (_rosterLock)
            {
                if (ReceiveRoster(set.Key, set.ToList(), peer, c))
                {
                    SettleRoster(set.Key);
                    changed.Add(set.Key);
                }
            }
        if (changed.Count > 0) AfterRoster(changed, peer);
    }

    /// <summary>Vezme jen to, co smí odesílatel nebo podepsaný tvrdit; true = něco nového.</summary>
    internal bool ReceiveRoster(string set, List<SetRoster.Item> got, string from, Connection? c)
    {
        string self = EnsureIdentity().Id;
        List<SetRoster.Item> old = _db.RosterItems(set);
        HashSet<string> trusted = TrustedMine();
        List<SetRoster.Item> docs = old.Where(i => i.Type == SetRoster.Doc).ToList();
        bool foreign = !OwnSet(set, old) && !got.Any(i => i.Type == SetRoster.Doc && (i.Owns(self) || trusted.Contains(i.Signer)));
        bool Owner(string id) => foreign ? docs.Any(d => d.Owns(id)) : trusted.Contains(id) || trusted.Contains(from) && docs.Any(d => d.Owns(id));
        var take = new List<SetRoster.Item>();
        foreach (SetRoster.Item d in got.Where(i => i.Type == SetRoster.Doc && docs.All(o => o.Hash != i.Hash)).OrderBy(i => i.Rev))
        {
            if (!d.Has(self) && !d.Owns(self) && (foreign || set == DeviceSets.Mine)) continue;
            // Sestavu cizí sady smí změnit jen její vlastník, nebo ji musel aspoň jeden potvrdit.
            bool ok = foreign ? docs.Count == 0 || Owner(d.Signer) || got.Any(a => a.Type == SetRoster.Yes && a.Hash == d.Hash && Owner(a.Signer))
                : trusted.Contains(d.Signer) || trusted.Contains(from);
            if (!ok) continue;
            docs.Add(d);
            take.Add(d);
        }
        take.AddRange(got.Where(i => i.Type is SetRoster.Yes or SetRoster.No && docs.Any(d => d.Hash == i.Hash && d.Has(i.Signer))));
        List<SetRoster.Item> outs = got.Where(i => i.Type == SetRoster.Out && docs.Any(d => d.Has(i.Target) || i.Target == SetRoster.Everyone)
            && (i.Signer == i.Target || Owner(i.Signer))).ToList();
        take.AddRange(outs);
        // Moje zařízení, které cizí členové ještě neznají: odebrání za něj potvrdí i tohle.
        if (!foreign && set != DeviceSets.Mine)
            foreach (SetRoster.Item o in outs.Where(o => o.Signer != o.Target && !docs.Any(d => d.Owns(o.Signer)) && docs.Any(d => d.Owns(self))
                && !old.Any(x => x.Type == SetRoster.Out && x.Target == o.Target && x.Rev >= o.Rev)).ToList()) take.Add(OutItem(set, o.Target, o.Rev));
        if (docs.Count > 0) take.AddRange(got.Where(i => i.Type == SetRoster.Info && Owner(i.Signer)));
        SetRoster.State s = SetRoster.Evaluate(old);
        // Odebrané zařízení bylo dlouho mimo a drží starou sestavu: řekne se mu to.
        if (c != null && !foreign && s.Valid != null && got.Any(i => i.Type == SetRoster.Doc && i.Rev < s.Valid.Rev && i.Has(from))
            && !old.Any(i => i.Type == SetRoster.Doc && i.Has(from))) SendRoster(c, new List<SetRoster.Item> { OutItem(set, from, s.Valid.Rev) });
        if (take.Count == 0 || !PutItems(set, take)) return false;
        if (set == DeviceSets.Mine)
        {
            HashSet<string> had = old.Where(i => i.Type == SetRoster.Out).Select(i => i.Target + "/" + i.Rev).ToHashSet();
            List<SetRoster.Item> now = _db.RosterItems(set);
            SetRoster.State after = SetRoster.Evaluate(now);
            Unmark(outs.Where(o => !had.Contains(o.Target + "/" + o.Rev) && !after.Members.Contains(o.Target) && !after.Proposed.Contains(o.Target)).Select(o => o.Target));
        }
        return true;
    }

    /// <summary>Souhlas bez dotazu, kde není o čem rozhodovat, a řádky sad podle potvrzené sestavy.</summary>
    private void SettleRoster(string set)
    {
        string self = EnsureIdentity().Id;
        List<SetRoster.Item> items = _db.RosterItems(set);
        SetRoster.State s = SetRoster.Evaluate(items);
        IEnumerable<string> marked = set == DeviceSets.Mine ? _db.GetContacts().Where(ct => ct.Accepted() && _db.MyDevice(ct.Id) == 1).Select(ct => ct.Id) : Array.Empty<string>();
        if (SetRoster.AutoYes(items, s, self, marked) && PutItems(set, new[] { AnswerItem(s.Pending!, true) }))
        {
            items = _db.RosterItems(set);
            s = SetRoster.Evaluate(items);
        }
        if (set == DeviceSets.Mine)
        {
            if (!s.Members.Contains(self)) return;
            Dictionary<string, long> before = MineSince();
            foreach (string id in s.Members)
                if (id != self && _db.GetContact(id)?.Accepted() == true && _db.MyDevice(id) != 1)
                {
                    _db.SetMyDevice(id, true);
                    foreach (Connection c in AllConnections(id)) SendMyDevice(c);
                }
            KeepDirect(before);
            return;
        }
        if (!OwnSet(set, items)) return;
        List<DeviceSets.Row> raw = _db.DeviceSetRows(), rows = new();
        List<DeviceSets.Row> live = raw.Where(r => r.SetId == set && !r.Deleted).ToList();
        long at = NextSetTime(raw);
        if (s.Ended) rows.AddRange(live.Where(r => r.Kind == DeviceSets.Set).Select(r => r with { Updated = at, Deleted = true }));
        else
        {
            if (s.Valid != null)
            {
                if (live.All(r => r.Kind != DeviceSets.Set)) rows.Add(new DeviceSets.Row(DeviceSets.Set, set, "", RosterName(set, items, s), Newer(raw, DeviceSets.Set, set, "", s.Valid.At), false));
                foreach (string id in s.Members)
                    if (live.All(r => r.Kind != DeviceSets.Device || r.Id != id))
                        rows.Add(new DeviceSets.Row(DeviceSets.Device, set, id, id == self ? _prefs.Name() : _db.GetContact(id)?.Name ?? s.Valid.Members.First(m => m.Id == id).Name,
                            Newer(raw, DeviceSets.Device, set, id, s.Valid.At), false));
            }
            HashSet<string> outs = items.Where(i => i.Type == SetRoster.Out).Select(i => i.Target).ToHashSet(StringComparer.Ordinal);
            rows.AddRange(live.Where(r => r.Kind == DeviceSets.Device && outs.Contains(r.Id) && !s.Members.Contains(r.Id) && !s.Proposed.Contains(r.Id))
                .Select(r => r with { Updated = at, Deleted = true }));
        }
        if (rows.Count == 0) return;
        Dictionary<string, long> mine = MineSince();
        rows.AddRange(DirectRows(raw, mine, Merged(raw, rows), mine));
        ShareSetRows(_db.PutDeviceSetRows(rows), null);
    }

    /// <summary>Čas z návrhu, aby ho všechna moje zařízení zapsala stejně; dřívější smazání řádku musí přebít.</summary>
    private static long Newer(List<DeviceSets.Row> raw, char kind, string set, string id, long at) =>
        Math.Max(at, raw.Where(r => r.Kind == kind && r.SetId == set && r.Id == id).Select(r => r.Updated + 1).DefaultIfEmpty(0).Max());

    /// <summary>Pošle změněné sady všem připojeným, kterých se týkají, a upozorní na krok, který čeká tady.</summary>
    private void AfterRoster(IReadOnlyCollection<string> sets, string? from)
    {
        foreach (DataContact ct in _db.GetContacts())
        {
            if (!SharesRoster(ct.Id) || AnyConnection(ct.Id) is not { } c) continue;
            foreach (string set in sets)
                if (RosterFor(set, ct.Id) is { Count: > 0 } items) SendRoster(c, items);
        }
        foreach (RosterInfo r in GetRosters().Where(r => sets.Contains(r.Set))) NotifyRoster(r);
        SchedulePluginMerge();
        Bus.Post(Bus.REFRESH, null);
    }

    /// <summary>Jedno upozornění na jeden návrh: tady je potřeba potvrdit, nebo můj návrh někdo odmítl.</summary>
    private void NotifyRoster(RosterInfo r)
    {
        SetRoster.Item? doc = SetRoster.Evaluate(_db.RosterItems(r.Set)).Pending;
        if (doc == null || r.Step != SetStep.NeedsMe && (r.Step != SetStep.Declined || doc.Signer != EnsureIdentity().Id)) return;
        if (!_db.NoteOnce("roster:" + r.Set, doc.Hash + (r.Step == SetStep.Declined ? ":no" : ""))) return;
        string who = string.Join(", ", r.Members.Where(m => r.Step == SetStep.Declined ? m.Step == MemberStep.Declined : m.Added && m.Id != EnsureIdentity().Id).Select(m => m.Name));
        try
        {
            _notifier?.SetStep(Lang.T("Sada {0}", r.Name), r.Step == SetStep.Declined ? Lang.T("Odmítl: {0}", who)
                : who.Length > 0 ? Lang.T("Přibude: {0}. Potvrďte to v sekci Zařízení.", who) : Lang.T("Potvrďte to v sekci Zařízení."));
        }
        catch (Exception t)
        {
            LogStore.Warn(TAG, "upozornění na sadu", t);
        }
    }

    /// <summary>Návrhy, které vznikají samy: starší sady bez sestavy a spojení mých zařízení.</summary>
    private void ProposeMissing()
    {
        var changed = new List<string>();
        lock (_rosterLock)
        {
            string self = EnsureIdentity().Id;
            List<DeviceSets.Row> raw = _db.DeviceSetRows();
            foreach (DeviceSets.Row set in raw.Where(r => r.Kind == DeviceSets.Set && !r.Deleted))
            {
                if (_db.RosterItems(set.SetId).Any(i => i.Type == SetRoster.Doc)) continue;
                List<string> ids = raw.Where(r => r.Kind == DeviceSets.Device && r.SetId == set.SetId && !r.Deleted).Select(r => r.Id).ToList();
                if (ids.Count == 0 || !Propose(set.SetId, set.Name, ids, false, set.Updated)) continue;
                SettleRoster(set.SetId);
                changed.Add(set.SetId);
            }
            List<SetRoster.Item> items = _db.RosterItems(DeviceSets.Mine);
            if (SetRoster.Union(items, SetRoster.Evaluate(items), self, MineSince().Keys) is { } want
                && Propose(DeviceSets.Mine, "", want, false, NowMillis()))
            {
                SettleRoster(DeviceSets.Mine);
                changed.Add(DeviceSets.Mine);
            }
        }
        if (changed.Count > 0) AfterRoster(changed, null);
    }

    /// <summary>Změna sady ze starší verze, která sestavu neumí: odebrání se podepíše, přidání navrhne.</summary>
    private void RosterFromOldRows(List<DeviceSets.Row> changed)
    {
        var sets = new List<string>();
        lock (_rosterLock)
        {
            foreach (IGrouping<string, DeviceSets.Row> g in changed.Where(r => r.Kind is DeviceSets.Set or DeviceSets.Device).GroupBy(r => r.SetId))
            {
                List<SetRoster.Item> items = _db.RosterItems(g.Key);
                if (!items.Any(i => i.Type == SetRoster.Doc)) continue;
                SetRoster.State s = SetRoster.Evaluate(items);
                if (g.Any(r => r.Kind == DeviceSets.Set && r.Deleted)) PutItems(g.Key, new[] { OutItem(g.Key, SetRoster.Everyone, s.Top) });
                else
                {
                    RemoveFromRoster(g.Key, g.Where(r => r.Kind == DeviceSets.Device && r.Deleted).Select(r => r.Id).ToList());
                    List<string> add = g.Where(r => r.Kind == DeviceSets.Device && !r.Deleted && !s.Members.Contains(r.Id) && !s.Proposed.Contains(r.Id)).Select(r => r.Id).ToList();
                    s = SetRoster.Evaluate(_db.RosterItems(g.Key));
                    if (add.Count > 0) Propose(g.Key, RosterName(g.Key, items, s), s.Members.Concat(s.Proposed).Concat(add), false, NowMillis());
                }
                SettleRoster(g.Key);
                sets.Add(g.Key);
            }
        }
        if (sets.Count > 0) AfterRoster(sets, null);
    }
}
