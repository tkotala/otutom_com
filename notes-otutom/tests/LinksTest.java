package com.otutom.notes.core;

import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Paths;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;

/** Stejné případy windows/vectors/links.json čte i C# LinksTests. */
public final class LinksTest {
    public static void main(String[] a) throws Exception {
        List<?> cases = (List<?>) Json.parse(new String(Files.readAllBytes(Paths.get(a[0])), StandardCharsets.UTF_8));
        for (Object o : cases) {
            Map<?, ?> m = (Map<?, ?>) o;
            String t = (String) m.get("text");
            List<String> got = new ArrayList<>();
            for (int[] f : Links.find(t)) got.add(t.substring(f[0], f[1]));
            if (!got.equals(m.get("odkazy"))) throw new AssertionError(t + ": " + got);
        }
        // Dlouhý text bez konce adresy nesmí zdržet.
        StringBuilder b = new StringBuilder("https://");
        for (int i = 0; i < 20000; i++) b.append('.');
        // Čas procesoru, ne hodiny: zatížený počítač nesmí test shodit.
        java.lang.management.ThreadMXBean cpu = java.lang.management.ManagementFactory.getThreadMXBean();
        long t0 = cpu.getCurrentThreadCpuTime();
        Links.find(b.toString());
        long ms = (cpu.getCurrentThreadCpuTime() - t0) / 1_000_000;
        if (ms > 2000) throw new AssertionError("pomalé: " + ms + " ms");
        System.out.println("Links OK (" + cases.size() + "), dlouhý text " + ms + " ms");
    }
}
