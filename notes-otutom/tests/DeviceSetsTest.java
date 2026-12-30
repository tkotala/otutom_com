package com.otutom.notes.core;

import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Paths;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;

/** Sady zařízení: společné případy s C# (windows/vectors/device-sets.json) a rámce. Toto zařízení se v nich jmenuje „ja“. */
public final class DeviceSetsTest {
    private static DeviceSets.Row row(Object o) {
        List<?> r = (List<?>) o;
        return new DeviceSets.Row(((String) r.get(0)).charAt(0), (String) r.get(1), (String) r.get(2), (String) r.get(3),
                ((Number) r.get(4)).longValue(), ((Number) r.get(5)).intValue() == 1);
    }

    private static List<DeviceSets.Row> rows(Object o) {
        List<DeviceSets.Row> out = new ArrayList<>();
        for (Object r : (List<?>) o) out.add(row(r));
        return out;
    }

    private static Map<String, Long> mine(Object o) {
        Map<String, Long> out = new HashMap<>();
        for (Map.Entry<?, ?> e : ((Map<?, ?>) o).entrySet()) out.put((String) e.getKey(), ((Number) e.getValue()).longValue());
        return out;
    }

    private static Map<String, Set<String>> members(Object o) {
        Map<String, Set<String>> out = new HashMap<>();
        for (Map.Entry<?, ?> e : ((Map<?, ?>) o).entrySet()) {
            Set<String> s = new HashSet<>();
            for (Object p : (List<?>) e.getValue()) s.add((String) p);
            out.put((String) e.getKey(), s);
        }
        return out;
    }

    private static void check(Object name, Object got, Object want) {
        if (!got.toString().equals(want.toString())) throw new AssertionError(name + ": " + got + " místo " + want);
    }

    private static boolean on(List<?> r, int i) { return ((Number) r.get(i)).intValue() == 1; }

    /** Přístupy jednoho zařízení před uložením (DeviceAccess). */
    private static void access(Map<?, ?> c) {
        List<DeviceAccess.SetRef> sets = new ArrayList<>();
        for (Object o : (List<?>) c.get("sady")) {
            List<?> r = (List<?>) o;
            List<String> shares = new ArrayList<>();
            for (Object s : (List<?>) r.get(1)) shares.add((String) s);
            sets.add(new DeviceAccess.SetRef((String) r.get(0), (String) r.get(0), shares, on(r, 2), on(r, 3)));
        }
        DeviceAccess d = new DeviceAccess(sets);
        for (Object o : (List<?>) c.get("polozky")) {
            List<?> r = (List<?>) o;
            d.add((String) r.get(0), on(r, 1), on(r, 2), on(r, 3));
        }
        for (Object o : (List<?>) c.get("kroky")) {
            String step = (String) o, id = step.substring(2);
            if (step.startsWith("p ")) d.items.get(id).want = !d.items.get(id).want;
            else for (DeviceAccess.SetRef s : sets) if (s.id.equals(id)) d.toggle(s);
        }
        List<String> has = new ArrayList<>();
        for (DeviceAccess.Item i : d.items.values()) if (i.want) has.add(i.id);
        check(c.get("co") + ": zapnout", d.turnOn(), c.get("zapnout"));
        check(c.get("co") + ": vypnout", d.turnOff(), c.get("vypnout"));
        check(c.get("co") + ": má", has, c.get("ma"));
        check(c.get("co") + ": změna", d.dirty() ? 1 : 0, ((Number) c.get("zmena")).intValue());
    }

    public static void main(String[] a) throws Exception {
        Map<?, ?> all = (Map<?, ?>) Json.parse(new String(Files.readAllBytes(Paths.get(a[0])), StandardCharsets.UTF_8));
        int n = 0;
        for (Object o : (List<?>) all.get("pozvat")) {
            Map<?, ?> c = (Map<?, ?>) o;
            List<DeviceSets.Row> rows = rows(c.get("radky"));
            check(c.get("co"), DeviceSets.invites(rows, mine(c.get("moje")), "ja", members(c.get("clenove")), null), c.get("pozvat"));
            // Rámec tam a zpět nic nezmění.
            List<DeviceSets.Row> back = DeviceSets.decode(DeviceSets.encodeRows(rows)).rows;
            if (back.size() != rows.size() || DeviceSets.sum(back) != DeviceSets.sum(rows)) throw new AssertionError("rámec: " + c.get("co"));
            n++;
        }
        for (Object o : (List<?>) all.get("ztrati")) {
            Map<?, ?> c = (Map<?, ?>) o;
            check(c.get("co"), DeviceSets.losses(rows(c.get("pred")), mine(c.get("mojePred")), rows(c.get("po")), mine(c.get("mojePo")), "ja",
                    members(c.get("clenove"))), c.get("ztrati"));
            n++;
        }
        for (Object o : (List<?>) all.get("primo")) {
            Map<?, ?> c = (Map<?, ?>) o;
            check(c.get("co"), DeviceSets.directs(rows(c.get("pred")), mine(c.get("mojePred")), rows(c.get("po")), mine(c.get("mojePo")), "ja",
                    members(c.get("clenove"))), c.get("primo"));
            n++;
        }
        for (Object o : (List<?>) Json.parse(new String(Files.readAllBytes(Paths.get(a[0]).resolveSibling("device-access.json")), StandardCharsets.UTF_8))) {
            access((Map<?, ?>) o);
            n++;
        }
        Map<?, ?> v = (Map<?, ?>) all.get("platne");
        for (Object o : (List<?>) v.get("radky")) {
            List<?> c = (List<?>) o;
            check("platnost " + c, DeviceSets.valid(row(c.get(0)), ((Number) v.get("ted")).longValue()) ? 1 : 0, ((Number) c.get(1)).intValue());
            n++;
        }
        check("součet", DeviceSets.decode(DeviceSets.encodeSum(-7)).sum, -7L);
        // Stejný otisk jako v C# (DeviceSetsTests.cs).
        System.out.println("DeviceSets: " + n + " případů OK, otisk "
                + DeviceSets.sum(rows(((Map<?, ?>) ((List<?>) all.get("ztrati")).get(0)).get("pred"))));
    }
}
