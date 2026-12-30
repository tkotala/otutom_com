using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Tasks;
using NotesOtuTom.Core.Net;
using DataContact = NotesOtuTom.Core.Data.Contact;
using DataDb = NotesOtuTom.Core.Data.Db;
using DataGroup = NotesOtuTom.Core.Data.Group;
using DataMember = NotesOtuTom.Core.Data.Member;
using DataMessage = NotesOtuTom.Core.Data.Message;
using DataNote = NotesOtuTom.Core.Data.Note;
using CodecMessage = NotesOtuTom.Core.Message;
using CodecGroup = NotesOtuTom.Core.Group;
using CodecMember = NotesOtuTom.Core.Member;
using CodecNote = NotesOtuTom.Core.Note;

namespace NotesOtuTom.Core.Engine;

// Skupiny, sešity, synchronizace, mazání zpráv a poznámky.
public sealed partial class Engine
{
    private static CodecGroup ToCodecGroup(DataGroup g) =>
        new(g.Id, g.Name, g.Key, g.CreatorId, g.CreatorName, g.Created,
            g.LastMessage, g.LastMessageTime, g.Unread, g.MemberCount,
            g.MembersUpdated, g.Kind);

    private static CodecMember ToCodecMember(DataMember m) =>
        new(m.GroupId, m.PeerId, m.Name, m.Pub, m.Status, m.Joined);

    private static DataMember ToDataMember(CodecMember m) =>
        new(m.GroupId, m.PeerId, m.Name, m.Pub, m.Status, m.Joined);

    private static CodecNote ToCodecNote(DataNote n) =>
        new(n.Id, n.NotebookId, n.Title, n.Content, n.AuthorId, n.AuthorName,
            n.Created, n.Updated, n.Deleted);

    private static DataNote FromCodecNote(CodecNote n) =>
        new(n.Id, n.NotebookId, n.Title, n.Content, n.AuthorId, n.AuthorName,
            n.Created, n.Updated, n.Deleted);

    private static byte[] EncodePostPayload(DataMessage m) =>
        Codec.EncodePostPayload(ToCodecMessage(m));

    private static List<CodecMember> ToCodecMembers(IEnumerable<DataMember> members) =>
        members.Select(ToCodecMember).ToList();

    private static List<DataMember> ToDataMembers(IEnumerable<CodecMember> members) =>
        members.Select(ToDataMember).ToList();

    // ------------------------------------------------------------------ skupiny

    public DataGroup CreateGroup(string? name, List<string>? contactIds)
    {
        string n = name == null ? "" : name.Trim();
        if (n.Length == 0)
            throw new ArgumentException(Lang.T("Název je prázdný"));
        if (n.Length > Protocol.MaxGroupName)
            n = n[..Protocol.MaxGroupName];
        IdentityStore.Identity id = EnsureIdentity();
        string gid = RandomId();
        long now = NowMillis();
        var g = new DataGroup(gid, n, Crypto.Random(32), id.Id, _prefs.Name(),
            now, null, 0, 0, 1, now, 0);
        _db.UpsertGroup(g);
        _db.UpsertMember(new DataMember(gid, id.Id, _prefs.Name(), id.Pub,
            Protocol.MemberJoined, now));
        if (contactIds != null)
        {
            foreach (string pid in contactIds)
            {
                DataContact? ct = _db.GetContact(pid);
                if (ct == null || !ct.Accepted())
                    continue;
                _db.UpsertMember(new DataMember(gid, pid, ct.Name, ct.Pub,
                    Protocol.MemberInvited, now));
                SendGroupInvite(gid, pid);
            }
        }
        Bus.Toast(Lang.T("Skupina vytvořena"));
        Bus.Post(Bus.REFRESH, null);
        return _db.GetGroup(gid)!;
    }

    /// <summary>Založí poznámkový sešit. Členství, pozvánky i odebírání jsou stejné jako u skupin.</summary>
    public DataGroup CreateNotebook(string? name, List<string>? contactIds)
    {
        string n = name == null ? "" : name.Trim();
        if (n.Length == 0)
            throw new ArgumentException(Lang.T("Zadejte název sešitu."));
        if (n.Length > Protocol.MaxGroupName)
            n = n[..Protocol.MaxGroupName];
        IdentityStore.Identity id = EnsureIdentity();
        string gid = RandomId();
        long now = NowMillis();
        var g = new DataGroup(gid, n, Crypto.Random(32), id.Id, _prefs.Name(),
            now, null, 0, 0, 1, now, 1);
        _db.UpsertGroup(g);
        _db.UpsertMember(new DataMember(gid, id.Id, _prefs.Name(), id.Pub,
            Protocol.MemberJoined, now));
        if (contactIds != null)
        {
            foreach (string pid in contactIds)
            {
                DataContact? ct = _db.GetContact(pid);
                if (ct == null || !ct.Accepted())
                    continue;
                _db.UpsertMember(new DataMember(gid, pid, ct.Name, ct.Pub,
                    Protocol.MemberInvited, now));
                SendGroupInvite(gid, pid);
            }
        }
        Bus.Post(Bus.REFRESH, null);
        return _db.GetGroup(gid)!;
    }

    /// <summary>Přejmenuje sešit a změnu rozešle členům.</summary>
    public void RenameNotebook(string notebookId, string? name) => RenameGroup(notebookId, name);

    /// <summary>Přejmenuje skupinu nebo sešit a změnu rozešle členům (nový název nese seznam členů).</summary>
    public void RenameGroup(string groupId, string? name)
    {
        DataGroup? g = _db.GetGroup(groupId);
        if (g == null)
            return;
        string n = name == null ? "" : name.Trim();
        if (n.Length == 0)
            throw new ArgumentException(Lang.T("Zadejte název sešitu."));
        if (n.Length > Protocol.MaxGroupName)
            n = n[..Protocol.MaxGroupName];
        _db.SetGroupName(groupId, n);
        _db.SetGroupMembersUpdated(groupId, Math.Max(NowMillis(), g.MembersUpdated + 1));
        BroadcastMembers(groupId);
        Bus.Post(Bus.REFRESH, null);
    }

    /// <summary>Uloží přílohu vloženou do poznámky a vrátí její ID.</summary>
    public string StoreNoteAttachment(PreparedAttachment? att)
    {
        if (att == null)
            throw new ArgumentException(Lang.T("Příloha chybí"));
        string id = RandomId();
        try
        {
            AttachmentStore.MoveIntoPlace(id, att.FilePath);
        }
        catch (Exception e)
        {
            throw new InvalidOperationException(Lang.T("Přílohu nelze uložit"), e);
        }
        return id;
    }

    public void InviteToGroup(string groupId, string peerId) => InviteToGroup(groupId, peerId, true);

    private void InviteToGroup(string groupId, string peerId, bool toast)
    {
        DataGroup? g = _db.GetGroup(groupId);
        DataContact? ct = _db.GetContact(peerId);
        if (g == null || ct == null || !ct.Accepted())
            return;
        DataMember? existing = _db.GetMember(groupId, peerId);
        if (existing != null && (existing.Status == Protocol.MemberJoined
            || existing.Status == Protocol.MemberInvited))
            return;
        if (_db.GetActiveMembers(groupId).Count >= Protocol.MaxGroupMembers)
            return;
        long now = Math.Max(NowMillis(), g.MembersUpdated + 1);
        _db.UpsertMember(new DataMember(groupId, peerId, ct.Name, ct.Pub,
            Protocol.MemberInvited, now));
        _db.SetGroupMembersUpdated(groupId, now);
        SendGroupInvite(groupId, peerId);
        BroadcastMembers(groupId);
        if (toast) ToastInvite(g, ct);
        Bus.Post(Bus.REFRESH, null);
    }

    /// <summary>Pošle čekající pozvánku znovu; kdo ji odmítl nebo smazal, dostane ji do chatu jako novou.</summary>
    public void ResendInvite(string groupId, string peerId)
    {
        DataGroup? g = _db.GetGroup(groupId);
        DataContact? ct = _db.GetContact(peerId);
        if (g == null || ct == null || _db.GetMember(groupId, peerId)?.Status != Protocol.MemberInvited)
            return;
        _db.SetGroupMembersUpdated(groupId, Math.Max(NowMillis(), g.MembersUpdated + 1));
        SendGroupInvite(groupId, peerId);
        ToastInvite(g, ct);
    }

    private void ToastInvite(DataGroup g, DataContact ct)
    {
        bool sent = AnyConnection(ct.Id) != null && (!g.PluginSpace() || SupportsPlugins(ct.Id));
        Bus.Toast(sent ? Lang.T("Pozvánka odeslána") : Lang.T("{0} teď není připojeno. Pozvánka se odešle, až se spojí.", ct.Name));
    }

