package com.otutom.notes.plugin;

import java.io.ByteArrayInputStream;
import java.io.ByteArrayOutputStream;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Paths;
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
        // Skutečné soubory .jwpub (nepovinné): vypíše, co z nich doplněk dostane.
        for (int i = 1; i < a.length; i++) System.out.println(JwPub.read(Files.newInputStream(Paths.get(a[i]))));
        System.out.println("JwPub: " + cases.size() + " případů OK");
    }
}
