package com.otutom.notes.plugin;

import java.io.IOException;
import java.util.List;

import com.otutom.notes.core.Crypto;
import com.otutom.notes.core.Json;

/** Jediné, co doplněk od aplikace dostane: záznamy vlastních kolekcí. Volání i odpověď jsou JSON. */
public final class PluginHost {
    /** Stránka WebView: nic nenačte, jen smí spustit kód doplňku předaný jako text. */
    public static final String PAGE = "<!DOCTYPE html><meta charset=\"utf-8\"><meta http-equiv=\"Content-Security-Policy\" "
            + "content=\"default-src 'none'; script-src 'unsafe-eval'\">";

    /** Spustí doplněk a vrátí první obrazovku. Chyba při načtení se vrátí jako běžná odpověď, ne jen do konzole. */
    public static String startScript(String runtime, String code) {
        return "(function(){try{window.__host=function(t){return __most.call(t)};\n" + runtime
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
    }

    private final PluginPackage pkg;
    private final Store store;

    public PluginHost(PluginPackage pkg, Store store) {
        this.pkg = pkg;
        this.store = store;
    }

    public String call(String request) {
        try {
            return "{\"v\":" + run((List<?>) Json.parse(request)) + "}";
        } catch (IOException | RuntimeException e) {
            return "{\"chyba\":" + Json.quote(e.getMessage() == null ? "Chybné volání" : e.getMessage()) + "}";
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
            if (!pkg.permissions.contains("upozorneni")) throw new IOException("Doplněk nemá oprávnění k upozorněním");
            String j = store.local(PluginReminder.LOCAL_KEY);
            return j == null || PluginReminder.parse(j) == null ? "null" : j;
        }
        if (op.equals("upozorneni_uloz")) {
            store.setLocal(PluginReminder.LOCAL_KEY, PluginReminder.normalize(pkg, r.size() > 1 ? (String) r.get(1) : null));
            return "null";
        }
        if (!pkg.permissions.contains("data")) throw new IOException("Doplněk nemá oprávnění k datům");
        String c = (String) r.get(1);
        boolean known = false;
        for (PluginPackage.Collection x : pkg.collections) known |= x.id.equals(c);
        if (!known) throw new IOException("Doplněk nemá kolekci " + c);
        switch (op) {
            case "vse": {
                StringBuilder b = new StringBuilder("[");
                for (Object[] x : store.all(c)) {
                    if (b.length() > 1) b.append(',');
                    b.append("{\"klic\":").append(Json.quote((String) x[0])).append(",\"json\":").append(Json.quote((String) x[1]))
                            .append(",\"zmeneno\":").append(x[2]).append(",\"autor\":").append(Json.quote((String) x[3])).append('}');
                }
                return b.append(']').toString();
            }
            case "cti": {
                String j = store.get(c, key(r, 2));
                return j == null ? "null" : Json.quote(j);
            }
            case "uloz": {
                String json = r.size() > 3 ? (String) r.get(3) : null;
                if (json == null) throw new IOException("Chybí hodnota záznamu");
                Json.parse(json);
                store.put(c, key(r, 2), json);
                return "null";
            }
            case "smaz":
                store.put(c, key(r, 2), null);
                return "null";
            default:
                throw new IOException("Neznámé volání " + op);
        }
    }

    private static String key(List<?> r, int i) throws IOException {
        Object k = r.size() > i ? r.get(i) : null;
        if (!(k instanceof String) || !((String) k).matches("[A-Za-z0-9_.:-]{1,100}")) throw new IOException("Neplatný klíč záznamu");
        return (String) k;
    }
}
