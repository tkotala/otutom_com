using System.Globalization;
using System.IO;
using System.Security.Cryptography;

namespace NotesOtuTom.Core;

/// <summary>
/// Pomocné metody věrné javovskému chování (String.trim, formátování, dropType).
/// </summary>
internal static class CodecUtil
{
    /// <summary>Aktuální čas v milisekundách od epochy (System.currentTimeMillis()).</summary>
    internal static long NowMillis() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>Java String.trim(): odstraní znaky &lt;= U+0020 na začátku a konci.</summary>
    internal static string JavaTrim(string? s)
    {
        if (s is null)
            return "";
        int start = 0;
        int end = s.Length;
        while (start < end && s[start] <= ' ')
            start++;
        while (end > start && s[end - 1] <= ' ')
            end--;
        if (start == 0 && end == s.Length)
            return s;
        return s.Substring(start, end - start);
    }

    /// <summary>Kontrola přesně 32 malých hex znaků [0-9a-f]{32}.</summary>
    internal static bool IsHex32(string? s)
    {
        if (s is null || s.Length != 32)
            return false;
        foreach (char c in s)
        {
            bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
            if (!ok)
                return false;
        }
        return true;
    }

    internal static void RequireHex32(string? s, string message)
    {
        if (!IsHex32(s))
            throw new IOException(message);
    }

    /// <summary>Zahodí úvodní typový bajt z BufOut (Engine.dropType).</summary>
    internal static byte[] DropType(byte[]? withType)
    {
        if (withType is null || withType.Length < 1)
            return Array.Empty<byte>();
        byte[] output = new byte[withType.Length - 1];
        Buffer.BlockCopy(withType, 1, output, 0, output.Length);
        return output;
    }

    internal static string LongToString(long value) =>
        value.ToString(CultureInfo.InvariantCulture);

    internal static long ParseLong(string s)
    {
        return long.Parse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
    }
}

/// <summary>Skupina / poznámkový sešit (data/Group.java).</summary>
public sealed class Group
{
    public string Id { get; set; } = "";
    public string? Name { get; set; } = "";
    public byte[] Key { get; set; } = Array.Empty<byte>();
    public string? CreatorId { get; set; } = "";
    public string? CreatorName { get; set; } = "";
    public long Created { get; set; }
    public string? LastMessage { get; set; }
    public long LastMessageTime { get; set; }
    public int Unread { get; set; }
    public int MemberCount { get; set; }
    public long MembersUpdated { get; set; }
    /// <summary>0 = chatová skupina, 1 = poznámkový sešit.</summary>
    public int Kind { get; set; }

    public Group()
    {
    }

    public Group(string id, string? name, byte[]? key, string? creatorId, string? creatorName,
        long created, string? lastMessage, long lastMessageTime, int unread, int memberCount,
        long membersUpdated, int kind = 0)
    {
        Id = id;
        Name = name;
        Key = key ?? Array.Empty<byte>();
        CreatorId = creatorId;
        CreatorName = creatorName;
        Created = created;
        LastMessage = lastMessage;
        LastMessageTime = lastMessageTime;
        Unread = unread;
        MemberCount = memberCount;
        MembersUpdated = membersUpdated;
        Kind = kind;
    }

    public bool Notebook() => Kind == 1;
    public bool IsNotebook => Kind == 1;
}

/// <summary>Člen skupiny (data/Member.java).</summary>
public sealed class Member
{
    public string GroupId { get; set; } = "";
    public string PeerId { get; set; } = "";
    public string? Name { get; set; } = "";
    public byte[] Pub { get; set; } = Array.Empty<byte>();
    public int Status { get; set; }
    public long Joined { get; set; }

    public Member()
    {
    }

    public Member(string groupId, string peerId, string? name, byte[]? pub, int status, long joined)
    {
        GroupId = groupId;
        PeerId = peerId;
        Name = name;
        Pub = pub ?? Array.Empty<byte>();
        Status = status;
        Joined = joined;
    }
}

/// <summary>Zpráva / skupinový příspěvek (data/Message.java).</summary>
public sealed class Message
{
    public string Id { get; set; } = "";
    public bool Group { get; set; }
    public string? PeerId { get; set; }
    public string? GroupId { get; set; }
    public string? AuthorId { get; set; }
    public string? AuthorName { get; set; }
    public string? Text { get; set; }
    public string? AttachmentId { get; set; }
    public string? AttachmentName { get; set; }
    public long AttachmentSize { get; set; }
    public string? AttachmentMime { get; set; }
    public string? AttachmentPath { get; set; }
    public long Timestamp { get; set; }
    public string? ReplyTo { get; set; }
    public byte[]? Signature { get; set; }
    public int State { get; set; }
    public bool Incoming { get; set; }

