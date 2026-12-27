package com.otutom.notes.core;

import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Paths;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;

/** Výběr společného prostoru doplňku: společné případy s C# (windows/vectors/plugin-spaces.json). */
public final class PluginSpacesTest {
    public static void main(String[] a) throws Exception {
        int n = 0;
        for (Object o : (List<?>) Json.parse(new String(Files.readAllBytes(Paths.get(a[0])), StandardCharsets.UTF_8))) {
            Map<?, ?> c = (Map<?, ?>) o;
            String now = (String) c.get("ted");
            List<PluginSpaces.Space> spaces = new ArrayList<>();
            for (Object s : (List<?>) c.get("prostory")) {
                List<PluginSpaces.Peer> peers = new ArrayList<>();
                for (Object p : (List<?>) ((List<?>) s).get(1)) {
                    String f = (String) p;
                    int i = f.indexOf(':');
                    String flags = i < 0 ? f : f.substring(0, i);
                    peers.add(new PluginSpaces.Peer(i < 0 ? "" : f.substring(i + 1), flags.contains("j"), flags.contains("m"), flags.contains("r"), flags.contains("n")));
                }
                spaces.add(new PluginSpaces.Space((String) ((List<?>) s).get(0), peers));
            }
            List<Object> plan = new ArrayList<>();
            for (PluginSpaces.Merge m : PluginSpaces.plan(now, spaces)) plan.add(java.util.Arrays.asList(m.target, m.sources));
            if (!plan.equals(c.get("plan"))) throw new AssertionError(c.get("co") + ": " + plan);
            n++;
        }
        System.out.println("PluginSpaces: " + n + " případů OK");
    }
}
