package com.otutom.notes.plugin;

import com.otutom.notes.core.Lang;
import java.io.IOException;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;

import com.otutom.notes.core.Crypto;
import com.otutom.notes.core.Json;
import com.otutom.notes.core.TagList;

/** Jediné, co doplněk od aplikace dostane: záznamy vlastních kolekcí. Volání i odpověď jsou JSON. */
public final class PluginHost {
    /** Stránka WebView: nic nenačte, jen smí spustit kód doplňku předaný jako text. */
    public static final String PAGE = "<!DOCTYPE html><meta charset=\"utf-8\"><meta http-equiv=\"Content-Security-Policy\" "
            + "content=\"default-src 'none'; script-src 'unsafe-eval'\">";

    /** Spustí doplněk a vrátí první obrazovku. Chyba při načtení se vrátí jako běžná odpověď, ne jen do konzole. */
    public static String startScript(String runtime, String code) {
        return "(function(){try{window.__host=function(t){return __most.call(t)};window.__jazyk=" + Json.quote(Lang.code()) + ";\n" + runtime
                + "\n(0,eval)(" + Json.quote(code).replace("\u2028", "\\u2028").replace("\u2029", "\\u2029")
                + ");return __notes.render()}catch(e){return JSON.stringify({chyba:String(e&&e.message||e)})}})()";
    }

    /** Úložiště jednoho doplňku v jeho prostoru. */
    public interface Store {
        /** {klíč, json, změněno, jméno autora} */
        List<Object[]> all(String collection);
        /** null = záznam není nebo je smazaný. */
        String get(String collection, String key);
        /** json null = smazat. */
        void put(String collection, String key, String json);
        /** Místní hodnota mimo sdílená data, null = není. */
        String local(String key) throws IOException;
        /** json null = smazat. */
        void setLocal(String key, String json) throws IOException;
        /** Jméno tohoto zařízení, jak ho vidí ostatní. */
        default String device() { return ""; }
        /** Společné štítky u záznamů kolekce (od 0.9.37): klíč → štítky. */
        Map<String, List<String>> tags(String collection);
        List<TagList.Entry> tagList(String collection);
        /** false = některý záznam má štítků už nejvyšší počet. */
        boolean setTag(String collection, List<String> keys, String tag, boolean on);
        /** Přejmenuje v celé aplikaci (existující cíl = sloučení). */
        void renameTag(String from, String to);
        void adoptTags(String collection, Map<String, List<String>> tags, List<String> names);
    }

    /** Podklad vestavěného přehledu Doplňky (od 0.9.40): čte záznamy zapnutých doplňků. */
    public interface Overview {
        List<PluginStore.Installed> plugins();
        Store store(PluginStore.Installed p);
        /** Změní se s každou změnou záznamů a štítků. */
        String revision();
    }

    private final PluginPackage pkg;
    private final Store store;
    private final Overview overview;

    public PluginHost(PluginPackage pkg, Store store) { this(pkg, store, null); }

    /** overview smí dostat jen přehled, který je součástí aplikace. */
    public PluginHost(PluginPackage pkg, Store store, Overview overview) {
        this.pkg = pkg;
        this.store = store;
        this.overview = overview;
    }

    public String call(String request) {
        try {
            return "{\"v\":" + run((List<?>) Json.parse(request)) + "}";
        } catch (IOException | RuntimeException e) {
            return "{\"chyba\":" + Json.quote(e.getMessage() == null ? Lang.t("Chybné volání") : e.getMessage()) + "}";
        }
    }