    public Message()
    {
    }

    public Message(string id, bool group, string? peerId, string? groupId, string? authorId,
        string? authorName, string? text, string? attachmentId, string? attachmentName,
        long attachmentSize, string? attachmentMime, string? attachmentPath, long timestamp,
        string? replyTo, byte[]? signature, int state, bool incoming)
    {
        Id = id;
        Group = group;
        PeerId = peerId;
        GroupId = groupId;
        AuthorId = authorId;
        AuthorName = authorName;
        Text = text;
        AttachmentId = attachmentId;
        AttachmentName = attachmentName;
        AttachmentSize = attachmentSize;
        AttachmentMime = attachmentMime;
        AttachmentPath = attachmentPath;
        Timestamp = timestamp;
        ReplyTo = replyTo;
        Signature = signature;
        State = state;
        Incoming = incoming;
    }

    public bool HasAttachment() => !string.IsNullOrEmpty(AttachmentId);

    public bool IsImage() =>
        AttachmentMime is not null && AttachmentMime.StartsWith("image/", StringComparison.Ordinal);

    public string ConversationKey() => Group ? "g:" + GroupId : "c:" + PeerId;
}

/// <summary>Poznámka v sešitě (data/Note.java).</summary>
public sealed class Note
{
    public string Id { get; set; } = "";
    public string NotebookId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Content { get; set; } = "";
    public string? AuthorId { get; set; } = "";
    public string? AuthorName { get; set; } = "";
    public long Created { get; set; }
    public long Updated { get; set; }
    public bool Deleted { get; set; }

    public Note()
    {
    }

    public Note(string id, string notebookId, string? title, string? content, string? authorId,
        string? authorName, long created, long updated, bool deleted)
    {
        Id = id;
        NotebookId = notebookId;
        Title = title ?? "";
        Content = content ?? "";
        AuthorId = authorId;
        AuthorName = authorName;
        Created = created;
        Updated = updated;
        Deleted = deleted;
    }
}

/// <summary>Dekódovaná pozvánka do skupiny / sešitu (Codec.InviteData).</summary>
public sealed class InviteData
{
    public Group Group { get; set; } = new();
    public List<Member> Members { get; set; } = new();
    public string Intro { get; set; } = "";
    public byte[] Signature { get; set; } = Array.Empty<byte>();
    public long Updated { get; set; }

    public InviteData()
    {
    }

    public InviteData(Group group, List<Member> members, string? intro, byte[]? signature, long updated)
    {
        Group = group;
        Members = members;
        Intro = intro ?? "";
        Signature = signature ?? Array.Empty<byte>();
        Updated = updated;
    }
}

/// <summary>Dekódovaný seznam členů (Codec.MembersData).</summary>
public sealed class MembersData
{
    public string GroupId { get; set; } = "";
    public long Updated { get; set; }
    public List<Member> Members { get; set; } = new();
    public byte[] Signature { get; set; } = Array.Empty<byte>();
    public int Kind { get; set; }
    public string? Name { get; set; }

    public MembersData()
    {
    }

    public MembersData(string groupId, long updated, List<Member> members, byte[]? signature,
        int kind, string? name)
    {
        GroupId = groupId;
        Updated = updated;
        Members = members;
        Signature = signature ?? Array.Empty<byte>();
        Kind = kind;
        Name = name;
    }
}

/// <summary>Dekódované přijetí pozvánky (Codec.AcceptData).</summary>
public sealed class AcceptData
{
    public string GroupId { get; set; } = "";
    public Member Member { get; set; } = new();
    public byte[] Signature { get; set; } = Array.Empty<byte>();

    public AcceptData()
    {
    }

    public AcceptData(string groupId, Member member, byte[]? signature)
    {
        GroupId = groupId;
        Member = member;
        Signature = signature ?? Array.Empty<byte>();
    }
}

/// <summary>Dekódovaný odchod člena (Codec.LeaveData).</summary>
public sealed class LeaveData
{
    public string GroupId { get; set; } = "";
    public string PeerId { get; set; } = "";
    public long Timestamp { get; set; }
    public byte[] Signature { get; set; } = Array.Empty<byte>();

    public LeaveData()
    {
    }

    public LeaveData(string groupId, string peerId, long timestamp, byte[]? signature)
    {
        GroupId = groupId;
        PeerId = peerId;
        Timestamp = timestamp;
        Signature = signature ?? Array.Empty<byte>();
    }
}

/// <summary>Dekódované odebrání člena (Codec.KickData).</summary>
public sealed class KickData
{
    public string GroupId { get; set; } = "";
    public string TargetId { get; set; } = "";
    public string ActorId { get; set; } = "";
    public long Timestamp { get; set; }
    public byte[] Signature { get; set; } = Array.Empty<byte>();