    private void SendGroupInvitesFor(Connection c)
    {
        if (c.PeerId == null)
            return;
        foreach (DataGroup g in _db.GetGroups())
        {
            DataMember? m = _db.GetMember(g.Id, c.PeerId);
            if (m != null && m.Status == Protocol.MemberInvited)
                SendGroupInvite(g.Id, c.PeerId);
        }
    }

    private void SendGroupInvite(string groupId, string peerId)
    {
        DataGroup? g = _db.GetGroup(groupId);
        if (g == null)
            return;
        IdentityStore.Identity id = EnsureIdentity();
        DataMember? me = _db.GetMember(groupId, id.Id);
        if (me == null || me.Status != Protocol.MemberJoined)
            return;
        List<DataMember> members = _db.GetMembers(groupId);
        if (members.Count > Protocol.MaxGroupMembers)
            return;
        // Starší verze by ukázala pozvánku do skupiny; odešle se, až se ohlásí nová verze.
        if (g.PluginSpace() && !SupportsPlugins(peerId))
        {
            LogStore.Log(TAG, "pozvánka " + NetInfo.ShortId(groupId) + " pro " + NetInfo.ShortId(peerId)
                + " čeká | důvod: druhé zařízení se neohlásilo verzí " + PluginsSince + "+");
            return;
        }
        try
        {
            var all = new List<DataMember>(members);
            // Verze se samovolným opakováním nemění, jinak by se odmítnutá pozvánka vracela při každém spojení.
            long updated = g.MembersUpdated > 0 ? g.MembersUpdated : NowMillis();
            var signed = new CodecGroup(g.Id, g.Name, g.Key, g.CreatorId, g.CreatorName,
                g.Created, g.LastMessage, g.LastMessageTime, g.Unread,
                all.Count, updated, g.Kind);
            string intro = g.Notebook()
                ? Lang.T("Přidejte se k sešitu „{0}“. Poznámky se synchronizují přímo mezi zařízeními.", g.Name)
                : g.PluginSpace() ? Lang.T("Přidejte se ke sdílení dat „{0}“. Data se synchronizují přímo mezi zařízeními.", g.Name)
                : Lang.T("Přidejte se do skupiny „{0}“. Je to šifrované a jde přímo mezi zařízeními.", g.Name);
            byte[] payload = Codec.EncodeInvite(signed, ToCodecMembers(all), intro, id.Priv);
            _db.SetGroupMembersUpdated(groupId, updated);
            int sent = 0;
            foreach (Connection c in AllConnections(peerId))
                if (c.Send(Protocol.GroupInvite, payload))
                    sent++;
            LogStore.Log(TAG, "pozvánka " + NetInfo.ShortId(groupId) + " pro " + NetInfo.ShortId(peerId)
                + (sent > 0 ? " odeslána" : " čeká | důvod: zařízení není připojené"));
        }
        catch (Exception t)
        {
            LogStore.Warn(TAG, "group invite", t);
        }
    }

    private void HandleGroupInvite(Connection c, byte[] payload)
    {
        string? sender = c.PeerId;
        if (sender == null)
            return;
        DataContact? ct = _db.GetContact(sender);
        if (ct == null || !ct.Accepted())
            return;
        InviteData data = Codec.DecodeInvite(payload);
        if (c.PeerPub == null)
            return;
        using (ECDsa inviterKey = Crypto.DecodePublic(c.PeerPub))
        {
            if (!Codec.VerifyInvite(data, inviterKey))
            {
                LogStore.Warn(TAG, "Neplatný podpis pozvánky do skupiny", null);
                return;
            }
        }
        bool inviterIsMember = false;
        foreach (CodecMember m in data.Members)
        {
            if (m.PeerId == sender && m.Status == Protocol.MemberJoined)
            {
                inviterIsMember = true;
                break;
            }
        }
        if (!inviterIsMember)
            return;
        string selfId = EnsureIdentity().Id;
        CodecMember? self = null;
        foreach (CodecMember m in data.Members)
        {
            if (m.PeerId == selfId)
                self = m;
        }
        if (self == null)
            return;

        DataGroup? existing = _db.GetGroup(data.Group.Id);
        if (existing == null)
        {
            if (AcceptOwnPluginInvite(c, sender, data, payload)) return;
            // Do nové skupiny/sešitu jen po potvrzení: pozvánka jako zpráva v chatu.
            OfferGroupInvite(sender, ct.Name, data, payload);
            return;
        }
        ApplyGroupInvite(data, c);
    }

    private void OfferGroupInvite(string inviterId, string inviterName,
        InviteData data, byte[] payload)
    {
        NotesOtuTom.Core.Data.GroupInvite? old = _db.GetGroupInvite(data.Group.Id);
        // Odvolané nebo vyřízené pozvánky se opakovaně posílají při každém spojení;
        // znovu se nabídne jen novější pozvánka (např. po odebrání a novém pozvání).
        bool shown = old != null && old.State == InvitePending && _db.GetMessage(old.MsgId) != null;
        if (old != null && (shown || data.Updated <= old.Updated))
        {
            if (old.State == InvitePending && data.Updated > old.Updated)
            {
                _db.PutGroupInvite(data.Group.Id, inviterId, old.MsgId, data.Group.Name,
                    data.Group.Kind, payload, data.Updated);
            }
            return;
        }
        byte[] hash = Crypto.Sha256(Crypto.Utf8(
            "group-invite:" + data.Group.Id + ":" + data.Updated));
        byte[] first = new byte[16];
        Buffer.BlockCopy(hash, 0, first, 0, 16);
        string msgId = Crypto.Hex(first);
        _db.PutGroupInvite(data.Group.Id, inviterId, msgId, data.Group.Name,
            data.Group.Kind, payload, data.Updated);
        string text = data.Group.Notebook()
            ? Lang.T("Pozvánka do sešitu „{0}“", data.Group.Name)
            : data.Group.Kind == 2 ? Lang.T("Pozvánka ke sdílení dat „{0}“", data.Group.Name)
            : Lang.T("Pozvánka do skupiny „{0}“", data.Group.Name);
        var m = new DataMessage(msgId, false, inviterId, null, inviterId, inviterName,
            text, null, null, 0, null, null, NowMillis(), null, null,
            Protocol.StateIncoming, true);
        if (_db.InsertMessage(m))
        {
            DeliverNotification(m);
            Bus.Post(Bus.MESSAGE, m.ConversationKey());
        }
        LogStore.Log(TAG, "pozvánka do " + (data.Group.Notebook() ? "sešitu" : data.Group.Kind == 2 ? "prostoru doplňku" : "skupiny")
            + " " + NetInfo.ShortId(data.Group.Id) + " od " + NetInfo.ShortId(inviterId)
            + " → čeká na potvrzení v chatu");
        Bus.Post(Bus.REFRESH, null);
    }

    /// <summary>Přijmout / Odmítnout pozvánku ze zprávy v chatu.</summary>
    public bool AnswerGroupInvite(string groupId, bool accept)
    {
        NotesOtuTom.Core.Data.GroupInvite? inv = _db.GetGroupInvite(groupId);
        if (inv == null || inv.State != InvitePending)
            return false;
        if (!accept)
        {
            _db.SetGroupInviteState(groupId, InviteDeclined);
            Bus.Post(Bus.REFRESH, null);
            return true;
        }
        try
        {
            DataContact? ct = _db.GetContact(inv.PeerId);
            if (ct == null || !ct.Accepted() || ct.Pub == null || inv.Payload == null)
                return false;
            InviteData data = Codec.DecodeInvite(inv.Payload);
            using (ECDsa key = Crypto.DecodePublic(ct.Pub))
            {
                if (!Codec.VerifyInvite(data, key))
                    return false;
            }
            _db.SetGroupInviteState(groupId, InviteAccepted);
            Connection? c = AnyConnection(inv.PeerId);
            ApplyGroupInvite(data, c);
            if (c == null)
                Bus.Toast(Lang.T("Přijato. Data dorazí, až se {0} připojí.", ct.Name));
            return true;
        }
        catch (Exception t)
        {
            LogStore.Warn(TAG, "přijetí pozvánky", t);
            return false;
        }
    }

