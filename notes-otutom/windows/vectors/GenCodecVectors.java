import com.otutom.notes.core.Crypto;
import com.otutom.notes.core.Invite;
import com.otutom.notes.core.Protocol;
import com.otutom.notes.core.Wire;
import com.otutom.notes.data.Group;
import com.otutom.notes.data.Member;
import com.otutom.notes.data.Message;
import com.otutom.notes.data.Note;
import com.otutom.notes.data.PluginRecord;
import com.otutom.notes.net.Codec;
import com.otutom.notes.net.PluginCodec;

import java.lang.reflect.Method;
import java.math.BigInteger;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.security.interfaces.ECPrivateKey;
import java.security.interfaces.ECPublicKey;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;

/**
 * Generátor pevných vektorů pro codec, payloady z Engine.java, pozvánku a discovery paket.
 * Java = zdroj pravdy. Použití: java GenCodecVectors codec-vectors.json
 * Kód z Engine.java / Discovery.java (nepřeložitelný bez Androidu) je zde zreplikován doslova.
 */
public class GenCodecVectors {
    // ------------------------------------------------------------ pomocníci
    static Map<String, Object> m(Object... kv) {
        LinkedHashMap<String, Object> r = new LinkedHashMap<>();
        for (int i = 0; i < kv.length; i += 2) r.put((String) kv[i], kv[i + 1]);
        return r;
    }

    static boolean loneSurrogate(String s) {
        for (int i = 0; i < s.length(); i++) {
            char c = s.charAt(i);
            if (Character.isHighSurrogate(c)) {
                if (i + 1 < s.length() && Character.isLowSurrogate(s.charAt(i + 1))) i++;
                else return true;
            } else if (Character.isLowSurrogate(c)) return true;
        }
        return false;
    }

    static void str(StringBuilder sb, String s) {
        if (loneSurrogate(s)) {
            sb.append("{\"u\":[");
            for (int i = 0; i < s.length(); i++) { if (i > 0) sb.append(','); sb.append((int) s.charAt(i)); }
            sb.append("]}");
            return;
        }
        sb.append('"');
        for (char c : s.toCharArray()) {
            if (c == '"' || c == '\\') sb.append('\\').append(c);
            else if (c < 0x20 || c > 0x7e) sb.append(String.format("\\u%04x", (int) c));
            else sb.append(c);
        }
        sb.append('"');
    }

    @SuppressWarnings("unchecked")
    static void js(StringBuilder sb, Object o, int ind) {
        if (o == null) sb.append("null");
        else if (o instanceof String) str(sb, (String) o);
        else if (o instanceof byte[]) sb.append('"').append(Crypto.hex((byte[]) o)).append('"');
        else if (o instanceof Map) {
            sb.append("{");
            boolean first = true;
            for (Map.Entry<String, Object> e : ((Map<String, Object>) o).entrySet()) {
                if (!first) sb.append(",");
                first = false;
                sb.append("\n").append("  ".repeat(ind + 1));
                str(sb, e.getKey());
                sb.append(": ");
                js(sb, e.getValue(), ind + 1);
            }
            sb.append("\n").append("  ".repeat(ind)).append("}");
        } else if (o instanceof List) {
            sb.append("[");
            boolean first = true;
            for (Object x : (List<Object>) o) {
                if (!first) sb.append(",");
                first = false;
                sb.append("\n").append("  ".repeat(ind + 1));
                js(sb, x, ind + 1);
            }
            sb.append("\n").append("  ".repeat(ind)).append("]");
        } else sb.append(o);
    }

    static byte[] seq(int start, int n) {
        byte[] b = new byte[n];
        for (int i = 0; i < n; i++) b[i] = (byte) (start + i);
        return b;
    }

    static String rep(String s, int n) { return s.repeat(n); }
    static List<Object> L(Object... x) { return new ArrayList<>(Arrays.asList(x)); }
    static byte[] u(int type, byte[] payload) { return Wire.concat(new byte[]{(byte) type}, payload); }

    static byte[] canon(String name, Object... args) throws Exception {
        for (Method me : Codec.class.getDeclaredMethods()) {
            if (me.getName().equals(name) && me.getParameterCount() == args.length) {
                me.setAccessible(true);
                return (byte[]) me.invoke(null, args);
            }
        }
        throw new IllegalStateException(name);
    }

    static ECPrivateKey priv(BigInteger d) throws Exception { return Crypto.decodePrivate(GenVectors.pkcs8(d)); }

    static final String G1 = "0123456789abcdef0123456789abcdef";
    static final String M1 = "fedcba9876543210fedcba9876543210";
    static final String M2 = "00112233445566778899aabbccddeeff";
    static final String M3 = "aaaaaaaaaaaaaaaa5555555555555555";
    static final String ATT = "abcdefabcdefabcdefabcdefabcdefab";

    static BigInteger dA, dB, dC;
    static ECPrivateKey pA, pB, pC;
    static byte[] bA, bB, bC; // veřejné klíče
    static String idA, idB, idC;

    static Map<String, Object> grpJ(Group g) {
        return m("id", g.id, "name", g.name, "key", g.key, "creatorId", g.creatorId, "creatorName", g.creatorName,
                "membersUpdated", g.membersUpdated, "kind", g.kind, "memberCount", g.memberCount);
    }
    static Map<String, Object> memJ(Member x) {
        return m("groupId", x.groupId, "peerId", x.peerId, "name", x.name, "pub", x.pub, "status", x.status, "joined", x.joined);
    }
    static List<Object> memsJ(List<Member> l) { List<Object> o = new ArrayList<>(); for (Member x : l) o.add(memJ(x)); return o; }
    static Map<String, Object> msgJ(Message x) {
        return m("id", x.id, "groupId", x.groupId, "peerId", x.peerId, "authorId", x.authorId, "authorName", x.authorName,
                "text", x.text, "replyTo", x.replyTo, "attachmentId", x.attachmentId, "attachmentName", x.attachmentName,
                "attachmentSize", x.attachmentSize, "attachmentMime", x.attachmentMime, "timestamp", x.timestamp);
    }
    static Map<String, Object> noteJ(Note n) {
        return m("id", n.id, "notebookId", n.notebookId, "title", n.title, "content", n.content, "authorId", n.authorId,
                "authorName", n.authorName, "created", n.created, "updated", n.updated, "deleted", n.deleted);
    }

    static Message post(String id, String text, String reply, String attId, String attName, long attSize, String attMime,
                        String authorName, long ts) {
        return new Message(id, true, null, G1, idA, authorName, text, attId, attName, attSize, attMime, null, ts,
                reply, null, 0, false);
    }

    // ------------------------------------------------------------ skupiny podepisovaných zpráv
    static List<Object> posts() throws Exception {
        List<Object> out = new ArrayList<>();
        String lone = rep("a", 7999) + "😀" + rep("b", 50);   // sudý surrogát na hranici 8000 znaků
        Message[] ms = {
                post(M1, "Ahoj světe", null, null, null, 0, null, "Alice", 1700000000123L),
                post(M2, "Příliš žluťoučký kůň 😀 úpěl ďábelské ódy", M1, ATT, "foto žluťoučká.jpg", 123456, "image/jpeg",
                        "Tomáš Kotala", 1700000000999L),
                post(M3, lone, "", "", "", 0, "", "A", 0L),
                post(M1, null, null, null, null, 0, null, rep("😀", 20), -5L),
                post(M2, rep("ž", 8100), rep("r", 140), ATT, rep("n", 230), 40_000_000L, rep("m", 140), rep("é", 40), Long.MAX_VALUE),
        };
        for (Message x : ms) {
            byte[] canonical = canon("canonicalPost", x);
            byte[] sig = Codec.signPost(x, pA);
            byte[] payload = Codec.encodePostPayload(x, sig);
            byte[] raw = u(Protocol.GROUP_POST, payload);
            Message d = Codec.decodePost(payload);
            Message withSig = new Message(d.id, true, null, d.groupId, d.authorId, d.authorName, d.text, d.attachmentId,
                    d.attachmentName, d.attachmentSize, d.attachmentMime, null, d.timestamp, d.replyTo, sig, 0, true);
            if (!Codec.verifyPost(withSig, Crypto.decodePublic(bA))) throw new IllegalStateException("post verify");
            out.add(m("in", msgJ(x), "signer", "A", "canonical", canonical, "sig", sig, "payload", payload, "raw", raw,
                    "dec", m("id", d.id, "groupId", d.groupId, "authorId", d.authorId, "authorName", d.authorName, "text", d.text,
                            "replyTo", d.replyTo, "attachmentId", d.attachmentId, "attachmentName", d.attachmentName,
                            "attachmentSize", d.attachmentSize, "attachmentMime", d.attachmentMime, "timestamp", d.timestamp,
                            "state", d.state, "incoming", d.incoming, "group", d.group)));
        }
        return out;
    }

