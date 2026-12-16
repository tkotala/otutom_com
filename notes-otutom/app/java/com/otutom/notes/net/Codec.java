package com.otutom.notes.net;

import java.io.IOException;
import java.security.interfaces.ECPrivateKey;
import java.security.interfaces.ECPublicKey;
import java.util.ArrayList;
import java.util.List;

import com.otutom.notes.core.Crypto;
import com.otutom.notes.core.Protocol;
import com.otutom.notes.core.Wire;
import com.otutom.notes.data.Group;
import com.otutom.notes.data.Member;
import com.otutom.notes.data.Message;
import com.otutom.notes.data.Note;

/** Kódování skupinových zpráv, pozvánek a synchronizace. */
public final class Codec {
    private static final String D_POST = "vatra/post/1";
    private static final String D_INVITE = "vatra/invite/1";
    private static final String D_MEMBERS = "vatra/members/1";
    private static final String D_ACCEPT = "vatra/accept/1";
    private static final String D_LEAVE = "vatra/leave/1";
    private static final String D_KICK = "vatra/kick/1";
    private static final String D_DELETE = "vatra/delete/1";
    private static final String D_NOTE = "vatra/note/1";

    private Codec() {}

    // ---------------- skupinový příspěvek ----------------

    public static Message decodePost(byte[] payload) throws Exception {
        Wire.BufIn in = new Wire.BufIn(payload);
        int ver = in.u8();
        if (ver != 1) throw new IOException("post version");
        String groupId = in.str(64);
        String messageId = in.str(64);
        String authorId = in.str(64);
        String authorName = in.str(Protocol.MAX_NAME);
        long ts = in.i64();
        String text = in.lstr(Protocol.MAX_TEXT);
        String reply = in.str(128);
        String attId = in.str(64);
        String attName = in.str(Protocol.MAX_FILE_NAME);
        long attSize = in.i64();
        String attMime = in.str(128);
        byte[] sig = in.bytes(200);
        in.requireEnd();
        if (!groupId.matches("[0-9a-f]{32}") || !messageId.matches("[0-9a-f]{32}")
                || !authorId.matches("[0-9a-f]{32}")) {
            throw new IOException("bad ids");
        }
        if (attSize < 0 || attSize > Protocol.MAX_ATTACHMENT) throw new IOException("bad attachment size");
        if (!attId.isEmpty() && !attId.matches("[0-9a-f]{32}")) throw new IOException("bad attachment id");
        return new Message(messageId, true, null, groupId, authorId, authorName, text,
                attId.isEmpty() ? null : attId, attName, attSize, attMime, null, ts, reply, sig,
                Protocol.STATE_INCOMING, true);
    }

    public static byte[] encodePost(Message m, ECPrivateKey priv) throws Exception {
        byte[] sig = Crypto.sign(priv, canonicalPost(m));
        byte[] withType = encodePostWithSig(m, sig);
        return withType;
    }

    public static byte[] encodePostPayload(Message m, ECPrivateKey priv) throws Exception {
        byte[] sig = Crypto.sign(priv, canonicalPost(m));
        return encodePostPayload(m, sig);
    }

    public static byte[] encodePostPayload(Message m, byte[] sig) throws Exception {
        byte[] withType = encodePostWithSig(m, sig);
        byte[] out = new byte[withType.length - 1];
        System.arraycopy(withType, 1, out, 0, out.length);
        return out;
    }

    public static byte[] signPost(Message m, ECPrivateKey priv) throws Exception {
        return Crypto.sign(priv, canonicalPost(m));
    }

    private static byte[] encodePostWithSig(Message m, byte[] sig) throws Exception {
        Wire.BufOut b = new Wire.BufOut(0);
        b.u8(1);
        b.str(m.groupId, 64);
        b.str(m.id, 64);
        b.str(m.authorId, 64);
        b.str(m.authorName, Protocol.MAX_NAME);
        b.i64(m.timestamp);
        b.lstr(m.text == null ? "" : m.text, Protocol.MAX_TEXT);
        b.str(m.replyTo == null ? "" : m.replyTo, 128);
        b.str(m.attachmentId == null ? "" : m.attachmentId, 64);
        b.str(m.attachmentName == null ? "" : m.attachmentName, Protocol.MAX_FILE_NAME);
        b.i64(m.attachmentSize);
        b.str(m.attachmentMime == null ? "" : m.attachmentMime, 128);
        b.bytes(sig);
        byte[] withType = b.finish();
        withType[0] = (byte) Protocol.GROUP_POST;
        return withType;
    }