    private void ApplyGroupInvite(InviteData data, Connection? c)
    {
        IdentityStore.Identity id = EnsureIdentity();
        string selfId = id.Id;
        CodecMember? self = null;
        foreach (CodecMember m in data.Members)
        {
            if (m.PeerId == selfId)
                self = m;
        }
        if (self == null)
            return;
        DataGroup? existing = _db.GetGroup(data.Group.Id);
        bool isNew = existing == null;
        if (!isNew && existing!.Key != null && !Crypto.Same(existing.Key, data.Group.Key))
            return;
        if (!isNew && data.Updated <= existing!.MembersUpdated)
        {
            sendGroupAccept(data.Group.Id, c);
            return;
        }
        var group = new DataGroup(data.Group.Id, data.Group.Name ?? "",
            data.Group.Key, data.Group.CreatorId, data.Group.CreatorName,
            data.Group.Created, data.Group.LastMessage, data.Group.LastMessageTime,
            data.Group.Unread, data.Members.Count, data.Updated, data.Group.Kind);
        _db.UpsertGroup(group);
        // Po dřívějším odebrání ukazoval prostor na místní kopii; nové sdílení se nesmí skrýt za ni.
        if (isNew && data.Group.Kind == 2) _db.ClearPluginMerged(data.Group.Id);
        List<DataMember> members = ToDataMembers(data.Members);
        var selfJoined = new DataMember(data.Group.Id, selfId, _prefs.Name(), id.Pub,
            Protocol.MemberJoined, self.Joined > 0 ? self.Joined : NowMillis());
        bool replaced = false;
        for (int i = 0; i < members.Count; i++)
        {
            if (members[i].PeerId == selfId)
            {
                members[i] = selfJoined;
                replaced = true;
            }
        }
        if (!replaced)
            members.Add(selfJoined);
        _db.ReplaceMembers(data.Group.Id, members, data.Updated);
        sendGroupAccept(data.Group.Id, c);
        if (isNew && c != null && data.Group.Kind == 2)
        {
            SyncPluginSpace(c, data.Group.Id);
            SendPluginVersions(c, data.Group.Id);
        }
        if (isNew && data.Group.Kind == 2) SchedulePluginMerge();
        if (isNew)
        {
            string joinedText = data.Group.Kind == 2 ? Lang.T("Sdílíte doplněk {0}", data.Group.Name) : Lang.T("Byli jste přidáni do skupiny {0}", data.Group.Name);
            try { _notifier?.Message("g:" + data.Group.Id, true, data.Group.Name ?? "", joinedText); }
            catch { }
            Bus.Toast(joinedText);
        }
        Bus.Post(Bus.REFRESH, null);
    }

    private void SendGroupAccept(string groupId, Connection? c) => sendGroupAccept(groupId, c);

    private void sendGroupAccept(string groupId, Connection? c)
    {
        if (c == null)
            return; // potvrdí se při příštím spojení (pozvánka přijde znovu)
        try
        {
            DataGroup? g = _db.GetGroup(groupId);
            if (g == null)
                return;
            IdentityStore.Identity id = EnsureIdentity();
            DataMember? me = _db.GetMember(groupId, id.Id);
            if (me == null)
                return;
            byte[] payload = Codec.EncodeAccept(ToCodecGroup(g), ToCodecMember(me), id.Priv);
            c.Send(Protocol.GroupAccept, payload);
        }
        catch (Exception t)
        {
            LogStore.Warn(TAG, "group accept", t);
        }
    }

    private void HandleGroupAccept(Connection c, byte[] payload)
    {
        AcceptData d = Codec.DecodeAccept(payload);
        if (!Codec.VerifyAccept(d))
            return;
        DataGroup? g = _db.GetGroup(d.GroupId);
        if (g == null)
            return;
        DataMember? m = _db.GetMember(d.GroupId, d.Member.PeerId);
        if (m == null)
            return;
        if (m.Pub == null || !Crypto.Same(m.Pub, d.Member.Pub))
            return;
        string memberName = !string.IsNullOrEmpty(d.Member.Name) ? d.Member.Name! : (m.Name ?? "");
        _db.UpsertMember(new DataMember(d.GroupId, d.Member.PeerId, memberName,
            m.Pub, Protocol.MemberJoined, d.Member.Joined));
        long now = Math.Max(NowMillis(), g.MembersUpdated + 1);
        _db.SetGroupMembersUpdated(d.GroupId, now);
        BroadcastMembers(d.GroupId);
        if (g.Notebook())
            PushNotesTo(d.GroupId, c.PeerId);
        else if (g.PluginSpace())
        {
            SyncPluginSpace(c, d.GroupId);
            SendPluginVersions(c, d.GroupId);
            SchedulePluginMerge();
        }
        else
            BackfillHistory(d.GroupId, c.PeerId);
        Bus.Toast(Lang.T("{0} se přidal(a) do skupiny", (m.Name ?? c.PeerName ?? "")));
        Bus.Post(Bus.REFRESH, null);
    }

    /// <summary>
    /// Jednorázový úklid po starších verzích, kde odebrání zařízení nechalo
    /// zařízení ve skupinách.
    /// </summary>
    private void CleanupOrphanMembers()
    {
        if (_prefs.Flag("orphan_members_cleaned_1"))
            return;
        string selfId = EnsureIdentity().Id;
        int n = 0;
        foreach (DataGroup g in _db.GetGroups())
        {
            DataMember? me = _db.GetMember(g.Id, selfId);
            if (me == null || me.Status != Protocol.MemberJoined)
                continue;
            var others = new List<DataMember>();
            bool anyContact = false;
            foreach (DataMember m in _db.GetActiveMembers(g.Id))
            {
                if (m.PeerId == selfId)
                    continue;
                DataContact? ct = _db.GetContact(m.PeerId);
                if (ct != null && ct.Accepted())
                    anyContact = true;
                others.Add(m);
            }
            if (anyContact || others.Count == 0)
                continue;
            foreach (DataMember m in others)
            {
                KickFromGroupInternal(g.Id, m.PeerId, false);
                n++;
            }
        }
        _prefs.SetFlag("orphan_members_cleaned_1");
        LogStore.Log(TAG, "úklid členů bez spojení: odebráno " + n);
        if (n > 0)
            Bus.Post(Bus.REFRESH, null);
    }

    /// <summary>Rámce, které posílá jen přidané zařízení (zprávy, synchronizace).</summary>
    private static bool NeedsContact(int type) =>
        type == Protocol.Text || type == Protocol.Receipt
        || type == Protocol.SyncRequest || type == Protocol.NoteSyncRequest
        || type == Protocol.AppInfo || type == Protocol.FileRequest
        || type == Protocol.PluginSyncRequest || type == Protocol.PluginVersions
        || type == Protocol.PluginWant || type == Protocol.TagState
        || type == Protocol.TagData || type == Protocol.MyDevice
        || type == Protocol.DeviceSets || type == Protocol.SetRoster;

    /// <summary>
    /// Ozvalo se zařízení, které tu není přidané (odebrali jsme ho, nebo mu
    /// nedošlo odebrání) – řekneme mu, že spojení je potřeba znovu spárovat.
    /// </summary>
    private void NoticeIfRemoved(Connection c)
    {
        string? pid = c.PeerId;
        if (pid == null || _db.GetContact(pid) != null)
            return;
        // Dokončené párování v mapě zůstává pro UI, nesmí ale blokovat
        // oznámení o odebrání (jinak by druhý engine nikdy nedostal CONTACT_REMOVED).
        if (_pairings.TryGetValue(pid, out Pairing? pairing) && pairing.Active())
            return;
        long now = NowMillis();
        if (_removedNotices.TryGetValue(pid, out long last) && now - last < 60_000)
            return;
        _removedNotices[pid] = now;
        LogStore.Log(TAG, "zařízení není přidané, posílám CONTACT_REMOVED peer="
            + NetInfo.ShortId(pid));
        c.Send(Protocol.ContactRemovedFrame, Payloads.EncodeContactRemovedFrame());
    }

    private void HandleContactRemoved(Connection c)
    {
        string? pid = c.PeerId;
        if (pid == null)
            return;
        DataContact? ct = _db.GetContact(pid);
        if (ct == null || ct.Removed())
            return;
        if (_pairings.TryGetValue(pid, out Pairing? pairing) && pairing.Active())
            return; // právě se znovu páruje
        if (ct.Status == Protocol.ContactPending)
            _db.DeleteContact(pid);
        else
            _db.SetContactStatus(pid, Protocol.ContactRemoved);
        LogStore.Log(TAG, "druhé zařízení mě odebralo peer=" + NetInfo.ShortId(pid)
            + " → potřeba znovu spárovat");
        foreach (Connection x in AllConnections(pid))
            x.Close(null);
        Bus.Toast(Lang.T("{0} vás odebral(o) – spojení je potřeba znovu spárovat", ct.Name));
        Bus.Post(Bus.CONNECTION, null);
        Bus.Post(Bus.REFRESH, null);
    }

    /// <summary>Pošle aktuální podepsaný seznam členů jednomu zařízení (i odebranému).</summary>
    private void SendMembersTo(string groupId, string? peerId)
    {
        if (peerId == null)
            return;
        try
        {
            DataGroup? g = _db.GetGroup(groupId);
            if (g == null)
                return;
            IdentityStore.Identity id = EnsureIdentity();
            List<DataMember> members = _db.GetMembers(groupId);
            byte[] payload = Codec.EncodeMembers(ToCodecGroup(g),
                ToCodecMembers(members), id.Priv);
            SendEverywhere(peerId, Protocol.GroupMembers, payload);
        }
        catch (Exception t)
        {
            LogStore.Warn(TAG, "members to", t);
        }
    }