    public KickData()
    {
    }

    public KickData(string groupId, string targetId, string actorId, long timestamp, byte[]? signature)
    {
        GroupId = groupId;
        TargetId = targetId;
        ActorId = actorId;
        Timestamp = timestamp;
        Signature = signature ?? Array.Empty<byte>();
    }
}

/// <summary>Dekódované smazání zprávy (Codec.DeleteData).</summary>
public sealed class DeleteData
{
    public bool Group { get; set; }
    public string ConvId { get; set; } = "";
    public string MessageId { get; set; } = "";
    public string ActorId { get; set; } = "";
    public long Timestamp { get; set; }
    public byte[] Signature { get; set; } = Array.Empty<byte>();

    public DeleteData()
    {
    }

    public DeleteData(bool group, string convId, string messageId, string actorId,
        long timestamp, byte[]? signature)
    {
        Group = group;
        ConvId = convId;
        MessageId = messageId;
        ActorId = actorId;
        Timestamp = timestamp;
        Signature = signature ?? Array.Empty<byte>();
    }
}

/// <summary>Dekódované ohraničení historie (Codec.HistoryData).</summary>
public sealed class HistoryData
{
    public string GroupId { get; set; } = "";
    public int Count { get; set; }

    public HistoryData()
    {
    }

    public HistoryData(string groupId, int count)
    {
        GroupId = groupId;
        Count = count;
    }
}

/// <summary>Dekódovaná žádost o synchronizaci skupiny (Codec.SyncData).</summary>
public sealed class SyncData
{
    public string GroupId { get; set; } = "";
    public List<string> KnownIds { get; set; } = new();

    public SyncData()
    {
    }

    public SyncData(string groupId, List<string> knownIds)
    {
        GroupId = groupId;
        KnownIds = knownIds;
    }
}

/// <summary>Dekódovaná poznámka s podpisem (Codec.NoteData).</summary>
public sealed class NoteData
{
    public NotesOtuTom.Core.Note Note { get; set; } = new();
    public byte[] Signature { get; set; } = Array.Empty<byte>();

    public NoteData()
    {
    }

    public NoteData(NotesOtuTom.Core.Note note, byte[]? signature)
    {
        Note = note;
        Signature = signature ?? Array.Empty<byte>();
    }
}

/// <summary>Žádost o doplnění poznámek: sešit + známé verze (id → updated).</summary>
public sealed class NoteSync
{
    public string NotebookId { get; set; } = "";
    public List<string> Ids { get; set; } = new();
    public List<long> Updated { get; set; } = new();

    public NoteSync()
    {
    }

    public NoteSync(string notebookId, IEnumerable<string>? ids, IEnumerable<long>? updated)
    {
        NotebookId = notebookId;
        Ids = ids is null ? new List<string>() : new List<string>(ids);
        Updated = updated is null ? new List<long>() : new List<long>(updated);
    }
}

/// <summary>
/// Kódování/dekódování skupinových zpráv, pozvánek, členů, mazání, historie,
/// synchronizace a poznámek. Bajtově kompatibilní s net/Codec.java.
/// </summary>
public static class Codec
{
    public const string D_POST = "vatra/post/1";
    public const string D_INVITE = "vatra/invite/1";
    public const string D_MEMBERS = "vatra/members/1";
    public const string D_ACCEPT = "vatra/accept/1";
    public const string D_LEAVE = "vatra/leave/1";
    public const string D_KICK = "vatra/kick/1";
    public const string D_DELETE = "vatra/delete/1";
    public const string D_NOTE = "vatra/note/1";

    public const string PostDomain = D_POST;
    public const string InviteDomain = D_INVITE;
    public const string MembersDomain = D_MEMBERS;
    public const string AcceptDomain = D_ACCEPT;
    public const string LeaveDomain = D_LEAVE;
    public const string KickDomain = D_KICK;
    public const string DeleteDomain = D_DELETE;
    public const string NoteDomain = D_NOTE;

    // ---------------- skupinový příspěvek ----------------