    public static byte[] encodePostPayload(Message m) throws Exception {
        if (m.signature == null) throw new IllegalArgumentException("unsigned post");
        return encodePostPayload(m, m.signature);
    }

    public static boolean verifyPost(Message m, ECPublicKey pub) {
        try {
            return Crypto.verify(pub, canonicalPost(m), m.signature);
        } catch (Throwable t) {
            return false;
        }
    }

    private static byte[] canonicalPost(Message m) {
        Wire.BufOut b = new Wire.BufOut(0).str(D_POST, 64).u8(1)
                .str(m.groupId, 64).str(m.id, 64).str(m.authorId, 64)
                .str(m.authorName, Protocol.MAX_NAME).i64(m.timestamp)
                .lstr(m.text == null ? "" : m.text, Protocol.MAX_TEXT)
                .str(m.replyTo == null ? "" : m.replyTo, 128)
                .str(m.attachmentId == null ? "" : m.attachmentId, 64)
                .str(m.attachmentName == null ? "" : m.attachmentName, Protocol.MAX_FILE_NAME)
                .i64(m.attachmentSize)
                .str(m.attachmentMime == null ? "" : m.attachmentMime, 128);
        return b.finish();
    }

    // ---------------- pozvánka / členové ----------------

    public static final class InviteData {
        public final Group group;
        public final List<Member> members;
        public final String intro;
        public final byte[] signature;
        public final long updated;

        InviteData(Group group, List<Member> members, String intro, byte[] signature, long updated) {
            this.group = group;
            this.members = members;
            this.intro = intro;
            this.signature = signature;
            this.updated = updated;
        }
    }

    public static byte[] encodeInvite(Group g, List<Member> members, String intro,
                                      ECPrivateKey priv) throws Exception {
        long updated = g.membersUpdated > 0 ? g.membersUpdated : System.currentTimeMillis();
        Group canonicalGroup = new Group(g.id, g.name, g.key, g.creatorId, g.creatorName,
                g.created, g.lastMessage, g.lastMessageTime, g.unread, g.memberCount, updated,
                g.kind);
        byte[] unsigned = inviteCanonical(canonicalGroup, members, intro);
        byte[] sig = Crypto.sign(priv, unsigned);
        Wire.BufOut b = new Wire.BufOut(0).u8(1).str(g.id, 64).str(g.name, Protocol.MAX_GROUP_NAME)
                .bytes(g.key).str(g.creatorId, 64).str(g.creatorName, Protocol.MAX_NAME)
                .i64(updated)
                .lstr(intro == null ? "" : intro, 500)
                .u16(members.size());
        for (Member m : members) writeMember(b, m);
        b.bytes(sig);
        if (g.kind != 0) b.u8(g.kind);
        byte[] raw = b.finish();
        raw[0] = (byte) Protocol.GROUP_INVITE;
        byte[] out = new byte[raw.length - 1];
        System.arraycopy(raw, 1, out, 0, out.length);
        return out;
    }

    public static InviteData decodeInvite(byte[] payload) throws Exception {
        Wire.BufIn in = new Wire.BufIn(payload);
        int ver = in.u8();
        if (ver != 1) throw new IOException("invite version");
        String id = in.str(64);
        String name = in.str(Protocol.MAX_GROUP_NAME);
        byte[] key = in.bytes(64);
        String creatorId = in.str(64);
        String creatorName = in.str(Protocol.MAX_NAME);
        long updated = in.i64();
        String intro = in.lstr(500);
        int n = in.u16();
        if (n > Protocol.MAX_GROUP_MEMBERS) throw new IOException("too many members");
        List<Member> members = new ArrayList<>();
        for (int i = 0; i < n; i++) members.add(readMember(in, id));
        byte[] sig = in.bytes(200);
        int kind = in.remaining() > 0 ? in.u8() : 0;
        in.requireEnd();
        if (!id.matches("[0-9a-f]{32}")) throw new IOException("group id");
        if (key.length != 32) throw new IOException("group key");
        Group g = new Group(id, name, key, creatorId, creatorName, System.currentTimeMillis(),
                null, 0, 0, members.size(), updated, kind);
        return new InviteData(g, members, intro, sig, updated);
    }