    /// <summary>
    /// Odebraný člen se ozval (synchronizace) – nejspíš mu nedošlo vykopnutí.
    /// Pošleme mu seznam členů, ze kterého pozná, že už ve skupině není.
    /// </summary>
    private void NoticeLeftMember(string groupId, string? peerId)
    {
        if (peerId == null)
            return;
        string key = groupId + ":" + peerId;
        long now = NowMillis();
        if (_leftNotices.TryGetValue(key, out long last) && now - last < 60_000)
            return;
        _leftNotices[key] = now;
        DataMember? me = _db.GetMember(groupId, EnsureIdentity().Id);
        if (me == null || me.Status != Protocol.MemberJoined)
            return;
        SendMembersTo(groupId, peerId);
    }

    private static string MembersKey(List<DataMember> list)
    {
        var parts = new List<string>(list.Count);
        foreach (DataMember m in list)
            parts.Add(m.PeerId + "/" + m.Status.ToString(CultureInfo.InvariantCulture)
                + "/" + m.Joined.ToString(CultureInfo.InvariantCulture));
        parts.Sort(StringComparer.Ordinal);
        return string.Join(",", parts);
    }

    private void HandleGroupMembers(Connection c, byte[] payload)
    {
        MembersData d = Codec.DecodeMembers(payload);
        if (c.PeerPub == null)
            return;
        using (ECDsa key = Crypto.DecodePublic(c.PeerPub))
        {
            if (!Codec.VerifyMembers(d, key))
                return;
        }
        DataGroup? g = _db.GetGroup(d.GroupId);
        if (g == null)
            return;
        CodecMember? sender = null;
        foreach (CodecMember m in d.Members)
        {
            if (m.PeerId == c.PeerId)
                sender = m;
        }
        if (sender == null || sender.Status != Protocol.MemberJoined)
            return;
        string selfId = EnsureIdentity().Id;
        List<DataMember> mine = _db.GetMembers(d.GroupId);
        bool newer = d.Updated > g.MembersUpdated;
        // Sloučit oba seznamy – změny z doby rozpojení se nezahodí.
        List<DataMember> merged = DataDb.MergeMembers(mine, ToDataMembers(d.Members));
        DataMember? self = null;
        DataMember? senderNow = null;
        foreach (DataMember m in merged)
        {
            if (m.PeerId == selfId)
                self = m;
            if (m.PeerId == c.PeerId)
                senderNow = m;
        }
        if (newer && (self == null || self.Status == Protocol.MemberLeft))
        {
            // Novější seznam, ve kterém nejsme, znamená, že nás někdo odebral.
            DropGroup(g, c.PeerId);
            Bus.Toast(Lang.T("Byli jste odebráni ze skupiny {0}", g.Name));
            Bus.Post(Bus.REFRESH, null);
            return;
        }
        if (newer && d.Kind == g.Kind && !string.IsNullOrWhiteSpace(d.Name)
            && !string.Equals(d.Name, g.Name, StringComparison.Ordinal))
        {
            _db.SetGroupName(d.GroupId, d.Name);
        }
        string mergedKey = MembersKey(merged);
        bool differsFromMine = !string.Equals(mergedKey, MembersKey(mine), StringComparison.Ordinal);
        bool differsFromTheirs = !string.Equals(mergedKey, MembersKey(ToDataMembers(d.Members)),
            StringComparison.Ordinal);
        if (!differsFromMine && !differsFromTheirs)
        {
            if (newer)
                _db.ReplaceMembers(d.GroupId, merged, d.Updated);
            return;
        }
        long updated = newer ? d.Updated : g.MembersUpdated;
        if (differsFromTheirs)
            updated = Math.Max(updated, Math.Max(d.Updated, g.MembersUpdated)) + 1;
        _db.ReplaceMembers(d.GroupId, merged, updated);
        if (differsFromTheirs)
        {
            LogStore.Log(TAG, "seznam členů sloučen group=" + NetInfo.ShortId(d.GroupId)
                + " od " + NetInfo.ShortId(c.PeerId));
            BroadcastMembers(d.GroupId);
            if (senderNow != null && senderNow.Status == Protocol.MemberLeft)
                SendMembersTo(d.GroupId, c.PeerId);
        }
        Bus.Post(Bus.REFRESH, null);
    }

    private void BroadcastMembers(string groupId)
    {
        try
        {
            DataGroup? g = _db.GetGroup(groupId);
            if (g == null)
                return;
            IdentityStore.Identity id = EnsureIdentity();
            List<DataMember> members = _db.GetMembers(groupId);
            byte[] payload = Codec.EncodeMembers(ToCodecGroup(g),
                ToCodecMembers(members), id.Priv);
            foreach (DataMember m in members)
            {
                if (m.Status != Protocol.MemberJoined)
                    continue;
                if (m.PeerId == id.Id)
                    continue;
                SendEverywhere(m.PeerId, Protocol.GroupMembers, payload);
            }
        }
        catch (Exception t)
        {
            LogStore.Warn(TAG, "broadcast members", t);
        }
    }

    public DataMessage SendGroupPost(string groupId, string? text, string? replyTo,
        PreparedAttachment? att)
    {
        DataGroup? g = _db.GetGroup(groupId);
        if (g == null)
            throw new InvalidOperationException(Lang.T("Skupina neexistuje"));
        IdentityStore.Identity id = EnsureIdentity();
        DataMember? me = _db.GetMember(groupId, id.Id);
        if (me == null || me.Status != Protocol.MemberJoined)
            throw new InvalidOperationException(Lang.T("Nejste členem skupiny"));
        if (text != null && text.Length > Protocol.MaxText)
            throw new ArgumentException(Lang.T("Zpráva je příliš dlouhá (max. 8 000 znaků)."));
        string mid = RandomId();
        string? attId = null, attName = null, attMime = null, attPath = null;
        long attSize = 0;
        if (att != null)
        {
            attId = RandomId();
            try
            {
                AttachmentStore.MoveIntoPlace(attId, att.FilePath);
            }
            catch (Exception e)
            {
                throw new InvalidOperationException(Lang.T("Přílohu nelze uložit"), e);
            }
            attName = att.Name;
            attMime = att.Mime;
            attSize = att.Size;
            attPath = "local";
        }
        long now = NowMillis();
        var unsigned = new DataMessage(mid, true, null, groupId, id.Id, _prefs.Name(),
            text ?? "", attId, attName, attSize, attMime, attPath,
            now, replyTo, null, Protocol.StateQueued, false);
        try
        {
            byte[] sig = Codec.SignPost(ToCodecMessage(unsigned), id.Priv);
            var signed = new DataMessage(mid, true, null, groupId, id.Id, _prefs.Name(),
                text ?? "", attId, attName, attSize, attMime, attPath,
                now, replyTo, sig, Protocol.StateQueued, false);
            byte[] payload = Codec.EncodePostPayload(ToCodecMessage(signed));
            _db.InsertMessage(signed);
            bool any = false;
            foreach (DataMember m in _db.GetMembers(groupId))
            {
                if (m.Status != Protocol.MemberJoined || m.PeerId == id.Id)
                    continue;
                if (SendEverywhere(m.PeerId, Protocol.GroupPost, payload))
                    any = true;
            }
            if (any)
                _db.UpdateMessageState(mid, Protocol.StateSent);
            ScheduleReceiptRetry(mid);
            Bus.Post(Bus.REFRESH, null);
            return _db.GetMessage(mid)!;
        }
        catch (Exception e)
        {
            throw new InvalidOperationException(Lang.T("Příspěvek nelze podepsat"), e);
        }
    }

