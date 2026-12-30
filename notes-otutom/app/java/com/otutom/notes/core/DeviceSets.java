package com.otutom.notes.core;

import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collection;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.TreeMap;
import java.util.TreeSet;

/**
 * Sady zařízení (0.9.45): komu se co sdílí najednou. Stav se synchronizuje jen mezi mými zařízeními, platí novější změna.
 * Sada MINE = moje zařízení (označená oboustranně), její zařízení se neukládají. Stejně DeviceSets.cs,
 * společné případy windows/vectors/device-sets.json, popis windows/spec/09-sady-zarizeni.md.
 */
public final class DeviceSets {
    /** Sada, její zařízení, co sdílí, ruční odebrání (id = skupina/zařízení), které sada nevrátí, a přímý přístup vedle sady (0.9.54). */
    public static final char SET = 's', DEVICE = 'd', SHARE = 'g', EXCEPT = 'x', DIRECT = 'p';
    public static final String MINE = "mine";
    public static final int DATA_ROWS = 40, MAX_ROWS = 2000, MAX_NAME = 64;
    private static final int SUM = 0, ROWS = 1;

    public static final class Row {
        public final char kind;
        public final String set;   // u EXCEPT a DIRECT prázdné
        public final String id;    // zařízení, skupina, u EXCEPT a DIRECT skupina/zařízení; u SET prázdné
        public final String name;
        public final long updated;
        public final boolean deleted;

        public Row(char kind, String set, String id, String name, long updated, boolean deleted) {
            this.kind = kind;
            this.set = set;
            this.id = id;
            this.name = name == null ? "" : name;
            this.updated = updated;
            this.deleted = deleted;
        }

        public String pos() { return kind + ":" + set + ":" + id; }

        long hash() {
            try {
                byte[] h = MessageDigest.getInstance("SHA-256").digest(
                        (pos() + "\0" + name + "\0" + updated + "\0" + (deleted ? 1 : 0)).getBytes(StandardCharsets.UTF_8));
                long v = 0;
                for (int i = 0; i < 8; i++) v = v << 8 | h[i] & 0xff;
                return v;
            } catch (java.security.NoSuchAlgorithmException e) {
                throw new IllegalStateException(e);
            }
        }
    }

    /** Zařízení peer a skupina group. */
    public static final class Pair {
        public final String group, peer;

        Pair(String key) {
            int i = key.indexOf('/');
            group = key.substring(0, i);
            peer = key.substring(i + 1);
        }

        @Override public String toString() { return group + "/" + peer; }
    }

    /** Přijatý rámec: buď součet, nebo řádky. */
    public static final class Frame {
        public long sum;
        public List<Row> rows;   // null = součet
    }

    private DeviceSets() {}

    /** Která verze platí: novější, při shodě smazaná, pak podle názvu. */
    public static int compare(Row a, Row b) {
        if (a.updated != b.updated) return a.updated < b.updated ? -1 : 1;
        if (a.deleted != b.deleted) return a.deleted ? 1 : -1;
        return a.name.compareTo(b.name);
    }

    public static boolean valid(Row r, long now) {
        if (r.updated <= 0 || r.updated > now + TagSync.MAX_AHEAD || r.name.length() > 255) return false;
        if (r.kind == EXCEPT || r.kind == DIRECT) return r.set.isEmpty() && r.id.matches("[0-9a-f]{32}/[^/]{1,64}");
        if (r.kind == SHARE) return isSet(r.set) && r.id.matches("[0-9a-f]{32}");
        if (r.set.equals(MINE) || !isSet(r.set)) return false;
        if (r.kind == SET) return r.id.isEmpty() && !r.name.trim().isEmpty() && r.name.length() <= MAX_NAME;
        return r.kind == DEVICE && r.id.matches("[^/]{1,64}");
    }

    private static boolean isSet(String s) { return s.equals(MINE) || s.matches("[0-9a-f]{32}"); }

