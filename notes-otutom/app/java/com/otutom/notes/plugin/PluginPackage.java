package com.otutom.notes.plugin;

import com.otutom.notes.core.Lang;
import java.io.ByteArrayInputStream;
import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.nio.ByteBuffer;
import java.nio.charset.CharacterCodingException;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Collections;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.TreeMap;
import java.util.zip.ZipEntry;
import java.util.zip.ZipInputStream;

import com.otutom.notes.core.Crypto;
import com.otutom.notes.core.Json;
import com.otutom.notes.core.Protocol;

/** Balíček doplňku (.notesplugin = zip s doplnek.json). Celý se ověří dřív, než se cokoli uloží. */
public final class PluginPackage {
    public static final String MANIFEST = "doplnek.json";
    /** Podpis autora aplikace. Balíček bez něj je cizí. */
    public static final String SIGNATURE = "podpis";
    /** Tato id smí mít jen doplňky podepsané autorem, cizí je proto nemůže nahradit. */
    public static final String AUTHOR_PREFIX = "otutom.";
    static final String AUTHOR_KEY = "0421a9b382a8b2d7dcaa7254ab34a48b0a243b22dff6acc2a1455b302e7688537d"
            + "3b583218b379d22ef30325f360f94bf05cb74a118c1a98c21395c58c8f358514";
    public static final String EXTENSION = ".notesplugin";
    public static final int MAX_PACKAGE = 5_000_000;
    public static final int MAX_UNPACKED = 10_000_000;
    public static final int MAX_FILES = 200;
    private static final List<String> PERMISSIONS = java.util.Arrays.asList("data", "odkazy", "rss", "upozorneni", "stitky", "json", "jwpub");

    /** Kolekce dat; requires = kolekce, bez kterých ji nelze sdílet. */
    public static final class Collection {
        public final String id;
        public final String name;
        public final List<String> requires;

        Collection(String id, String name, List<String> requires) {
            this.id = id;
            this.name = name;
            this.requires = requires;
        }
    }

    public final String id;
    public final String name;
    public final String version;
    public final String author;
    public final String description;
    public final String minApp;
    public final String entry;
    /** Kód jazyka, null = obyčejný doplněk (LangStore). */
    public final String language;
    /** Název sekce v menu, null = doplněk sekci nemá. */
    public final String section;
    /** Ikona sekce (kniha, ruce, usmev, kalendar, film), "" = obecná. */
    public final String sectionIcon;
    /** Vlastní ikona sekce ze souboru balíčku (sekce.svg, od 0.9.27); null = podle sectionIcon. */
    public final SvgIcon sectionSvg;
    public final List<String> platforms;
    public final List<String> permissions;
    public final List<Collection> collections;
    /** true = podepsal autor aplikace, false = cizí doplněk. */
    public final boolean byAuthor;
    private final Map<String, byte[]> files;
    /** Překlady údajů pro zobrazení (od 0.9.53): kód jazyka → {název, popis, název sekce}, "" = není. */
    private final Map<String, String[]> translations = new LinkedHashMap<>();

    private PluginPackage(Map<?, ?> m, Map<String, byte[]> files, boolean byAuthor) throws IOException {
        this.files = files;
        this.byAuthor = byAuthor;
        id = text(m, "id", Protocol.MAX_PLUGIN_ID, true);
        if (!id.matches("[a-z0-9][a-z0-9.-]{0,63}")) throw bad("id");
        if (id.startsWith(AUTHOR_PREFIX) != byAuthor) {
            throw new IOException(byAuthor ? Lang.t("Id doplňku autora musí začínat {0}", AUTHOR_PREFIX)
                    : Lang.t("Doplněk se vydává za doplněk autora aplikace"));
        }
        name = text(m, "nazev", 60, true);
        version = version(m, "verze");
        author = text(m, "autor", 100, true);
        description = text(m, "popis", 500, false);
        minApp = version(m, "minAplikace");
        platforms = strings(m, "platformy", true);
        permissions = strings(m, "opravneni", false);
        for (String p : permissions) {
            if (!PERMISSIONS.contains(p)) throw new IOException(Lang.t("Doplněk chce neznámé oprávnění: {0}", p));
        }
        entry = text(m, "vstup", 100, true);
        if (!files.containsKey(entry)) throw new IOException(Lang.t("V balíčku chybí {0}", entry));
        String lang = text(m, "jazyk", 12, false);
        language = lang.isEmpty() ? null : lang;
        if (language != null && (!LangStore.validCode(language) || !byAuthor || !id.equals(AUTHOR_PREFIX + "jazyk." + language))) throw bad("jazyk");
        Object sec = m.get("sekce");
        if (sec != null && !(sec instanceof Map)) throw bad("sekce");
        section = sec == null ? null : text((Map<?, ?>) sec, "nazev", 60, true);
        sectionIcon = sec == null ? "" : text((Map<?, ?>) sec, "ikona", 30, false);
        String svg = sec == null ? "" : text((Map<?, ?>) sec, "svg", 100, false);
        sectionSvg = svg.isEmpty() ? null : SvgIcon.read(files.get(svg));
        collections = Collections.unmodifiableList(collections(m.get("kolekce")));
        Object tr = m.get("preklady");
        if (tr != null && !(tr instanceof Map)) throw bad("preklady");
        if (tr != null) for (Map.Entry<?, ?> e : ((Map<?, ?>) tr).entrySet()) {
            if (!LangStore.validCode(String.valueOf(e.getKey())) || !(e.getValue() instanceof Map)) throw bad("preklady");
            Map<?, ?> t = (Map<?, ?>) e.getValue();
            translations.put(String.valueOf(e.getKey()), new String[]{text(t, "nazev", 60, false), text(t, "popis", 500, false), text(t, "sekce", 60, false)});
        }
    }