    public static Message DecodePost(byte[] payload)
    {
        var input = new BufIn(payload);
        int ver = input.U8();
        if (ver != 1)
            throw new IOException("post version");
        string groupId = input.Str(64);
        string messageId = input.Str(64);
        string authorId = input.Str(64);
        string authorName = input.Str(Protocol.MaxName);
        long ts = input.I64();
        string text = input.LStr(Protocol.MaxText);
        string reply = input.Str(128);
        string attId = input.Str(64);
        string attName = input.Str(Protocol.MaxFileName);
        long attSize = input.I64();
        string attMime = input.Str(128);
        byte[] sig = input.Bytes(200);
        input.RequireEnd();
        if (!CodecUtil.IsHex32(groupId) || !CodecUtil.IsHex32(messageId) ||
            !CodecUtil.IsHex32(authorId))
        {
            throw new IOException("bad ids");
        }
        if (attSize < 0 || attSize > Protocol.MaxAttachment)
            throw new IOException("bad attachment size");
        if (attId.Length != 0 && !CodecUtil.IsHex32(attId))
            throw new IOException("bad attachment id");
        return new Message(messageId, true, null, groupId, authorId, authorName, text,
            attId.Length == 0 ? null : attId, attName, attSize, attMime, null, ts, reply, sig,
            Protocol.StateIncoming, true);
    }

    /// <summary>Vrací raw rámec s typovým bajtem Protocol.GROUP_POST a podpisem.</summary>
    public static byte[] EncodePost(Message m, ECDsa priv)
    {
        byte[] sig = Crypto.Sign(priv, CanonicalPost(m));
        return EncodePostWithSig(m, sig);
    }

    public static byte[] EncodePostPayload(Message m, ECDsa priv)
    {
        byte[] sig = Crypto.Sign(priv, CanonicalPost(m));
        return EncodePostPayload(m, sig);
    }

    public static byte[] EncodePostPayload(Message m, byte[]? sig)
    {
        byte[] withType = EncodePostWithSig(m, sig);
        return CodecUtil.DropType(withType);
    }

    public static byte[] SignPost(Message m, ECDsa priv) =>
        Crypto.Sign(priv, CanonicalPost(m));

    private static byte[] EncodePostWithSig(Message m, byte[]? sig)
    {
        byte[] raw = new BufOut(0)
            .U8(1)
            .Str(m.GroupId, 64)
            .Str(m.Id, 64)
            .Str(m.AuthorId, 64)
            .Str(m.AuthorName, Protocol.MaxName)
            .I64(m.Timestamp)
            .LStr(m.Text ?? "", Protocol.MaxText)
            .Str(m.ReplyTo ?? "", 128)
            .Str(m.AttachmentId ?? "", 64)
            .Str(m.AttachmentName ?? "", Protocol.MaxFileName)
            .I64(m.AttachmentSize)
            .Str(m.AttachmentMime ?? "", 128)
            .Bytes(sig)
            .Finish();
        raw[0] = (byte)Protocol.GroupPost;
        return raw;
    }

    public static byte[] EncodePostPayload(Message m)
    {
        if (m.Signature is null)
            throw new ArgumentException("unsigned post");
        return EncodePostPayload(m, m.Signature);
    }

    public static bool VerifyPost(Message m, ECDsa pub)
    {
        try
        {
            return Crypto.Verify(pub, CanonicalPost(m), m.Signature);
        }
        catch
        {
            return false;
        }
    }

    public static byte[] CanonicalPost(Message m)
    {
        return new BufOut(0).Str(D_POST, 64).U8(1)
            .Str(m.GroupId, 64).Str(m.Id, 64).Str(m.AuthorId, 64)
            .Str(m.AuthorName, Protocol.MaxName).I64(m.Timestamp)
            .LStr(m.Text ?? "", Protocol.MaxText)
            .Str(m.ReplyTo ?? "", 128)
            .Str(m.AttachmentId ?? "", 64)
            .Str(m.AttachmentName ?? "", Protocol.MaxFileName)
            .I64(m.AttachmentSize)
            .Str(m.AttachmentMime ?? "", 128)
            .Finish();
    }

    // ---------------- pozvánka / členové ----------------

    public static byte[] EncodeInvite(Group g, IReadOnlyList<Member> members, string? intro,
        ECDsa priv)
    {
        long updated = g.MembersUpdated > 0 ? g.MembersUpdated : CodecUtil.NowMillis();
        var canonicalGroup = new Group(g.Id, g.Name, g.Key, g.CreatorId, g.CreatorName,
            g.Created, g.LastMessage, g.LastMessageTime, g.Unread, g.MemberCount, updated,
            g.Kind);
        byte[] unsigned = InviteCanonical(canonicalGroup, members, intro);
        byte[] sig = Crypto.Sign(priv, unsigned);
        var b = new BufOut(0).U8(1).Str(g.Id, 64).Str(g.Name, Protocol.MaxGroupName)
            .Bytes(g.Key).Str(g.CreatorId, 64).Str(g.CreatorName, Protocol.MaxName)
            .I64(updated)
            .LStr(intro ?? "", 500)
            .U16(members.Count);
        foreach (Member m in members)
            WriteMember(b, m);
        b.Bytes(sig);
        if (g.Kind != 0)
            b.U8(g.Kind);
        return CodecUtil.DropType(b.Finish());
    }