    static List<Member> members3(String gid) {
        return new ArrayList<>(Arrays.asList(
                new Member(gid, idA, "Alice Žlutá", bA, Protocol.MEMBER_JOINED, 1700000000000L),
                new Member(gid, idB, "Bob 😀", bB, Protocol.MEMBER_INVITED, 1700000001000L),
                new Member(gid, idC, null, bC, Protocol.MEMBER_LEFT, 0L)));
    }

    static List<Object> invites() throws Exception {
        List<Object> out = new ArrayList<>();
        Object[][] cfg = {
                {0, "Skupina Žluťoučká", null, 3, 1700000005000L},
                {1, "Sešit 😀", "Vítej v sešitě, příteli! ěščřžýáíé", 2, 1700000006000L},
                {0, rep("N", 90), rep("i", 600), 0, 5L},
                {1, "", "", 1, 9L},
        };
        for (Object[] c : cfg) {
            int kind = (Integer) c[0];
            Group g = new Group(G1, (String) c[1], seq(1, 32), idA, rep("Č", 70), 1L, null, 0, 0, 0, (Long) c[4], kind);
            List<Member> ms = members3(G1).subList(0, (Integer) c[3]);
            byte[] payload = Codec.encodeInvite(g, ms, (String) c[2], pA);
            Codec.InviteData d = Codec.decodeInvite(payload);
            if (!Codec.verifyInvite(d, Crypto.decodePublic(bA))) throw new IllegalStateException("invite verify");
            byte[] canonical = canon("inviteCanonical", d.group, d.members, d.intro);
            out.add(m("group", grpJ(g), "members", memsJ(ms), "intro", c[2], "signer", "A", "canonical", canonical,
                    "sig", d.signature, "payload", payload,
                    "dec", m("group", grpJ(d.group), "members", memsJ(d.members), "intro", d.intro, "updated", d.updated,
                            "sig", d.signature)));
        }
        return out;
    }

    static List<Object> members() throws Exception {
        List<Object> out = new ArrayList<>();
        Object[][] cfg = {
                {0, "ignorováno", 3, 1700000007000L},
                {1, "Sešit žlutý 😀", 2, 1700000008000L},
                {1, rep("x", 100), 0, 1L},
                {0, "", 0, 0L},
        };
        for (Object[] c : cfg) {
            int kind = (Integer) c[0];
            Group g = new Group(G1, (String) c[1], seq(1, 32), idA, "A", 1L, null, 0, 0, 0, (Long) c[3], kind);
            List<Member> ms = members3(G1).subList(0, (Integer) c[2]);
            byte[] payload = Codec.encodeMembers(g, ms, pB);
            Codec.MembersData d = Codec.decodeMembers(payload);
            if (!Codec.verifyMembers(d, Crypto.decodePublic(bB))) throw new IllegalStateException("members verify");
            byte[] canonical = canon("membersCanonical", g, ms);
            out.add(m("group", grpJ(g), "members", memsJ(ms), "signer", "B", "canonical", canonical, "sig", d.signature,
                    "payload", payload,
                    "dec", m("groupId", d.groupId, "updated", d.updated, "members", memsJ(d.members), "kind", d.kind,
                            "name", d.name, "sig", d.signature)));
        }
        return out;
    }

    static List<Object> accepts() throws Exception {
        List<Object> out = new ArrayList<>();
        String[] names = {"Alice", "Řehoř 😀 Čáp", rep("é", 50)};
        long[] joined = {1700000000000L, 0L, Long.MIN_VALUE};
        for (int i = 0; i < names.length; i++) {
            Group g = new Group(G1, "x", seq(1, 32), idA, "A", 1L, null, 0, 0, 0, 1L, 0);
            Member me = new Member(G1, idA, names[i], bA, Protocol.MEMBER_JOINED, joined[i]);
            byte[] payload = Codec.encodeAccept(g, me, pA);
            Codec.AcceptData d = Codec.decodeAccept(payload);
            if (!Codec.verifyAccept(d)) throw new IllegalStateException("accept verify");
            byte[] canonical = canon("acceptCanonical", G1, me);
            out.add(m("groupId", G1, "member", memJ(me), "signer", "A", "canonical", canonical, "sig", d.signature,
                    "payload", payload,
                    "dec", m("groupId", d.groupId, "member", memJ(d.member), "sig", d.signature)));
        }
        return out;
    }

    static List<Object> leaves() throws Exception {
        List<Object> out = new ArrayList<>();
        long[] ts = {1700000000000L, 0L, -1L};
        for (long t : ts) {
            byte[] payload = Codec.encodeLeave(G1, idA, t, pA);
            Codec.LeaveData d = Codec.decodeLeave(payload);
            if (!Codec.verifyLeave(d, Crypto.decodePublic(bA))) throw new IllegalStateException("leave verify");
            out.add(m("groupId", G1, "peerId", idA, "ts", t, "signer", "A",
                    "canonical", canon("leaveCanonical", G1, idA, t), "sig", d.signature, "payload", payload,
                    "dec", m("groupId", d.groupId, "peerId", d.peerId, "ts", d.timestamp)));
        }
        return out;
    }

    static List<Object> kicks() throws Exception {
        List<Object> out = new ArrayList<>();
        long[] ts = {1700000000000L, 7L};
        for (long t : ts) {
            byte[] payload = Codec.encodeKick(G1, idB, idA, t, pA);
            Codec.KickData d = Codec.decodeKick(payload);
            if (!Codec.verifyKick(d, Crypto.decodePublic(bA))) throw new IllegalStateException("kick verify");
            out.add(m("groupId", G1, "targetId", idB, "actorId", idA, "ts", t, "signer", "A",
                    "canonical", canon("kickCanonical", G1, idB, idA, t), "sig", d.signature, "payload", payload,
                    "dec", m("groupId", d.groupId, "targetId", d.targetId, "actorId", d.actorId, "ts", d.timestamp)));
        }
        return out;
    }

    static List<Object> deletes() throws Exception {
        List<Object> out = new ArrayList<>();
        boolean[] gr = {true, false};
        String[] conv = {G1, idB};
        for (int i = 0; i < 2; i++) {
            byte[] payload = Codec.encodeDelete(gr[i], conv[i], M1, idA, 1700000000000L + i, pA);
            Codec.DeleteData d = Codec.decodeDelete(payload);
            if (!Codec.verifyDelete(d, Crypto.decodePublic(bA))) throw new IllegalStateException("delete verify");
            out.add(m("group", gr[i], "convId", conv[i], "messageId", M1, "actorId", idA, "ts", 1700000000000L + i,
                    "signer", "A", "canonical", canon("deleteCanonical", gr[i], conv[i], M1, idA, 1700000000000L + i),
                    "sig", d.signature, "payload", payload,
                    "dec", m("group", d.group, "convId", d.convId, "messageId", d.messageId, "actorId", d.actorId,
                            "ts", d.timestamp)));
        }
        return out;
    }

    static List<Object> history() throws Exception {
        List<Object> out = new ArrayList<>();
        for (int c : new int[]{0, 5, 2147483647, -1}) {
            byte[] payload = Codec.encodeHistoryMarker(G1, c);
            Codec.HistoryData d = Codec.decodeHistoryMarker(payload);
            out.add(m("groupId", G1, "count", c, "payload", payload, "dec", m("groupId", d.groupId, "count", d.count)));
        }
        return out;
    }

    static List<Object> syncs() throws Exception {
        List<Object> out = new ArrayList<>();
        List<String> many = new ArrayList<>();
        for (int i = 0; i < 105; i++) many.add(String.format("%032x", (long) i * 7919L + 1));
        List<String> mixed = new ArrayList<>(Arrays.asList(M1, "short", null, M2, rep("g", 5), M3));
        Object[][] cfg = {
                {L(), L()},
                {L(G1), L(L())},
                {L(G1, M1), L(L(M1, M2), many)},
                {L(G1), L(mixed)},
        };
        for (Object[] c : cfg) {
            @SuppressWarnings("unchecked") List<String> g = (List<String>) (List<?>) c[0];
            List<List<String>> known = new ArrayList<>();
            for (Object o : (List<?>) c[1]) {
                @SuppressWarnings("unchecked") List<String> k = (List<String>) o;
                known.add(k);
            }
            byte[] payload = Codec.encodeSyncRequest(g, known);
            List<Object> dec = new ArrayList<>();
            for (Codec.SyncData d : Codec.decodeSyncRequest(payload)) dec.add(m("groupId", d.groupId, "knownIds", new ArrayList<Object>(d.knownIds)));
            out.add(m("groupIds", new ArrayList<Object>(g), "known", new ArrayList<Object>(known), "payload", payload, "dec", dec));
        }
        return out;
    }

    static Note note(String id, String title, String content, long created, long updated, boolean del, String an) {
        return new Note(id, G1, title, content, idA, an, created, updated, del);
    }