    /// <summary>
    /// Uloží už ověřené zprávy ze souboru do skupiny pod vlastním jménem a s původním časem.
    /// Ostatní členové je dostanou jako historii, tedy bez upozornění.
    /// </summary>
    public (int Added, int Same, int Deleted) ImportMessages(string groupId, IEnumerable<MessageImportItem> items)
    {
        IdentityStore.Identity id = EnsureIdentity();
        DataGroup? g = _db.GetGroup(groupId);
        DataMember? me = _db.GetMember(groupId, id.Id);
        if (g == null || g.Kind != 0 || me == null || me.Status != Protocol.MemberJoined)
            throw new InvalidOperationException(Lang.T("Nejste členem skupiny"));
        int added = 0, same = 0, deleted = 0;
        try
        {
            foreach (MessageImportItem x in items)
            {
                string mid = MessageImport.Id(groupId, x.Key, false);
                if (_db.IsMessageDeleted(mid))
                {
                    deleted++;
                    continue;
                }
                if (_db.GetMessage(mid) != null)
                {
                    same++;
                }
                else
                {
                    string? attId = null, attName = null;
                    if (x.File != null)
                    {
                        attId = MessageImport.Id(groupId, x.Key, true);
                        attName = AttachmentStore.SanitizeName(x.FileName);
                        string tmp = Path.GetTempFileName();
                        File.WriteAllBytes(tmp, x.File);
                        AttachmentStore.MoveIntoPlace(attId, tmp);
                    }
                    var unsigned = new DataMessage(mid, true, null, groupId, id.Id, _prefs.Name(), x.Text,
                        attId, attName, x.File?.Length ?? 0, x.FileMime, attId == null ? null : "local",
                        x.Time, null, null, Protocol.StateDelivered, false);
                    byte[] sig = Codec.SignPost(ToCodecMessage(unsigned), id.Priv);
                    _db.InsertMessage(new DataMessage(mid, true, null, groupId, id.Id, _prefs.Name(), x.Text,
                        attId, attName, x.File?.Length ?? 0, x.FileMime, attId == null ? null : "local",
                        x.Time, null, sig, Protocol.StateDelivered, false), true);
                    added++;
                }
                // Štítky dostanou jen moje zařízení, ne členové skupiny: doplní se i ke zprávě, která už dorazila od jiného.
                _db.AddTagsToMessages(new List<string> { mid }, x.Tags);
            }
        }
        finally
        {
            if (added > 0)
            {
                foreach (DataMember m in _db.GetMembers(groupId))
                {
                    if (m.Status != Protocol.MemberJoined || m.PeerId == id.Id)
                        continue;
                    _prefs.SetHistoryDebt(groupId + ":" + m.PeerId, true);
                    BackfillHistory(groupId, m.PeerId);
                }
            }
            LogStore.Log(TAG, $"import zpráv {groupId}: +{added} ={same} smazané {deleted}");
            Bus.Post(Bus.REFRESH, null);
        }
        return (added, same, deleted);
    }

    /// <summary>Po připojení dodá historii, která po importu zpráv ještě neodešla celá.</summary>
    private void SendOwedHistory(Connection c)
    {
        if (c.PeerId == null)
            return;
        foreach (string key in _prefs.HistoryDebts())
        {
            if (!key.EndsWith(":" + c.PeerId, StringComparison.Ordinal))
                continue;
            string groupId = key[..^(c.PeerId.Length + 1)];
            if (_db.GetMember(groupId, c.PeerId)?.Status == Protocol.MemberJoined)
                BackfillHistory(groupId, c.PeerId);
            else
                _prefs.SetHistoryDebt(key, false);
        }
    }

    private void HandleGroupPost(Connection c, byte[] payload)
    {
        CodecMessage m = Codec.DecodePost(payload);
        string groupId = m.GroupId ?? "";
        string authorId = m.AuthorId ?? "";
        DataGroup? g = _db.GetGroup(groupId);
        if (g == null)
            return;
        DataMember? member = _db.GetMember(groupId, authorId);
        if (member == null || member.Status != Protocol.MemberJoined)
            return;
        if (member.Pub == null || c.PeerPub == null || !Crypto.Same(member.Pub, c.PeerPub))
        {
            // Příspěvek může přijít přes jiného člena, ale autor musí být člen.
            DataMember? author = _db.GetMember(groupId, authorId);
            if (author == null)
                return;
            member = author;
        }
        if (member.Pub == null)
            return;
        using (ECDsa key = Crypto.DecodePublic(member.Pub))
        {
            if (!Codec.VerifyPost(m, key))
                return;
        }
        if (_db.IsMessageDeleted(m.Id))
            return;
        bool historical = c.PeerId != null
            && _historyIncoming.ContainsKey(c.PeerId + ":" + groupId);
        var stored = new DataMessage(m.Id, true, null, groupId, authorId,
            string.IsNullOrEmpty(member.Name) ? (m.AuthorName ?? "") : member.Name!,
            m.Text, m.AttachmentId, m.AttachmentName, m.AttachmentSize, m.AttachmentMime,
            null, m.Timestamp, m.ReplyTo, m.Signature, Protocol.StateIncoming, true);
        bool added = _db.InsertMessage(stored, historical);
        if (!historical)
        {
            // Potvrzení autorovi, aby viděl dvě fajvky až po doručení všem.
            c.Send(Protocol.Receipt, Payloads.EncodeReceipt(m.Id, c.Transport));
        }
        if (!added)
            return;
        if (historical)
        {
            // Historie se doplňuje potichu: žádná notifikace, žádné nepřečtené.
            long now = NowMillis();
            if (!_historyUiRefresh.TryGetValue(groupId, out long last) || now - last >= 1000)
            {
                _historyUiRefresh[groupId] = now;
                Bus.Post(Bus.REFRESH, null);
            }
            return;
        }
        DeliverNotification(stored);
        if (stored.HasAttachment())
            RequestAttachment(stored);
        Bus.Post(Bus.MESSAGE, stored.ConversationKey());
        Bus.Post(Bus.REFRESH, null);
    }

    private void HandleHistoryBegin(Connection c, byte[] payload)
    {
        HistoryData d = Codec.DecodeHistoryMarker(payload);
        if (c.PeerId == null)
            return;
        DataMember? m = _db.GetMember(d.GroupId, c.PeerId);
        if (m == null || m.Status != Protocol.MemberJoined)
            return;
        _historyIncoming[c.PeerId + ":" + d.GroupId] = 0;
        LogStore.Log(TAG, "history begin group=" + d.GroupId + " from="
            + NetInfo.ShortId(c.PeerId) + " count=" + d.Count);
    }

    private void HandleHistoryEnd(Connection c, byte[] payload)
    {
        HistoryData d = Codec.DecodeHistoryMarker(payload);
        if (c.PeerId != null)
            _historyIncoming.TryRemove(c.PeerId + ":" + d.GroupId, out _);
        _historyUiRefresh.TryRemove(d.GroupId, out _);
        LogStore.Log(TAG, "history end group=" + d.GroupId + " from="
            + NetInfo.ShortId(c.PeerId));
        Bus.Post(Bus.REFRESH, null);
    }

    public void LeaveGroup(string groupId)
    {
        DataGroup? g = _db.GetGroup(groupId);
        if (g == null)
            return;
        IdentityStore.Identity id = EnsureIdentity();
        try
        {
            byte[] payload = Codec.EncodeLeave(groupId, id.Id, NowMillis(), id.Priv);
            foreach (DataMember m in _db.GetMembers(groupId))
            {
                if (m.Status != Protocol.MemberJoined || m.PeerId == id.Id)
                    continue;
                SendEverywhere(m.PeerId, Protocol.GroupLeave, payload);
            }
        }
        catch
        {
            // Oznámení odchodu nesmí zabránit smazání místní kopie.
        }
        ExceptFromSets(groupId, id.Id);
        _db.DeleteGroup(groupId);
        if (!g.PluginSpace())
            Bus.Toast(Lang.T("Skupina opuštěna"));
        Bus.Post(Bus.REFRESH, null);
    }

    private void HandleGroupLeave(Connection c, byte[] payload)
    {
        LeaveData d = Codec.DecodeLeave(payload);
        DataMember? m = _db.GetMember(d.GroupId, d.PeerId);
        if (m == null || m.Pub == null || c.PeerPub == null)
            return;
        if (!Crypto.Same(m.Pub, c.PeerPub))
            return;
        using (ECDsa key = Crypto.DecodePublic(m.Pub))
        {
            if (!Codec.VerifyLeave(d, key))
                return;
        }
        _db.RemoveMember(d.GroupId, d.PeerId, d.Timestamp);
        ExceptFromSets(d.GroupId, d.PeerId);
        Bus.Toast(Lang.T("{0} opustil(a) skupinu", (m.Name ?? "")));
        Bus.Post(Bus.REFRESH, null);
    }

    /// <summary>
    /// Odebere člena ze skupiny. Všechna zařízení jsou jednoho uživatele,
    /// takže to smí kterýkoli člen; změna se pošle ostatním a ověří podpisem.
    /// </summary>
    public void KickFromGroup(string groupId, string peerId) =>
        KickFromGroupInternal(groupId, peerId, true);