    /** Název v jazyce aplikace. Porovnávat a posílat jiným zařízením se smí jen {@link #name}. */
    public String title() { return shown(0, name); }

    /** Název sekce v jazyce aplikace, null = doplněk sekci nemá. */
    public String sectionTitle() { return section == null ? null : shown(2, section); }

    /** Bez překladu do jazyka aplikace platí angličtina, bez ní původní text. */
    private String shown(int i, String source) {
        if (Lang.code().equals("cs")) return source;
        String[] t = translations.get(Lang.code());
        if (t == null || t[i].isEmpty()) t = translations.get("en");
        return t == null || t[i].isEmpty() ? source : t[i];
    }

    public static PluginPackage read(byte[] zip) throws IOException {
        return read(zip, AUTHOR_KEY);
    }

    /** Doplněk, který je součástí aplikace (přehled Doplňky); podpis nepotřebuje, chrání ho podpis aplikace. */
    static PluginPackage builtIn(byte[] manifest, String entry, byte[] code) throws IOException {
        Map<String, byte[]> files = new LinkedHashMap<>();
        files.put(MANIFEST, manifest);
        files.put(entry, code);
        return new PluginPackage((Map<?, ?>) Json.parse(utf8(manifest)), files, true);
    }

    /** Co autor podepisuje: otisky všech souborů kromě podpisu, seřazené podle názvu. */
    public static byte[] signedData(Map<String, byte[]> files) {
        StringBuilder b = new StringBuilder("vatra/plugin-package/1\n");
        for (Map.Entry<String, byte[]> e : new TreeMap<>(files).entrySet()) {
            if (e.getKey().equals(SIGNATURE)) continue;
            b.append(e.getKey()).append(':').append(Crypto.hex(Crypto.sha256(e.getValue()))).append('\n');
        }
        return Crypto.utf8(b.toString());
    }

    /** Vadný podpis není totéž co žádný: balíček někdo změnil, proto se odmítne. */
    private static boolean signed(Map<String, byte[]> files, String key) throws IOException {
        byte[] sig = files.get(SIGNATURE);
        if (sig == null) return false;
        try {
            if (Crypto.verify(Crypto.decodePublic(Crypto.unhex(key)), signedData(files), sig)) return true;
        } catch (Exception e) {
            throw new IOException(Lang.t("Podpis doplňku nelze ověřit"), e);
        }
        throw new IOException(Lang.t("Podpis doplňku nesouhlasí, balíček je poškozený nebo upravený"));
    }

    static PluginPackage read(byte[] zip, String authorKey) throws IOException {
        if (zip.length > MAX_PACKAGE) throw new IOException(Lang.t("Balíček doplňku je příliš velký"));
        Map<String, byte[]> files = new LinkedHashMap<>();
        int total = 0;
        byte[] buf = new byte[8192];
        try (ZipInputStream in = new ZipInputStream(new ByteArrayInputStream(zip))) {
            ZipEntry e;
            while ((e = in.getNextEntry()) != null) {
                String n = e.getName();
                if (!validPath(n.endsWith("/") ? n.substring(0, n.length() - 1) : n)) {
                    throw new IOException(Lang.t("Nepovolený název souboru v balíčku"));
                }
                if (n.endsWith("/")) continue;
                ByteArrayOutputStream out = new ByteArrayOutputStream();
                int r;
                while ((r = in.read(buf)) > 0) {
                    total += r;
                    if (total > MAX_UNPACKED) throw new IOException(Lang.t("Balíček doplňku je příliš velký"));
                    out.write(buf, 0, r);
                }
                if (files.put(n, out.toByteArray()) != null) throw new IOException(Lang.t("Soubor je v balíčku dvakrát"));
                if (files.size() > MAX_FILES) throw new IOException(Lang.t("Balíček má příliš mnoho souborů"));
            }
        } catch (IllegalArgumentException e) {
            throw new IOException(Lang.t("Nepovolený název souboru v balíčku"), e);
        }
        byte[] manifest = files.get(MANIFEST);
        if (manifest == null) throw new IOException(Lang.t("Soubor není doplněk (chybí {0})", MANIFEST));
        Object json = Json.parse(utf8(manifest));
        if (!(json instanceof Map)) throw new IOException(Lang.t("Neplatný {0}", MANIFEST));
        return new PluginPackage((Map<?, ?>) json, files, signed(files, authorKey));
    }