    private String run(List<?> r) throws IOException {
        String op = (String) r.get(0);
        if (op.equals("nahodne")) return Json.quote(Crypto.hex(Crypto.random(16)));
        if (op.equals("mistni_cti")) {
            String j = store.local(key(r, 1));
            return j == null ? "null" : Json.quote(j);
        }
        if (op.equals("mistni_uloz")) {
            String json = r.size() > 2 ? (String) r.get(2) : null;
            if (json != null) Json.parse(json);
            store.setLocal(key(r, 1), json);
            return "null";
        }
        // Denní upozornění (od 0.9.29, PluginReminder): nastavení jen v tomto zařízení.
        if (op.equals("upozorneni_cti")) {
            if (!pkg.permissions.contains("upozorneni")) throw new IOException(Lang.t("Doplněk nemá oprávnění k upozorněním"));
            String j = store.local(PluginReminder.LOCAL_KEY);
            return j == null || PluginReminder.parse(j) == null ? "null" : j;
        }
        if (op.equals("upozorneni_uloz")) {
            store.setLocal(PluginReminder.LOCAL_KEY, PluginReminder.normalize(pkg, r.size() > 1 ? (String) r.get(1) : null));
            return "null";
        }
        if (op.startsWith("server_")) return server(op, r);
        if (op.startsWith("prehled_")) return overview(op, r);
        if (!pkg.permissions.contains("data")) throw new IOException(Lang.t("Doplněk nemá oprávnění k datům"));
        String c = (String) r.get(1);
        if (!hasCollection(pkg, c)) throw new IOException(Lang.t("Doplněk nemá kolekci {0}", c));
        if (op.startsWith("stitky_") && !pkg.permissions.contains("stitky")) throw new IOException(Lang.t("Doplněk nemá oprávnění ke štítkům"));
        switch (op) {
            case "stitky_seznam": {
                StringBuilder b = new StringBuilder("[");
                for (TagList.Entry e : store.tagList(c)) {
                    b.append(b.length() > 1 ? "," : "").append('[').append(Json.quote(e.name)).append(',').append(e.count).append(']');
                }
                return b.append(']').toString();
            }
            case "stitky_vse": return tags(store, c);
            case "stitky_nastav": {
                List<String> keys = new ArrayList<>();
                List<?> l = (List<?>) r.get(2);
                for (int i = 0; i < l.size(); i++) keys.add(key(l, i));
                String tag = TagList.clean((String) r.get(3));
                if (tag == null) throw new IOException(Lang.t("Neplatný štítek"));
                return String.valueOf(store.setTag(c, keys, tag, (Boolean) r.get(4)));
            }
            case "stitky_prejmenuj": {
                String from = (String) r.get(2), to = TagList.clean((String) r.get(3));
                if (to == null) throw new IOException(Lang.t("Neplatný štítek"));
                store.renameTag(from, to);
                return "null";
            }
            case "stitky_prevezmi": {
                Map<String, List<String>> tags = new LinkedHashMap<>();
                for (Map.Entry<?, ?> e : ((Map<?, ?>) r.get(2)).entrySet()) {
                    tags.put(key(java.util.Collections.singletonList(e.getKey()), 0), strings(e.getValue()));
                }
                store.adoptTags(c, tags, strings(r.get(3)));
                return "null";
            }
            case "vse": return rows(store, c);
            case "cti": {
                String j = store.get(c, key(r, 2));
                return j == null ? "null" : Json.quote(j);
            }
            case "uloz": {
                String json = r.size() > 3 ? (String) r.get(3) : null;
                if (json == null) throw new IOException(Lang.t("Chybí hodnota záznamu"));
                Json.parse(json);
                store.put(c, key(r, 2), json);
                return "null";
            }
            case "smaz":
                store.put(c, key(r, 2), null);
                return "null";
            default:
                throw new IOException(Lang.t("Neznámé volání {0}", op));
        }
    }

    /** Server publikací (od 0.9.60, JwServer): nastavení a průběh jen v tomto zařízení, ostatní vidí záznam KEY_SERVER. */
    private String server(String op, List<?> r) throws IOException {
        JwServer.allowed(pkg);
        JwServer.Config old = JwServer.parse(store.local(JwServer.LOCAL_KEY));
        if (op.equals("server_cti")) {
            String state = old == null ? null : store.local(JwServer.STATE_KEY);
            return "{\"nastaveni\":" + (old == null ? "null" : old.json()) + ",\"stav\":" + (state == null ? "null" : state) + "}";
        }
        if (!op.equals("server_uloz")) throw new IOException(Lang.t("Neznámé volání {0}", op));
        String json = r.size() > 1 ? (String) r.get(1) : null;
        if (json == null) {
            store.setLocal(JwServer.LOCAL_KEY, null);
            store.setLocal(JwServer.STATE_KEY, null);
            if (old != null) {
                JwServer.Config shared = JwServer.parse(store.get(old.collection, JwServer.KEY_SERVER));
                if (shared != null && shared.id.equals(old.id)) store.put(old.collection, JwServer.KEY_SERVER, null);
            }
            return "null";
        }
        JwServer.Config c = JwServer.normalize(pkg, json, old, Crypto.hex(Crypto.random(8)), System.currentTimeMillis());
        store.setLocal(JwServer.LOCAL_KEY, c.json());
        store.put(c.collection, JwServer.KEY_SERVER, JwServer.record(c, store.device(), 0, 0, "ceka", System.currentTimeMillis()));
        return "null";
    }