    public static long sum(Collection<Row> rows) {
        long t = 0;
        for (Row r : rows) t ^= r.hash();
        return t;
    }

    /** Platné sady (bez smazaných) a jejich platné řádky druhu kind: sada → id → řádek. */
    private static Map<String, Map<String, Row>> live(Collection<Row> rows, char kind) {
        Map<String, Map<String, Row>> out = new TreeMap<>();
        out.put(MINE, new TreeMap<>());
        for (Row r : rows) if (r.kind == SET && !r.deleted) out.put(r.set, new TreeMap<>());
        for (Row r : rows) {
            if (r.kind != kind || r.deleted || !out.containsKey(r.set)) continue;
            Row old = out.get(r.set).get(r.id);
            if (old == null || old.updated < r.updated) out.get(r.set).put(r.id, r);
        }
        return out;
    }

    /** Zařízení sady a čas, od kdy v ní jsou. mine = moje zařízení → odkdy. */
    public static Map<String, Long> devices(Collection<Row> rows, String set, Map<String, Long> mine) {
        if (set.equals(MINE)) return new TreeMap<>(mine);
        Map<String, Long> out = new TreeMap<>();
        Map<String, Row> d = live(rows, DEVICE).get(set);
        if (d != null) for (Row r : d.values()) out.put(r.id, r.updated);
        return out;
    }

    /** Skupiny, které sada sdílí. */
    public static Set<String> shares(Collection<Row> rows, String set) {
        Map<String, Row> s = live(rows, SHARE).get(set);
        return s == null ? new TreeSet<>() : new TreeSet<>(s.keySet());
    }

    /** Dostává zařízení skupinu z nějaké sady? */
    public static boolean covers(Collection<Row> rows, Map<String, Long> mine, String group, String peer) {
        for (Map.Entry<String, Map<String, Row>> s : live(rows, SHARE).entrySet()) {
            if (s.getValue().containsKey(group) && devices(rows, s.getKey(), mine).containsKey(peer)) return true;
        }
        return false;
    }

    /**
     * Koho pozvat. members = skupiny, kde jsem členem → jejich členové a pozvaní. Kdo byl odebrán ručně nebo odešel (EXCEPT)
     * později, než se sada s položkou či zařízením naposledy změnila, se nezve. confirmed = sady se sestavou, kterou potvrdili všichni,
     * a jejich zařízení; jiná sada nikoho nezve (null = nezkoumat).
     */
    public static List<Pair> invites(Collection<Row> rows, Map<String, Long> mine, String self, Map<String, Set<String>> members,
                                     Map<String, ? extends Set<String>> confirmed) {
        Map<String, Long> except = new HashMap<>();
        for (Row r : rows) if (r.kind == EXCEPT && !r.deleted) except.merge(r.id, r.updated, Math::max);
        TreeSet<String> out = new TreeSet<>();
        for (Map.Entry<String, Map<String, Row>> s : live(rows, SHARE).entrySet()) {
            Map<String, Long> devices = devices(rows, s.getKey(), mine);
            Set<String> agreed = confirmed == null ? null : confirmed.get(s.getKey());
            if (confirmed != null && agreed == null) continue;
            for (Row g : s.getValue().values()) {
                Set<String> in = members.get(g.id);
                if (in == null) continue;
                for (Map.Entry<String, Long> d : devices.entrySet()) {
                    String key = g.id + "/" + d.getKey();
                    Long not = except.get(key);
                    if (d.getKey().equals(self) || in.contains(d.getKey()) || agreed != null && !agreed.contains(d.getKey())) continue;
                    if (not == null || not < Math.max(g.updated, d.getValue())) out.add(key);
                }
            }
        }
        return pairs(out);
    }

    /** Platné záznamy skupina/zařízení druhu EXCEPT nebo DIRECT. */
    public static Set<String> marks(Collection<Row> rows, char kind) {
        Set<String> out = new TreeSet<>();
        for (Row r : rows) if (r.kind == kind && !r.deleted) out.add(r.id);
        return out;
    }