    /** Obsah souboru z balíčku, null = není v něm. */
    public byte[] file(String path) {
        byte[] b = files.get(path);
        return b == null ? null : b.clone();
    }

    /** Porovná verze po číslech; přípona za pomlčkou se nepočítá. */
    public static int compareVersions(String a, String b) {
        String[] x = a.split("-", 2)[0].split("\\."), y = b.split("-", 2)[0].split("\\.");
        for (int i = 0; i < Math.max(x.length, y.length); i++) {
            int c = Integer.compare(i < x.length ? Integer.parseInt(x[i]) : 0,
                    i < y.length ? Integer.parseInt(y[i]) : 0);
            if (c != 0) return c;
        }
        return 0;
    }

    /** Jen malá písmena: Windows velikost nerozlišuje, Android ano. */
    private static boolean validPath(String p) {
        return p.length() <= 100 && p.matches("[a-z0-9_-][a-z0-9_.-]*(/[a-z0-9_-][a-z0-9_.-]*)*");
    }

    static String utf8(byte[] b) throws IOException {
        try {
            return StandardCharsets.UTF_8.newDecoder().decode(ByteBuffer.wrap(b)).toString();
        } catch (CharacterCodingException e) {
            throw new IOException(Lang.t("Soubor není v UTF-8"), e);
        }
    }

    private static IOException bad(String field) {
        return new IOException(Lang.t("Neplatný údaj „{0}“ v {1}", field, MANIFEST));
    }

    private static String text(Map<?, ?> m, String key, int max, boolean required) throws IOException {
        Object v = m.get(key);
        if (v == null && !required) return "";
        if (!(v instanceof String)) throw bad(key);
        String s = (String) v;
        if (s.length() > max || (required && s.isEmpty())) throw bad(key);
        for (int i = 0; i < s.length(); i++) {
            char c = s.charAt(i);
            if (c < 0x20 || (c >= 0x7f && c < 0xa0)) throw bad(key);
        }
        if (s.startsWith(" ") || s.endsWith(" ")) throw bad(key);
        return s;
    }

    private static String version(Map<?, ?> m, String key) throws IOException {
        String v = text(m, key, 30, true);
        if (!v.matches("[0-9]{1,5}(\\.[0-9]{1,5}){0,3}")) throw bad(key);
        return v;
    }

    private static List<String> strings(Map<?, ?> m, String key, boolean required) throws IOException {
        Object v = m.get(key);
        List<String> out = new ArrayList<>();
        if (v == null && !required) return out;
        if (!(v instanceof List) || ((List<?>) v).size() > 50) throw bad(key);
        for (Object o : (List<?>) v) {
            if (!(o instanceof String) || ((String) o).isEmpty() || out.contains(o)) throw bad(key);
            out.add((String) o);
        }
        if (required && out.isEmpty()) throw bad(key);
        return Collections.unmodifiableList(out);
    }

    private static List<Collection> collections(Object v) throws IOException {
        List<Collection> out = new ArrayList<>();
        if (v == null) return out;
        if (!(v instanceof List) || ((List<?>) v).size() > 50) throw bad("kolekce");
        List<String> ids = new ArrayList<>();
        for (Object o : (List<?>) v) {
            if (!(o instanceof Map)) throw bad("kolekce");
            Map<?, ?> m = (Map<?, ?>) o;
            String id = text(m, "id", Protocol.MAX_PLUGIN_COLLECTION, true);
            if (!id.matches("[a-z0-9_]{1,32}") || ids.contains(id)) throw bad("kolekce");
            ids.add(id);
            out.add(new Collection(id, text(m, "nazev", 60, true), strings(m, "vyzaduje", false)));
        }
        for (Collection c : out) {
            if (c.requires.contains(c.id) || !ids.containsAll(c.requires)) throw bad("vyzaduje");
        }
        return out;
    }
}
