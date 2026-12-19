package com.otutom.notes.core;

import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Paths;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;

/** Pořadí a skrytí menu, úvodní obrazovka: společné případy s C# (windows/vectors/menu-layout.json). */
public final class MenuLayoutTest {
    private static int count;

    public static void main(String[] a) throws Exception {
        Map<?, ?> v = (Map<?, ?>) Json.parse(new String(Files.readAllBytes(Paths.get(a[0])), StandardCharsets.UTF_8));
        for (Object o : (List<?>) v.get("resolve")) {
            Map<?, ?> c = (Map<?, ?>) o;
            List<MenuLayout.Entry> r = MenuLayout.resolve((String) c.get("poradi"), (String) c.get("skryte"), strings(c.get("doplnky")));
            List<String> keys = new ArrayList<>(), hidden = new ArrayList<>();
            for (MenuLayout.Entry e : r) {
                keys.add(e.key);
                if (e.hidden) hidden.add(e.key);
            }
            check(keys.equals(strings(c.get("vysledek"))) && hidden.equals(strings(c.get("skryto"))), "resolve " + c + " → " + keys + hidden);
        }
        for (Object o : (List<?>) v.get("move")) {
            Map<?, ?> c = (Map<?, ?>) o;
            List<MenuLayout.Entry> r = MenuLayout.resolve((String) c.get("poradi"), "", strings(c.get("doplnky")));
            String got = MenuLayout.move(r, (String) c.get("klic"), ((Number) c.get("o")).intValue());
            check(got.equals(c.get("vysledek")), "move " + c + " → " + got);
        }
        for (Object o : (List<?>) v.get("hide")) {
            Map<?, ?> c = (Map<?, ?>) o;
            String got = MenuLayout.setHidden((String) c.get("skryte"), (String) c.get("klic"), (Boolean) c.get("skryt"));
            check(got.equals(c.get("vysledek")), "hide " + c + " → " + got);
        }
        for (Object o : (List<?>) v.get("start")) {
            Map<?, ?> c = (Map<?, ?>) o;
            List<MenuLayout.Entry> r = MenuLayout.resolve((String) c.get("poradi"), (String) c.get("skryte"), strings(c.get("doplnky")));
            String got = MenuLayout.start(r, (String) c.get("uvod"), (String) c.get("posledni"));
            check(got.equals(c.get("vysledek")), "start " + c + " → " + got);
        }
        System.out.println("Menu a úvodní obrazovka: " + count + " případů OK");
    }

    private static List<String> strings(Object o) {
        List<String> r = new ArrayList<>();
        for (Object x : (List<?>) o) r.add((String) x);
        return r;
    }

    private static void check(boolean ok, String what) {
        if (!ok) throw new AssertionError(what);
        count++;
    }
}
