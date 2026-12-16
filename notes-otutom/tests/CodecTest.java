import com.otutom.notes.core.*;
import com.otutom.notes.data.*;
import com.otutom.notes.net.Codec;
import java.security.KeyPair;
import java.security.interfaces.*;
import java.util.*;

public class CodecTest {
    static void check(boolean ok, String msg) {
        if (!ok) throw new RuntimeException("FAIL: " + msg);
        System.out.println("OK  " + msg);
    }
    public static void main(String[] args) throws Exception {
        KeyPair a = Crypto.generateKeyPair();
        KeyPair b = Crypto.generateKeyPair();
        byte[] ap = Crypto.encodePublic((ECPublicKey) a.getPublic());
        byte[] bp = Crypto.encodePublic((ECPublicKey) b.getPublic());
        String aid = Crypto.peerId(ap), bid = Crypto.peerId(bp);
        long now = System.currentTimeMillis();
        Group g = new Group("0123456789abcdef0123456789abcdef", "Test skupina",
                Crypto.random(32), aid, "Alice", now, null, 0, 0, 2, now);
        List<Member> members = new ArrayList<>();
        members.add(new Member(g.id, aid, "Alice", ap, Protocol.MEMBER_JOINED, now));
        members.add(new Member(g.id, bid, "Bob", bp, Protocol.MEMBER_INVITED, now));
        byte[] invitePayload = Codec.encodeInvite(g, members, "Ahoj", (ECPrivateKey) a.getPrivate());
        Codec.InviteData inv = Codec.decodeInvite(invitePayload);
        check(inv.group.name.equals("Test skupina") && inv.members.size() == 2, "invite decode");
        check(Codec.verifyInvite(inv, (ECPublicKey) a.getPublic()), "invite signature");
        check(!Codec.verifyInvite(inv, (ECPublicKey) b.getPublic()), "invite wrong signer");

        Message m = new Message("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", true, null, g.id, aid,
                "Alice", "Ahoj všem", null, null, 0, null, null, now, "",
                null, Protocol.STATE_SENT, false);
        byte[] postPayload = Codec.encodePostPayload(m, (ECPrivateKey) a.getPrivate());
        Message m2 = Codec.decodePost(postPayload);
        check(m2.text.equals("Ahoj všem") && m2.authorId.equals(aid), "post decode");
        check(Codec.verifyPost(m2, (ECPublicKey) a.getPublic()), "post signature");
        check(!Codec.verifyPost(m2, (ECPublicKey) b.getPublic()), "post wrong signer");

        byte[] accept = Codec.encodeAccept(g, members.get(1), (ECPrivateKey) b.getPrivate());
        Codec.AcceptData ad = Codec.decodeAccept(accept);
        check(ad.member.peerId.equals(bid) && Codec.verifyAccept(ad), "accept signature");

        byte[] membersPayload = Codec.encodeMembers(g, members, (ECPrivateKey) a.getPrivate());
        Codec.MembersData md = Codec.decodeMembers(membersPayload);
        check(md.members.size() == 2 && Codec.verifyMembers(md, (ECPublicKey) a.getPublic()), "members signature");

        byte[] leave = Codec.encodeLeave(g.id, bid, now, (ECPrivateKey) b.getPrivate());
        Codec.LeaveData ld = Codec.decodeLeave(leave);
        check(Codec.verifyLeave(ld, (ECPublicKey) b.getPublic()), "leave signature");

        byte[] kick = Codec.encodeKick(g.id, bid, aid, now, (ECPrivateKey) a.getPrivate());
        Codec.KickData kd = Codec.decodeKick(kick);
        check(kd.groupId.equals(g.id) && kd.targetId.equals(bid) && kd.actorId.equals(aid),
                "kick decode");
        check(Codec.verifyKick(kd, (ECPublicKey) a.getPublic()), "kick signature");
        check(!Codec.verifyKick(kd, (ECPublicKey) b.getPublic()), "kick wrong signer");
        byte[] kickTampered = kick.clone();
        kickTampered[5] ^= 0x01;
        boolean kickTamperRejected;
        try {
            Codec.KickData tk = Codec.decodeKick(kickTampered);
            kickTamperRejected = !Codec.verifyKick(tk, (ECPublicKey) a.getPublic());
        } catch (Exception e) {
            kickTamperRejected = true;
        }
        check(kickTamperRejected, "kick tamper rejected");

        byte[] del = Codec.encodeDelete(true, g.id, m.id, aid, now, (ECPrivateKey) a.getPrivate());
        Codec.DeleteData dd = Codec.decodeDelete(del);
        check(dd.group && dd.convId.equals(g.id) && dd.messageId.equals(m.id),
                "delete decode");
        check(Codec.verifyDelete(dd, (ECPublicKey) a.getPublic()), "delete signature");
        check(!Codec.verifyDelete(dd, (ECPublicKey) b.getPublic()), "delete wrong signer");
        byte[] dirDel = Codec.encodeDelete(false, bid, m.id, aid, now, (ECPrivateKey) a.getPrivate());
        Codec.DeleteData dd2 = Codec.decodeDelete(dirDel);
        check(!dd2.group && dd2.convId.equals(bid), "direct delete decode");

        List<String> gids = Arrays.asList(g.id);
        List<List<String>> known = Arrays.asList(Arrays.asList(m.id));
        byte[] sync = Codec.encodeSyncRequest(gids, known);
        List<Codec.SyncData> sd = Codec.decodeSyncRequest(sync);
        check(sd.size() == 1 && sd.get(0).knownIds.get(0).equals(m.id), "sync roundtrip");

        byte[] hm = Codec.encodeHistoryMarker(g.id, 42);
        Codec.HistoryData hd = Codec.decodeHistoryMarker(hm);
        check(hd.groupId.equals(g.id) && hd.count == 42, "history marker roundtrip");

        // Poznámkové sešity: druh skupiny se přenáší v pozvánce i v členech.
        Group nb = new Group("fedcba9876543210fedcba9876543210", "Sešit",
                Crypto.random(32), aid, "Alice", now, null, 0, 0, 1, now, 1);
        byte[] nbInvite = Codec.encodeInvite(nb, members, "Sešit", (ECPrivateKey) a.getPrivate());
        Codec.InviteData nbi = Codec.decodeInvite(nbInvite);
        check(nbi.group.notebook() && Codec.verifyInvite(nbi, (ECPublicKey) a.getPublic()),
                "notebook invite kind");
        byte[] nbMembers = Codec.encodeMembers(nb, members, (ECPrivateKey) a.getPrivate());
        Codec.MembersData nbm = Codec.decodeMembers(nbMembers);
        check(nbm.kind == 1 && "Sešit".equals(nbm.name)
                && Codec.verifyMembers(nbm, (ECPublicKey) a.getPublic()),
                "notebook members kind and name");

        Note note = new Note("11111111111111111111111111111111", nb.id, "Nápad",
                "Ahoj **světe**\n[[o|22222222222222222222222222222222|dGVzdA|dGV4dC9wbGFpbg|5]]",
                aid, "Alice", now, now + 5, false);
        byte[] notePayload = Codec.encodeNote(note, (ECPrivateKey) a.getPrivate());
        Codec.NoteData nd = Codec.decodeNote(notePayload);
        check(nd.note.title.equals("Nápad") && nd.note.content.equals(note.content),
                "note decode");
        check(Codec.verifyNote(nd, (ECPublicKey) a.getPublic()), "note signature");
        check(!Codec.verifyNote(nd, (ECPublicKey) b.getPublic()), "note wrong signer");

        byte[] nsync = Codec.encodeNoteSyncRequest(Arrays.asList(
                new Codec.NoteSync(nb.id, Arrays.asList(note.id), Arrays.asList(note.updated))));
        List<Codec.NoteSync> ns = Codec.decodeNoteSyncRequest(nsync);
        check(ns.size() == 1 && ns.get(0).ids.get(0).equals(note.id)
                && ns.get(0).updated.get(0) == note.updated, "note sync roundtrip");

        System.out.println("Codec testy prošly.");
    }
}