    static List<Object> notes() throws Exception {
        List<Object> out = new ArrayList<>();
        Note[] ns = {
                note(M1, "Nákupní seznam", "mléko\nchléb 🍞\nžluťoučký kůň", 1700000000000L, 1700000009999L, false, "Alice"),
                note(M2, "", "", 0L, 0L, true, null),
                note(M3, rep("T", 250), rep("ž", 50) + rep("x", 180_000), 5L, 6L, false, rep("😀", 20)),
                note(M1, null, null, -3L, 8L, false, "Bob"),
        };
        for (Note n : ns) {
            byte[] canonical = canon("noteCanonical", n);
            byte[] payload = Codec.encodeNote(n, pA);
            Codec.NoteData d = Codec.decodeNote(payload);
            if (!Codec.verifyNote(d, Crypto.decodePublic(bA))) throw new IllegalStateException("note verify");
            byte[] fixedSig = seq(3, 70);
            byte[] withSig = Codec.encodeNotePayload(n, fixedSig);
            out.add(m("in", noteJ(n), "signer", "A", "canonical", canonical, "sig", d.signature, "payload", payload,
                    "fixedSig", fixedSig, "payloadFixedSig", withSig,
                    "dec", noteJ(d.note)));
        }
        return out;
    }

    static List<Object> noteSyncs() throws Exception {
        List<Object> out = new ArrayList<>();
        List<String> ids = new ArrayList<>();
        List<Long> upd = new ArrayList<>();
        for (int i = 0; i < 1005; i++) { ids.add(String.format("%032x", (long) i + 1)); upd.add(1700000000000L + i); }
        List<List<Codec.NoteSync>> cfg = new ArrayList<>();
        cfg.add(new ArrayList<>());
        cfg.add(L2(new Codec.NoteSync(G1, new ArrayList<>(), new ArrayList<>())));
        cfg.add(L2(new Codec.NoteSync(G1, Arrays.asList(M1, M2), Arrays.asList(5L, -7L)),
                new Codec.NoteSync(M1, Arrays.asList(M3), Arrays.asList(Long.MAX_VALUE))));
        cfg.add(L2(new Codec.NoteSync(G1, ids, upd)));
        for (List<Codec.NoteSync> l : cfg) {
            byte[] payload = Codec.encodeNoteSyncRequest(l);
            List<Object> in = new ArrayList<>();
            for (Codec.NoteSync s : l) in.add(m("notebookId", s.notebookId, "ids", new ArrayList<Object>(s.ids), "updated", new ArrayList<Object>(s.updated)));
            List<Object> dec = new ArrayList<>();
            for (Codec.NoteSync s : Codec.decodeNoteSyncRequest(payload))
                dec.add(m("notebookId", s.notebookId, "ids", new ArrayList<Object>(s.ids), "updated", new ArrayList<Object>(s.updated)));
            out.add(m("in", in, "payload", payload, "dec", dec));
        }
        return out;
    }

    static final String PL = "otutom.lide";

    static PluginRecord plug(String col, String key, String json, long updated, boolean del, String an) {
        return new PluginRecord(G1, PL, col, key, json, updated, del, idA, an);
    }

    static List<Object> pluginRecords() throws Exception {
        List<Object> out = new ArrayList<>();
        PluginRecord[] rs = {
                plug("osoby", M1, "{\"jmeno\":\"Žofie Příkladná 🍞\"}", 1700000000000L, false, "Alice"),
                plug("osoby", M1, "{\"jmeno\":\"Jiná\"}", 1700000000000L, false, "Alice"),
                plug("clenstvi", M1 + ":" + M2, "zahodit", 1700000000001L, true, null),
                plug(rep("k", 32), rep("Z", 100), rep("ž", 180_000), Long.MAX_VALUE, false, rep("😀", 20)),
        };
        Method can = PluginCodec.class.getDeclaredMethod("canonical", PluginRecord.class);
        can.setAccessible(true);
        for (PluginRecord r : rs) {
            byte[] payload = PluginCodec.encode(r, pA);
            PluginCodec.Data d = PluginCodec.decode(payload);
            if (!PluginCodec.verify(d, Crypto.decodePublic(bA))) throw new IllegalStateException("plugin verify");
            if (!Arrays.equals(PluginCodec.digest(r), PluginCodec.digest(d.record))) throw new IllegalStateException("plugin digest");
            out.add(m("space", r.spaceId, "plugin", r.pluginId, "collection", r.collection, "key", r.key, "json", r.json,
                    "updated", r.updated, "deleted", r.deleted, "authorId", r.authorId, "authorName", r.authorName,
                    "decAuthorName", d.record.authorName, "canonical", (byte[]) can.invoke(null, r),
                    "digest", PluginCodec.digest(r), "sig", d.signature, "payload", payload));
        }
        return out;
    }

    static List<Object> pluginSyncs() throws Exception {
        List<PluginCodec.Known> plno = new ArrayList<>();
        for (int i = 0; i < Protocol.MAX_PLUGIN_SYNC; i++) {
            plno.add(new PluginCodec.Known("osoby/" + String.format("%032x", (long) i + 1), 1700000000000L + i, seq(i, 8)));
        }
        List<PluginCodec.Sync> list = L2(
                new PluginCodec.Sync(G1, PL, "", "", new ArrayList<>()),
                // Velké písmeno je v ASCII před malým: řazení nesmí záviset na jazyku.
                new PluginCodec.Sync(G1, PL, "osoby/A", "osoby/c",
                        L2(new PluginCodec.Known("osoby/Z", 5L, seq(1, 8)), new PluginCodec.Known("osoby/a", 6L, seq(200, 8)))),
                new PluginCodec.Sync(G1, PL, "", plno.get(plno.size() - 1).position, plno));
        List<Object> out = new ArrayList<>();
        for (PluginCodec.Sync s : list) {
            byte[] payload = PluginCodec.encodeSync(s);
            if (PluginCodec.decodeSync(payload).known.size() != s.known.size()) throw new IllegalStateException("plugin sync");
            List<Object> known = new ArrayList<>();
            for (PluginCodec.Known k : s.known) known.add(m("position", k.position, "updated", k.updated, "digest", k.digest));
            out.add(m("space", s.spaceId, "plugin", s.pluginId, "after", s.after, "until", s.until, "known", known, "payload", payload));
        }
        return out;
    }

    static byte[] plugRaw(String plugin, String col, String key, String json, long updated, int del) {
        return dropType(new Wire.BufOut(0).u8(1).str(G1, 64).str(plugin, 64).str(col, 64).str(key, 120)
                .lstr(json, 400_000).i64(updated).u8(del).str(idA, 64).str("Alice", 64).bytes(seq(3, 70)).finish());
    }

    static byte[] plugSyncRaw(String after, String until, int count, String... pos) {
        Wire.BufOut b = new Wire.BufOut(0).u8(1).str(G1, 64).str(PL, 64).str(after, 255).str(until, 255).u16(count);
        for (String p : pos) b.str(p, 255).i64(1).raw(seq(1, 8));
        return dropType(b.finish());
    }

    /** Rámce, které musí obě strany odmítnout. */
    static List<Object> pluginBad() throws Exception {
        List<Object> out = new ArrayList<>();
        byte[] ok = plugRaw(PL, "osoby", M1, "{}", 1, 0);
        PluginCodec.decode(ok);
        byte[][] data = {
                plugRaw("Velke", "osoby", M1, "{}", 1, 0), plugRaw("a/b", "osoby", M1, "{}", 1, 0),
                plugRaw(PL, "oso-by", M1, "{}", 1, 0), plugRaw(PL, rep("k", 33), M1, "{}", 1, 0),
                plugRaw(PL, "osoby", "", "{}", 1, 0), plugRaw(PL, "osoby", "a\n", "{}", 1, 0),
                plugRaw(PL, "osoby", rep("k", 101), "{}", 1, 0), plugRaw(PL, "osoby", M1, rep("x", 180_001), 1, 0),
                plugRaw(PL, "osoby", M1, "{}", 0, 0), plugRaw(PL, "osoby", M1, "{}", 1, 1),
                plugRaw(PL, "osoby", M1, "", 1, 2), Arrays.copyOf(ok, ok.length + 1), Arrays.copyOf(ok, ok.length - 1),
        };
        for (byte[] p : data) {
            try { PluginCodec.decode(p); } catch (Exception e) { out.add(m("kind", "data", "payload", p)); continue; }
            throw new IllegalStateException("plugin bad data " + out.size());
        }
        byte[][] sync = {
                plugSyncRaw("osoby/b", "osoby/a", 0), plugSyncRaw("osoby/a", "osoby/a", 0), plugSyncRaw("osoby", "", 0),
                plugSyncRaw("", "", 2, "osoby/b", "osoby/a"), plugSyncRaw("", "", 2, "osoby/a", "osoby/a"),
                plugSyncRaw("osoby/b", "", 1, "osoby/a"), plugSyncRaw("", "osoby/a", 1, "osoby/b"),
                plugSyncRaw("", "", 2001), plugSyncRaw("", "", 1),
        };
        for (byte[] p : sync) {
            try { PluginCodec.decodeSync(p); } catch (Exception e) { out.add(m("kind", "sync", "payload", p)); continue; }
            throw new IllegalStateException("plugin bad sync " + out.size());
        }
        return out;
    }

