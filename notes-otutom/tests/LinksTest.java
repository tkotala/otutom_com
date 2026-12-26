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
        long t0 = System.nanoTime();
        Links.find(b.toString());
        if (System.nanoTime() - t0 > 2_000_000_000L) throw new AssertionError("pomalé");
        System.out.println("Links OK (" + cases.size() + ")");
    }
}
