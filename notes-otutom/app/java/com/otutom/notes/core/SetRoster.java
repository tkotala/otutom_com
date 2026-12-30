package com.otutom.notes.core;

import java.io.IOException;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collection;
import java.util.Collections;
import java.util.HashMap;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.TreeSet;

/**
 * Sestava sady zařízení, kterou potvrzují všichni její členové (0.9.55). Podepsané záznamy jen přibývají a členové si je přeposílají;
 * co platí, se z nich vždy spočítá stejně. Sestava nikoho nevynechává mlčky, odebrání je vždy záznam OUT.
 * Stejně SetRoster.cs, společné případy windows/vectors/set-roster.json, popis windows/spec/09-sady-zarizeni.md.
 */
public final class SetRoster {
    /** Návrh sestavy, souhlas a odmítnutí jejího člena, odebrání zařízení, název a obsah sady pro cizí členy. */
    public static final int DOC = 1, YES = 2, NO = 3, OUT = 4, INFO = 5;
    /** Cíl OUT: sada skončila celá. */
    public static final String EVERYONE = "*";
    public static final int MAX_MEMBERS = 100, MAX_ITEMS = 1000, MAX_SHARES = 200;
    private static final int SUM = 0, ITEMS = 1;
    private static final byte[] DOMAIN = Crypto.utf8("notes-set-roster-1\0");

    private SetRoster() {}

    /** Člen sestavy. added = návrh ho nově přidává (proti tomu, co platilo tomu, kdo ho podal). */
    public static final class Device {
        public final String id, name;
        public final byte[] pub;
        public final boolean added;

        public Device(String id, String name, byte[] pub, boolean added) {
            this.id = id;
            this.name = name == null ? "" : name;
            this.pub = pub;
            this.added = added;
        }
    }

    /**
     * Jeden podepsaný záznam. hash = otisk sestavy (u DOC vlastní, u YES a NO té, na kterou odpovídá).
     * rev = pořadí sestavy; u OUT poslední, pro kterou odebrání platí; u INFO čas. base = pořadí sestavy, která platila tomu, kdo návrh podal.
     */
    public static final class Item {
        public int type;
        public String set = "", signer = "", hash = "", name = "", target = "";
        public long rev, at, base;
        public byte[] pub = new byte[0], body = new byte[0], sig = new byte[0];
        public List<Device> members = new ArrayList<>();
        /** Kdo smí sadu měnit; u Moje zařízení prázdné = všichni členové. */
        public List<String> owners = new ArrayList<>();
        public List<String> shares = new ArrayList<>();

        public Item(int type, String set, long rev) {
            this.type = type;
            this.set = set;
            this.rev = rev;
        }

        public boolean has(String id) {
            for (Device m : members) if (m.id.equals(id)) return true;
            return false;
        }

        public boolean owns(String id) { return set.equals(DeviceSets.MINE) ? has(id) : owners.contains(id); }

        /** Na jednom místě je vždy jen jeden záznam. */
        public String pos() {
            if (type == DOC) return "d:" + set + ":" + hash;
            if (type == YES || type == NO) return "a:" + set + ":" + hash + ":" + signer;
            return type == OUT ? "o:" + set + ":" + target + ":" + signer : "i:" + set;
        }
    }

    /** Co ze záznamů jedné sady vychází. */
    public static final class State {
        /** Platná sestava a kdo z ní zbývá po odebráních. */
        public Item valid;
        public TreeSet<String> members = new TreeSet<>();
        /** Návrh, který přidává někoho nového a ještě ho nepotvrdili všichni. */
        public Item pending;
        public TreeSet<String> proposed = new TreeSet<>();
        /** Odpovědi na návrh: ID → souhlasí. */
        public final Map<String, Boolean> answers = new HashMap<>();
        /** Sada skončila a nikdo ji neobnovil. */
        public boolean ended;
        /** Nejvyšší pořadí, které se dosud objevilo. */
        public long top;

        public boolean declined() { return answers.containsValue(false); }
    }

    // ------------------------------------------------------------------ vyhodnocení

    public static int compare(Item a, Item b) { return a.rev != b.rev ? Long.compare(a.rev, b.rev) : a.hash.compareTo(b.hash); }

    private static List<Item> docs(Collection<Item> items) {
        List<Item> out = new ArrayList<>();
        for (Item i : items) if (i.type == DOC) out.add(i);
        out.sort(SetRoster::compare);
        return out;
    }