    public static boolean verifyInvite(InviteData data, ECPublicKey inviterPub) {
        try {
            return Crypto.verify(inviterPub, inviteCanonical(data.group, data.members, data.intro), data.signature);
        } catch (Throwable t) {
            return false;
        }
    }

    private static byte[] inviteCanonical(Group g, List<Member> members, String intro) {
        Wire.BufOut b = new Wire.BufOut(0).str(D_INVITE, 64).u8(1).str(g.id, 64)
                .str(g.name, Protocol.MAX_GROUP_NAME).bytes(g.key).str(g.creatorId, 64)
                .str(g.creatorName, Protocol.MAX_NAME).i64(g.membersUpdated)
                .lstr(intro == null ? "" : intro, 500).u16(members.size());
        for (Member m : members) writeMember(b, m);
        if (g.kind != 0) b.u8(g.kind);
        return b.finish();
    }

    public static byte[] encodeMembers(Group g, List<Member> members, ECPrivateKey priv) throws Exception {
        byte[] unsigned = membersCanonical(g, members);
        byte[] sig = Crypto.sign(priv, unsigned);
        Wire.BufOut b = new Wire.BufOut(0).u8(1).str(g.id, 64).i64(g.membersUpdated)
                .u16(members.size());
        for (Member m : members) writeMember(b, m);
        b.bytes(sig);
        // Druh a název posíláme vždy (od 0.9.3 i u skupin – kvůli přejmenování); starší
        // verze je u skupin přečtou a ignorují.
        b.u8(g.kind);
        b.str(g.name == null ? "" : g.name, Protocol.MAX_GROUP_NAME);
        byte[] raw = b.finish();
        byte[] out = new byte[raw.length - 1];
        System.arraycopy(raw, 1, out, 0, out.length);
        return out;
    }

    public static final class MembersData {
        public final String groupId;
        public final long updated;
        public final List<Member> members;
        public final byte[] signature;
        public final int kind;
        public final String name;

        MembersData(String groupId, long updated, List<Member> members, byte[] signature,
                    int kind, String name) {
            this.groupId = groupId;
            this.updated = updated;
            this.members = members;
            this.signature = signature;
            this.kind = kind;
            this.name = name;
        }
    }

    public static MembersData decodeMembers(byte[] payload) throws Exception {
        Wire.BufIn in = new Wire.BufIn(payload);
        int ver = in.u8();
        if (ver != 1) throw new IOException("members version");
        String groupId = in.str(64);
        long updated = in.i64();
        int n = in.u16();
        if (n > Protocol.MAX_GROUP_MEMBERS) throw new IOException("too many members");
        List<Member> members = new ArrayList<>();
        for (int i = 0; i < n; i++) members.add(readMember(in, groupId));
        byte[] sig = in.bytes(200);
        int kind = in.remaining() > 0 ? in.u8() : 0;
        String name = in.remaining() > 0 ? in.str(Protocol.MAX_GROUP_NAME) : null;
        in.requireEnd();
        return new MembersData(groupId, updated, members, sig, kind, name);
    }

    public static boolean verifyMembers(MembersData d, ECPublicKey senderPub) {
        try {
            Group g = new Group(d.groupId, "", new byte[32], "", "", 0, null, 0, 0, 0, d.updated);
            return Crypto.verify(senderPub, membersCanonical(g, d.members), d.signature);
        } catch (Throwable t) {
            return false;
        }
    }

    private static byte[] membersCanonical(Group g, List<Member> members) {
        Wire.BufOut b = new Wire.BufOut(0).str(D_MEMBERS, 64).u8(1).str(g.id, 64)
                .i64(g.membersUpdated).u16(members.size());
        for (Member m : members) writeMember(b, m);
        return b.finish();
    }

    public static byte[] encodeAccept(Group g, Member me, ECPrivateKey priv) throws Exception {
        byte[] unsigned = acceptCanonical(g.id, me);
        byte[] sig = Crypto.sign(priv, unsigned);
        Wire.BufOut b = new Wire.BufOut(0).u8(1).str(g.id, 64).str(me.peerId, 64)
                .str(me.name, Protocol.MAX_NAME).bytes(me.pub).i64(me.joined).bytes(sig);
        byte[] raw = b.finish();
        byte[] out = new byte[raw.length - 1];
        System.arraycopy(raw, 1, out, 0, out.length);
        return out;
    }

