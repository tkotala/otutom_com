package com.otutom.notes.plugin;

import java.io.BufferedReader;
import java.io.InputStreamReader;
import java.io.PrintStream;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Paths;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import java.util.TreeMap;

import com.otutom.notes.core.TagList;

/** Hostitel doplňku v Javě pro tests/doplnky-runtime.js: řádek dotazu na vstupu, řádek odpovědi na výstupu. */
public final class PluginHostMain {
    public static void main(String[] a) throws Exception {
        Map<String, String> rows = new TreeMap<>(), local = new TreeMap<>();
        PluginHost host = new PluginHost(PluginPackage.read(Files.readAllBytes(Paths.get(a[0]))), new PluginHost.Store() {
            public List<Object[]> all(String c) {
                List<Object[]> out = new ArrayList<>();
                for (Map.Entry<String, String> e : rows.entrySet()) out.add(new Object[]{e.getKey(), e.getValue(), 1L, "A"});
                return out;
            }
            public String get(String c, String key) { return rows.get(key); }
            public void put(String c, String key, String json) { if (json == null) rows.remove(key); else rows.put(key, json); }
            private final Map<String, List<String>> tags = new TreeMap<>();
            public Map<String, List<String>> tags(String c) { return tags; }
            public List<TagList.Entry> tagList(String c) {
                List<TagList.Entry> raw = new ArrayList<>();
                for (List<String> l : tags.values()) for (String t : l) raw.add(new TagList.Entry(t, 1));
                return TagList.merge(raw);
            }
            public boolean setTag(String c, List<String> keys, String tag, boolean on) {
                for (String k : keys) {
                    List<String> l = tags.computeIfAbsent(k, x -> new ArrayList<>());
                    TagList.toggle(l, tag, on);
                    if (l.isEmpty()) tags.remove(k);
                }
                return true;
            }
            public void renameTag(String from, String to) {
                for (List<String> l : tags.values()) if (TagList.has(l, from)) { TagList.toggle(l, from, false); TagList.toggle(l, to, true); }
            }
            public void adoptTags(String c, Map<String, List<String>> add, List<String> names) {
                for (Map.Entry<String, List<String>> e : add.entrySet()) for (String t : e.getValue()) setTag(c, java.util.Collections.singletonList(e.getKey()), t, true);
            }
            public String local(String key) { return local.get(key); }
            public void setLocal(String key, String json) { if (json == null) local.remove(key); else local.put(key, json); }
        });
        BufferedReader in = new BufferedReader(new InputStreamReader(System.in, StandardCharsets.UTF_8));
        PrintStream out = new PrintStream(System.out, true, "UTF-8");
        for (String l; (l = in.readLine()) != null; ) out.print(host.call(l) + "\n");
    }
}
