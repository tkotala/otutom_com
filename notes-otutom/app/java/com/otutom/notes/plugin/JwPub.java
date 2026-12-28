package com.otutom.notes.plugin;

import com.otutom.notes.core.Lang;
import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.util.Map;
import java.util.zip.ZipEntry;
import java.util.zip.ZipInputStream;

import com.otutom.notes.core.Json;

/**
 * Údaje o publikaci ze souboru .jwpub pro doplňky s oprávněním „jwpub“ (od 0.9.38, notes.jwpub.pick).
 * Čte se jen manifest.json, obsah publikace se zahodí: {ok, symbol, nazev, rok, cislo, typ, jazyk} nebo {ok: false, chyba}.
 * Totéž JwPub.cs, společné případy windows/vectors/jwpub.json.
 */
public final class JwPub {
    public static final int MAX_MANIFEST = 1_000_000;
    private static final int MAX_ENTRIES = 50;

    private JwPub() {}

    public static String read(InputStream file) {
        try (ZipInputStream in = new ZipInputStream(file)) {
            ZipEntry e;
            for (int n = 0; n < MAX_ENTRIES && (e = in.getNextEntry()) != null; n++) {
                if (!e.getName().equals("manifest.json")) continue;
                ByteArrayOutputStream b = new ByteArrayOutputStream();
                byte[] buf = new byte[8192];
                for (int r; (r = in.read(buf)) > 0; ) {
                    b.write(buf, 0, r);
                    if (b.size() > MAX_MANIFEST) return bad();
                }
                return manifest(b.toByteArray());
            }
            return bad();
        } catch (IOException | RuntimeException e) {
            return bad();
        }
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
        String t = ((String) v).replaceAll("<[^>]*>", "").replaceAll("[ \\t\\r\\n\u00a0]+", " ").replaceAll("^ | $", "");
        return t.length() > max ? t.substring(0, max) : t;
    }

    private static long number(Map<?, ?> m, String key) {
        Object v = m.get(key);
        double d = v instanceof Double ? (Double) v : 0;
        return d > 0 && d < 1e9 ? (long) d : 0;
    }
}