    @SafeVarargs
    static <T> List<T> L2(T... x) { return new ArrayList<>(Arrays.asList(x)); }

    // ------------------------------------------------------------ zreplikováno z Engine.java
    static byte[] dropType(byte[] withType) {
        byte[] out = new byte[withType.length - 1];
        System.arraycopy(withType, 1, out, 0, out.length);
        return out;
    }

    static List<Object> texts() throws Exception {
        List<Object> out = new ArrayList<>();
        Message[] ms = {
                new Message(M1, false, idB, null, idA, "x", "Ahoj", null, null, 0, null, null, 1700000000000L, null, null, 0, false),
                new Message(M2, false, idB, null, idA, "x", "Čau 😀", ATT, "dokument žlutý.pdf", 4_000_000, "application/pdf", null,
                        42L, M1, null, 0, false),
                new Message(M3, false, idB, null, idA, "x", rep("ž", 8050), "", rep("f", 250), 0, rep("m", 200), null, 0L,
                        rep("r", 200), null, 0, false),
        };
        for (Message m : ms) {
            // Engine.textPayload
            Wire.BufOut b = new Wire.BufOut(0).u8(1)
                    .str(m.id, 64)
                    .lstr(m.text == null ? "" : m.text, Protocol.MAX_TEXT)
                    .str(m.attachmentId == null ? "" : m.attachmentId, 64)
                    .str(m.attachmentName == null ? "" : m.attachmentName, Protocol.MAX_FILE_NAME)
                    .i64(m.attachmentSize)
                    .str(m.attachmentMime == null ? "" : m.attachmentMime, 128)
                    .i64(m.timestamp)
                    .str(m.replyTo == null ? "" : m.replyTo, 128);
            byte[] payload = dropType(b.finish());
            // handleText
            Wire.BufIn in = new Wire.BufIn(payload);
            in.u8();
            String id = in.str(64), text = in.lstr(Protocol.MAX_TEXT), attId = in.str(64), attName = in.str(Protocol.MAX_FILE_NAME);
            long attSize = in.i64();
            String attMime = in.str(128);
            long ts = in.i64();
            String reply = in.str(128);
            in.requireEnd();
            out.add(m("in", msgJ(m), "payload", payload,
                    "dec", m("id", id, "text", text, "attId", attId, "attName", attName, "attSize", attSize, "attMime", attMime,
                            "ts", ts, "reply", reply)));
        }
        return out;
    }

    static List<Object> receipts() throws Exception {
        List<Object> out = new ArrayList<>();
        for (String t : new String[]{"LAN", "BLE", null, "WIFI"}) {
            boolean bt = "BLE".equals(t);   // Engine.isBtTransport: viz Engine; jen BLE => BT
            int flag = bt ? Protocol.FLAG_BT : Protocol.FLAG_LAN;
            byte[] payload = dropType(new Wire.BufOut(0).str(M1, 64).u8(flag).finish());
            out.add(m("id", M1, "transport", t, "flag", flag, "payload", payload));
        }
        // starý formát bez příznaku
        out.add(m("id", M1, "transport", "legacy", "flag", Protocol.FLAG_LAN, "payload", dropType(new Wire.BufOut(0).str(M1, 64).finish())));
        return out;
    }

    static List<String> addrs(int n) {
        List<String> a = new ArrayList<>();
        for (int i = 0; i < n; i++) a.add(i % 3 == 0 ? "192.168.1." + (i + 10) + ":47821" : i % 3 == 1 ? "[fd00::" + i + "]:47821" : "100.64.0." + i);
        return a;
    }

    static List<Object> contacts() throws Exception {
        List<Object> out = new ArrayList<>();
        Object[][] cfg = {
                {seq(1, 16), "Alice", 47821, addrs(3)},
                {null, "Řehoř 😀", 47821, addrs(0)},
                {seq(9, 16), rep("é", 50), 1, addrs(14)},
        };
        for (Object[] c : cfg) {
            byte[] token = (byte[]) c[0];
            @SuppressWarnings("unchecked") List<String> ad = (List<String>) c[3];
            // Engine.sendContactRequest
            Wire.BufOut b = new Wire.BufOut(0).u8(1).bytes(token)
                    .str((String) c[1], Protocol.MAX_NAME)
                    .i32((Integer) c[2])
                    .u8(Math.min(ad.size(), 12));
            for (int i = 0; i < Math.min(ad.size(), 12); i++) b.str(ad.get(i), 200);
            byte[] req = dropType(b.finish());
            // handleContactRequest (bez remoteHost)
            Wire.BufIn in = new Wire.BufIn(req);
            in.u8();
            byte[] tok = in.bytes(16);
            String name = in.str(Protocol.MAX_NAME);
            int port = in.i32();
            int n = in.u8();
            List<Object> da = new ArrayList<>();
            for (int i = 0; i < n && i < 16; i++) da.add(in.str(200));
            in.requireEnd();
            // Engine.sendContactAccept
            Wire.BufOut a = new Wire.BufOut(0).u8(1).str((String) c[1], Protocol.MAX_NAME).i32((Integer) c[2])
                    .u8(Math.min(ad.size(), 12));
            for (int i = 0; i < Math.min(ad.size(), 12); i++) a.str(ad.get(i), 200);
            byte[] acc = dropType(a.finish());
            out.add(m("token", token, "name", c[1], "port", c[2], "addresses", new ArrayList<Object>(ad),
                    "requestPayload", req, "acceptPayload", acc,
                    "dec", m("token", tok, "name", name, "port", port, "addresses", da)));
        }
        // profil
        List<Object> prof = new ArrayList<>();
        for (String nm : new String[]{"Alice", rep("😀", 30), ""}) {
            byte[] p = dropType(new Wire.BufOut(0).u8(1).str(nm, Protocol.MAX_NAME).finish());
            Wire.BufIn in = new Wire.BufIn(p);
            in.u8();
            prof.add(m("name", nm, "payload", p, "dec", in.str(Protocol.MAX_NAME)));
        }
        return new ArrayList<>(Arrays.asList(out, prof));
    }

    static List<Object> appInfos() throws Exception {
        List<Object> out = new ArrayList<>();
        for (Object[] c : new Object[][]{{"1.2.3", 42}, {"", 0}, {rep("v", 40), Integer.MAX_VALUE}, {"2.0-žluť", -1}}) {
            byte[] p = dropType(new Wire.BufOut(0).u8(1).str((String) c[0], 32).i32((Integer) c[1]).finish());
            Wire.BufIn in = new Wire.BufIn(p);
            in.u8();
            String v = in.str(32);
            int code = in.i32();
            out.add(m("version", c[0], "code", c[1], "payload", p, "dec", m("version", v, "code", code)));
        }
        return out;
    }

    static List<Object> files() throws Exception {
        List<Object> out = new ArrayList<>();
        byte[] chunk = seq(0, 200);
        byte[] big = new byte[Protocol.FILE_CHUNK_SIZE];
        for (int i = 0; i < big.length; i++) big[i] = (byte) (i * 31 + 7);
        String hash = Crypto.hex(Crypto.sha256(chunk));
        out.add(m("kind", "fileRequest", "messageId", M1, "attachmentId", ATT,
                "payload", dropType(new Wire.BufOut(0).u8(1).str(M1, 64).str(ATT, 64).finish())));
        out.add(m("kind", "fileRequest", "messageId", M1, "attachmentId", null,
                "payload", dropType(new Wire.BufOut(0).u8(1).str(M1, 64).str("", 64).finish())));
        out.add(m("kind", "fileChunk", "id", M1, "seq", 0, "chunk", chunk,
                "payload", dropType(new Wire.BufOut(0).str(M1, 64).i32(0).bytes(chunk).finish())));
        out.add(m("kind", "fileChunk", "id", M1, "seq", 2147483647, "chunk", big,
                "payload", dropType(new Wire.BufOut(0).str(M1, 64).i32(2147483647).bytes(big).finish())));
        out.add(m("kind", "fileEnd", "id", M1, "hash", hash,
                "payload", dropType(new Wire.BufOut(0).str(M1, 64).str(hash, 128).finish())));
        out.add(m("kind", "fileError", "id", M1, "reason", "unknown message",
                "payload", dropType(new Wire.BufOut(0).str(M1, 64).str("unknown message", 128).finish())));
        out.add(m("kind", "fileError", "id", null, "reason", rep("ž", 100),
                "payload", dropType(new Wire.BufOut(0).str("", 64).str(rep("ž", 100), 128).finish())));
        out.add(m("kind", "noteFileRequest", "id", ATT,
                "payload", dropType(new Wire.BufOut(0).u8(1).str(ATT, 64).finish())));
        out.add(m("kind", "noteFileChunk", "id", ATT, "seq", 5, "chunk", chunk,
                "payload", dropType(new Wire.BufOut(0).str(ATT, 64).i32(5).bytes(chunk).finish())));
        out.add(m("kind", "noteFileEnd", "id", ATT, "hash", hash,
                "payload", dropType(new Wire.BufOut(0).str(ATT, 64).str(hash, 128).finish())));
        out.add(m("kind", "noteFileError", "id", ATT, "reason", "denied",
                "payload", dropType(new Wire.BufOut(0).str(ATT, 64).str("denied", 128).finish())));
        out.add(m("kind", "noteFileError", "id", null, "reason", "missing",
                "payload", dropType(new Wire.BufOut(0).str("", 64).str("missing", 128).finish())));
        return out;
    }

