package com.otutom.notes.core;

import java.text.Normalizer;
import java.util.ArrayList;
import java.util.Collection;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;

/**
 * Seznam štítků v okně štítků (0.9.32): hledání bez diakritiky a velikosti, řazení, filtr.
 * Chování podle doplňku Čtení Bible. Totéž v C# (TagList.cs), společné případy windows/vectors/tag-list.json.
 */
public final class TagList {
    /** Ve filtru „Bez štítku“; s ostatními štítky se nekombinuje. */
    public static final String NONE = "\u0000bez";
    public static final int MAX_LENGTH = 64;

    public static final class Entry {
        public final String name;
        public final int count;

        public Entry(String name, int count) {
            this.name = name;
            this.count = count;
        }
    }

    private TagList() {}

    /** Tvar pro hledání: malá písmena, bez diakritiky, mezer a teček. */
    public static String norm(String s) {
        if (s == null) return "";
        String d = Normalizer.normalize(s.toLowerCase(Locale.ROOT), Normalizer.Form.NFD);
        StringBuilder b = new StringBuilder();
        for (int i = 0; i < d.length(); i++) {
            char c = d.charAt(i);
            if (c >= '\u0300' && c <= '\u036f' || space(c) || c == '.') continue;
            b.append(c);
        }
        return b.toString();
    }

    private static boolean space(char c) { return c <= ' ' || c == '\u00a0'; }

    /** Název nového štítku: bez # na začátku, jednoduché mezery, velké první písmeno; null = nic použitelného. */
    public static String clean(String s) {
        String t = squeeze(s);
        if (t.startsWith("#")) t = squeeze(t.substring(1));
        if (t.length() > MAX_LENGTH) {
            int end = Character.isHighSurrogate(t.charAt(MAX_LENGTH - 1)) ? MAX_LENGTH - 1 : MAX_LENGTH;
            t = squeeze(t.substring(0, end));
        }
        if (norm(t).isEmpty()) return null;
        return Character.toUpperCase(t.charAt(0)) + t.substring(1);
    }

    private static String squeeze(String s) {
        StringBuilder b = new StringBuilder();
        boolean gap = false;
        for (int i = 0; s != null && i < s.length(); i++) {
            char c = s.charAt(i);
            if (space(c)) {
                gap = b.length() > 0;
                continue;
            }
            if (gap) b.append(' ');
            gap = false;
            b.append(c);
        }
        return b.toString();
    }

    /** Hledaný text v tvaru pro porovnání (úvodní # se nepočítá). */
    public static String query(String s) {
        String t = squeeze(s);
        return norm(t.startsWith("#") ? t.substring(1) : t);
    }

    /** Sloučí varianty lišící se jen velikostí písmen (název té nejčastější) a seřadí podle abecedy. */
    public static List<Entry> merge(Collection<Entry> raw) {
        Map<String, Entry> best = new LinkedHashMap<>();
        Map<String, Integer> sum = new LinkedHashMap<>();
        for (Entry e : raw) {
            String k = e.name.toLowerCase(Locale.ROOT);
            Entry b = best.get(k);
            if (b == null || e.count > b.count || e.count == b.count && e.name.compareTo(b.name) < 0) best.put(k, e);
            Integer s = sum.get(k);
            sum.put(k, (s == null ? 0 : s) + e.count);
        }
        List<Entry> out = new ArrayList<>();
        for (Map.Entry<String, Entry> e : best.entrySet()) out.add(new Entry(e.getValue().name, sum.get(e.getKey())));
        out.sort((x, y) -> {
            int c = norm(x.name).compareTo(norm(y.name));
            return c != 0 ? c : x.name.compareTo(y.name);
        });
        return out;
    }

    /** Názvy podle abecedy stejně jako v okně štítků. */
    public static void sort(List<String> names) {
        names.sort((x, y) -> {
            int c = norm(x).compareTo(norm(y));
            return c != 0 ? c : x.compareTo(y);
        });
    }

    /** Stejný štítek i s jinou velikostí písmen, mezerami nebo bez diakritiky; přesný název má přednost. */
    public static Entry find(List<Entry> all, String name, String except) {
        Entry loose = null;
        String n = norm(name);
        for (Entry e : all) {
            if (except != null && e.name.equalsIgnoreCase(except)) continue;
            if (e.name.equalsIgnoreCase(name)) return e;
            if (loose == null && norm(e.name).equals(n)) loose = e;
        }
        return loose;
    }

    /**
     * Řádky okna: bez hledání vybrané při otevření (top) a pak ostatní; při hledání přesná shoda, začátek, uvnitř.
     * only = po založení jen tento štítek (null = podle hledání).
     */
    public static List<Entry> show(List<Entry> all, String search, Collection<String> top, String only) {
        String q = query(search), o = only == null ? null : norm(only);
        List<List<Entry>> parts = new ArrayList<>();
        for (int i = 0; i < 3; i++) parts.add(new ArrayList<>());
        for (Entry e : all) {
            String n = norm(e.name);
            if (o != null ? !n.equals(o) : !n.contains(q)) continue;
            parts.get(q.isEmpty() ? (has(top, e.name) ? 0 : 1) : n.equals(q) ? 0 : n.startsWith(q) ? 1 : 2).add(e);
        }
        List<Entry> out = new ArrayList<>();
        for (List<Entry> p : parts) out.addAll(p);
        return out;
    }

    public static boolean has(Collection<String> tags, String name) {
        if (tags != null) for (String t : tags) if (t.equalsIgnoreCase(name)) return true;
        return false;
    }

    /** Filtr: všechny vybrané štítky, nebo „Bez štítku“. */
    public static boolean matches(Collection<String> tags, List<String> filter) {
        if (filter == null || filter.isEmpty()) return true;
        if (filter.contains(NONE)) return tags == null || tags.isEmpty();
        for (String f : filter) if (!has(tags, f)) return false;
        return true;
    }

    /** Zapne nebo vypne štítek ve výběru; „Bez štítku“ a ostatní se navzájem ruší. */
    public static void toggle(List<String> chosen, String name, boolean on) {
        chosen.removeIf(x -> x.equalsIgnoreCase(name) || on && (NONE.equals(name) || NONE.equals(x)));
        if (on) chosen.add(name);
    }

    /** Náhled v okně štítků: ukotvený nadpis (první řádek s 📖, jinak prázdný) a text pod ním. */
    public static String[] preview(String text) {
        String t = text.trim();
        int i = t.indexOf('\n');
        return t.startsWith("📖") && i > 0 ? new String[]{t.substring(0, i).trim(), t.substring(i).trim()} : new String[]{"", t};
    }

    /** „1 zpráva“, „3 zprávy“, „5 zpráv“. */
    public static String count(int n, String one, String few, String many) {
        return n + " " + (n == 1 ? one : n >= 2 && n <= 4 ? few : many);
    }
}
