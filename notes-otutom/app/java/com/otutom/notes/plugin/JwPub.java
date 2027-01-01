package com.otutom.notes.plugin;

import com.otutom.notes.core.Lang;
import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.util.List;
import java.util.Map;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import java.util.zip.ZipEntry;
import java.util.zip.ZipInputStream;

import com.otutom.notes.core.Json;

/**
 * Údaje o publikaci ze souboru .jwpub pro doplňky s oprávněním „jwpub“ (od 0.9.38, notes.jwpub.pick).
 * Z manifest.json {ok, symbol, nazev, rok, cislo, typ, jazyk} nebo {ok: false, chyba}, od 0.9.59 i clanky z databáze
 * publikace: [{i: číslo článku, n: název, d: nadřazený řádek, v: 1 = obálka, tiráž nebo obsah}]. Text publikace se zahodí.
 * Totéž JwPub.cs, společné případy windows/vectors/jwpub.json.
 */
public final class JwPub {
    public static final int MAX_MANIFEST = 1_000_000;
    public static final int MAX_ARTICLES = 10_000;
    private static final long MAX_DB = 300_000_000;
    private static final int MAX_ENTRIES = 50, MAX_INNER = 20_000;
    private static final Pattern ENTITY = Pattern.compile("&(?:#(\\d{1,7})|#[xX]([0-9a-fA-F]{1,6})|(amp|lt|gt|quot|apos|nbsp));");

    private JwPub() {}

    public static String read(InputStream file) { return read(file, null); }

    /** Do db (smí být null) uloží databázi publikace; když v souboru není nebo je moc velká, zůstane db prázdný. */
    public static String read(InputStream file, File db) {
        try (ZipInputStream in = new ZipInputStream(file)) {
            ZipEntry e;
            String out = null;
            boolean contents = db == null;
            if (db != null) empty(db);
            for (int n = 0; n < MAX_ENTRIES && (out == null || !contents) && (e = in.getNextEntry()) != null; n++) {
                if (out == null && e.getName().equals("manifest.json")) {
                    ByteArrayOutputStream b = new ByteArrayOutputStream();
                    if (!copy(in, b, MAX_MANIFEST)) return bad();
                    out = manifest(b.toByteArray());
                    if (!out.startsWith("{\"ok\":true")) return out;
                } else if (!contents && e.getName().equals("contents")) {
                    contents = true;
                    try {
                        database(new ZipInputStream(in), db); // nezavírat, zavřel by se i vnější soubor
                    } catch (IOException | RuntimeException x) {
                        empty(db); // bez seznamu článků, údaje o publikaci platí dál
                    }
                }
            }
            return out == null ? bad() : out;
        } catch (IOException | RuntimeException e) {
            return bad();
        }
    }

    private static void database(ZipInputStream in, File db) throws IOException {
        ZipEntry e;
        for (int n = 0; n < MAX_INNER && (e = in.getNextEntry()) != null; n++) {
            if (!e.getName().endsWith(".db")) continue;
            boolean whole;
            try (OutputStream o = new FileOutputStream(db)) { whole = copy(in, o, MAX_DB); }
            if (!whole) empty(db);
            return;
        }
    }

    private static void empty(File f) throws IOException { new FileOutputStream(f).close(); }

    private static boolean copy(InputStream in, OutputStream out, long max) throws IOException {
        byte[] buf = new byte[16384];
        long sum = 0;
        for (int r; (r = in.read(buf)) > 0; ) {
            if ((sum += r) > max) return false;
            out.write(buf, 0, r);
        }
        return true;
    }

    /** Řádek tabulky Document jako prvek clanky, bez názvu nebo čísla prázdný text. */
    public static String article(long id, String title, String toc, String context, String cls) {
        String n = clean(toc, 300), d = clean(context, 200);
        if (n.isEmpty()) n = clean(title, 300);
        if (id <= 0 || id >= 1_000_000_000_000L || n.isEmpty()) return "";
        boolean skip = "39".equals(cls) || "18".equals(cls) || "68".equals(cls);
        return "{\"i\":" + id + ",\"n\":" + Json.quote(n) + (d.isEmpty() ? "" : ",\"d\":" + Json.quote(d)) + (skip ? ",\"v\":1" : "") + "}";
    }

    public static String withArticles(String manifest, List<String> articles) {
        return articles.isEmpty() ? manifest : manifest.substring(0, manifest.length() - 1) + ",\"clanky\":[" + String.join(",", articles) + "]}";
    }

    private static String clean(String s, int max) {
        if (s == null) return "";
        Matcher m = ENTITY.matcher(s);
        StringBuffer b = new StringBuffer();
        while (m.find()) {
            String c;
            if (m.group(3) != null) {
                switch (m.group(3)) {
                    case "amp": c = "&"; break;
                    case "lt": c = "<"; break;
                    case "gt": c = ">"; break;
                    case "quot": c = "\""; break;
                    case "apos": c = "'"; break;
                    default: c = " ";
                }
            } else {
                int x = m.group(1) != null ? Integer.parseInt(m.group(1)) : Integer.parseInt(m.group(2), 16);
                c = x < 32 || x > 0x10FFFF || x >= 0xD800 && x < 0xE000 ? " " : new String(Character.toChars(x));
            }
            m.appendReplacement(b, Matcher.quoteReplacement(c));
        }
        return tidy(m.appendTail(b).toString(), max);
    }

    static String bad() { return RssFeed.error(Lang.t("Soubor není publikace .jwpub.")); }

    static String manifest(byte[] json) throws IOException {
        String t = PluginPackage.utf8(json);
        Object root = Json.parse(t.startsWith("\uFEFF") ? t.substring(1) : t);
        Object po = root instanceof Map ? ((Map<?, ?>) root).get("publication") : null;
        if (!(po instanceof Map)) return bad();
        Map<?, ?> p = (Map<?, ?>) po;
        long issue = number(p, "issueId");
        String symbol = text(p, "symbol", 40), title = "";
        if (issue > 0) {
            // Starší čísla časopisů mají ve zkratce i rok (w97), katalog ho nemá (w).
            String undated = text(p, "undatedSymbol", 40);
            symbol = (undated.isEmpty() ? symbol : undated).replaceAll("[0-9]+$", "");
            Object props = p.get("issueProperties");
            if (props instanceof Map) title = text((Map<?, ?>) props, "title", 300);
        }
        if (title.isEmpty()) title = text(p, "title", 300);
        if (symbol.isEmpty() || title.isEmpty()) return bad();
        return "{\"ok\":true,\"symbol\":" + Json.quote(symbol) + ",\"nazev\":" + Json.quote(title) + ",\"rok\":" + number(p, "year")
                + ",\"cislo\":" + issue + ",\"typ\":" + Json.quote(text(p, "publicationType", 60)) + ",\"jazyk\":" + number(p, "language") + "}";
    }

    private static String text(Map<?, ?> m, String key, int max) {
        Object v = m.get(key);
        if (!(v instanceof String)) return "";
        return tidy((String) v, max);
    }

    private static String tidy(String v, int max) {
        String t = v.replaceAll("<[^>]*>", "").replaceAll("[ \\t\\r\\n\u00a0]+", " ").replaceAll("^ | $", "");
        return t.length() > max ? t.substring(0, max) : t;
    }

    private static long number(Map<?, ?> m, String key) {
        Object v = m.get(key);
        double d = v instanceof Double ? (Double) v : 0;
        return d > 0 && d < 1e9 ? (long) d : 0;
    }
}