    static List<String> readAddresses(Wire.BufIn in) {   // Engine.readAddresses
        List<String> out = new ArrayList<>();
        try {
            if (in.remaining() <= 0) return out;
            int n = Math.min(in.u8(), 12);
            for (int i = 0; i < n; i++) {
                String a = in.str(200).trim();
                if (!a.isEmpty() && !out.contains(a)) out.add(a);
            }
        } catch (Throwable ignored) {
        }
        return out;
    }

    static final byte[] PAIR_C = Crypto.utf8("NotesOtuTom-pair-commit");
    static final byte[] PAIR_S = Crypto.utf8("NotesOtuTom-pair-code");

    static String sixDigits(byte[] h, int off) {
        long v = ((h[off] & 0xFFL) << 24) | ((h[off + 1] & 0xFFL) << 16)
                | ((h[off + 2] & 0xFFL) << 8) | (h[off + 3] & 0xFFL);
        return String.format(java.util.Locale.ROOT, "%06d", v % 1_000_000L);
    }

    static Wire.BufOut withAddresses(Wire.BufOut b, List<String> addrs) {   // Engine.withAddresses
        int n = Math.min(addrs.size(), 12);
        b.u8(n);
        for (int i = 0; i < n; i++) b.str(addrs.get(i), 200);
        return b;
    }

    static List<Object> qrCheckCodes() {
        // Engine.qrCheckCode(v případě, že Engine.java nejde přeložit bez Androidu):
        byte[] label = Crypto.utf8("NotesOtuTom-qr-code");
        Object[][] cases = {
                {bA, bB}, {bB, bA}, {bA, bA}, {bB, bB},
                {seq(1, 65), seq(2, 65)}, {null, bA}, {bA, null}, {null, null}
        };
        List<Object> out = new ArrayList<>();
        for (Object[] c : cases) {
            byte[] inviter = (byte[]) c[0];
            byte[] scanner = (byte[]) c[1];
            String code = null;
            if (inviter != null && scanner != null) {
                code = sixDigits(Crypto.sha256(Wire.concat(label, inviter, scanner)), 0);
            }
            out.add(m("inviterPub", inviter, "scannerPub", scanner, "code", code));
        }
        return out;
    }

    static List<Object> pairing() throws Exception {
        List<Object> out = new ArrayList<>();
        byte[] nI = seq(10, 32), nR = seq(100, 32);
        byte[] commitI = Crypto.sha256(Wire.concat(PAIR_C, bA, nI));
        byte[] h = Crypto.sha256(Wire.concat(PAIR_S, bA, bB, nI, nR));
        // kódy s nulami na začátku: hledáme nonce, kde sixDigits začíná '0'
        byte[] nZ = null;
        for (int i = 0; i < 5000 && nZ == null; i++) {
            byte[] nn = new byte[32];
            nn[0] = (byte) i; nn[1] = (byte) (i >> 8);
            byte[] hh = Crypto.sha256(Wire.concat(PAIR_S, bA, bB, nn, nR));
            if (sixDigits(hh, 0).startsWith("00")) nZ = nn;
        }
        byte[] hZ = Crypto.sha256(Wire.concat(PAIR_S, bA, bB, nZ, nR));
        out.add(m("pubI", bA, "pubR", bB, "nI", nI, "nR", nR, "commit", commitI, "hash", h,
                "codeI", sixDigits(h, 0), "codeR", sixDigits(h, 4)));
        out.add(m("pubI", bA, "pubR", bB, "nI", nZ, "nR", nR, "commit", Crypto.sha256(Wire.concat(PAIR_C, bA, nZ)),
                "hash", hZ, "codeI", sixDigits(hZ, 0), "codeR", sixDigits(hZ, 4)));
        // payloady
        List<Object> pay = new ArrayList<>();
        List<List<String>> addrCases = new ArrayList<>();
        addrCases.add(new ArrayList<>());
        addrCases.add(addrs(3));
        addrCases.add(addrs(14));
        addrCases.add(new ArrayList<>(Arrays.asList(" 10.0.0.1:47821 ", "10.0.0.1:47821", "", "  ", "10.0.0.2")));
        for (List<String> ad : addrCases) {
            byte[] commit = dropType(withAddresses(new Wire.BufOut(0).u8(1).bytes(commitI), ad).finish());
            byte[] nonce = dropType(withAddresses(new Wire.BufOut(0).u8(1).bytes(nI), ad).finish());
            Wire.BufIn in = new Wire.BufIn(commit);
            in.u8(); in.bytes(32);
            List<String> da = readAddresses(in);
            Wire.BufIn in2 = new Wire.BufIn(nonce);
            in2.u8(); in2.bytes(32);
            List<String> da2 = readAddresses(in2);
            pay.add(m("addresses", new ArrayList<Object>(ad), "commit", commitI, "nonce", nI, "commitPayload", commit,
                    "noncePayload", nonce, "decAddresses", new ArrayList<Object>(da), "decAddresses2", new ArrayList<Object>(da2)));
        }
        // poškozený tail adres: n=3, ale jen jedna adresa
        byte[] broken = dropType(new Wire.BufOut(0).u8(1).bytes(commitI).u8(3).str("10.1.1.1", 200).finish());
        Wire.BufIn bi = new Wire.BufIn(broken);
        bi.u8(); bi.bytes(32);
        pay.add(m("addresses", L(), "commit", commitI, "nonce", nI, "commitPayload", broken, "noncePayload", broken,
                "decAddresses", new ArrayList<Object>(readAddresses(bi)), "decAddresses2", new ArrayList<Object>(), "broken", true));
        out.add(m("payloads", pay,
                "reveal", dropType(new Wire.BufOut(0).u8(1).bytes(nI).finish()),
                "single", dropType(new Wire.BufOut(0).u8(1).finish())));
        return out;
    }

    // ------------------------------------------------------------ pozvánka
    static List<Object> invitesCore() throws Exception {
        List<Object> out = new ArrayList<>();
        byte[] tok = seq(50, 16), rtok = seq(80, 16);
        List<String> long13 = addrs(13);
        Object[][] cfg = {
                {"Alice", 47821, addrs(2), null, null},
                {"  Řehoř 😀  ", 1, addrs(0), tok, null},
                {rep("Ž", 80), 65535, long13, tok, rtok},
                {rep("😀", 40), 47821, new ArrayList<>(Arrays.asList(rep("a", 100), " 10.0.0.1:1 ", "x")), new byte[0], rtok},
                {"", 0, addrs(1), tok, rtok},
        };
        long created = 1700000012345L;
        for (Object[] c : cfg) {
            @SuppressWarnings("unchecked") List<String> ad = (List<String>) c[2];
            Invite inv = new Invite(Crypto.peerId(bA), bA, (String) c[0], (Integer) c[1], ad, (byte[]) c[3], created, (byte[]) c[4]);
            String text = inv.encode();
            Invite p = Invite.parse(text);
            out.add(m("name", c[0], "port", c[1], "addresses", new ArrayList<Object>(ad), "token", c[3], "replyToken", c[4],
                    "created", created, "text", text, "isResponse", inv.isResponse(),
                    "dec", m("peerId", p.peerId, "pub", p.pub, "name", p.name, "port", p.port, "created", p.created,
                            "token", p.token, "addresses", new ArrayList<Object>(p.addresses), "replyToken", p.replyToken)));
        }
        return out;
    }

    static List<Object> inviteCreate() throws Exception {
        List<Object> out = new ArrayList<>();
        List<String> raw = new ArrayList<>(Arrays.asList("  10.0.0.1:1 ", "10.0.0.1:1", " 10.0.0.1:1", null, "", "   ", rep("a", 121), rep("b", 120)));
        for (int i = 0; i < 14; i++) raw.add("1.1.1." + i);
        Invite c = Invite.create(bA, "   " + rep("Č", 70) + "  ", 47821, raw, seq(1, 16), null);
        out.add(m("name", "   " + rep("Č", 70) + "  ", "addresses", new ArrayList<Object>(raw), "dec",
                m("name", c.name, "addresses", new ArrayList<Object>(c.addresses), "peerId", c.peerId)));
        String emoji = rep("a", 63) + "😀" + "zzz";
        Invite c2 = Invite.create(bA, emoji, 1, null, null, seq(2, 16));
        out.add(m("name", emoji, "addresses", L(), "replyToken", seq(2, 16), "dec",
                m("name", c2.name, "addresses", new ArrayList<Object>(c2.addresses), "peerId", c2.peerId)));
        return out;
    }

