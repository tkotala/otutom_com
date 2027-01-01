package com.otutom.notes.plugin;

import java.io.ByteArrayInputStream;
import java.io.ByteArrayOutputStream;
import java.io.File;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Paths;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import java.util.zip.ZipEntry;
import java.util.zip.ZipOutputStream;

import com.otutom.notes.core.Json;

/** JwPub a JsonFeed; stejné případy windows/vectors/jwpub.json čte i C# JwPubTests. */
public final class JwPubTest {
    private static byte[] zip(String... files) throws Exception {
        ByteArrayOutputStream b = new ByteArrayOutputStream();
        try (ZipOutputStream z = new ZipOutputStream(b)) {
            for (int i = 0; i < files.length; i += 2) {
                z.putNextEntry(new ZipEntry(files[i]));
                z.write(files[i + 1].getBytes(StandardCharsets.UTF_8));
                z.closeEntry();
            }
        }
        return b.toByteArray();
    }

    private static void same(String name, String got, Object want) throws Exception {
        if (!Json.parse(got).equals(want)) throw new AssertionError(name + ": " + got);
    }

    /** Čtení tabulky samo potřebuje Android (JwPubArticles), tady jen úprava řádků a vytažení databáze. */
    private static void articles(String dir) throws Exception {
        Map<?, ?> v = (Map<?, ?>) Json.parse(new String(Files.readAllBytes(Paths.get(dir, "jwpub-clanky.json")), StandardCharsets.UTF_8));
        List<String> out = new ArrayList<>();
        long last = -1;
        for (Object o : (List<?>) v.get("radky")) {
            List<?> r = (List<?>) o;
            long id = ((Number) r.get(0)).longValue();
            String s = JwPub.article(id, (String) r.get(1), (String) r.get(2), (String) r.get(3), (String) r.get(4));
            if (!s.isEmpty() && id != last) out.add(s);
            last = id;
        }
        same("články", "[" + String.join(",", out) + "]", v.get("vysledek"));
        same("články u publikace", JwPub.withArticles("{\"ok\":true}", out), Json.parse("{\"ok\":true,\"clanky\":[" + String.join(",", out) + "]}"));
        same("bez článků", JwPub.withArticles("{\"ok\":true}", new ArrayList<>()), Json.parse("{\"ok\":true}"));
        File db = File.createTempFile("jwpub", ".db");
        try {
            String m = JwPub.read(Files.newInputStream(Paths.get(dir, "jwpub-vzor.jwpub")), db);
            if (!m.startsWith("{\"ok\":true") || !new String(Files.readAllBytes(db.toPath()), StandardCharsets.ISO_8859_1).startsWith("SQLite format 3")) throw new AssertionError("databáze: " + m);
            m = JwPub.read(new ByteArrayInputStream(zip("contents", "x", "manifest.json", "{\"publication\":{\"title\":\"A\",\"symbol\":\"a\"}}")), db);
            if (db.length() > 0 && m.startsWith("{\"ok\":true")) throw new AssertionError("stará databáze zůstala");
        } finally {
            db.delete();
        }
    }

    public static void main(String[] a) throws Exception {
        List<?> cases = (List<?>) Json.parse(new String(Files.readAllBytes(Paths.get(a[0])), StandardCharsets.UTF_8));
        for (Object o : cases) {
            Map<?, ?> m = (Map<?, ?>) o;
            same((String) m.get("nazev"), JwPub.read(new ByteArrayInputStream(zip("contents", "x", "manifest.json", (String) m.get("manifest")))), m.get("vysledek"));
        }
        Object bad = Json.parse("{\"ok\":false,\"chyba\":\"Soubor není publikace .jwpub.\"}");
        same("bez manifestu", JwPub.read(new ByteArrayInputStream(zip("contents", "x"))), bad);
        same("není zip", JwPub.read(new ByteArrayInputStream(new byte[]{1, 2, 3})), bad);
        same("velký manifest", JwPub.read(new ByteArrayInputStream(zip("manifest.json", " ".repeat(JwPub.MAX_MANIFEST + 1)))), bad);
        same("json", JsonFeed.parse("\uFEFF{\"a\":[1,\"ž\"]}".getBytes(StandardCharsets.UTF_8)), Json.parse("{\"ok\":true,\"data\":{\"a\":[1,\"ž\"]}}"));
        for (byte[] x : new byte[][]{{}, "<html>".getBytes(), {'"', (byte) 0xff, '"'}}) {
            same("neplatný json", JsonFeed.parse(x), Json.parse("{\"ok\":false,\"chyba\":\"Odpověď není platný JSON.\"}"));
        }
        articles(new File(a[0]).getParent());
        // Skutečné soubory .jwpub (nepovinné): vypíše, co z nich doplněk dostane, a velikost vytažené databáze.
        for (int i = 1; i < a.length; i++) {
            File db = File.createTempFile("jwpub", ".db");
            try {
                System.out.println(JwPub.read(Files.newInputStream(Paths.get(a[i])), db) + " db " + db.length() + " " + a[i]);
            } finally {
                db.delete();
            }
        }
        System.out.println("JwPub: " + cases.size() + " případů OK");
    }
}