    /** Řádky, kterým druhé zařízení rozumí: přímý přístup zná až od 0.9.54, jinak by jim nikdy neseděl součet. */
    public static List<Row> known(Collection<Row> rows, boolean direct) {
        List<Row> out = new ArrayList<>();
        for (Row r : rows) if (direct || r.kind != DIRECT) out.add(r);
        return out;
    }

    /** Kdo má skupinu dosud jen přímo a změnou sad (before → after) ji dostane i ze sady. Zapíše se (DIRECT), aby o ni odebráním ze sady nepřišel. */
    public static List<Pair> directs(Collection<Row> before, Map<String, Long> mineBefore, Collection<Row> after, Map<String, Long> mineAfter,
                                     String self, Map<String, Set<String>> members) {
        TreeSet<String> out = new TreeSet<>();
        for (Map.Entry<String, Map<String, Row>> s : live(after, SHARE).entrySet()) {
            for (String peer : devices(after, s.getKey(), mineAfter).keySet()) {
                if (peer.equals(self)) continue;
                for (String group : s.getValue().keySet()) {
                    Set<String> in = members.get(group);
                    if (in != null && in.contains(peer) && !covers(before, mineBefore, group, peer)) out.add(group + "/" + peer);
                }
            }
        }
        return pairs(out);
    }

    /** Kdo změnou sad (before → after) ztratí přístup, který nemá přímo a nedává mu ho jiná sada. */
    public static List<Pair> losses(Collection<Row> before, Map<String, Long> mineBefore, Collection<Row> after, Map<String, Long> mineAfter,
                                    String self, Map<String, Set<String>> members) {
        TreeSet<String> out = new TreeSet<>();
        Set<String> direct = marks(after, DIRECT);
        for (Map.Entry<String, Map<String, Row>> s : live(before, SHARE).entrySet()) {
            for (String peer : devices(before, s.getKey(), mineBefore).keySet()) {
                if (peer.equals(self)) continue;
                for (String group : s.getValue().keySet()) {
                    Set<String> in = members.get(group);
                    if (in != null && in.contains(peer) && !direct.contains(group + "/" + peer) && !covers(after, mineAfter, group, peer)) out.add(group + "/" + peer);
                }
            }
        }
        return pairs(out);
    }

    private static List<Pair> pairs(Set<String> keys) {
        List<Pair> out = new ArrayList<>();
        for (String k : keys) out.add(new Pair(k));
        return out;
    }

    // ------------------------------------------------------------------ rámec DEVICE_SETS

    public static byte[] encodeSum(long sum) { return drop(new Wire.BufOut(0).u8(1).u8(SUM).i64(sum)); }

    public static byte[] encodeRows(List<Row> rows) {
        Wire.BufOut b = new Wire.BufOut(0).u8(1).u8(ROWS).u16(rows.size());
        for (Row r : rows) b.u8(r.kind).str(r.set, 32).str(r.id, 255).str(r.name, 255).i64(r.updated).u8(r.deleted ? 1 : 0);
        return drop(b);
    }

    public static Frame decode(byte[] payload) throws IOException {
        Wire.BufIn in = new Wire.BufIn(payload);
        if (in.u8() != 1) throw new IOException("device sets version");
        Frame f = new Frame();
        int what = in.u8();
        if (what == SUM) f.sum = in.i64();
        else if (what == ROWS) {
            int n = in.u16();
            if (n > MAX_ROWS) throw new IOException("too many set rows");
            f.rows = new ArrayList<>();
            for (int i = 0; i < n; i++) {
                f.rows.add(new Row((char) in.u8(), in.str(32), in.str(255), in.str(255), in.i64(), in.u8() != 0));
            }
        } else throw new IOException("device sets kind");
        in.requireEnd();
        return f;
    }

    private static byte[] drop(Wire.BufOut b) {
        byte[] raw = b.finish();
        return Arrays.copyOfRange(raw, 1, raw.length);
    }
}