    public static final class AcceptData {
        public final String groupId;
        public final Member member;
        public final byte[] signature;

        AcceptData(String groupId, Member member, byte[] signature) {
            this.groupId = groupId;
            this.member = member;
            this.signature = signature;
        }
    }

    public static AcceptData decodeAccept(byte[] payload) throws Exception {
        Wire.BufIn in = new Wire.BufIn(payload);
        int ver = in.u8();
        if (ver != 1) throw new IOException("accept version");
        String groupId = in.str(64);
        String peerId = in.str(64);
        String name = in.str(Protocol.MAX_NAME);
        byte[] pub = in.bytes(Crypto.PUB_LEN);
        long joined = in.i64();
        byte[] sig = in.bytes(200);
        in.requireEnd();
        if (!Crypto.peerId(pub).equals(peerId)) throw new IOException("accept pub mismatch");
        Member m = new Member(groupId, peerId, name, pub, Protocol.MEMBER_JOINED, joined);
        return new AcceptData(groupId, m, sig);
    }

    public static boolean verifyAccept(AcceptData d) {
        try {
            return Crypto.verify(Crypto.decodePublic(d.member.pub),
                    acceptCanonical(d.groupId, d.member), d.signature);
        } catch (Throwable t) {
            return false;
        }
    }

    private static byte[] acceptCanonical(String groupId, Member m) {
        return new Wire.BufOut(0).str(D_ACCEPT, 64).u8(1).str(groupId, 64)
                .str(m.peerId, 64).str(m.name, Protocol.MAX_NAME).bytes(m.pub).i64(m.joined).finish();
    }

    public static byte[] encodeLeave(String groupId, String peerId, long ts, ECPrivateKey priv) throws Exception {
        byte[] unsigned = leaveCanonical(groupId, peerId, ts);
        byte[] sig = Crypto.sign(priv, unsigned);
        Wire.BufOut b = new Wire.BufOut(0).u8(1).str(groupId, 64).str(peerId, 64).i64(ts).bytes(sig);
        byte[] raw = b.finish();
        byte[] out = new byte[raw.length - 1];
        System.arraycopy(raw, 1, out, 0, out.length);
        return out;
    }

    public static final class LeaveData {
        public final String groupId;
        public final String peerId;
        public final long timestamp;
        public final byte[] signature;

        LeaveData(String groupId, String peerId, long timestamp, byte[] signature) {
            this.groupId = groupId;
            this.peerId = peerId;
            this.timestamp = timestamp;
            this.signature = signature;
        }
    }

    public static LeaveData decodeLeave(byte[] payload) throws Exception {
        Wire.BufIn in = new Wire.BufIn(payload);
        int ver = in.u8();
        if (ver != 1) throw new IOException("leave version");
        String groupId = in.str(64);
        String peerId = in.str(64);
        long ts = in.i64();
        byte[] sig = in.bytes(200);
        in.requireEnd();
        return new LeaveData(groupId, peerId, ts, sig);
    }

    public static boolean verifyLeave(LeaveData d, ECPublicKey pub) {
        try {
            return Crypto.verify(pub, leaveCanonical(d.groupId, d.peerId, d.timestamp), d.signature);
        } catch (Throwable t) {
            return false;
        }
    }

    private static byte[] leaveCanonical(String groupId, String peerId, long ts) {
        return new Wire.BufOut(0).str(D_LEAVE, 64).u8(1).str(groupId, 64)
                .str(peerId, 64).i64(ts).finish();
    }

    // ---------------- odebrání člena a mazání zpráv ----------------

    public static byte[] encodeKick(String groupId, String targetId, String actorId,
                                    long ts, ECPrivateKey priv) throws Exception {
        byte[] sig = Crypto.sign(priv, kickCanonical(groupId, targetId, actorId, ts));
        Wire.BufOut b = new Wire.BufOut(0).u8(1).str(groupId, 64).str(targetId, 64)
                .str(actorId, 64).i64(ts).bytes(sig);
        byte[] raw = b.finish();
        byte[] out = new byte[raw.length - 1];
        System.arraycopy(raw, 1, out, 0, out.length);
        return out;
    }

