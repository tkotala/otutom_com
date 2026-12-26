package com.otutom.notes.core;

import java.util.ArrayList;
import java.util.Arrays;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Set;

/**
 * Pořadí a skrytí položek menu a úvodní obrazovka (0.9.30, uživatel 19. 12.).
 * Totéž v C# (MenuLayout.cs), společné případy windows/vectors/menu-layout.json.
 *
 * Klíče: zarizeni, skupiny, poznamky, ukoly, doplnky (přehled, od 0.9.40), doplnek:&lt;id&gt;, cara (zelený oddělovač),
 * pismo (Velikost písma), nastaveni. Pořadí se ukládá jako klíče oddělené čárkou;
 * chybějící klíč (nový doplněk, nová sekce) se vloží za svého předchůdce ve výchozím pořadí.
 */
public final class MenuLayout {
    public static final String DEVICES = "zarizeni";
    public static final String GROUPS = "skupiny";
    public static final String NOTES = "poznamky";
    public static final String TASKS = "ukoly";
    public static final String PLUGINS = "doplnky";
    public static final String LINE = "cara";
    public static final String FONT = "pismo";
    public static final String SETTINGS = "nastaveni";
    public static final String PLUGIN = "doplnek:";
    public static final String LAST = "posledni";

    private static final List<String> TOP = Arrays.asList(DEVICES, GROUPS, NOTES, TASKS, PLUGINS);
    private static final List<String> BOTTOM = Arrays.asList(LINE, FONT, SETTINGS);

    public static final class Entry {
        public final String key;
        public final boolean hidden;

        Entry(String key, boolean hidden) {
            this.key = key;
            this.hidden = hidden;
        }

        public boolean isPlugin() { return key.startsWith(PLUGIN); }

        public String pluginId() { return isPlugin() ? key.substring(PLUGIN.length()) : null; }

        /** Obrazovka, kterou lze otevřít (ne čára ani Velikost písma). */
        public boolean isScreen() { return MenuLayout.isScreen(key); }
    }

    private MenuLayout() {}

    /** Doplněk, který položka otevře (overview = id přehledu Doplňky), null = sekce hlavní obrazovky. */
    public static String pluginOf(String key, String overview) {
        return PLUGINS.equals(key) ? overview : key.startsWith(PLUGIN) ? key.substring(PLUGIN.length()) : null;
    }

    /** Klíč položky menu pro otevřený doplněk. */
    public static String keyOfPlugin(String id, String overview) { return id.equals(overview) ? PLUGINS : PLUGIN + id; }

    public static boolean isScreen(String key) {
        return !LINE.equals(key) && !FONT.equals(key);
    }

    /** Lze skrýt? Nastavení a čára zůstávají vždy (jinak by nešlo menu vrátit). */
    public static boolean canHide(String key) {
        return !SETTINGS.equals(key) && !LINE.equals(key);
    }

    /** Výchozí pořadí s doplňky (id v pořadí instalace). */
    public static List<String> defaults(List<String> plugins) {
        List<String> d = new ArrayList<>(TOP);
        for (String p : plugins) d.add(PLUGIN + p);
        d.addAll(BOTTOM);
        return d;
    }

    /** Položky menu v uloženém pořadí; neznámé klíče vypadnou, chybějící se doplní. */
    public static List<Entry> resolve(String order, String hidden, List<String> plugins) {
        List<String> def = defaults(plugins);
        Set<String> known = new LinkedHashSet<>(def);
        List<String> out = new ArrayList<>();
        for (String k : split(order)) if (known.contains(k) && !out.contains(k)) out.add(k);
        for (int i = 0; i < def.size(); i++) {
            String k = def.get(i);
            if (out.contains(k)) continue;
            int at = 0;
            for (int j = i - 1; j >= 0; j--) {
                int p = out.indexOf(def.get(j));
                if (p >= 0) { at = p + 1; break; }
            }
            out.add(at, k);
        }
        Set<String> h = new LinkedHashSet<>(split(hidden));
        List<Entry> r = new ArrayList<>();
        for (String k : out) r.add(new Entry(k, canHide(k) && h.contains(k)));
        return r;
    }

    public static String order(List<Entry> entries) {
        StringBuilder b = new StringBuilder();
        for (Entry e : entries) {
            if (b.length() > 0) b.append(',');
            b.append(e.key);
        }
        return b.toString();
    }

    /** Posune položku o delta míst; vrátí nové pořadí. */
    public static String move(List<Entry> entries, String key, int delta) {
        List<Entry> l = new ArrayList<>(entries);
        int i = indexOf(l, key);
        int j = i + delta;
        if (i >= 0 && j >= 0 && j < l.size()) l.add(j, l.remove(i));
        return order(l);
    }

    /** Skryje nebo ukáže položku; ostatní uložené skryté klíče (i vypnutých doplňků) zůstanou. */
    public static String setHidden(String hidden, String key, boolean hide) {
        List<String> h = new ArrayList<>(split(hidden));
        h.remove(key);
        if (hide && canHide(key)) h.add(key);
        return String.join(",", h);
    }

    /**
     * Úvodní obrazovka: uložený klíč, nebo „posledni“ = naposledy otevřená.
     * Skrytá či nedostupná volba → první viditelná obrazovka menu.
     */
    public static String start(List<Entry> entries, String start, String last) {
        String want = LAST.equals(start) ? last : start;
        int i = indexOf(entries, want);
        if (i >= 0 && !entries.get(i).hidden && entries.get(i).isScreen()) return want;
        for (Entry e : entries) if (!e.hidden && e.isScreen()) return e.key;
        return SETTINGS;
    }

    /** Viditelné položky nad čarou a pod ní (čára sama vynechána). */
    public static List<Entry> visible(List<Entry> entries, boolean below) {
        List<Entry> r = new ArrayList<>();
        boolean under = false;
        for (Entry e : entries) {
            if (LINE.equals(e.key)) { under = true; continue; }
            if (under == below && !e.hidden) r.add(e);
        }
        return r;
    }

    private static int indexOf(List<Entry> l, String key) {
        if (key == null) return -1;
        for (int i = 0; i < l.size(); i++) if (l.get(i).key.equals(key)) return i;
        return -1;
    }

    private static List<String> split(String s) {
        List<String> r = new ArrayList<>();
        if (s == null) return r;
        for (String p : s.split(",")) {
            String t = p.trim();
            if (!t.isEmpty()) r.add(t);
        }
        return r;
    }
}
