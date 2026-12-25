package com.otutom.notes.core;

import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.List;

/**
 * Společné štítky všech mých zařízení (0.9.33): stav štítků, slučování a rámce. Platí novější změna.
 * Smazaný (přejmenovaný) štítek platí i pro starší přiřazení, která dorazí až po něm.
 * Totéž v C# (TagSync.cs), společné případy windows/vectors/tag-sync.json, popis windows/spec/07-stitky.md.
 */
public final class TagSync {
    /** Přiřazení ke zprávě, k poznámce, k záznamu doplňku (od 0.9.37, id prostor/doplněk/kolekce/klíč) a samotný název v seznamu. */
    public static final char MESSAGE = 'm', NOTE = 'n', PLUGIN = 'd', NAME = 't';
    /** Čas štítků z doby před synchronizací: při prvním spojení se jen sloučí. */
    public static final long LEGACY = 1;
    public static final int BUCKETS = 256, DATA_ROWS = 40, MAX_KNOWN = 2000;
    public static final long MAX_AHEAD = 24L * 3600 * 1000;

    /** Druhy rámce TAG_STATE. */
    public static final int SUM = 0, SUMS = 1, KNOWN = 2, WANT = 3;

    public static final class Row {
        public final char kind;
        public final String id;   // zpráva nebo poznámka, u názvu prázdné
        public final String tag;
        public final String key;
        public final String to;   // jen u smazaného názvu: na co se přejmenoval
        public final long updated;
        public final boolean deleted;

        public Row(char kind, String id, String tag, String to, long updated, boolean deleted) {
            this.kind = kind;
            this.id = kind == NAME ? "" : id;
            this.tag = tag;
            this.key = key(tag);
            this.to = kind == NAME && deleted && to != null ? to : "";
            this.updated = updated;
            this.deleted = deleted;
        }

        public String pos() { return TagSync.pos(kind, id, key); }

        public long hash() {
            return first8(sha(kind + "\0" + id + "\0" + tag + "\0" + to + "\0" + updated + "\0" + (deleted ? 1 : 0)));
        }
    }

    /** Uložený stav; put zároveň promítne změnu do zobrazovaných štítků. */
    public interface Store {
        Row get(String pos);
        void put(Row r);
        /** Platná přiřazení štítku (bez názvu samotného). */
        List<Row> assigned(String key);
    }

    private TagSync() {}

    /** Štítek bez ohledu na velikost písmen; po znacích, aby vyšel stejně v Javě i v C#. */
    public static String key(String tag) {
        char[] c = tag.toCharArray();
        for (int i = 0; i < c.length; i++) c[i] = c[i] == '\u0130' ? 'i' : Character.toLowerCase(c[i]);
        return new String(c);
    }

    public static String pos(char kind, String id, String key) {
        byte[] h = sha(kind + "\0" + id + "\0" + key);
        return hex(Arrays.copyOf(h, 16));
    }

    /** Která verze platí: novější, při shodě smazaná, pak podle textu. */
    public static int compare(Row a, Row b) {
        if (a.updated != b.updated) return a.updated < b.updated ? -1 : 1;
        if (a.deleted != b.deleted) return a.deleted ? 1 : -1;
        int c = a.tag.compareTo(b.tag);
        return c != 0 ? c : a.to.compareTo(b.to);
    }

    public static boolean valid(Row r, long now) {
        return (r.kind == NAME || (r.kind == MESSAGE || r.kind == NOTE || r.kind == PLUGIN) && !r.id.isEmpty() && r.id.length() <= idMax(r.kind))
                && !r.tag.trim().isEmpty() && r.tag.length() <= TagList.MAX_LENGTH && r.to.length() <= TagList.MAX_LENGTH
                && r.updated > 0 && r.updated <= now + MAX_AHEAD;
    }

    private static int idMax(char kind) { return kind == PLUGIN ? 255 : 64; }