    /**
     * Členové sestavy bez těch, které někdo odebral nebo odešli. Platí i odebrání, o kterém návrh podaný současně nevěděl
     * (rev aspoň base), pokud návrh to zařízení sám znovu nepřidává.
     */
    public static TreeSet<String> left(Collection<Item> items, Item doc) {
        TreeSet<String> out = new TreeSet<>();
        for (Device m : doc.members) {
            boolean gone = false;
            for (Item o : items) {
                if (o.type != OUT || o.rev < doc.base) continue;
                if (o.target.equals(m.id) ? o.rev >= doc.rev || !m.added : o.target.equals(EVERYONE) && o.rev >= doc.rev) gone = true;
            }
            if (!gone) out.add(m.id);
        }
        return out;
    }

    /** null = neodpověděl. */
    private static Boolean answer(Collection<Item> items, Item doc, String id) {
        Boolean out = null;
        for (Item i : items) {
            if ((i.type == YES || i.type == NO) && i.hash.equals(doc.hash) && i.signer.equals(id)) out = i.type == YES && !Boolean.FALSE.equals(out);
        }
        return out;
    }

    private static boolean all(Collection<Item> items, Item doc, Set<String> ids) {
        for (String id : ids) if (!Boolean.TRUE.equals(answer(items, doc, id))) return false;
        return true;
    }

    private static boolean refused(Collection<Item> items, Item doc, Set<String> ids) {
        for (String id : ids) if (Boolean.FALSE.equals(answer(items, doc, id))) return true;
        return false;
    }

    /** items = záznamy jedné sady. Platí nejvyšší sestava, kterou potvrdili všichni zbývající a která nikoho neztrácí. */
    public static State evaluate(Collection<Item> items) {
        State s = new State();
        for (Item i : items) if (i.type == DOC || i.type == OUT) s.top = Math.max(s.top, i.rev);
        for (Item i : items) if (i.type == OUT && i.target.equals(EVERYONE) && i.rev == s.top) s.ended = true;
        List<Item> docs = docs(items);
        for (Item d : docs) {
            TreeSet<String> left = left(items, d);
            if (left.isEmpty() || !all(items, d, left) || !left.containsAll(s.members)) continue;
            s.valid = d;
            s.members = left;
        }
        if (docs.isEmpty()) return s;
        Item last = docs.get(docs.size() - 1);
        if (s.valid != null && compare(last, s.valid) <= 0) return s;
        TreeSet<String> left = left(items, last);
        if (left.isEmpty() || s.members.containsAll(left) || !left.containsAll(s.members)) return s;
        s.pending = last;
        s.proposed = left;
        for (String m : left) {
            Boolean a = answer(items, last, m);
            if (a != null) s.answers.put(m, a);
        }
        return s;
    }

    /**
     * Smí self na návrh odpovědět ano bez dotazu? Jen když v něm není nikdo, koho by tu uživatel ještě neschválil.
     * known = další schválená zařízení (u Moje zařízení ta, která tu označil sám).
     */
    public static boolean autoYes(Collection<Item> items, State s, String self, Collection<String> known) {
        if (s.pending == null || s.declined() || !s.proposed.contains(self) || s.answers.containsKey(self)) return false;
        Set<String> approved = new HashSet<>(known);
        approved.add(self);
        if (s.members.contains(self)) approved.addAll(s.members);
        // Odkud toto zařízení mezitím odešlo nebo ho odebrali, tam se před návratem ptá znovu.
        for (Item d : docs(items)) {
            if (!Boolean.TRUE.equals(answer(items, d, self))) continue;
            TreeSet<String> left = left(items, d);
            if (left.contains(self)) approved.addAll(left);
        }
        return approved.containsAll(s.proposed);
    }

