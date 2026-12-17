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
            public String local(String key) { return local.get(key); }
            public void setLocal(String key, String json) { if (json == null) local.remove(key); else local.put(key, json); }
        });
        BufferedReader in = new BufferedReader(new InputStreamReader(System.in, StandardCharsets.UTF_8));
        PrintStream out = new PrintStream(System.out, true, "UTF-8");
        for (String l; (l = in.readLine()) != null; ) out.print(host.call(l) + "\n");
    }
}