    private void KickFromGroupInternal(string groupId, string peerId, bool toast)
    {
        IdentityStore.Identity id = EnsureIdentity();
        DataGroup? g = _db.GetGroup(groupId);
        DataMember? me = _db.GetMember(groupId, id.Id);
        DataMember? target = _db.GetMember(groupId, peerId);
        if (g == null || me == null || me.Status != Protocol.MemberJoined)
            return;
        if (target == null || peerId == id.Id)
            return;
        long now = Math.Max(NowMillis(), g.MembersUpdated + 1);
        try
        {
            byte[] payload = Codec.EncodeKick(groupId, peerId, id.Id, now, id.Priv);
            foreach (DataMember m in _db.GetMembers(groupId))
            {
                if (m.Status != Protocol.MemberJoined || m.PeerId == id.Id)
                    continue;
                SendEverywhere(m.PeerId, Protocol.GroupKick, payload);
            }
        }
        catch (Exception t)
        {
            LogStore.Warn(TAG, "kick", t);
            return;
        }
        _db.RemoveMember(groupId, peerId, now);
        _db.SetGroupMembersUpdated(groupId, now);
        ExceptFromSets(groupId, peerId);
        BroadcastMembers(groupId);
        // Vykopnutý se to dozví i z nového seznamu členů (kdyby rámec KICK nedošel).
        SendMembersTo(groupId, peerId);
        if (toast)
        {
            string name = string.IsNullOrEmpty(target.Name) ? NetInfo.ShortId(peerId) : target.Name!;
            Bus.Toast(Lang.T("{0} byl(a) odebrán(a) ze skupiny", name));
        }
        // Odebírá se i ze sloučených prostorů, jinak by se přes ně zařízení vrátilo.
        if (g.PluginSpace())
            foreach (string s in _db.PluginSpacesIn(groupId)) KickFromGroupInternal(s, peerId, false);
        Bus.Post(Bus.REFRESH, null);
    }

    private void HandleGroupKick(Connection c, byte[] payload)
    {
        KickData d = Codec.DecodeKick(payload);
        DataGroup? g = _db.GetGroup(d.GroupId);
        if (g == null || c.PeerId == null)
            return;
        DataMember? sender = _db.GetMember(d.GroupId, c.PeerId);
        if (sender == null || sender.Status != Protocol.MemberJoined || sender.Pub == null)
            return;
        if (c.PeerPub == null || !Crypto.Same(sender.Pub, c.PeerPub))
            return;
        if (d.ActorId != c.PeerId)
            return;
        using (ECDsa key = Crypto.DecodePublic(sender.Pub))
        {
            if (!Codec.VerifyKick(d, key))
                return;
        }
        DataMember? target = _db.GetMember(d.GroupId, d.TargetId);
        string selfId = EnsureIdentity().Id;
        if (d.TargetId == selfId)
        {
            DropGroup(g, c.PeerId);
            Bus.Toast(Lang.T("Byli jste odebráni ze skupiny {0}", g.Name));
            Bus.Post(Bus.REFRESH, null);
            return;
        }
        if (target == null)
            return;
        _db.RemoveMember(d.GroupId, d.TargetId, d.Timestamp);
        ExceptFromSets(d.GroupId, d.TargetId);
        string name = string.IsNullOrEmpty(target.Name)
            ? NetInfo.ShortId(d.TargetId) : target.Name!;
        Bus.Toast(Lang.T("{0} byl(a) odebrán(a) ze skupiny", name));
        Bus.Post(Bus.REFRESH, null);
    }

    // ------------------------------------------------------------------ mazání zpráv

    /// <summary>Smaže zprávu lokálně i na ostatních zařízeních.</summary>
    public void DeleteMessageEverywhere(DataMessage? m)
    {
        if (m == null)
            return;
        SendDelete(m, EnsureIdentity());
        DeleteMessageLocal(m, false);
        Bus.Post(Bus.REFRESH, null);
    }

    /// <summary>
    /// Smaže více zpráv najednou (na pozadí, jedno obnovení UI na konci).
    /// </summary>
    public void DeleteMessages(List<DataMessage>? list, bool everywhere)
    {
        if (list == null || list.Count == 0)
            return;
        var copy = new List<DataMessage>(list);
        RunControl(() =>
        {
            IdentityStore.Identity id = EnsureIdentity();
            foreach (DataMessage m in copy)
            {
                try
                {
                    if (everywhere)
                        SendDelete(m, id);
                    DeleteMessageLocal(m, !everywhere);
                }
                catch (Exception t)
                {
                    LogStore.Warn(TAG, "hromadné mazání", t);
                }
            }
            Bus.Post(Bus.REFRESH, null);
        });
    }

    /// <summary>Vyčistí přímý chat tady i na druhém zařízení: každá zpráva odejde jako smazání (dojde i později přes frontu).</summary>
    public void ClearConversationEverywhere(string peerId)
    {
        RunControl(() =>
        {
            try
            {
                IdentityStore.Identity id = EnsureIdentity();
                List<DataMessage> all = _db.GetMessages(false, peerId, int.MaxValue);
                foreach (DataMessage m in all)
                    SendDelete(m, id);
                foreach (string a in _db.ClearConversation(false, peerId))
                    AttachmentStore.Delete(a);
                LogStore.Log(TAG, "chat s " + NetInfo.ShortId(peerId) + " vyčištěn na obou zařízeních (" + all.Count + " zpráv)");
            }
            catch (Exception t)
            {
                LogStore.Warn(TAG, "vyčištění chatu na obou zařízeních selhalo", t);
            }
            Bus.Post(Bus.REFRESH, null);
        });
    }

    /// <summary>Vyčistí celou konverzaci jen na tomto zařízení (ostatním zůstane).</summary>
    public void ClearConversation(bool group, string? convId)
    {
        RunControl(() =>
        {
            try
            {
                foreach (string a in _db.ClearConversation(group, convId))
                    AttachmentStore.Delete(a);
            }
            catch (Exception t)
            {
                LogStore.Warn(TAG, "vyčištění chatu selhalo", t);
            }
            Bus.Post(Bus.REFRESH, null);
        });
    }

    private void SendDelete(DataMessage m, IdentityStore.Identity id)
    {
        long now = NowMillis();
        try
        {
            if (m.Group)
            {
                if (m.GroupId == null)
                    return;
                byte[] payload = Codec.EncodeDelete(true, m.GroupId, m.Id, id.Id, now, id.Priv);
                foreach (DataMember x in _db.GetMembers(m.GroupId))
                {
                    if (x.Status != Protocol.MemberJoined || x.PeerId == id.Id)
                        continue;
                    SendEverywhere(x.PeerId, Protocol.MessageDelete, payload);
                }
            }
            else
            {
                string? peer = m.PeerId ?? m.AuthorId;
                if (peer == null)
                    return;
                byte[] payload = Codec.EncodeDelete(false, peer, m.Id, id.Id, now, id.Priv);
                SendEverywhere(peer, Protocol.MessageDelete, payload);
            }
        }
        catch (Exception t)
        {
            LogStore.Warn(TAG, "delete sync", t);
        }
    }

    private void HandleMessageDelete(Connection c, byte[] payload)
    {
        DeleteData d = Codec.DecodeDelete(payload);
        if (c.PeerId == null || d.ActorId != c.PeerId)
            return;
        byte[]? pub;
        if (d.Group)
        {
            DataMember? member = _db.GetMember(d.ConvId, c.PeerId);
            if (member == null || member.Status != Protocol.MemberJoined || member.Pub == null)
                return;
            pub = member.Pub;
        }
        else
        {
            DataContact? ct = _db.GetContact(c.PeerId);
            if (ct == null || ct.Pub == null)
                return;
            pub = ct.Pub;
        }
        using (ECDsa key = Crypto.DecodePublic(pub))
        {
            if (!Codec.VerifyDelete(d, key))
                return;
        }
        DataMessage? m = _db.GetMessage(d.MessageId);
        if (m == null)
        {
            // Zpráva ještě nedošla (jiná cesta) – zapamatovat, ať se nevrátí.
            _db.MarkMessageDeleted(d.MessageId, d.Group, d.Group ? d.ConvId : c.PeerId);
            return;
        }
        if (m.Group != d.Group)
            return;
        if (d.Group)
        {
            if (m.GroupId == null || m.GroupId != d.ConvId)
                return;
        }
        else if (m.PeerId == null || m.PeerId != c.PeerId)
        {
            return;
        }
        DeleteMessageLocal(m);
        Bus.Post(Bus.REFRESH, null);
    }

    private void DeleteMessageLocal(DataMessage m) => DeleteMessageLocal(m, false);

    private void DeleteMessageLocal(DataMessage m, bool onlyHere)
    {
        if (m == null)
            return;
        if (m.HasAttachment() && m.AttachmentId != null)
            AttachmentStore.Delete(m.AttachmentId);
        _db.DeleteMessage(m.Id, onlyHere);
    }

