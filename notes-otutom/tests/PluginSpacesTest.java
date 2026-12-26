package com.otutom.notes.core;

import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Paths;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import java.util.Objects;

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
                    peers.add(new PluginSpaces.Peer(f.contains("j"), f.contains("m"), f.contains("r")));
                }
                spaces.add(new PluginSpaces.Space((String) ((List<?>) s).get(0), peers));
            }
            String target = PluginSpaces.target(now, spaces);
            if (!Objects.equals(target, c.get("cil"))) throw new AssertionError(c.get("co") + ": " + target);
            List<String> sources = target == null ? new ArrayList<>() : PluginSpaces.sources(now, spaces, target);
            if (!sources.equals(c.get("z"))) throw new AssertionError(c.get("co") + ": " + sources);
            n++;
        }
        System.out.println("PluginSpaces: " + n + " případů OK");
    }
}