    public static InviteData DecodeInvite(byte[] payload)
    {
        var input = new BufIn(payload);
        int ver = input.U8();
        if (ver != 1)
            throw new IOException("invite version");
        string id = input.Str(64);
        string name = input.Str(Protocol.MaxGroupName);
        byte[] key = input.Bytes(64);
        string creatorId = input.Str(64);
        string creatorName = input.Str(Protocol.MaxName);
        long updated = input.I64();
        string intro = input.LStr(500);
        int n = input.U16();
        if (n > Protocol.MaxGroupMembers)
            throw new IOException("too many members");
        var members = new List<Member>();
        for (int i = 0; i < n; i++)
            members.Add(ReadMember(input, id));
        byte[] sig = input.Bytes(200);
        int kind = input.Remaining() > 0 ? input.U8() : 0;
        input.RequireEnd();
        if (!CodecUtil.IsHex32(id))
            throw new IOException("group id");
        if (key.Length != 32)
            throw new IOException("group key");
        var g = new Group(id, name, key, creatorId, creatorName, CodecUtil.NowMillis(),
            null, 0, 0, members.Count, updated, kind);
        return new InviteData(g, members, intro, sig, updated);
    }

    public static bool VerifyInvite(InviteData data, ECDsa inviterPub)
    {
        try
        {
            return Crypto.Verify(inviterPub,
                InviteCanonical(data.Group, data.Members, data.Intro), data.Signature);
        }
        catch
        {
            return false;
        }
    }

    public static byte[] InviteCanonical(Group g, IReadOnlyList<Member> members, string? intro)
    {
        var b = new BufOut(0).Str(D_INVITE, 64).U8(1).Str(g.Id, 64)
            .Str(g.Name, Protocol.MaxGroupName).Bytes(g.Key).Str(g.CreatorId, 64)
            .Str(g.CreatorName, Protocol.MaxName).I64(g.MembersUpdated)
            .LStr(intro ?? "", 500).U16(members.Count);
        foreach (Member m in members)
            WriteMember(b, m);
        if (g.Kind != 0)
            b.U8(g.Kind);
        return b.Finish();
    }

    public static byte[] EncodeMembers(Group g, IReadOnlyList<Member> members, ECDsa priv)
    {
        byte[] unsigned = MembersCanonical(g, members);
        byte[] sig = Crypto.Sign(priv, unsigned);
        var b = new BufOut(0).U8(1).Str(g.Id, 64).I64(g.MembersUpdated)
            .U16(members.Count);
        foreach (Member m in members)
            WriteMember(b, m);
        b.Bytes(sig);
        // Druh a název posíláme vždy (od 0.9.3 i u skupin – kvůli přejmenování); starší
        // verze je u skupin přečtou a ignorují.
        b.U8(g.Kind);
        b.Str(g.Name ?? "", Protocol.MaxGroupName);
        return CodecUtil.DropType(b.Finish());
    }

    public static MembersData DecodeMembers(byte[] payload)
    {
        var input = new BufIn(payload);
        int ver = input.U8();
        if (ver != 1)
            throw new IOException("members version");
        string groupId = input.Str(64);
        long updated = input.I64();
        int n = input.U16();
        if (n > Protocol.MaxGroupMembers)
            throw new IOException("too many members");
        var members = new List<Member>();
        for (int i = 0; i < n; i++)
            members.Add(ReadMember(input, groupId));
        byte[] sig = input.Bytes(200);
        int kind = input.Remaining() > 0 ? input.U8() : 0;
        string? name = input.Remaining() > 0 ? input.Str(Protocol.MaxGroupName) : null;
        input.RequireEnd();
        return new MembersData(groupId, updated, members, sig, kind, name);
    }

    public static bool VerifyMembers(MembersData d, ECDsa senderPub)
    {
        try
        {
            var g = new Group(d.GroupId, "", new byte[32], "", "", 0, null, 0, 0, 0,
                d.Updated, 0);
            return Crypto.Verify(senderPub, MembersCanonical(g, d.Members), d.Signature);
        }
        catch
        {
            return false;
        }
    }

    public static byte[] MembersCanonical(Group g, IReadOnlyList<Member> members)
    {
        var b = new BufOut(0).Str(D_MEMBERS, 64).U8(1).Str(g.Id, 64)
            .I64(g.MembersUpdated).U16(members.Count);
        foreach (Member m in members)
            WriteMember(b, m);
        return b.Finish();
    }