    /// <summary>Dorovná smazané zprávy při novém připojení (např. po offline smazání).</summary>
    private void ResendDeletes(string? peerId)
    {
        if (peerId == null)
            return;
        IdentityStore.Identity id = EnsureIdentity();
        try
        {
            foreach (NotesOtuTom.Core.Data.DeletedRef d in _db.GetDeletedRefs(300))
            {
                if (d.Group)
                {
                    DataMember? member = d.ConvId == null ? null : _db.GetMember(d.ConvId, peerId);
                    if (member == null || member.Status != Protocol.MemberJoined)
                        continue;
                }
                else if (peerId != d.ConvId)
                {
                    continue;
                }
                byte[] payload = Codec.EncodeDelete(d.Group, d.ConvId ?? "",
                    d.Id, id.Id, NowMillis(), id.Priv);
                SendEverywhere(peerId, Protocol.MessageDelete, payload);
            }
        }
        catch (Exception t)
        {
            LogStore.Warn(TAG, "resend deletes", t);
        }
    }

    /// <summary>Zpětné nahrání celé historie novému členovi.</summary>
    private void BackfillHistory(string groupId, string? peerId)
    {
        if (peerId == null)
            return;
        string key = groupId + ":" + peerId;
        if (!_backfills.TryAdd(key, 0))
            return;
        _ = Task.Run(async () =>
        {
            try
            {
                Connection? c = _connections.TryGetValue(peerId, out Connection? conn) ? conn : null;
                if (c == null)
                    return;
                List<DataMessage> all = _db.GetAllGroupPosts(groupId, 5000);
                var posts = new List<DataMessage>();
                foreach (DataMessage m in all)
                {
                    if (m.Signature != null)
                        posts.Add(m);
                }
                if (posts.Count == 0)
                    return;
                c.Send(Protocol.GroupHistoryBegin,
                    Codec.EncodeHistoryMarker(groupId, posts.Count));
                int sent = 0;
                foreach (DataMessage m in posts)
                {
                    if (c.IsClosed)
                        break;
                    try
                    {
                        if (c.Send(Protocol.GroupPost, EncodePostPayload(m)))
                            sent++;
                    }
                    catch
                    {
                        // poškozený příspěvek přeskočit
                    }
                    if (sent > 0 && (sent % 40) == 0)
                    {
                        try { await Task.Delay(40).ConfigureAwait(false); }
                        catch { return; }
                    }
                }
                if (!c.IsClosed)
                {
                    c.Send(Protocol.GroupHistoryEnd,
                        Codec.EncodeHistoryMarker(groupId, sent));
                    if (sent == posts.Count)
                        _prefs.SetHistoryDebt(key, false);
                }
                LogStore.Log(TAG, "backfill " + groupId + " -> " + NetInfo.ShortId(peerId)
                    + ": " + sent + " posts");
                Bus.Post(Bus.REFRESH, null);
            }
            finally
            {
                _backfills.TryRemove(key, out _);
            }
        });
    }

    // ------------------------------------------------------------------ synchronizace

    /// <summary>
    /// Pošle druhému zařízení náš seznam členů společných skupin. Dorovná
    /// i odebrání člena, ke kterému došlo, když bylo zařízení offline.
    /// </summary>
    private void SendMembersFor(Connection c)
    {
        try
        {
            if (c.PeerId == null)
                return;
            IdentityStore.Identity id = EnsureIdentity();
            string selfId = id.Id;
            foreach (DataGroup g in _db.GetGroups())
            {
                DataMember? me = _db.GetMember(g.Id, selfId);
                DataMember? peer = _db.GetMember(g.Id, c.PeerId);
                if (me == null || peer == null)
                    continue;
                if (me.Status != Protocol.MemberJoined || peer.Status != Protocol.MemberJoined)
                    continue;
                c.Send(Protocol.GroupMembers,
                    Codec.EncodeMembers(ToCodecGroup(g),
                        ToCodecMembers(_db.GetMembers(g.Id)), id.Priv));
            }
        }
        catch (Exception t)
        {
            LogStore.Warn(TAG, "seznam členů", t);
        }
    }

    private void SyncGroups(Connection c)
    {
        try
        {
            if (c.PeerId == null)
                return;
            string selfId = EnsureIdentity().Id;
            var gids = new List<string>();
            var known = new List<List<string>>();
            foreach (DataGroup g in _db.GetGroups(0))
            {
                DataMember? me = _db.GetMember(g.Id, selfId);
                DataMember? peer = _db.GetMember(g.Id, c.PeerId);
                if (me == null || peer == null || me.Status != Protocol.MemberJoined
                    || peer.Status != Protocol.MemberJoined)
                    continue;
                gids.Add(g.Id);
                known.Add(_db.GetGroupMessageIds(g.Id, Protocol.MaxSyncIds));
            }
            if (gids.Count > 0)
            {
                byte[] payload = Codec.EncodeSyncRequest(gids, known);
                c.Send(Protocol.SyncRequest, payload);
            }
        }
        catch (Exception t)
        {
            LogStore.Warn(TAG, "sync request", t);
        }
    }

    private void HandleSyncRequest(Connection c, byte[] payload)
    {
        List<SyncData> list = Codec.DecodeSyncRequest(payload);
        if (c.PeerId == null)
            return;
        foreach (SyncData d in list)
        {
            DataMember? peer = _db.GetMember(d.GroupId, c.PeerId);
            if (peer != null && peer.Status == Protocol.MemberLeft)
            {
                NoticeLeftMember(d.GroupId, c.PeerId);
                continue;
            }
            if (peer == null || peer.Status != Protocol.MemberJoined)
                continue;
            string key = c.PeerId + ":" + d.GroupId;
            long now = NowMillis();
            if (_syncTimes.TryGetValue(key, out long last) && now - last < 15_000)
                continue;
            _syncTimes[key] = now;
            // Historie po importu jde celá a potichu, ne jako nové příspěvky.
            if (_prefs.HistoryDebts().Contains(d.GroupId + ":" + c.PeerId))
            {
                BackfillHistory(d.GroupId, c.PeerId);
                continue;
            }
            List<DataMessage> posts;
            if (d.KnownIds.Count == 0)
            {
                posts = _db.GetAllGroupPosts(d.GroupId, 2000);
            }
            else
            {
                posts = _db.GetGroupPostsMissingNewest(d.GroupId, d.KnownIds, 100,
                    d.KnownIds.Count >= Protocol.MaxSyncIds);
            }
            // Prázdný seznam známých zpráv = nový člen; historie se doplní potichu.
            bool fresh = d.KnownIds.Count == 0 && posts.Count > 0;
            if (fresh)
            {
                c.Send(Protocol.GroupHistoryBegin,
                    Codec.EncodeHistoryMarker(d.GroupId, posts.Count));
            }
            int sent = 0;
            foreach (DataMessage m in posts)
            {
                if (m.Signature == null)
                    continue;
                if (!c.Send(Protocol.GroupPost, EncodePostPayload(m)))
                    break;
                sent++;
            }
            if (fresh && !c.IsClosed)
            {
                c.Send(Protocol.GroupHistoryEnd,
                    Codec.EncodeHistoryMarker(d.GroupId, sent));
            }
        }
    }

    // ------------------------------------------------------------------ poznámky

    /// <summary>Uloží poznámku, podepíše ji a rozešle členům sešitu.</summary>
    public DataNote SaveNote(string? noteId, string notebookId, string? title, string? content)
    {
        DataGroup? g = _db.GetGroup(notebookId);
        IdentityStore.Identity id = EnsureIdentity();
        if (g == null || !g.Notebook())
            throw new InvalidOperationException(Lang.T("Sešit neexistuje"));
        DataMember? me = _db.GetMember(notebookId, id.Id);
        if (me == null || me.Status != Protocol.MemberJoined)
            throw new InvalidOperationException(Lang.T("Nejste členem sešitu"));
        DataNote? old = noteId == null ? null : _db.GetNote(noteId);
        string nid = old != null ? old.Id : RandomId();
        long now = NowMillis();
        long created = old != null && old.Created > 0 ? old.Created : now;
        long updated = Math.Max(now, old != null ? old.Updated + 1 : 0);
        string t = title == null ? "" : title.Trim();
        if (t.Length > Protocol.MaxNoteTitle)
            t = t[..Protocol.MaxNoteTitle];
        string c = content ?? "";
        if (c.Length > Protocol.MaxNoteContent)
            c = c[..Protocol.MaxNoteContent];
        var n = new DataNote(nid, notebookId, t, c, id.Id, _prefs.Name(),
            created, updated, false);
        try
        {
            byte[] payload = Codec.EncodeNote(ToCodecNote(n), id.Priv);
            _db.PutNote(n, false);
            _db.PutNotePayload(n.Id, payload);
            BroadcastNote(n, payload);
            Bus.Post(Bus.REFRESH, null);
            return _db.GetNote(nid)!;
        }
        catch (Exception e)
        {
            throw new InvalidOperationException(Lang.T("Poznámku nelze uložit"), e);
        }
    }