    public static final class KickData {
        public final String groupId;
        public final String targetId;
        public final String actorId;
        public final long timestamp;
        public final byte[] signature;

        KickData(String groupId, String targetId, String actorId, long timestamp, byte[] signature) {
            this.groupId = groupId;
            this.targetId = targetId;
            this.actorId = actorId;
            this.timestamp = timestamp;
            this.signature = signature;
        }
    }

    public static KickData decodeKick(byte[] payload) throws Exception {
        Wire.BufIn in = new Wire.BufIn(payload);
        int ver = in.u8();
        if (ver != 1) throw new IOException("kick version");
        String groupId = in.str(64);
        String targetId = in.str(64);
        String actorId = in.str(64);
        long ts = in.i64();
        byte[] sig = in.bytes(200);
        in.requireEnd();
        return new KickData(groupId, targetId, actorId, ts, sig);
    }

    public static boolean verifyKick(KickData d, ECPublicKey pub) {
        try {
            return Crypto.verify(pub,
                    kickCanonical(d.groupId, d.targetId, d.actorId, d.timestamp), d.signature);
        } catch (Throwable t) {
            return false;
        }
    }

    private static byte[] kickCanonical(String groupId, String targetId, String actorId, long ts) {
        return new Wire.BufOut(0).str(D_KICK, 64).u8(1).str(groupId, 64)
                .str(targetId, 64).str(actorId, 64).i64(ts).finish();
    }

    public static byte[] encodeDelete(boolean group, String convId, String messageId,
                                      String actorId, long ts, ECPrivateKey priv) throws Exception {
        byte[] sig = Crypto.sign(priv, deleteCanonical(group, convId, messageId, actorId, ts));
        Wire.BufOut b = new Wire.BufOut(0).u8(1).u8(group ? 1 : 0).str(convId, 64)
                .str(messageId, 64).str(actorId, 64).i64(ts).bytes(sig);
        byte[] raw = b.finish();
        byte[] out = new byte[raw.length - 1];
        System.arraycopy(raw, 1, out, 0, out.length);
        return out;
    }

    public static final class DeleteData {
        public final boolean group;
        public final String convId;
        public final String messageId;
        public final String actorId;
        public final long timestamp;
        public final byte[] signature;

        DeleteData(boolean group, String convId, String messageId, String actorId,
                   long timestamp, byte[] signature) {
            this.group = group;
            this.convId = convId;
            this.messageId = messageId;
            this.actorId = actorId;
            this.timestamp = timestamp;
            this.signature = signature;
        }
    }

    public static DeleteData decodeDelete(byte[] payload) throws Exception {
        Wire.BufIn in = new Wire.BufIn(payload);
        int ver = in.u8();
        if (ver != 1) throw new IOException("delete version");
        int g = in.u8();
        if (g != 0 && g != 1) throw new IOException("delete group flag");
        String convId = in.str(64);
        String messageId = in.str(64);
        String actorId = in.str(64);
        long ts = in.i64();
        byte[] sig = in.bytes(200);
        in.requireEnd();
        if (!messageId.matches("[0-9a-f]{32}")) throw new IOException("delete id");
        return new DeleteData(g == 1, convId, messageId, actorId, ts, sig);
    }

    public static boolean verifyDelete(DeleteData d, ECPublicKey pub) {
        try {
            return Crypto.verify(pub, deleteCanonical(d.group, d.convId, d.messageId,
                    d.actorId, d.timestamp), d.signature);
        } catch (Throwable t) {
            return false;
        }
    }

    private static byte[] deleteCanonical(boolean group, String convId, String messageId,
                                          String actorId, long ts) {
        return new Wire.BufOut(0).str(D_DELETE, 64).u8(1).u8(group ? 1 : 0)
                .str(convId, 64).str(messageId, 64).str(actorId, 64).i64(ts).finish();
    }

    // ---------------- historie skupiny (backfill) ----------------

    /** Ohraničení dávky historických příspěvků; count je počet následujících postů. */
    public static byte[] encodeHistoryMarker(String groupId, int count) {
        Wire.BufOut b = new Wire.BufOut(0).u8(1).str(groupId, 64).i32(count);
        byte[] raw = b.finish();
        byte[] out = new byte[raw.length - 1];
        System.arraycopy(raw, 1, out, 0, out.length);
        return out;
    }