    /**
     * Kdo má být v Moje zařízení: platná sestava, neodmítnuté návrhy a zařízení označená navzájem (mutual), která nikdo neodmítl.
     * null = není co navrhnout. Tak se spojí i dvě skupiny mých zařízení, které o sobě dosud nevěděly.
     */
    public static TreeSet<String> union(Collection<Item> items, State s, String self, Collection<String> mutual) {
        TreeSet<String> valid = s.members.contains(self) ? s.members : new TreeSet<>(Collections.singleton(self));
        TreeSet<String> want = new TreeSet<>(valid);
        Set<String> refused = new HashSet<>();
        for (Item d : docs(items)) {
            if (s.valid != null && compare(d, s.valid) <= 0) continue;
            TreeSet<String> left = left(items, d);
            if (refused(items, d, left)) refused.addAll(left);
            else if (left.contains(self)) want.addAll(left);
        }
        for (String m : mutual) if (!refused.contains(m)) want.add(m);
        TreeSet<String> now = s.pending != null && !s.declined() && s.proposed.contains(self) ? s.proposed : valid;
        return now.containsAll(want) ? null : want;
    }

    /** Můj návrh, který přebil jiný a který by přidal ještě někoho; jde poslat znovu. null = není. */
    public static TreeSet<String> lost(Collection<Item> items, State s, String self) {
        List<Item> docs = docs(items);
        Collections.reverse(docs);
        for (Item d : docs) {
            if (!d.signer.equals(self) || d == s.valid || d == s.pending) continue;
            TreeSet<String> left = left(items, d);
            if (refused(items, d, left)) return null;
            left.removeAll(s.members);
            left.removeAll(s.proposed);
            return left.isEmpty() ? null : left;
        }
        return null;
    }

    /** Co platná sestava překonala, už není potřeba (souběžný návrh se stejným pořadím ano, viz lost); odpovědi na neznámé sestavy se nedrží. */
    public static List<Item> prune(Collection<Item> items) {
        State s = evaluate(items);
        Set<String> keep = new HashSet<>();
        for (Item i : items) if (i.type == DOC && (s.valid == null || i.rev >= s.valid.rev)) keep.add(i.hash);
        List<Item> out = new ArrayList<>();
        for (Item i : items) if (i.type == INFO || (i.type == OUT ? s.valid == null || i.rev >= s.valid.base : keep.contains(i.hash))) out.add(i);
        return out;
    }

    /** Nahradí nový záznam ten na stejném místě? Odmítnutí má přednost před souhlasem, jinak novější. */
    public static boolean beats(Item fresh, Item old) {
        if (fresh.type == DOC) return false;
        if (fresh.type == YES || fresh.type == NO) return fresh.type == NO && old.type == YES;
        return fresh.rev != old.rev ? fresh.rev > old.rev : fresh.type == INFO && compareBytes(fresh.body, old.body) > 0;
    }

    private static int compareBytes(byte[] a, byte[] b) {
        for (int i = 0; i < Math.min(a.length, b.length); i++) if (a[i] != b[i]) return (a[i] & 0xff) - (b[i] & 0xff);
        return a.length - b.length;
    }

    /** Záznamy sady, které se týkají zařízení: sestavy, kde je členem nebo vlastníkem, a co k nim patří. */
    public static List<Item> forPeer(Collection<Item> items, String peer) {
        Set<String> docs = new HashSet<>();
        for (Item i : items) if (i.type == DOC && (i.has(peer) || i.owns(peer))) docs.add(i.hash);
        List<Item> out = new ArrayList<>();
        if (!docs.isEmpty()) for (Item i : items) if (i.type == OUT || i.type == INFO || docs.contains(i.hash)) out.add(i);
        return out;
    }

    public static long sum(Collection<Item> items) {
        long t = 0;
        for (Item i : items) {
            byte[] h = Crypto.sha256(i.body);
            long v = 0;
            for (int b = 0; b < 8; b++) v = v << 8 | h[b] & 0xff;
            t ^= v;
        }
        return t;
    }

    // ------------------------------------------------------------------ záznamy

    public interface Signer {
        byte[] sign(byte[] data) throws Exception;
    }

    /** Doplní tělo, otisk a podpis. */
    public static Item signed(Item i, Signer signer) throws Exception {
        i.body = encodeBody(i);
        if (i.type == DOC) i.hash = Crypto.hex(Crypto.sha256(i.body));
        i.sig = signer.sign(Wire.concat(DOMAIN, i.body));
        return i;
    }