    private static String rows(Store store, String c) {
        StringBuilder b = new StringBuilder("[");
        for (Object[] x : store.all(c)) {
            if (b.length() > 1) b.append(',');
            b.append("{\"klic\":").append(Json.quote((String) x[0])).append(",\"json\":").append(Json.quote((String) x[1]))
                    .append(",\"zmeneno\":").append(x[2]).append(",\"autor\":").append(Json.quote((String) x[3])).append('}');
        }
        return b.append(']').toString();
    }

    private static String tags(Store store, String c) {
        StringBuilder b = new StringBuilder("{");
        for (Map.Entry<String, List<String>> e : store.tags(c).entrySet()) {
            b.append(b.length() > 1 ? "," : "").append(Json.quote(e.getKey())).append(":[");
            for (int i = 0; i < e.getValue().size(); i++) b.append(i > 0 ? "," : "").append(Json.quote(e.getValue().get(i)));
            b.append(']');
        }
        return b.append('}').toString();
    }

    /** Volání přehledu Doplňky; záznamy a štítky jen ze zapnutého doplňku, který je sám uvádí ve svém popisu. */
    private String overview(String op, List<?> r) throws IOException {
        if (overview == null) throw new IOException(Lang.t("Doplněk nemá oprávnění k přehledu"));
        List<PluginStore.Installed> all = overview.plugins();
        if (op.equals("prehled_doplnky")) {
            StringBuilder b = new StringBuilder("[");
            for (PluginStore.Installed p : all) {
                b.append(b.length() > 1 ? "," : "").append("{\"id\":").append(Json.quote(p.pkg.id)).append(",\"nazev\":").append(Json.quote(p.pkg.title()))
                        .append(",\"sekce\":").append(Json.quote(p.pkg.section == null ? "" : p.pkg.sectionTitle())).append(",\"verze\":").append(Json.quote(p.pkg.version))
                        .append(",\"autor\":").append(Json.quote(p.pkg.author)).append(",\"cizi\":").append(!p.pkg.byAuthor).append(",\"zapnuto\":").append(p.enabled)
                        .append(",\"manifest\":").append(Json.quote(PluginPackage.utf8(p.pkg.file(PluginPackage.MANIFEST)))).append('}');
            }
            return b.append(']').toString();
        }
        if (op.equals("prehled_revize")) {
            StringBuilder b = new StringBuilder(overview.revision());
            for (PluginStore.Installed p : all) b.append(' ').append(p.pkg.id).append(' ').append(p.pkg.version).append(' ').append(p.enabled).append(' ').append(p.spaceId);
            return Json.quote(b.toString());
        }
        String c = (String) r.get(1), id = key(r, 2);
        for (PluginStore.Installed p : all) {
            if (!p.pkg.id.equals(id) || !p.enabled || !p.pkg.permissions.contains("data") || !hasCollection(p.pkg, c)) continue;
            if (op.equals("prehled_zaznamy")) return rows(overview.store(p), c);
            if (op.equals("prehled_stitky")) return canTag(p.pkg, c) ? tags(overview.store(p), c) : "{}";
        }
        throw new IOException(Lang.t("Neznámé volání {0}", op));
    }

    private static List<String> strings(Object o) {
        List<String> out = new ArrayList<>();
        for (Object x : (List<?>) o) out.add((String) x);
        return out;
    }

    static boolean hasCollection(PluginPackage pkg, String collection) {
        for (PluginPackage.Collection x : pkg.collections) if (x.id.equals(collection)) return true;
        return false;
    }

    /** Smí doplněk otevřít okno štítků nad touto kolekcí? */
    public static boolean canTag(PluginPackage pkg, String collection) {
        return pkg.permissions.contains("data") && pkg.permissions.contains("stitky") && hasCollection(pkg, collection);
    }

    private static String key(List<?> r, int i) throws IOException {
        Object k = r.size() > i ? r.get(i) : null;
        if (!(k instanceof String) || !((String) k).matches("[A-Za-z0-9_.:-]{1,100}")) throw new IOException(Lang.t("Neplatný klíč záznamu"));
        return (String) k;
    }
}