    public static byte[] EncodeAccept(Group g, Member me, ECDsa priv)
    {
        byte[] unsigned = AcceptCanonical(g.Id, me);
        byte[] sig = Crypto.Sign(priv, unsigned);
        var b = new BufOut(0).U8(1).Str(g.Id, 64).Str(me.PeerId, 64)
            .Str(me.Name, Protocol.MaxName).Bytes(me.Pub).I64(me.Joined).Bytes(sig);
        return CodecUtil.DropType(b.Finish());
    }

    public static AcceptData DecodeAccept(byte[] payload)
    {
        var input = new BufIn(payload);
        int ver = input.U8();
        if (ver != 1)
            throw new IOException("accept version");
        string groupId = input.Str(64);
        string peerId = input.Str(64);
        string name = input.Str(Protocol.MaxName);
        byte[] pub = input.Bytes(Crypto.PubLen);
        long joined = input.I64();
        byte[] sig = input.Bytes(200);
        input.RequireEnd();
        if (!string.Equals(Crypto.PeerId(pub), peerId, StringComparison.Ordinal))
            throw new IOException("accept pub mismatch");
        var m = new Member(groupId, peerId, name, pub, Protocol.MemberJoined, joined);
        return new AcceptData(groupId, m, sig);
    }

    public static bool VerifyAccept(AcceptData d)
    {
        try
        {
            using ECDsa pub = Crypto.DecodePublic(d.Member.Pub);
            return Crypto.Verify(pub, AcceptCanonical(d.GroupId, d.Member), d.Signature);
        }
        catch
        {
            return false;
        }
    }

    public static byte[] AcceptCanonical(string groupId, Member m)
    {
        return new BufOut(0).Str(D_ACCEPT, 64).U8(1).Str(groupId, 64)
            .Str(m.PeerId, 64).Str(m.Name, Protocol.MaxName).Bytes(m.Pub).I64(m.Joined).Finish();
    }

    public static byte[] EncodeLeave(string groupId, string peerId, long ts, ECDsa priv)
    {
        byte[] unsigned = LeaveCanonical(groupId, peerId, ts);
        byte[] sig = Crypto.Sign(priv, unsigned);
        var b = new BufOut(0).U8(1).Str(groupId, 64).Str(peerId, 64).I64(ts).Bytes(sig);
        return CodecUtil.DropType(b.Finish());
    }

    public static LeaveData DecodeLeave(byte[] payload)
    {
        var input = new BufIn(payload);
        int ver = input.U8();
        if (ver != 1)
            throw new IOException("leave version");
        string groupId = input.Str(64);
        string peerId = input.Str(64);
        long ts = input.I64();
        byte[] sig = input.Bytes(200);
        input.RequireEnd();
        return new LeaveData(groupId, peerId, ts, sig);
    }

    public static bool VerifyLeave(LeaveData d, ECDsa pub)
    {
        try
        {
            return Crypto.Verify(pub, LeaveCanonical(d.GroupId, d.PeerId, d.Timestamp), d.Signature);
        }
        catch
        {
            return false;
        }
    }

    public static byte[] LeaveCanonical(string groupId, string peerId, long ts)
    {
        return new BufOut(0).Str(D_LEAVE, 64).U8(1).Str(groupId, 64)
            .Str(peerId, 64).I64(ts).Finish();
    }

    // ---------------- odebrání člena a mazání zpráv ----------------

    public static byte[] EncodeKick(string groupId, string targetId, string actorId,
        long ts, ECDsa priv)
    {
        byte[] sig = Crypto.Sign(priv, KickCanonical(groupId, targetId, actorId, ts));
        var b = new BufOut(0).U8(1).Str(groupId, 64).Str(targetId, 64)
            .Str(actorId, 64).I64(ts).Bytes(sig);
        return CodecUtil.DropType(b.Finish());
    }

    public static KickData DecodeKick(byte[] payload)
    {
        var input = new BufIn(payload);
        int ver = input.U8();
        if (ver != 1)
            throw new IOException("kick version");
        string groupId = input.Str(64);
        string targetId = input.Str(64);
        string actorId = input.Str(64);
        long ts = input.I64();
        byte[] sig = input.Bytes(200);
        input.RequireEnd();
        return new KickData(groupId, targetId, actorId, ts, sig);
    }

    public static bool VerifyKick(KickData d, ECDsa pub)
    {
        try
        {
            return Crypto.Verify(pub,
                KickCanonical(d.GroupId, d.TargetId, d.ActorId, d.Timestamp), d.Signature);
        }
        catch
        {
            return false;
        }
    }

    public static byte[] KickCanonical(string groupId, string targetId, string actorId, long ts)
    {
        return new BufOut(0).Str(D_KICK, 64).U8(1).Str(groupId, 64)
            .Str(targetId, 64).Str(actorId, 64).I64(ts).Finish();
    }