    public static final class HistoryData {
        public final String groupId;
        public final int count;

        HistoryData(String groupId, int count) {
            this.groupId = groupId;
            this.count = count;
        }
    }

    public static HistoryData decodeHistoryMarker(byte[] payload) throws Exception {
        Wire.BufIn in = new Wire.BufIn(payload);
        int ver = in.u8();
        if (ver != 1) throw new IOException("history marker version");
        String groupId = in.str(64);
        int count = in.i32();
        in.requireEnd();
        if (!groupId.matches("[0-9a-f]{32}")) throw new IOException("bad group id");
        return new HistoryData(groupId, count);
    }

    // ---------------- synchronizace ----------------

    public static byte[] encodeSyncRequest(List<String> groupIds, List<List<String>> known) {
        Wire.BufOut b = new Wire.BufOut(0).u8(1).u16(groupIds.size());
        for (int i = 0; i < groupIds.size(); i++) {
            b.str(groupIds.get(i), 64);
            List<String> ids = known.get(i);
            List<String> valid = new ArrayList<>();
            for (String id : ids) {
                if (id != null && id.length() == 32) valid.add(id);
                if (valid.size() >= Protocol.MAX_SYNC_IDS) break;
            }
            b.u16(valid.size());
            for (String id : valid) b.raw(Crypto.unhex(id));
        }
        byte[] raw = b.finish();
        byte[] out = new byte[raw.length - 1];
        System.arraycopy(raw, 1, out, 0, out.length);
        return out;
    }

    public static final class SyncData {
        public final String groupId;
        public final List<String> knownIds;

        SyncData(String groupId, List<String> knownIds) {
            this.groupId = groupId;
            this.knownIds = knownIds;
        }
    }

    public static List<SyncData> decodeSyncRequest(byte[] payload) throws Exception {
        Wire.BufIn in = new Wire.BufIn(payload);
        int ver = in.u8();
        if (ver != 1) throw new IOException("sync version");
        int groups = in.u16();
        if (groups > 100) throw new IOException("too many groups");
        List<SyncData> out = new ArrayList<>();
        for (int i = 0; i < groups; i++) {
            String gid = in.str(64);
            int n = in.u16();
            if (n > Protocol.MAX_SYNC_IDS) throw new IOException("too many ids");
            List<String> ids = new ArrayList<>();
            for (int j = 0; j < n; j++) ids.add(Crypto.hex(in.fixed(16)));
            out.add(new SyncData(gid, ids));
        }
        in.requireEnd();
        return out;
    }

    // ---------------- pomocné ----------------

    private static void writeMember(Wire.BufOut b, Member m) {
        b.str(m.peerId, 64).str(m.name == null ? "" : m.name, Protocol.MAX_NAME)
                .bytes(m.pub).u8(m.status).i64(m.joined);
    }

    private static Member readMember(Wire.BufIn in, String groupId) throws Exception {
        String peerId = in.str(64);
        String name = in.str(Protocol.MAX_NAME);
        byte[] pub = in.bytes(Crypto.PUB_LEN);
        int status = in.u8();
        long joined = in.i64();
        if (!Crypto.peerId(pub).equals(peerId)) throw new IOException("member pub mismatch");
        return new Member(groupId, peerId, name, pub, status, joined);
    }

    // ---------------- poznámky ----------------

    public static final class NoteData {
        public final Note note;
        public final byte[] signature;

        NoteData(Note note, byte[] signature) {
            this.note = note;
            this.signature = signature;
        }
    }

    public static byte[] encodeNotePayload(Note n, byte[] signature) {
        Wire.BufOut b = new Wire.BufOut(0).u8(1)
                .str(n.notebookId, 64)
                .str(n.id, 64)
                .str(n.title == null ? "" : n.title, Protocol.MAX_NOTE_TITLE)
                .lstr(n.content == null ? "" : n.content, Protocol.MAX_NOTE_CONTENT)
                .i64(n.updated)
                .u8(n.deleted ? 1 : 0)
                .str(n.authorId, 64)
                .str(n.authorName == null ? "" : n.authorName, Protocol.MAX_NAME)
                .str(n.created > 0 ? String.valueOf(n.created) : "0", 32)
                .bytes(signature);
        byte[] raw = b.finish();
        byte[] out = new byte[raw.length - 1];
        System.arraycopy(raw, 1, out, 0, out.length);
        return out;
    }