    static List<Object> inviteBad() throws Exception {
        List<Object> out = new ArrayList<>();
        Invite ok = new Invite(Crypto.peerId(bA), bA, "Alice", 47821, addrs(2), seq(1, 16), 1L, null);
        String good = ok.encode();
        String body = good.substring(Invite.PREFIX.length());
        byte[] raw = Crypto.unb64(body);
        List<Object[]> cases = new ArrayList<>();
        cases.add(new Object[]{"s textem před", "Zdravím: " + good + " díky"});
        cases.add(new Object[]{"s mezerami", "  " + good + "\n"});
        cases.add(new Object[]{"jiný prefix", "https://x/" + body});
        cases.add(new Object[]{"bez prefixu", body});
        byte[] v2 = raw.clone(); v2[0] = 2;
        cases.add(new Object[]{"verze 2", Invite.PREFIX + Crypto.b64(v2)});
        cases.add(new Object[]{"zkrácená", Invite.PREFIX + Crypto.b64(Arrays.copyOf(raw, 40))});
        byte[] nonPoint = raw.clone(); nonPoint[1] = 4; nonPoint[5] = 1; nonPoint[40] ^= 0x55;
        cases.add(new Object[]{"bod mimo křivku", Invite.PREFIX + Crypto.b64(nonPoint)});
        byte[] extra = Arrays.copyOf(raw, raw.length + 5);
        cases.add(new Object[]{"přebytečná data", Invite.PREFIX + Crypto.b64(extra)});
        byte[] ext2 = Arrays.copyOf(raw, raw.length + 18);
        ext2[raw.length] = 'X'; ext2[raw.length + 1] = 'Y';
        cases.add(new Object[]{"špatný trailer", Invite.PREFIX + Crypto.b64(ext2)});
        cases.add(new Object[]{"velké", Invite.PREFIX + Crypto.b64(new byte[5000])});
        cases.add(new Object[]{"prázdné tělo", Invite.PREFIX});
        // token délky 5: pub+jméno "" + port + created + tokenLen 5
        Wire.BufOut bo = new Wire.BufOut(0).u8(1).raw(bA).u8(0).i32(1).i64(1).u8(5).raw(seq(0, 5)).u8(0);
        cases.add(new Object[]{"token 5", Invite.PREFIX + Crypto.b64(dropType(bo.finish()))});
        Wire.BufOut b13 = new Wire.BufOut(0).u8(1).raw(bA).u8(0).i32(1).i64(1).u8(0).u8(13);
        for (int i = 0; i < 13; i++) b13.u8(0);
        cases.add(new Object[]{"13 adres", Invite.PREFIX + Crypto.b64(dropType(b13.finish()))});
        for (Object[] c : cases) {
            Object result;
            try {
                Invite p = Invite.parse((String) c[1]);
                result = m("name", p.name, "port", p.port, "created", p.created, "token", p.token,
                        "addresses", new ArrayList<Object>(p.addresses), "replyToken", p.replyToken);
            } catch (Throwable t) {
                result = null;
            }
            out.add(m("label", c[0], "text", c[1], "dec", result));
        }
        return out;
    }

    // ------------------------------------------------------------ discovery
    static byte[] discEncode(String selfId, String name, int port, long ts, List<String> addresses) {   // Discovery.encode
        Wire.BufOut b = new Wire.BufOut(0);
        b.raw(new byte[]{'V', 'A', 'T', 'R'}).u8(1);
        b.raw(Crypto.unhex(selfId));
        b.str(name, 64);
        b.i32(port);
        b.i64(ts);
        b.u8(Math.min(addresses.size(), 8));
        for (int i = 0; i < addresses.size() && i < 8; i++) {
            String a = addresses.get(i);
            if (a.length() > 120) a = a.substring(0, 120);
            b.str(a, 120);
        }
        return dropType(b.finish());
    }

    static Map<String, Object> discDecode(byte[] raw) {   // Discovery.decode
        try {
            Wire.BufIn in = new Wire.BufIn(raw);
            byte[] magic = in.fixed(4);
            if (magic[0] != 'V' || magic[1] != 'A' || magic[2] != 'T' || magic[3] != 'R') return null;
            int ver = in.u8();
            if (ver != 1) return null;
            String id = Crypto.hex(in.fixed(16));
            if (!id.matches("[0-9a-f]{32}")) return null;
            String name = in.str(64);
            int port = in.i32();
            if (port < 1 || port > 65535) return null;
            long ts = in.i64();
            List<Object> addresses = new ArrayList<>();
            try {
                if (in.remaining() > 0) {
                    int n = in.u8();
                    for (int i = 0; i < n && i < 8; i++) {
                        String a = in.str(120);
                        if (!a.isEmpty() && !addresses.contains(a)) addresses.add(a);
                    }
                }
            } catch (Throwable ignored) {
            }
            return m("id", id, "name", name, "port", port, "ts", ts, "addresses", addresses);
        } catch (Throwable t) {
            return null;
        }
    }

    static List<Object> discovery() throws Exception {
        List<Object> out = new ArrayList<>();
        Object[][] cfg = {
                {idA, "Alice", 47821, 1700000000000L, addrs(3)},
                {idB, "Řehoř 😀", 65535, 0L, addrs(0)},
                {idC, rep("é", 50), 1, -1L, addrs(10)},
                {idA, "Dup", 5, 3L, new ArrayList<>(Arrays.asList("1.1.1.1", "1.1.1.1", "", rep("z", 130)))},
        };
        for (Object[] c : cfg) {
            @SuppressWarnings("unchecked") List<String> ad = (List<String>) c[4];
            byte[] pkt = discEncode((String) c[0], (String) c[1], (Integer) c[2], (Long) c[3], ad);
            out.add(m("id", c[0], "name", c[1], "port", c[2], "ts", c[3], "addresses", new ArrayList<Object>(ad), "packet", pkt,
                    "dec", discDecode(pkt)));
        }
        // surové pakety pro decode (včetně vadných)
        byte[] good = discEncode(idA, "Alice", 47821, 1L, addrs(2));
        List<Object> raws = new ArrayList<>();
        raws.add(good);
        raws.add(Arrays.copyOf(good, 30));                     // bez adres a uříznutý
        byte[] bad1 = good.clone(); bad1[0] = 'X';
        raws.add(bad1);
        byte[] bad2 = good.clone(); bad2[4] = 2;
        raws.add(bad2);
        byte[] bad3 = good.clone(); bad3[4 + 1 + 16 + 1 + 5 + 0] = 0;   // poškození (jméno "Alice" je 5 B; port výše)
        raws.add(bad3);
        byte[] noAddr = discEncode(idA, "Alice", 47821, 1L, addrs(0));
        raws.add(Arrays.copyOf(noAddr, noAddr.length - 1));   // staré pakety bez bloku adres
        byte[] zeroPort = discEncode(idA, "Alice", 0, 1L, addrs(1));
        raws.add(zeroPort);
        byte[] bigPort = discEncode(idA, "Alice", 70000, 1L, addrs(1));
        raws.add(bigPort);
        byte[] trunc = Arrays.copyOf(good, good.length - 4);  // uříznutá poslední adresa
        raws.add(trunc);
        List<Object> decs = new ArrayList<>();
        for (Object r : raws) decs.add(m("packet", r, "dec", discDecode((byte[]) r)));
        return new ArrayList<>(Arrays.asList(out, decs));
    }


    // ------------------------------------------------------------ mutace: přijme/odmítne stejně
    interface Dec { void run(byte[] p) throws Exception; }

