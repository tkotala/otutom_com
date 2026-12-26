package com.otutom.notes.core;

import java.util.ArrayList;
import java.util.List;
import java.util.TreeSet;

/**
 * Který prostor má doplněk mezi mými zařízeními používat (0.9.43). Stejně PluginSpaces.cs,
 * společné případy vectors/plugin-spaces.json, popis spec/05-doplnky.md.
 */
public final class PluginSpaces {
    /** Jiný člen prostoru: už přijal, je to moje zařízení (označené oboustranně), umí slučování. */
    public static final class Peer {
        final boolean joined, mine, ready;

        public Peer(boolean joined, boolean mine, boolean ready) {
            this.joined = joined;
            this.mine = mine;
            this.ready = ready;
        }
    }

    /** Sdílený prostor s daty doplňku a jeho členy kromě tohoto zařízení (bez odebraných). */
    public static final class Space {
        final String id;
        final List<Peer> peers;

        public Space(String id, List<Peer> peers) {
            this.id = id;
            this.peers = peers;
        }

        boolean own() {
            for (Peer p : peers) if (!p.mine || p.joined && !p.ready) return false;
            return true;
        }

        boolean shared() {
            for (Peer p : peers) if (p.joined) return true;
            return false;
        }
    }

    private PluginSpaces() {}

    private static TreeSet<String> own(List<Space> spaces) {
        TreeSet<String> out = new TreeSet<>();
        for (Space s : spaces) if (s.own() && s.shared()) out.add(s.id);
        return out;
    }

    /**
     * Společný prostor = nejmenší ID ze sdílených jen mezi mými zařízeními; vyjde všude stejně. null = nic neměnit:
     * není s čím slučovat, nebo doplněk ukazuje prostor, kde je i cizí nebo neaktualizované zařízení.
     */
    public static String target(String current, List<Space> spaces) {
        for (Space s : spaces) if (s.id.equals(current) && !s.own()) return null;
        TreeSet<String> own = own(spaces);
        return own.isEmpty() ? null : own.first();
    }

    /** Prostory, jejichž data patří do společného. */
    public static List<String> sources(String current, List<Space> spaces, String target) {
        TreeSet<String> ids = own(spaces);
        if (current != null) ids.add(current);
        ids.remove(target);
        return new ArrayList<>(ids);
    }
}