    public static byte[] EncodeDelete(bool group, string convId, string messageId,
        string actorId, long ts, ECDsa priv)
    {
        byte[] sig = Crypto.Sign(priv, DeleteCanonical(group, convId, messageId, actorId, ts));
        var b = new BufOut(0).U8(1).U8(group ? 1 : 0).Str(convId, 64)
            .Str(messageId, 64).Str(actorId, 64).I64(ts).Bytes(sig);
        return CodecUtil.DropType(b.Finish());
    }

    public static DeleteData DecodeDelete(byte[] payload)
    {
        var input = new BufIn(payload);
        int ver = input.U8();
        if (ver != 1)
            throw new IOException("delete version");
        int g = input.U8();
        if (g != 0 && g != 1)
            throw new IOException("delete group flag");
        string convId = input.Str(64);
        string messageId = input.Str(64);
        string actorId = input.Str(64);
        long ts = input.I64();
        byte[] sig = input.Bytes(200);
        input.RequireEnd();
        if (!CodecUtil.IsHex32(messageId))
            throw new IOException("delete id");
        return new DeleteData(g == 1, convId, messageId, actorId, ts, sig);
    }

    public static bool VerifyDelete(DeleteData d, ECDsa pub)
    {
        try
        {
            return Crypto.Verify(pub,
                DeleteCanonical(d.Group, d.ConvId, d.MessageId, d.ActorId, d.Timestamp),
                d.Signature);
        }
        catch
        {
            return false;
        }
    }

    public static byte[] DeleteCanonical(bool group, string convId, string messageId,
        string actorId, long ts)
    {
        return new BufOut(0).Str(D_DELETE, 64).U8(1).U8(group ? 1 : 0)
            .Str(convId, 64).Str(messageId, 64).Str(actorId, 64).I64(ts).Finish();
    }

    // ---------------- historie skupiny (backfill) ----------------

    public static byte[] EncodeHistoryMarker(string groupId, int count)
    {
        var b = new BufOut(0).U8(1).Str(groupId, 64).I32(count);
        return CodecUtil.DropType(b.Finish());
    }

    public static HistoryData DecodeHistoryMarker(byte[] payload)
    {
        var input = new BufIn(payload);
        int ver = input.U8();
        if (ver != 1)
            throw new IOException("history marker version");
        string groupId = input.Str(64);
        int count = input.I32();
        input.RequireEnd();
        if (!CodecUtil.IsHex32(groupId))
            throw new IOException("bad group id");
        return new HistoryData(groupId, count);
    }

    // ---------------- synchronizace ----------------

    public static byte[] EncodeSyncRequest(IEnumerable<string> groupIds,
        IEnumerable<IEnumerable<string>> known)
    {
        var groups = groupIds.ToList();
        var knownLists = new List<List<string>>();
        foreach (IEnumerable<string> items in known)
            knownLists.Add(items is null ? new List<string>() : new List<string>(items));

        var b = new BufOut(0).U8(1).U16(groups.Count);
        for (int i = 0; i < groups.Count; i++)
        {
            b.Str(groups[i], 64);
            List<string> ids = knownLists[i];
            var valid = new List<string>();
            foreach (string id in ids)
            {
                if (id is not null && id.Length == 32)
                    valid.Add(id);
                if (valid.Count >= Protocol.MaxSyncIds)
                    break;
            }
            b.U16(valid.Count);
            foreach (string id in valid)
                b.Raw(Crypto.Unhex(id));
        }
        return CodecUtil.DropType(b.Finish());
    }

    public static List<SyncData> DecodeSyncRequest(byte[] payload)
    {
        var input = new BufIn(payload);
        int ver = input.U8();
        if (ver != 1)
            throw new IOException("sync version");
        int groups = input.U16();
        if (groups > 100)
            throw new IOException("too many groups");
        var output = new List<SyncData>();
        for (int i = 0; i < groups; i++)
        {
            string gid = input.Str(64);
            int n = input.U16();
            if (n > Protocol.MaxSyncIds)
                throw new IOException("too many ids");
            var ids = new List<string>();
            for (int j = 0; j < n; j++)
                ids.Add(Crypto.Hex(input.Fixed(16)));
            output.Add(new SyncData(gid, ids));
        }
        input.RequireEnd();
        return output;
    }

    // ---------------- pomocné ----------------

    private static void WriteMember(BufOut b, Member m)
    {
        b.Str(m.PeerId, 64).Str(m.Name ?? "", Protocol.MaxName)
            .Bytes(m.Pub).U8(m.Status).I64(m.Joined);
    }