    /** Zapíše změnu, pokud je novější; do changed přidá vše, co se tím změnilo. */
    public static void apply(Store s, Row r, List<Row> changed) {
        Row old = s.get(r.pos());
        if (old != null && compare(r, old) <= 0) return;
        if (r.kind != NAME && !r.deleted) {
            Row name = s.get(pos(NAME, "", r.key));
            if (name != null && name.deleted && name.updated > r.updated) {
                apply(s, new Row(r.kind, r.id, r.tag, "", name.updated, true), changed);
                if (!name.to.isEmpty()) apply(s, new Row(r.kind, r.id, name.to, "", name.updated, false), changed);
                return;
            }
        }
        s.put(r);
        changed.add(r);
        if (r.kind == NAME && r.deleted) {
            for (Row x : s.assigned(r.key)) {
                if (x.updated >= r.updated) continue;
                apply(s, new Row(x.kind, x.id, x.tag, "", r.updated, true), changed);
                if (!r.to.isEmpty()) apply(s, new Row(x.kind, x.id, r.to, "", r.updated, false), changed);
            }
        }
    }

    // ------------------------------------------------------------------ místní změny

    /** Založí název, když v seznamu není; vrátí jeho platnou podobu. */
    public static String name(Store s, String tag, long at, List<Row> changed) {
        Row n = s.get(pos(NAME, "", key(tag)));
        if (n != null && !n.deleted) return n.tag;
        apply(s, new Row(NAME, "", tag, "", at, false), changed);
        return tag;
    }

    public static void set(Store s, char kind, String id, String tag, boolean on, long at, List<Row> changed) {
        if (on) tag = name(s, tag, at, changed);
        Row old = s.get(pos(kind, id, key(tag)));
        if (old == null ? !on : old.deleted == !on) return;
        apply(s, new Row(kind, id, tag, "", at, !on), changed);
    }

    /**
     * Převezme štítek, který si doplněk dosud vedl sám. Opakování nic nezmění a štítek, o kterém se už rozhodlo, nechá být.
     * Čas LEGACY: dvě zařízení převedená zvlášť skončí stejně. Přejmenovaný název se převezme pod novým,
     * dřív smazaný se obnoví, aby se štítek neztratil.
     */
    public static void adopt(Store s, char kind, String id, String tag, long at, List<Row> changed) {
        if (s.get(pos(kind, id, key(tag))) != null) return;
        Row n = s.get(pos(NAME, "", key(tag)));
        boolean renamed = n != null && n.deleted && !n.to.isEmpty();
        long when = n != null && n.deleted && !renamed ? at : LEGACY;
        if (!renamed) name(s, tag, when, changed);
        apply(s, new Row(kind, id, tag, "", when, false), changed);
    }

    /** Přejmenuje všude (existující cíl = sloučení); to = null štítek smaže. */
    public static void replace(Store s, String tag, String to, long at, List<Row> changed) {
        if (to != null && key(to).equals(key(tag))) {
            apply(s, new Row(NAME, "", to, "", at, false), changed);
            return;
        }
        String target = to == null ? "" : name(s, to, at, changed);
        apply(s, new Row(NAME, "", tag, target, at, true), changed);
    }

    // ------------------------------------------------------------------ rámce

    public static final class Known {
        public final String pos;
        public final long updated;
        public final long hash;

        public Known(String pos, long updated, long hash) {
            this.pos = pos;
            this.updated = updated;
            this.hash = hash;
        }
    }

    /** Rámec TAG_STATE; podle what je vyplněno jen to, co k němu patří. */
    public static final class State {
        public int what;
        public long[] sums;          // SUM jeden, SUMS po přihrádkách
        public int bucket;
        public List<Known> known = new ArrayList<>();
        public List<String> want = new ArrayList<>();
    }

    public static int bucket(String pos) { return Integer.parseInt(pos.substring(0, 2), 16); }

    public static byte[] encodeSums(long[] sums) {
        Wire.BufOut b = new Wire.BufOut(0).u8(1).u8(sums.length == 1 ? SUM : SUMS);
        for (long x : sums) b.i64(x);
        return drop(b);
    }