    static byte[] encodeBody(Item i) {
        Wire.BufOut b = new Wire.BufOut(0).u8(i.type).str(i.set, 32).i64(i.rev).str(i.signer, 64).bytes(i.pub);
        if (i.type == DOC) {
            b.str(i.name, DeviceSets.MAX_NAME).i64(i.at).i64(i.base).u16(i.members.size());
            for (Device d : i.members) b.str(d.id, 64).str(d.name, DeviceSets.MAX_NAME).bytes(d.pub).u8(d.added ? 1 : 0);
            b.u16(i.owners.size());
            for (String o : i.owners) b.str(o, 64);
        } else if (i.type == YES || i.type == NO) b.str(i.hash, 64);
        else if (i.type == OUT) b.str(i.target, 64);
        else {
            b.str(i.name, DeviceSets.MAX_NAME).u16(i.shares.size());
            for (String s : i.shares) b.str(s, 80);
        }
        return drop(b);
    }

    public static Item decodeItem(byte[] body, byte[] sig) throws IOException {
        Wire.BufIn in = new Wire.BufIn(body);
        int type = in.u8();
        if (type < DOC || type > INFO) throw new IOException("roster item type");
        String set = in.str(32);
        Item i = new Item(type, set, in.i64());
        i.signer = in.str(64);
        i.pub = in.bytes(Crypto.PUB_LEN);
        if (type == DOC) {
            i.name = in.str(255);
            i.at = in.i64();
            i.base = in.i64();
            for (int n = count(in.u16(), MAX_MEMBERS); n > 0; n--) i.members.add(new Device(in.str(64), in.str(255), in.bytes(Crypto.PUB_LEN), in.u8() != 0));
            for (int n = count(in.u16(), MAX_MEMBERS); n > 0; n--) i.owners.add(in.str(64));
            i.hash = Crypto.hex(Crypto.sha256(body));
        } else if (type == YES || type == NO) i.hash = in.str(64);
        else if (type == OUT) i.target = in.str(64);
        else {
            i.name = in.str(255);
            for (int n = count(in.u16(), MAX_SHARES); n > 0; n--) i.shares.add(in.str(255));
        }
        in.requireEnd();
        i.body = body;
        i.sig = sig;
        return i;
    }

    private static int count(int n, int max) throws IOException {
        if (n > max) throw new IOException("roster count " + n);
        return n;
    }

    /** Sedí podpis, ID ke klíčům a tvar? (Kdo záznam smí vydat, řeší Engine.) */
    public static boolean verify(Item i) {
        try {
            if (!i.set.equals(DeviceSets.MINE) && !i.set.matches("[0-9a-f]{32}") || i.rev <= 0 || !Crypto.peerId(i.pub).equals(i.signer)) return false;
            if (i.type == DOC) {
                Set<String> ids = new HashSet<>();
                for (Device m : i.members) if (!ids.add(m.id) || !Crypto.peerId(m.pub).equals(m.id)) return false;
                if (ids.isEmpty() || i.base < 0 || i.base >= i.rev || !i.owns(i.signer)) return false;
            }
            return Crypto.verify(Crypto.decodePublic(i.pub), Wire.concat(DOMAIN, i.body), i.sig);
        } catch (Exception e) {
            return false;
        }
    }

    // ------------------------------------------------------------------ rámec SET_ROSTER

    /** Přijatý rámec: buď součet, nebo záznamy. */
    public static final class Frame {
        public long sum;
        public List<Item> items;   // null = součet
    }

    public static byte[] encodeSum(long sum) { return drop(new Wire.BufOut(0).u8(1).u8(SUM).i64(sum)); }

    public static byte[] encodeItems(Collection<Item> items) {
        Wire.BufOut b = new Wire.BufOut(0).u8(1).u8(ITEMS).u16(items.size());
        for (Item i : items) b.bytes(i.body).bytes(i.sig);
        return drop(b);
    }

    public static Frame decode(byte[] payload) throws IOException {
        Wire.BufIn in = new Wire.BufIn(payload);
        if (in.u8() != 1) throw new IOException("roster version");
        Frame f = new Frame();
        int what = in.u8();
        if (what == SUM) f.sum = in.i64();
        else if (what == ITEMS) {
            f.items = new ArrayList<>();
            for (int n = count(in.u16(), MAX_ITEMS); n > 0; n--) f.items.add(decodeItem(in.bytes(64 * 1024), in.bytes(256)));
        } else throw new IOException("roster kind");
        in.requireEnd();
        return f;
    }

    private static byte[] drop(Wire.BufOut b) {
        byte[] raw = b.finish();
        return Arrays.copyOfRange(raw, 1, raw.length);
    }
}