    private static Member ReadMember(BufIn input, string groupId)
    {
        string peerId = input.Str(64);
        string name = input.Str(Protocol.MaxName);
        byte[] pub = input.Bytes(Crypto.PubLen);
        int status = input.U8();
        long joined = input.I64();
        if (!string.Equals(Crypto.PeerId(pub), peerId, StringComparison.Ordinal))
            throw new IOException("member pub mismatch");
        return new Member(groupId, peerId, name, pub, status, joined);
    }

    // ---------------- poznámky ----------------

    public static byte[] EncodeNotePayload(Note n, byte[]? signature)
    {
        var b = new BufOut(0).U8(1)
            .Str(n.NotebookId, 64)
            .Str(n.Id, 64)
            .Str(n.Title ?? "", Protocol.MaxNoteTitle)
            .LStr(n.Content ?? "", Protocol.MaxNoteContent)
            .I64(n.Updated)
            .U8(n.Deleted ? 1 : 0)
            .Str(n.AuthorId, 64)
            .Str(n.AuthorName ?? "", Protocol.MaxName)
            .Str(n.Created > 0 ? CodecUtil.LongToString(n.Created) : "0", 32)
            .Bytes(signature);
        return CodecUtil.DropType(b.Finish());
    }

    public static byte[] EncodeNote(Note n, ECDsa priv)
    {
        byte[] sig = Crypto.Sign(priv, NoteCanonical(n));
        return EncodeNotePayload(n, sig);
    }

    public static NoteData DecodeNote(byte[] payload)
    {
        var input = new BufIn(payload);
        int ver = input.U8();
        if (ver != 1)
            throw new IOException("note version");
        string notebookId = input.Str(64);
        string id = input.Str(64);
        string title = input.Str(Protocol.MaxNoteTitle);
        string content = input.LStr(Protocol.MaxNoteContent);
        long updated = input.I64();
        bool deleted = input.U8() == 1;
        string authorId = input.Str(64);
        string authorName = input.Str(Protocol.MaxName);
        long created = CodecUtil.ParseLong(input.Str(32));
        byte[] sig = input.Bytes(200);
        input.RequireEnd();
        if (!CodecUtil.IsHex32(notebookId) || !CodecUtil.IsHex32(id))
            throw new IOException("note id");
        var n = new Note(id, notebookId, title, content, authorId, authorName,
            created, updated, deleted);
        return new NoteData(n, sig);
    }

    public static bool VerifyNote(NoteData d, ECDsa authorPub)
    {
        try
        {
            return Crypto.Verify(authorPub, NoteCanonical(d.Note), d.Signature);
        }
        catch
        {
            return false;
        }
    }

    public static byte[] NoteCanonical(Note n)
    {
        return new BufOut(0).Str(D_NOTE, 64).U8(1)
            .Str(n.NotebookId, 64).Str(n.Id, 64)
            .Str(n.Title ?? "", Protocol.MaxNoteTitle)
            .LStr(n.Content ?? "", Protocol.MaxNoteContent)
            .I64(n.Updated).U8(n.Deleted ? 1 : 0)
            .Str(n.AuthorId, 64)
            .Str(n.AuthorName ?? "", Protocol.MaxName)
            .Str(n.Created > 0 ? CodecUtil.LongToString(n.Created) : "0", 32)
            .Finish();
    }

    public static byte[] EncodeNoteSyncRequest(IEnumerable<NoteSync> list)
    {
        var items = list.ToList();
        int n = Math.Min(items.Count, 200);
        var b = new BufOut(0).U8(1).U16(n);
        for (int i = 0; i < n; i++)
        {
            NoteSync s = items[i];
            b.Str(s.NotebookId, 64);
            int m = Math.Min(s.Ids.Count, Protocol.MaxNoteSyncIds);
            b.U16(m);
            for (int j = 0; j < m; j++)
            {
                b.Str(s.Ids[j], 64);
                b.I64(s.Updated[j]);
            }
        }
        return CodecUtil.DropType(b.Finish());
    }

    public static List<NoteSync> DecodeNoteSyncRequest(byte[] payload)
    {
        var input = new BufIn(payload);
        int ver = input.U8();
        if (ver != 1)
            throw new IOException("note sync version");
        int count = input.U16();
        if (count > 200)
            throw new IOException("too many notebooks");
        var output = new List<NoteSync>();
        for (int i = 0; i < count; i++)
        {
            string notebookId = input.Str(64);
            int m = input.U16();
            if (m > Protocol.MaxNoteSyncIds)
                throw new IOException("too many notes");
            var ids = new List<string>();
            var updated = new List<long>();
            for (int j = 0; j < m; j++)
            {
                ids.Add(input.Str(64));
                updated.Add(input.I64());
            }
            output.Add(new NoteSync(notebookId, ids, updated));
        }
        input.RequireEnd();
        return output;
    }
}
