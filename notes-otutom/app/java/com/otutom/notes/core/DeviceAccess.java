package com.otutom.notes.core;

import java.util.ArrayList;
import java.util.Collection;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;

/**
 * Rozpracované přístupy jednoho zařízení (0.9.54), dokud je uživatel neuloží: zařízení má vše ze svých sad, kromě toho, co se mu
 * vypnulo, a k tomu to, co dostalo přímo. Stejně DeviceAccess.cs, společné případy windows/vectors/device-access.json.
 */
public final class DeviceAccess {
    /** Sada. gives = opravdu platí (Moje zařízení až po označení na obou stranách), was/on = je v ní před změnou a teď. */
    public static final class SetRef {
        public final String id, name;
        public final Collection<String> shares;
        public final boolean was, gives;
        public boolean on;

        public SetRef(String id, String name, Collection<String> shares, boolean was, boolean gives) {
            this.id = id;
            this.name = name;
            this.shares = shares;
            this.was = on = was;
            this.gives = gives;
        }

        public boolean changed() { return on != was; }
    }

    /** Skupina, sešit, doplněk nebo projekt. start/want = zařízení ho má (mít) před změnou a teď. */
    public static final class Item {
        public final String id;
        public final boolean member, direct, off;
        public boolean start, want;

        Item(String id, boolean member, boolean direct, boolean off) {
            this.id = id;
            this.member = member;
            this.direct = direct;
            this.off = off;
        }

        public boolean changed() { return want != start; }
    }

    public final List<SetRef> sets;
    public final Map<String, Item> items = new LinkedHashMap<>();

    public DeviceAccess(List<SetRef> sets) { this.sets = sets; }

    /** direct = přímý přístup zapsaný vedle sady, off = ze sady vypnutý jen u tohoto zařízení. */
    public Item add(String id, boolean member, boolean direct, boolean off) {
        boolean set = false;
        for (SetRef s : sets) set |= s.was && s.gives && s.shares.contains(id);
        Item i = new Item(id, member, member && (direct || !set), off);
        i.start = i.want = member || set && !off;
        items.put(id, i);
        return i;
    }

    /** Sady, ze kterých položku právě dostává. */
    public List<SetRef> from(Item i) {
        List<SetRef> out = new ArrayList<>();
        for (SetRef s : sets) if (s.on && s.gives && s.shares.contains(i.id)) out.add(s);
        return out;
    }

    /** Zařadit do sady nebo vyřadit: s novou sadou dostane vše, bez ní mu zůstane, co má přímo nebo z jiné sady. */
    public void toggle(SetRef s) {
        s.on = !s.on;
        if (!s.gives) return;
        for (Item i : items.values()) {
            if (!s.shares.contains(i.id)) continue;
            if (from(i).isEmpty()) i.want = i.direct;
            else if (s.on) i.want = !s.was || i.start;
        }
    }

    public boolean dirty() {
        for (SetRef s : sets) if (s.changed()) return true;
        for (Item i : items.values()) if (i.changed()) return true;
        return false;
    }

    /** Co po uložení zapnout. Co přinese nová sada, přijde samo. */
    public List<String> turnOn() {
        List<String> out = new ArrayList<>();
        for (Item i : items.values()) if (i.want && !i.member && !i.start && !fromNew(i)) out.add(i.id);
        return out;
    }

    /** Co po uložení vypnout, i když to zařízení teprve má dostat ze sady. */
    public List<String> turnOff() {
        List<String> out = new ArrayList<>();
        for (Item i : items.values()) if (!i.want && (i.member || !from(i).isEmpty() && (i.start || fromNew(i)))) out.add(i.id);
        return out;
    }

    private boolean fromNew(Item i) {
        for (SetRef s : from(i)) if (!s.was) return true;
        return false;
    }
}
