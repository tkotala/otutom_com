package com.otutom.notes.plugin;

import com.otutom.notes.core.Lang;
import java.io.IOException;
import java.util.ArrayList;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;

import com.otutom.notes.core.Json;
import com.otutom.notes.core.Protocol;

/** Soubor s daty doplňku (notes-plugin-data/1). Celý se ověří dřív, než se cokoli uloží. */
public final class PluginImport {
    public static final String FORMAT = "notes-plugin-data/1";
    public static final int MAX_FILE = 20_000_000;
    public static final int MAX_RECORDS = 20_000;

    public static final class Row {
        public final String collection;
        public final String key;
        public final String json;

        public Row(String collection, String key, String json) {
            this.collection = collection;
            this.key = key;
            this.json = json;
        }
    }

    private PluginImport() {}

    public static List<Row> read(byte[] file, PluginPackage pkg) throws IOException {
        if (file.length > MAX_FILE) throw new IOException(Lang.t("Soubor s daty je příliš velký"));
        if (!pkg.permissions.contains("data")) throw new IOException(Lang.t("Doplněk nemá oprávnění k datům"));
        Object root;
        try {
            root = Json.parse(PluginPackage.utf8(file));
        } catch (IOException e) {
            throw new IOException(Lang.t("Soubor neobsahuje data doplňku"), e);
        }
        if (!(root instanceof Map) || !FORMAT.equals(((Map<?, ?>) root).get("format"))) {
            throw new IOException(Lang.t("Soubor neobsahuje data doplňku"));
        }
        Map<?, ?> m = (Map<?, ?>) root;
        if (!pkg.id.equals(m.get("plugin"))) throw new IOException(Lang.t("Data patří jinému doplňku"));
        Object list = m.get("records");
        if (!(list instanceof List) || ((List<?>) list).isEmpty()) throw new IOException(Lang.t("V souboru nejsou žádné záznamy"));
        if (((List<?>) list).size() > MAX_RECORDS) throw new IOException(Lang.t("Soubor má příliš mnoho záznamů"));
        Set<String> collections = new HashSet<>(), seen = new HashSet<>();
        for (PluginPackage.Collection c : pkg.collections) collections.add(c.id);
        List<Row> out = new ArrayList<>();
        for (Object o : (List<?>) list) {
            int no = out.size() + 1;
            if (!(o instanceof Map)) throw bad(no, Lang.t("není objekt"));
            Object c = ((Map<?, ?>) o).get("collection"), k = ((Map<?, ?>) o).get("key"), j = ((Map<?, ?>) o).get("json");
            if (!(c instanceof String) || !collections.contains(c)) throw bad(no, Lang.t("neznámá kolekce"));
            if (!(k instanceof String) || !((String) k).matches("[A-Za-z0-9_.:-]{1,100}")) throw bad(no, Lang.t("neplatný klíč"));
            if (!(j instanceof String)) throw bad(no, Lang.t("chybí hodnota"));
            if (((String) j).length() > Protocol.MAX_PLUGIN_JSON) throw bad(no, Lang.t("příliš velká hodnota"));
            try {
                Json.parse((String) j);
            } catch (IOException e) {
                throw bad(no, Lang.t("neplatná hodnota"));
            }
            if (!seen.add(c + "/" + k)) throw bad(no, Lang.t("opakovaný klíč"));
            out.add(new Row((String) c, (String) k, (String) j));
        }
        return out;
    }

    private static IOException bad(int no, String why) {
        return new IOException(Lang.t("Záznam {0}: {1}", no, why));
    }
}
