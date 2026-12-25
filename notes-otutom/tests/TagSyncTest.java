package com.otutom.notes.core;

import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Paths;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collections;
import java.util.List;
import java.util.Map;
import java.util.Objects;
import java.util.TreeMap;

/** Společné štítky: slučování ve všech pořadích, rámce a okno štítků; stejné případy jako v C# (TagSyncTests.cs). */
public final class TagSyncTest {
    private static int count;

    static final class Mem implements TagSync.Store {
        final Map<String, TagSync.Row> rows = new TreeMap<>();
        public TagSync.Row get(String pos) { return rows.get(pos); }
        public void put(TagSync.Row r) { rows.put(r.pos(), r); }
        public List<TagSync.Row> assigned(String key) {
            List<TagSync.Row> out = new ArrayList<>();
            for (TagSync.Row r : rows.values()) if (r.kind != TagSync.NAME && !r.deleted && r.key.equals(key)) out.add(r);
            return out;
        }
        List<String> valid() {
            List<String> out = new ArrayList<>();
            for (TagSync.Row r : rows.values()) if (!r.deleted) {
                TagSync.Row n = get(TagSync.pos(TagSync.NAME, "", r.key));
                out.add((r.kind == TagSync.NAME ? "t" : r.id) + ":" + (n != null && !n.deleted ? n.tag : r.tag));
            }
            Collections.sort(out);
            return out;
        }
        String state() {
            StringBuilder b = new StringBuilder();
            for (TagSync.Row r : rows.values()) b.append(r.pos()).append(r.hash()).append(';');
            return b.toString();
        }
    }

    public static void main(String[] a) throws Exception {
        Map<?, ?> v = read(a[0]);
        for (Object o : (List<?>) v.get("key")) eq(TagSync.key((String) at(o, 0)), at(o, 1), o);
        // Pevné otisky: musí vyjít stejně v C#.
        TagSync.Row fixed = new TagSync.Row('m', "0a1b", "Čtení", "", 1766600000000L, false);
        eq(fixed.pos() + " " + fixed.hash(), new String(Files.readAllBytes(Paths.get(a[2])), StandardCharsets.UTF_8).trim(), "otisk");
        for (Object o : (List<?>) v.get("slouceni")) {
            Map<?, ?> c = (Map<?, ?>) o;
            List<TagSync.Row> rows = new ArrayList<>();
            for (Object r : (List<?>) c.get("radky")) rows.add(new TagSync.Row(((String) at(r, 0)).charAt(0), (String) at(r, 1),
                    (String) at(r, 2), (String) at(r, 3), ((Number) at(r, 4)).longValue(), ((Number) at(r, 5)).intValue() != 0));
            eq(TagSync.decodeRows(TagSync.encodeRows(rows)).get(0).hash(), rows.get(0).hash(), "rámec");
            List<List<TagSync.Row>> orders = new ArrayList<>();
            if (Boolean.FALSE.equals(c.get("poradi"))) orders.add(rows);
            else permute(rows, 0, orders);
            String state = null;
            for (List<TagSync.Row> order : orders) {
                Mem m = new Mem();
                for (TagSync.Row r : order) TagSync.apply(m, r, new ArrayList<>());
                eq(m.valid(), c.get("platne"), c.get("co"));
                if (state == null) state = m.state();
                eq(m.state(), state, c.get("co") + " – stejný stav");
            }
        }
        for (Object o : (List<?>) v.get("prevzeti")) {
            Map<?, ?> c = (Map<?, ?>) o;
            Mem m = new Mem();
            for (Object r : (List<?>) c.get("pred")) TagSync.apply(m, new TagSync.Row(((String) at(r, 0)).charAt(0), (String) at(r, 1),
                    (String) at(r, 2), (String) at(r, 3), ((Number) at(r, 4)).longValue(), ((Number) at(r, 5)).intValue() != 0), new ArrayList<>());
            for (Object t : (List<?>) c.get("stitky")) TagSync.adopt(m, TagSync.PLUGIN, "k", (String) t, 50, new ArrayList<>());
            eq(m.valid(), c.get("platne"), c.get("co"));
            List<Long> times = new ArrayList<>(), want = new ArrayList<>();
            for (TagSync.Row r : m.rows.values()) times.add(r.updated);
            for (Object x : (List<?>) c.get("casy")) want.add(((Number) x).longValue());
            Collections.sort(times);
            eq(times, want, c.get("co") + " – časy");
        }
        String path = String.join("", Collections.nCopies(32, "a")) + "/" + String.join("", Collections.nCopies(64, "b")) + "/"
                + String.join("", Collections.nCopies(32, "c")) + "/" + String.join("", Collections.nCopies(100, "d"));
        TagSync.Row plugin = new TagSync.Row(TagSync.PLUGIN, path, "Víra", "", 5, false);
        eq(TagSync.valid(plugin, 5), true, "nejdelší záznam doplňku");
        eq(TagSync.decodeRows(TagSync.encodeRows(Collections.singletonList(plugin))).get(0).hash(), plugin.hash(), "rámec doplňku");
        eq(TagSync.valid(new TagSync.Row(TagSync.MESSAGE, path, "Víra", "", 5, false), 5), false, "dlouhé id zprávy");
        long[] sums = new long[256];
        sums[7] = -5;
        eq(TagSync.decodeState(TagSync.encodeSums(sums)).sums[7], -5L, "SUMS");
        String pos = fixed.pos();
        TagSync.State k = TagSync.decodeState(TagSync.encodeKnown(TagSync.bucket(pos), Collections.singletonList(new TagSync.Known(pos, 3, -9))));
        eq(k.known.get(0).pos + k.known.get(0).updated + k.known.get(0).hash, pos + "3-9", "KNOWN");
        eq(TagSync.decodeState(TagSync.encodeWant(Arrays.asList(pos))).want, Arrays.asList(pos), "WANT");
        edit(read(a[1]));
        System.out.println("Společné štítky: " + count + " případů OK");
    }