    static Map<String, Dec> decoders() {
        Map<String, Dec> d = new LinkedHashMap<>();
        d.put("post", Codec::decodePost);
        d.put("invite", Codec::decodeInvite);
        d.put("members", Codec::decodeMembers);
        d.put("accept", Codec::decodeAccept);
        d.put("leave", Codec::decodeLeave);
        d.put("kick", Codec::decodeKick);
        d.put("delete", Codec::decodeDelete);
        d.put("history", Codec::decodeHistoryMarker);
        d.put("sync", Codec::decodeSyncRequest);
        d.put("note", Codec::decodeNote);
        d.put("notesync", Codec::decodeNoteSyncRequest);
        d.put("text", p -> {
            Wire.BufIn in = new Wire.BufIn(p);
            if (in.u8() != 1) throw new java.io.IOException("v");
            String id = in.str(64); in.lstr(Protocol.MAX_TEXT);
            String attId = in.str(64); in.str(Protocol.MAX_FILE_NAME);
            long attSize = in.i64(); in.str(128); in.i64(); in.str(128);
            in.requireEnd();
            if (!id.matches("[0-9a-f]{32}")) throw new java.io.IOException("id");
            if (!attId.isEmpty() && !attId.matches("[0-9a-f]{32}")) throw new java.io.IOException("att id");
            if (attSize < 0 || attSize > Protocol.MAX_ATTACHMENT) throw new java.io.IOException("att size");
        });
        d.put("receipt", p -> { Wire.BufIn in = new Wire.BufIn(p); in.str(64); if (in.remaining() > 0) in.u8(); in.requireEnd(); });
        d.put("contactreq", p -> {
            Wire.BufIn in = new Wire.BufIn(p);
            if (in.u8() != 1) throw new java.io.IOException("v");
            in.bytes(16); in.str(Protocol.MAX_NAME); in.i32();
            int n = in.u8();
            for (int i = 0; i < n && i < 16; i++) in.str(200);
            in.requireEnd();
        });
        d.put("contactacc", p -> {
            Wire.BufIn in = new Wire.BufIn(p);
            if (in.u8() != 1) throw new java.io.IOException("v");
            in.str(Protocol.MAX_NAME); in.i32();
            int n = in.u8();
            for (int i = 0; i < n && i < 16; i++) in.str(200);
            in.requireEnd();
        });
        d.put("profile", p -> { Wire.BufIn in = new Wire.BufIn(p); if (in.u8() != 1) throw new java.io.IOException("v"); in.str(Protocol.MAX_NAME); in.requireEnd(); });
        d.put("appinfo", p -> { Wire.BufIn in = new Wire.BufIn(p); if (in.u8() != 1) throw new java.io.IOException("ignored"); in.str(32); in.i32(); in.requireEnd(); });
        d.put("filereq", p -> { Wire.BufIn in = new Wire.BufIn(p); if (in.u8() != 1) throw new java.io.IOException("v"); in.str(64); in.str(64); in.requireEnd(); });
        d.put("filechunk", p -> { Wire.BufIn in = new Wire.BufIn(p); in.str(64); in.i32(); in.bytes(Protocol.FILE_CHUNK_SIZE + 1024); in.requireEnd(); });
        d.put("fileend", p -> { Wire.BufIn in = new Wire.BufIn(p); in.str(64); in.str(128); in.requireEnd(); });
        d.put("fileerror", p -> { Wire.BufIn in = new Wire.BufIn(p); in.str(64); in.str(128); });
        d.put("notefilereq", p -> {
            Wire.BufIn in = new Wire.BufIn(p);
            if (in.u8() != 1) throw new java.io.IOException("v");
            String a = in.str(64); in.requireEnd();
            if (!a.matches("[0-9a-f]{32}")) throw new java.io.IOException("att id");
        });
        d.put("notefilechunk", p -> {
            Wire.BufIn in = new Wire.BufIn(p);
            String a = in.str(64); in.i32(); in.bytes(Protocol.FILE_CHUNK_SIZE + 1024); in.requireEnd();
            if (!a.matches("[0-9a-f]{32}")) throw new java.io.IOException("att id");
        });
        d.put("notefileend", p -> { Wire.BufIn in = new Wire.BufIn(p); in.str(64); in.str(128); in.requireEnd(); });
        d.put("notefileerror", p -> { Wire.BufIn in = new Wire.BufIn(p); in.str(64); in.str(128); in.requireEnd(); });
        d.put("paircommit", p -> {
            Wire.BufIn in = new Wire.BufIn(p);
            if (in.u8() != 1) throw new java.io.IOException("v");
            byte[] c = in.bytes(32);
            if (c.length != 32) throw new java.io.IOException("commit");
            readAddresses(in);
        });
        d.put("pairnonce", p -> {
            Wire.BufIn in = new Wire.BufIn(p);
            if (in.u8() != 1) throw new java.io.IOException("v");
            byte[] n = in.bytes(32);
            readAddresses(in);
            if (n.length != 32) throw new java.io.IOException("ignored: nonce != 32");   // handler tiše skončí
        });
        d.put("pairreveal", p -> { Wire.BufIn in = new Wire.BufIn(p); if (in.u8() != 1) throw new java.io.IOException("v"); in.bytes(32); });
        d.put("discovery", p -> { if (discDecode(p) == null) throw new java.io.IOException("null"); });
        d.put("invitelink", p -> Invite.parse(new String(p, StandardCharsets.UTF_8)));
        return d;
    }

    /** Recept na mutace: stejná posloupnost musí být v C# (CodecVectorTests.Mutants). */
    static List<byte[]> mutants(byte[] base) {
        List<byte[]> out = new ArrayList<>();
        int n = base.length;
        for (int len = 0; len < n; len++) {
            if (len > 200 && len < n - 8) continue;
            out.add(Arrays.copyOf(base, len));
        }
        for (int off = 0; off < Math.min(n, 150); off++) {
            for (int mask : new int[]{0xFF, 0x01, 0x80}) {
                byte[] x = base.clone();
                x[off] ^= (byte) mask;
                out.add(x);
            }
        }
        for (int k : new int[]{1, 2, 5}) out.add(Arrays.copyOf(base, n + k));
        byte[] ff = Arrays.copyOf(base, n + 1);
        ff[n] = (byte) 0xFF;
        out.add(ff);
        return out;
    }

    static List<Object> fuzz(Map<String, List<byte[]>> samples) {
        List<Object> out = new ArrayList<>();
        Map<String, Dec> decs = decoders();
        for (Map.Entry<String, List<byte[]>> e : samples.entrySet()) {
            Dec dec = decs.get(e.getKey());
            for (byte[] base : e.getValue()) {
                StringBuilder bits = new StringBuilder();
                for (byte[] mu : mutants(base)) {
                    boolean ok;
                    try { dec.run(mu); ok = true; } catch (Throwable t) { ok = false; }
                    bits.append(ok ? '1' : '0');
                }
                out.add(m("kind", e.getKey(), "base", base, "bits", bits.toString()));
            }
        }
        return out;
    }

    /** Ruční hraniční případy (limity), které mutace nepokryjí: payload + očekávané přijetí v Javě. */
    static List<Object> limits() throws Exception {
        List<Object> out = new ArrayList<>();
        Map<String, Dec> decs = decoders();
        // členové: 100 vs 101
        for (int n : new int[]{100, 101}) {
            Wire.BufOut b = new Wire.BufOut(0).u8(1).str(G1, 64).i64(1L).u16(n);
            List<Member> ms = new ArrayList<>();
            for (int i = 0; i < n; i++) {
                b.str(idA, 64).str("x", 64).bytes(bA).u8(1).i64(1L);
            }
            b.bytes(seq(1, 70));
            out.add(limit("members", dropType(b.finish()), decs));
        }
        // sync: 101 skupin, 100 / 101 ids
        for (int g : new int[]{100, 101}) {
            Wire.BufOut b = new Wire.BufOut(0).u8(1).u16(g);
            for (int i = 0; i < g; i++) b.str(G1, 64).u16(0);
            out.add(limit("sync", dropType(b.finish()), decs));
        }
        for (int ids : new int[]{100, 101}) {
            Wire.BufOut b = new Wire.BufOut(0).u8(1).u16(1).str(G1, 64).u16(ids);
            for (int i = 0; i < ids; i++) b.raw(seq(i, 16));
            out.add(limit("sync", dropType(b.finish()), decs));
        }
        // poznámky: 200 / 201 sešitů, 1000 / 1001 id
        for (int g : new int[]{200, 201}) {
            Wire.BufOut b = new Wire.BufOut(0).u8(1).u16(g);
            for (int i = 0; i < g; i++) b.str(G1, 64).u16(0);
            out.add(limit("notesync", dropType(b.finish()), decs));
        }
        for (int ids : new int[]{1000, 1001}) {
            Wire.BufOut b = new Wire.BufOut(0).u8(1).u16(1).str(G1, 64).u16(ids);
            for (int i = 0; i < ids; i++) b.str(M1, 64).i64(i);
            out.add(limit("notesync", dropType(b.finish()), decs));
        }
        // příloha: 40 000 000 vs +1 vs -1; id neplatné
        for (long sz : new long[]{Protocol.MAX_ATTACHMENT, Protocol.MAX_ATTACHMENT + 1, -1L}) {
            byte[] p = dropType(new Wire.BufOut(0).u8(1).str(M1, 64).lstr("t", 8000).str(ATT, 64).str("f", 200).i64(sz)
                    .str("m", 128).i64(1).str("", 128).finish());
            out.add(limit("text", p, decs));
        }
        byte[] badAtt = dropType(new Wire.BufOut(0).u8(1).str(M1, 64).lstr("t", 8000).str("XYZ", 64).str("f", 200).i64(1)
                .str("m", 128).i64(1).str("", 128).finish());
        out.add(limit("text", badAtt, decs));
        // text: lstr 8000 vs 24000 bajtů vs 24001
        for (int bytes : new int[]{24000, 24001}) {
            Wire.BufOut b = new Wire.BufOut(0).u8(1).str(M1, 64);
            b.i32(bytes).raw(new byte[bytes]);
            b.str("", 64).str("", 200).i64(0).str("", 128).i64(0).str("", 128);
            out.add(limit("text", dropType(b.finish()), decs));
        }
        // 16 adres v contact request, 17
        for (int n : new int[]{16, 17}) {
            Wire.BufOut b = new Wire.BufOut(0).u8(1).bytes(seq(1, 16)).str("n", 64).i32(1).u8(n);
            for (int i = 0; i < Math.min(n, 16); i++) b.str("1.1.1." + i, 200);
            out.add(limit("contactreq", dropType(b.finish()), decs));
        }
        // token v contact request: 16 B vs 17 B vs prázdný
        for (int tl : new int[]{0, 15, 16, 17}) {
            byte[] p = dropType(new Wire.BufOut(0).u8(1).bytes(new byte[tl]).str("n", 64).i32(1).u8(0).finish());
            out.add(limit("contactreq", p, decs));
        }
        // file chunk: 17408 vs 17409 bajtů
        for (int cl : new int[]{Protocol.FILE_CHUNK_SIZE + 1024, Protocol.FILE_CHUNK_SIZE + 1025}) {
            out.add(limit("filechunk", dropType(new Wire.BufOut(0).str(M1, 64).i32(1).bytes(new byte[cl]).finish()), decs));
            out.add(limit("notefilechunk", dropType(new Wire.BufOut(0).str(ATT, 64).i32(1).bytes(new byte[cl]).finish()), decs));
        }
        // pair: nonce 31/32/33 B, commit 31/32
        for (int nl : new int[]{31, 32, 33}) {
            out.add(limit("pairnonce", dropType(new Wire.BufOut(0).u8(1).bytes(new byte[nl]).finish()), decs));
            out.add(limit("paircommit", dropType(new Wire.BufOut(0).u8(1).bytes(new byte[nl]).finish()), decs));
            out.add(limit("pairreveal", dropType(new Wire.BufOut(0).u8(1).bytes(new byte[nl]).finish()), decs));
        }
        // receipt: příznak jako 2 bajty
        out.add(limit("receipt", dropType(new Wire.BufOut(0).str(M1, 64).u8(1).u8(2).finish()), decs));
        // delete: group příznak 2
        out.add(limit("delete", dropType(new Wire.BufOut(0).u8(1).u8(2).str(G1, 64).str(M1, 64).str(idA, 64).i64(1).bytes(seq(1, 70)).finish()), decs));
        // sync request, groupId neplatný/přesné
        return out;
    }