    public static byte[] encodeKnown(int bucket, List<Known> known) {
        int n = Math.min(known.size(), MAX_KNOWN);
        Wire.BufOut b = new Wire.BufOut(0).u8(1).u8(KNOWN).u8(bucket).u16(n);
        for (Known k : known.subList(0, n)) b.raw(unhex(k.pos)).i64(k.updated).i64(k.hash);
        return drop(b);
    }

    public static byte[] encodeWant(List<String> want) {
        Wire.BufOut b = new Wire.BufOut(0).u8(1).u8(WANT).u16(want.size());
        for (String p : want) b.raw(unhex(p));
        return drop(b);
    }

    public static State decodeState(byte[] payload) throws IOException {
        Wire.BufIn in = new Wire.BufIn(payload);
        if (in.u8() != 1) throw new IOException("tag state version");
        State s = new State();
        s.what = in.u8();
        if (s.what == SUM || s.what == SUMS) {
            s.sums = new long[s.what == SUM ? 1 : BUCKETS];
            for (int i = 0; i < s.sums.length; i++) s.sums[i] = in.i64();
        } else if (s.what == KNOWN) {
            s.bucket = in.u8();
            int n = in.u16();
            if (n > MAX_KNOWN) throw new IOException("too many tags");
            for (int i = 0; i < n; i++) {
                Known k = new Known(hex(in.fixed(16)), in.i64(), in.i64());
                if (bucket(k.pos) != s.bucket) throw new IOException("tag bucket");
                s.known.add(k);
            }
        } else if (s.what == WANT) {
            int n = in.u16();
            if (n > MAX_KNOWN) throw new IOException("too many tags");
            for (int i = 0; i < n; i++) s.want.add(hex(in.fixed(16)));
        } else {
            throw new IOException("tag state kind");
        }
        in.requireEnd();
        return s;
    }

    /** Nejvýš DATA_ROWS řádků – malé rámce projdou i přes Bluetooth mezi zprávami. */
    public static byte[] encodeRows(List<Row> rows) {
        Wire.BufOut b = new Wire.BufOut(0).u8(1).u16(rows.size());
        for (Row r : rows) {
            b.u8(r.kind).str(r.id, idMax(r.kind)).str(r.tag, 255).str(r.to, 255).i64(r.updated).u8(r.deleted ? 1 : 0);
        }
        return drop(b);
    }

    public static List<Row> decodeRows(byte[] payload) throws IOException {
        Wire.BufIn in = new Wire.BufIn(payload);
        if (in.u8() != 1) throw new IOException("tag data version");
        int n = in.u16();
        if (n > MAX_KNOWN) throw new IOException("too many tags");
        List<Row> out = new ArrayList<>();
        for (int i = 0; i < n; i++) {
            char kind = (char) in.u8();
            out.add(new Row(kind, in.str(idMax(kind)), in.str(255), in.str(255), in.i64(), in.u8() != 0));
        }
        in.requireEnd();
        return out;
    }

    private static byte[] drop(Wire.BufOut b) {
        byte[] raw = b.finish();
        return Arrays.copyOfRange(raw, 1, raw.length);
    }

    private static byte[] sha(String s) {
        try {
            return MessageDigest.getInstance("SHA-256").digest(s.getBytes(StandardCharsets.UTF_8));
        } catch (java.security.NoSuchAlgorithmException e) {
            throw new IllegalStateException(e);
        }
    }

    private static long first8(byte[] b) {
        long v = 0;
        for (int i = 0; i < 8; i++) v = v << 8 | b[i] & 0xff;
        return v;
    }

    private static String hex(byte[] b) {
        StringBuilder s = new StringBuilder();
        for (byte x : b) s.append(Character.forDigit(x >> 4 & 15, 16)).append(Character.forDigit(x & 15, 16));
        return s.toString();
    }

    private static byte[] unhex(String s) {
        byte[] b = new byte[s.length() / 2];
        for (int i = 0; i < b.length; i++) b[i] = (byte) Integer.parseInt(s.substring(2 * i, 2 * i + 2), 16);
        return b;
    }
}