    /// <summary>Smaže poznámku na všech zařízeních (zůstává tichý tombstone).</summary>
    public void DeleteNote(DataNote? note)
    {
        if (note == null)
            return;
        IdentityStore.Identity id = EnsureIdentity();
        long now = Math.Max(NowMillis(), note.Updated + 1);
        var tomb = new DataNote(note.Id, note.NotebookId, note.Title, "", id.Id,
            _prefs.Name(), note.Created, now, true);
        try
        {
            byte[] payload = Codec.EncodeNote(ToCodecNote(tomb), id.Priv);
            _db.PutNote(tomb, false);
            _db.PutNotePayload(tomb.Id, payload);
            BroadcastNote(tomb, payload);
            Bus.Post(Bus.REFRESH, null);
        }
        catch (Exception t)
        {
            LogStore.Warn(TAG, "smazání poznámky", t);
        }
    }

    private void BroadcastNote(DataNote n, byte[] payload)
    {
        string selfId = EnsureIdentity().Id;
        bool any = false;
        foreach (DataMember m in _db.GetMembers(n.NotebookId))
        {
            if (m.Status != Protocol.MemberJoined || m.PeerId == selfId)
                continue;
            if (SendEverywhere(m.PeerId, Protocol.NoteData, payload))
                any = true;
        }
        // Doručeno živě – tuto verzi už ostatní znají (nejde o souběžnou úpravu).
        if (any)
            _db.SetNoteBase(n.Id, n.Updated);
    }

    /// <summary>Po připojení si vyměníme jen novější verze poznámek ve společných sešitech.</summary>
    private void SyncNotes(Connection c)
    {
        try
        {
            if (c.PeerId == null)
                return;
            string selfId = EnsureIdentity().Id;
            var list = new List<NoteSync>();
            foreach (DataGroup g in _db.GetGroups(1))
            {
                DataMember? me = _db.GetMember(g.Id, selfId);
                DataMember? peer = _db.GetMember(g.Id, c.PeerId);
                if (me == null || peer == null || me.Status != Protocol.MemberJoined
                    || peer.Status != Protocol.MemberJoined)
                    continue;
                List<DataNote> notes = _db.GetAllNotes(g.Id, Protocol.MaxNoteSyncIds);
                var ids = new List<string>();
                var updated = new List<long>();
                foreach (DataNote n in notes)
                {
                    ids.Add(n.Id);
                    updated.Add(n.Updated);
                }
                list.Add(new NoteSync(g.Id, ids, updated));
            }
            if (list.Count > 0)
                c.Send(Protocol.NoteSyncRequest, Codec.EncodeNoteSyncRequest(list));
        }
        catch (Exception t)
        {
            LogStore.Warn(TAG, "sync poznámek", t);
        }
    }

    private void HandleNoteSyncRequest(Connection c, byte[] payload)
    {
        List<NoteSync> list = Codec.DecodeNoteSyncRequest(payload);
        string selfId = EnsureIdentity().Id;
        foreach (NoteSync s in list)
        {
            DataMember? peer = _db.GetMember(s.NotebookId, c.PeerId ?? "");
            DataMember? me = _db.GetMember(s.NotebookId, selfId);
            if (peer != null && peer.Status == Protocol.MemberLeft)
            {
                NoticeLeftMember(s.NotebookId, c.PeerId);
                continue;
            }
            if (peer == null || me == null || peer.Status != Protocol.MemberJoined
                || me.Status != Protocol.MemberJoined)
                continue;
            var known = new Dictionary<string, long>(StringComparer.Ordinal);
            for (int i = 0; i < s.Ids.Count; i++)
                known[s.Ids[i]] = s.Updated[i];
            foreach (DataNote n in _db.GetAllNotes(s.NotebookId, Protocol.MaxNoteSyncIds))
            {
                if (known.TryGetValue(n.Id, out long have) && n.Updated <= have)
                    continue;
                byte[]? signed = NotePayload(n);
                if (signed != null)
                    c.Send(Protocol.NoteData, signed);
            }
        }
    }

    /// <summary>
    /// Přeposíláme původní podepsaný rámec, i když je poznámka od jiného
    /// člena.
    /// </summary>
    private byte[]? NotePayload(DataNote n)
    {
        try
        {
            byte[]? stored = _db.GetNotePayload(n.Id);
            if (stored != null)
                return stored;
            IdentityStore.Identity id = EnsureIdentity();
            if (id.Id == n.AuthorId)
            {
                byte[] payload = Codec.EncodeNote(ToCodecNote(n), id.Priv);
                _db.PutNotePayload(n.Id, payload);
                return payload;
            }
            return null;
        }
        catch
        {
            return null;
        }
    }

    private static bool Differs(DataNote a, DataNote b) =>
        a.Title != b.Title || a.Content != b.Content;

    /// <summary>
    /// Kopie verze, která by jinak při sloučení zmizela. ID je odvozené z
    /// původní poznámky a verze, takže když kopii vytvoří obě strany, splyne.
    /// </summary>
    private void SaveConflictCopy(DataNote loser)
    {
        try
        {
            IdentityStore.Identity id = EnsureIdentity();
            byte[] hash = Crypto.Sha256(Crypto.Utf8(
                "conflict:" + loser.Id + ":" + loser.Updated + ":" + loser.AuthorId));
            byte[] first = new byte[16];
            Buffer.BlockCopy(hash, 0, first, 0, 16);
            string cid = Crypto.Hex(first);
            if (_db.GetNote(cid) != null)
                return;
            string who = string.IsNullOrEmpty(loser.AuthorName)
                ? NetInfo.ShortId(loser.AuthorId) : loser.AuthorName!;
            string title = (loser.Title.Length == 0 ? "" : loser.Title + " ") + "(souběžná úprava – " + who + ")";
            if (title.Length > Protocol.MaxNoteTitle)
                title = title[..Protocol.MaxNoteTitle];
            // Pevný čas verze: obě strany vytvoří stejnou kopii.
            var copy = new DataNote(cid, loser.NotebookId, title, loser.Content, id.Id,
                _prefs.Name(), loser.Updated, loser.Updated, false);
            byte[] payload = Codec.EncodeNote(ToCodecNote(copy), id.Priv);
            _db.PutNote(copy, false);
            _db.PutNotePayload(copy.Id, payload);
            BroadcastNote(copy, payload);
            LogStore.Log(TAG, "poznámka: souběžná úprava, kopie " + NetInfo.ShortId(cid)
                + " z " + NetInfo.ShortId(loser.Id));
        }
        catch (Exception t)
        {
            LogStore.Warn(TAG, "kopie poznámky při konfliktu", t);
        }
    }

    private void HandleNoteData(Connection c, byte[] payload)
    {
        NoteData d = Codec.DecodeNote(payload);
        CodecNote cn = d.Note;
        DataGroup? g = _db.GetGroup(cn.NotebookId);
        if (g == null || !g.Notebook())
            return;
        DataMember? sender = _db.GetMember(cn.NotebookId, c.PeerId ?? "");
        DataMember? author = _db.GetMember(cn.NotebookId, cn.AuthorId ?? "");
        if (sender == null || sender.Status != Protocol.MemberJoined)
            return;
        if (author == null || author.Status != Protocol.MemberJoined || author.Pub == null)
            return;
        using (ECDsa key = Crypto.DecodePublic(author.Pub))
        {
            if (!Codec.VerifyNote(d, key))
            {
                LogStore.Warn(TAG, "Neplatný podpis poznámky " + NetInfo.ShortId(cn.Id), null);
                return;
            }
        }
        DataNote incoming = FromCodecNote(cn);
        DataNote? old = _db.GetNote(incoming.Id);
        if (old != null && !old.Deleted && !incoming.Deleted && Differs(old, incoming)
            && old.Updated > _db.GetNoteBase(old.Id))
        {
            // Obě strany upravily poznámku nezávisle (po dobu rozpojení):
            // starší verze se zachová jako kopie, ať se nic neztratí.
            DataNote loser = incoming.Updated > old.Updated ? old : incoming;
            SaveConflictCopy(loser);
        }
        if (old != null && incoming.Updated <= old.Updated)
        {
            _db.SetNoteBase(old.Id, old.Updated);
            return;
        }
        _db.PutNote(incoming, true);
        _db.SetNoteBase(incoming.Id, incoming.Updated);
        _db.PutNotePayload(incoming.Id, payload);
        Bus.Post(Bus.REFRESH, null);
    }

    /// <summary>Doručí všechny poznámky sešitu novému členovi hned po přijetí pozvánky.</summary>
    private void PushNotesTo(string notebookId, string? peerId)
    {
        if (peerId == null)
            return;
        try
        {
            foreach (DataNote n in _db.GetAllNotes(notebookId, Protocol.MaxNoteSyncIds))
            {
                byte[]? signed = NotePayload(n);
                if (signed != null)
                    SendEverywhere(peerId, Protocol.NoteData, signed);
            }
        }
        catch (Exception t)
        {
            LogStore.Warn(TAG, "push poznámek", t);
        }
    }
}