    static Map<String, Object> limit(String kind, byte[] payload, Map<String, Dec> decs) {
        boolean ok;
        try { decs.get(kind).run(payload); ok = true; } catch (Throwable t) { ok = false; }
        return m("kind", kind, "payload", payload, "accepted", ok);
    }

    static byte[] firstPayload(List<Object> l, String key) {
        @SuppressWarnings("unchecked") Map<String, Object> mm = (Map<String, Object>) l.get(0);
        return (byte[]) mm.get(key);
    }


    @SuppressWarnings("unchecked")
    static List<byte[]> pick(Map<String, Object> root, String list, String key, int... idx) {
        return pick((List<Object>) root.get(list), key, idx);
    }

    @SuppressWarnings("unchecked")
    static List<byte[]> pick(List<Object> l, String key, int... idx) {
        List<byte[]> out = new ArrayList<>();
        for (int i : idx) out.add((byte[]) ((Map<String, Object>) l.get(i)).get(key));
        return out;
    }

    // ------------------------------------------------------------ main
    public static void main(String[] args) throws Exception {
        String outFile = args.length > 0 ? args[0] : "codec-vectors.json";
        dA = new BigInteger("1a2b3c4d5e6f708192a3b4c5d6e7f8091a2b3c4d5e6f708192a3b4c5d6e7f809", 16);
        dB = new BigInteger("0f1e2d3c4b5a69788796a5b4c3d2e1f00f1e2d3c4b5a69788796a5b4c3d2e1f0", 16);
        dC = new BigInteger("3141592653589793238462643383279502884197169399375105820974944592", 16);
        BigInteger[] G = {GenVectors.GX, GenVectors.GY};
        bA = GenVectors.pub65(GenVectors.mul(dA, G));
        bB = GenVectors.pub65(GenVectors.mul(dB, G));
        bC = GenVectors.pub65(GenVectors.mul(dC, G));
        pA = priv(dA); pB = priv(dB); pC = priv(dC);
        idA = Crypto.peerId(bA); idB = Crypto.peerId(bB); idC = Crypto.peerId(bC);

        Map<String, Object> root = new LinkedHashMap<>();
        Map<String, Object> keys = new LinkedHashMap<>();
        keys.put("A", m("pkcs8", GenVectors.pkcs8(dA), "pub", bA, "peerId", idA));
        keys.put("B", m("pkcs8", GenVectors.pkcs8(dB), "pub", bB, "peerId", idB));
        keys.put("C", m("pkcs8", GenVectors.pkcs8(dC), "pub", bC, "peerId", idC));
        root.put("keys", keys);

        Map<String, Object> proto = new LinkedHashMap<>();
        for (java.lang.reflect.Field f : Protocol.class.getFields()) {
            if (f.getType() == int.class) proto.put(f.getName(), f.getInt(null));
        }
        root.put("protocol", proto);

        root.put("posts", posts());
        root.put("invites", invites());
        root.put("members", members());
        root.put("accepts", accepts());
        root.put("leaves", leaves());
        root.put("kicks", kicks());
        root.put("deletes", deletes());
        root.put("history", history());
        root.put("syncs", syncs());
        root.put("notes", notes());
        root.put("noteSyncs", noteSyncs());
        root.put("pluginRecords", pluginRecords());
        root.put("pluginSyncs", pluginSyncs());
        root.put("pluginBad", pluginBad());
        root.put("texts", texts());
        root.put("receipts", receipts());
        List<Object> ct = contacts();
        root.put("contacts", ct.get(0));
        root.put("profiles", ct.get(1));
        root.put("appInfos", appInfos());
        root.put("files", files());
        root.put("pairing", pairing());
        root.put("qrCheckCode", qrCheckCodes());
        root.put("inviteLinks", invitesCore());
        root.put("inviteCreate", inviteCreate());
        root.put("inviteBad", inviteBad());
        List<Object> dc = discovery();
        root.put("discovery", dc.get(0));
        root.put("discoveryDecode", dc.get(1));

        Map<String, List<byte[]>> smp = new LinkedHashMap<>();
        smp.put("post", pick(root, "posts", "payload", 0, 1));
        smp.put("invite", pick(root, "invites", "payload", 0, 1));
        smp.put("members", pick(root, "members", "payload", 0, 1));
        smp.put("accept", pick(root, "accepts", "payload", 0, 1));
        smp.put("leave", pick(root, "leaves", "payload", 0));
        smp.put("kick", pick(root, "kicks", "payload", 0));
        smp.put("delete", pick(root, "deletes", "payload", 0, 1));
        smp.put("history", pick(root, "history", "payload", 1));
        smp.put("sync", pick(root, "syncs", "payload", 2));
        smp.put("note", pick(root, "notes", "payload", 0, 1));
        smp.put("notesync", pick(root, "noteSyncs", "payload", 2));
        smp.put("text", pick(root, "texts", "payload", 0, 1));
        smp.put("receipt", pick(root, "receipts", "payload", 1));
        smp.put("contactreq", pick(root, "contacts", "requestPayload", 0, 1));
        smp.put("contactacc", pick(root, "contacts", "acceptPayload", 0));
        smp.put("profile", pick(root, "profiles", "payload", 0));
        smp.put("appinfo", pick(root, "appInfos", "payload", 0));
        smp.put("filereq", pick(root, "files", "payload", 0));
        smp.put("filechunk", pick(root, "files", "payload", 2));
        smp.put("fileend", pick(root, "files", "payload", 4));
        smp.put("fileerror", pick(root, "files", "payload", 5));
        smp.put("notefilereq", pick(root, "files", "payload", 7));
        smp.put("notefilechunk", pick(root, "files", "payload", 8));
        smp.put("notefileend", pick(root, "files", "payload", 9));
        smp.put("notefileerror", pick(root, "files", "payload", 10));
        @SuppressWarnings("unchecked") Map<String, Object> pr = (Map<String, Object>) ((List<Object>) root.get("pairing")).get(2);
        @SuppressWarnings("unchecked") List<Object> prp = (List<Object>) pr.get("payloads");
        smp.put("paircommit", pick(prp, "commitPayload", 1, 3));
        smp.put("pairnonce", pick(prp, "noncePayload", 1));
        smp.put("pairreveal", new ArrayList<>(Arrays.asList((byte[]) pr.get("reveal"))));
        smp.put("discovery", pick(root, "discovery", "packet", 0, 1));
        List<byte[]> links = new ArrayList<>();
        @SuppressWarnings("unchecked") List<Object> il = (List<Object>) root.get("inviteLinks");
        for (int i : new int[]{0, 1, 2}) links.add(((String) ((Map<String, Object>) il.get(i)).get("text")).getBytes(StandardCharsets.UTF_8));
        smp.put("invitelink", links);
        root.put("fuzz", fuzz(smp));
        root.put("limits", limits());

        StringBuilder sb = new StringBuilder();
        js(sb, root, 0);
        Files.writeString(Path.of(outFile), sb.append("\n").toString(), StandardCharsets.UTF_8);
        System.out.println("codec-vectors: " + sb.length() + " znaků");
    }
}
