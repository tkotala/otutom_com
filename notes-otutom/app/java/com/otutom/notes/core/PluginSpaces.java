package com.otutom.notes.core;

import java.util.ArrayList;
import java.util.Collections;
import java.util.List;
import java.util.TreeMap;
import java.util.TreeSet;

/**
 * Které sdílené prostory doplňku patří do jednoho: mezi mými zařízeními všechny (0.9.43), s ostatními ty, které mají přesně
 * stejné členy (0.9.45) – sloučením se tak nikdo nedozví nic, co s ním už sdílené není. Stejně PluginSpaces.cs,
 * společné případy vectors/plugin-spaces.json, popis spec/05-doplnky.md.
 */
public final class PluginSpaces {
    /** Jiný člen prostoru: už přijal, je to moje zařízení (označené oboustranně), slučuje moje prostory (0.9.43), slučuje i ostatní (0.9.45). */
    public static final class Peer {
        final String id;
        final boolean joined, mine, ready, any;

        public Peer(String id, boolean joined, boolean mine, boolean ready, boolean any) {
            this.id = id;
            this.joined = joined;
            this.mine = mine;
            this.ready = ready;
            this.any = any;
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

        /** Všichni, kdo přijali, slučují i prostory s ostatními. */
        boolean any() {
            for (Peer p : peers) if (p.joined && !p.any) return false;
            return true;
        }

        String members() {
            TreeSet<String> ids = new TreeSet<>();
            for (Peer p : peers) ids.add(p.id);
            return String.join(",", ids);
        }
    }

    /** Data ze sources patří do target. */
    public static final class Merge {
        public final String target;
        public final List<String> sources;

        Merge(String target, List<String> sources) {
            this.target = target;
            this.sources = sources;
        }
    }

    private PluginSpaces() {}

    /**
     * Cíl = nejmenší ID ze sdílených prostorů skupiny; vyjde na všech zařízeních stejně. current = prostor, který doplněk ukazuje
     * (null = není nainstalovaný). Dosavadní místní data přejdou samy jen mezi moje zařízení, s ostatními až po souhlasu uživatele.
     */
    public static List<Merge> plan(String current, List<Space> spaces) {
        TreeSet<String> own = new TreeSet<>(), ownShared = new TreeSet<>();
        TreeMap<String, TreeSet<String>> same = new TreeMap<>(), sameShared = new TreeMap<>();
        if (current != null) own.add(current);
        for (Space s : spaces) {
            if (s.own()) {
                if (s.shared()) {
                    own.add(s.id);
                    ownShared.add(s.id);
                }
                continue;
            }
            if (s.id.equals(current)) own.remove(current);
            if (!s.any()) continue;
            same.computeIfAbsent(s.members(), k -> new TreeSet<>()).add(s.id);
            if (s.shared()) sameShared.computeIfAbsent(s.members(), k -> new TreeSet<>()).add(s.id);
        }
        List<Merge> out = new ArrayList<>();
        add(out, own, ownShared);
        for (String members : sameShared.keySet()) add(out, same.get(members), sameShared.get(members));
        Collections.sort(out, (a, b) -> a.target.compareTo(b.target));
        return out;
    }

    private static void add(List<Merge> out, TreeSet<String> all, TreeSet<String> shared) {
        if (shared.isEmpty()) return;
        List<String> sources = new ArrayList<>(all);
        sources.remove(shared.first());
        if (!sources.isEmpty()) out.add(new Merge(shared.first(), sources));
    }
}
