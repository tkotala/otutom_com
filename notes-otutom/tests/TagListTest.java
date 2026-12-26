package com.otutom.notes.core;

import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Paths;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import java.util.Objects;

/** Okno štítků: společné případy s C# (windows/vectors/tag-list.json). */
public final class TagListTest {
    private static int count;

    public static void main(String[] a) throws Exception {
        Map<?, ?> v = (Map<?, ?>) Json.parse(new String(Files.readAllBytes(Paths.get(a[0])), StandardCharsets.UTF_8));
        for (Object o : (List<?>) v.get("clean")) eq(TagList.clean((String) at(o, 0)), at(o, 1), o);
        for (Object o : (List<?>) v.get("norm")) eq(TagList.norm((String) at(o, 0)), at(o, 1), o);
        for (Object o : (List<?>) v.get("merge")) {
            Map<?, ?> c = (Map<?, ?>) o;
            eq(text(TagList.merge(entries(c.get("vstup")))), text(entries(c.get("vysledek"))), o);
        }
        List<TagList.Entry> all = TagList.merge(entries(v.get("seznam")));
        for (Object o : (List<?>) v.get("show")) {
            Map<?, ?> c = (Map<?, ?>) o;
            List<String> got = new ArrayList<>();
            for (TagList.Entry e : TagList.show(all, (String) c.get("hledat"), strings(c.get("nahore")), (String) c.get("jen"))) got.add(e.name);
            eq(got, strings(c.get("vysledek")), o);
        }
        for (Object o : (List<?>) v.get("find")) {
            TagList.Entry e = TagList.find(all, (String) at(o, 0), (String) at(o, 1));
            eq(e == null ? null : e.name, at(o, 2), o);
        }
        for (Object o : (List<?>) v.get("matches")) eq(TagList.matches(strings(at(o, 0)), strings(at(o, 1))), at(o, 2), o);
        for (Object o : (List<?>) v.get("toggle")) {
            List<String> l = strings(at(o, 0));
            TagList.toggle(l, (String) at(o, 1), (Boolean) at(o, 2));
            eq(l, strings(at(o, 3)), o);
        }
        for (Object o : (List<?>) v.get("count"))
            eq(TagList.count(((Number) at(o, 0)).intValue(), "zpráva", "zprávy", "zpráv"), at(o, 1), o);
        for (Object o : (List<?>) v.get("preview")) {
            String[] p = TagList.preview((String) at(o, 0));
            eq(p[0], at(o, 1), o);
            eq(p[1], at(o, 2), o);
        }
        System.out.println("Okno štítků: " + count + " případů OK");
    }

    private static Object at(Object o, int i) { return ((List<?>) o).get(i); }

    private static List<TagList.Entry> entries(Object o) {
        List<TagList.Entry> r = new ArrayList<>();
        for (Object x : (List<?>) o) r.add(new TagList.Entry((String) at(x, 0), ((Number) at(x, 1)).intValue()));
        return r;
    }

    private static String text(List<TagList.Entry> l) {
        StringBuilder b = new StringBuilder();
        for (TagList.Entry e : l) b.append(e.name).append('=').append(e.count).append(';');
        return b.toString();
    }

    private static List<String> strings(Object o) {
        List<String> r = new ArrayList<>();
        for (Object x : (List<?>) o) r.add((String) x);
        return r;
    }

    private static void eq(Object got, Object want, Object what) {
        if (!Objects.equals(got, want)) throw new AssertionError(what + " → " + got);
        count++;
    }
}