    public static byte[] encodeNote(Note n, ECPrivateKey priv) throws Exception {
        byte[] sig = Crypto.sign(priv, noteCanonical(n));
        return encodeNotePayload(n, sig);
    }

    public static NoteData decodeNote(byte[] payload) throws Exception {
        Wire.BufIn in = new Wire.BufIn(payload);
        int ver = in.u8();
        if (ver != 1) throw new IOException("note version");
        String notebookId = in.str(64);
        String id = in.str(64);
        String title = in.str(Protocol.MAX_NOTE_TITLE);
        String content = in.lstr(Protocol.MAX_NOTE_CONTENT);
        long updated = in.i64();
        boolean deleted = in.u8() == 1;
        String authorId = in.str(64);
        String authorName = in.str(Protocol.MAX_NAME);
        long created = Long.parseLong(in.str(32));
        byte[] sig = in.bytes(200);
        in.requireEnd();
        if (!notebookId.matches("[0-9a-f]{32}") || !id.matches("[0-9a-f]{32}")) {
            throw new IOException("note id");
        }
        Note n = new Note(id, notebookId, title, content, authorId, authorName,
                created, updated, deleted);
        return new NoteData(n, sig);
    }

    public static boolean verifyNote(NoteData d, ECPublicKey authorPub) {
        try {
            return Crypto.verify(authorPub, noteCanonical(d.note), d.signature);
        } catch (Throwable t) {
            return false;
        }
    }

    private static byte[] noteCanonical(Note n) {
        return new Wire.BufOut(0).str(D_NOTE, 64).u8(1)
                .str(n.notebookId, 64).str(n.id, 64)
                .str(n.title == null ? "" : n.title, Protocol.MAX_NOTE_TITLE)
                .lstr(n.content == null ? "" : n.content, Protocol.MAX_NOTE_CONTENT)
                .i64(n.updated).u8(n.deleted ? 1 : 0)
                .str(n.authorId, 64)
                .str(n.authorName == null ? "" : n.authorName, Protocol.MAX_NAME)
                .str(n.created > 0 ? String.valueOf(n.created) : "0", 32)
                .finish();
    }

    /** Žádost o doplnění poznámek: sešit + známé verze (id → updated). */
    public static final class NoteSync {
        public final String notebookId;
        public final List<String> ids;
        public final List<Long> updated;

        public NoteSync(String notebookId, List<String> ids, List<Long> updated) {
            this.notebookId = notebookId;
            this.ids = ids;
            this.updated = updated;
        }
    }

    public static byte[] encodeNoteSyncRequest(List<NoteSync> list) {
        Wire.BufOut b = new Wire.BufOut(0).u8(1).u16(Math.min(list.size(), 200));
        int n = Math.min(list.size(), 200);
        for (int i = 0; i < n; i++) {
            NoteSync s = list.get(i);
            b.str(s.notebookId, 64);
            int m = Math.min(s.ids.size(), Protocol.MAX_NOTE_SYNC_IDS);
            b.u16(m);
            for (int j = 0; j < m; j++) {
                b.str(s.ids.get(j), 64);
                b.i64(s.updated.get(j));
            }
        }
        byte[] raw = b.finish();
        byte[] out = new byte[raw.length - 1];
        System.arraycopy(raw, 1, out, 0, out.length);
        return out;
    }

    public static List<NoteSync> decodeNoteSyncRequest(byte[] payload) throws Exception {
        Wire.BufIn in = new Wire.BufIn(payload);
        int ver = in.u8();
        if (ver != 1) throw new IOException("note sync version");
        int count = in.u16();
        if (count > 200) throw new IOException("too many notebooks");
        List<NoteSync> out = new ArrayList<>();
        for (int i = 0; i < count; i++) {
            String notebookId = in.str(64);
            int m = in.u16();
            if (m > Protocol.MAX_NOTE_SYNC_IDS) throw new IOException("too many notes");
            List<String> ids = new ArrayList<>();
            List<Long> updated = new ArrayList<>();
            for (int j = 0; j < m; j++) {
                ids.add(in.str(64));
                updated.add(in.i64());
            }
            out.add(new NoteSync(notebookId, ids, updated));
        }
        in.requireEnd();
        return out;
    }
}