    private static void edit(Map<?, ?> v) {
        for (Object o : (List<?>) v.get("pripady")) {
            Map<?, ?> c = (Map<?, ?>) o;
            List<List<String>> items = new ArrayList<>();
            for (Object x : (List<?>) c.get("polozky")) items.add(strings(x));
            TagEdit e = new TagEdit(entries(v.get("seznam")), items, Boolean.TRUE.equals(c.get("filtr")), ((Number) v.get("max")).intValue());
            boolean fits = true;
            for (Object x : (List<?>) c.get("akce")) {
                String op = (String) at(x, 0), name = (String) at(x, 1);
                if (op.equals("n")) e.create(name);
                else if (op.equals("=")) e.replace(name, (String) at(x, 2));
                else fits &= e.set(name, op.equals("+"));
            }
            eq(fits, !Boolean.FALSE.equals(c.get("vejde")), c.get("co"));
            eq(e.changed(), c.get("zmena"), c.get("co"));
            for (int i = 0; i < items.size(); i++) eq(e.item(i), strings(((List<?>) c.get("vysledek")).get(i)), c.get("co"));
            List<String> all = new ArrayList<>(), want = new ArrayList<>(), log = new ArrayList<>();
            for (TagList.Entry x : e.all()) all.add(x.name + x.count);
            for (TagList.Entry x : entries(c.get("seznam"))) want.add(x.name + x.count);
            eq(all, want, c.get("co"));
            e.save(new TagEdit.Target() {
                public void create(String n) { log.add("n" + n); }
                public void set(String n, boolean on) { log.add((on ? "+" : "-") + n); }
                public void replace(String n, String to) { log.add("=" + n + ">" + (to == null ? "" : to)); }
            });
            eq(log, strings(c.get("zapis")), c.get("co"));
        }
    }

    private static void permute(List<TagSync.Row> l, int i, List<List<TagSync.Row>> out) {
        if (i == l.size()) out.add(new ArrayList<>(l));
        for (int j = i; j < l.size(); j++) {
            Collections.swap(l, i, j);
            permute(l, i + 1, out);
            Collections.swap(l, i, j);
        }
    }

    private static Map<?, ?> read(String p) throws Exception {
        return (Map<?, ?>) Json.parse(new String(Files.readAllBytes(Paths.get(p)), StandardCharsets.UTF_8));
    }

    private static Object at(Object o, int i) { return ((List<?>) o).get(i); }

    private static List<TagList.Entry> entries(Object o) {
        List<TagList.Entry> r = new ArrayList<>();
        for (Object x : (List<?>) o) r.add(new TagList.Entry((String) at(x, 0), ((Number) at(x, 1)).intValue()));
        return r;
    }

    private static List<String> strings(Object o) {
        List<String> r = new ArrayList<>();
        for (Object x : (List<?>) o) r.add((String) x);
        return r;
    }

    private static void eq(Object got, Object want, Object what) {
        if (!Objects.equals(got, want)) throw new AssertionError(what + " → " + got + ", má být " + want);
        count++;
    }
}
