package com.otutom.notes.plugin;

import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.Paths;
import java.util.Arrays;
import java.util.Base64;
import java.util.List;
import java.util.Map;
import java.util.zip.ZipEntry;
import java.util.zip.ZipOutputStream;

import com.otutom.notes.core.Json;

/** Balíčky a správa doplňků v Javě. Argumenty: plugin-manifests.json a plugin-signed.json (společné s C#), pracovní složka, plugin-imports.json. */
public final class PluginStoreTest {
    interface Run { void run() throws Exception; }
    private static int checks;

    static void check(boolean ok, String what) {
        checks++;
        if (!ok) throw new AssertionError(what);
    }

    static void fails(String what, String part, Run r) throws Exception {
        try { r.run(); } catch (IOException e) {
            check(String.valueOf(e.getMessage()).contains(part), what + ": " + e.getMessage());
            return;
        }
        check(false, what + " prošlo");
    }

    static byte[] zip(String... nameAndText) throws IOException {
        ByteArrayOutputStream o = new ByteArrayOutputStream();
        try (ZipOutputStream z = new ZipOutputStream(o)) {
            for (int i = 0; i < nameAndText.length; i += 2) {
                z.putNextEntry(new ZipEntry(nameAndText[i]));
                z.write(nameAndText[i + 1].getBytes(StandardCharsets.UTF_8));
            }
        }
        return o.toByteArray();
    }

    static String manifest(String version, String min, String platform) {
        return "{\"id\":\"con\",\"nazev\":\"Test\",\"verze\":\"" + version + "\",\"autor\":\"A\",\"minAplikace\":\"" + min
                + "\",\"platformy\":[\"" + platform + "\"],\"vstup\":\"main.js\"}";
    }

    static byte[] pkg(String version) throws IOException {
        return zip("doplnek.json", manifest(version, "0.9.10", "android"), "main.js", "// " + version);
    }

    public static void main(String[] a) throws Exception {
        for (Object o : (List<?>) Json.parse(Files.readString(Paths.get(a[0])))) {
            Map<?, ?> m = (Map<?, ?>) o;
            boolean ok = true;
            try { PluginPackage.read(zip("doplnek.json", (String) m.get("manifest"), "main.js", "")); }
            catch (IOException e) { ok = false; }
            check(ok == (Boolean) m.get("ok"), "manifest: " + m.get("nazev"));
        }
        // Překlad názvu (od 0.9.53): jazyk aplikace, pak angličtina, pak původní; name se nemění, porovnává se s ním mezi zařízeními.
        PluginPackage tr = PluginPackage.read(zip("doplnek.json", manifest("1", "0.9.10", "android").replace("\"vstup\"",
                "\"sekce\":{\"nazev\":\"Sekce\"},\"preklady\":{\"en\":{\"nazev\":\"Exam\",\"sekce\":\"Section\"},\"de\":{\"nazev\":\"Probe\"}},\"vstup\""), "main.js", ""));
        check(tr.title().equals("Test") && tr.sectionTitle().equals("Sekce"), "čeština");
        com.otutom.notes.core.Lang.load("{\"kod\":\"de\",\"texty\":{}}", null);
        check(tr.title().equals("Probe") && tr.sectionTitle().equals("Section") && tr.name.equals("Test"), "němčina, sekce anglicky");
        com.otutom.notes.core.Lang.load("{\"kod\":\"pl\",\"texty\":{}}", null);
        check(tr.title().equals("Exam") && PluginPackage.read(pkg("1")).title().equals("Test"), "bez překladu");
        com.otutom.notes.core.Lang.load(null, null);
        Map<?, ?> signed = (Map<?, ?>) Json.parse(Files.readString(Paths.get(a[1])));
        for (Object o : (List<?>) signed.get("balicky")) {
            Map<?, ?> m = (Map<?, ?>) o;
            String got;
            try {
                got = PluginPackage.read(Base64.getDecoder().decode((String) m.get("zip")),
                        (String) signed.get("klic")).byAuthor ? "autor" : "cizi";
            } catch (IOException e) { got = "chyba"; }
            check(got.equals(m.get("stav")), "podpis: " + m.get("nazev") + " = " + got);
        }
        Map<?, ?> imports = (Map<?, ?>) Json.parse(Files.readString(Paths.get(a[3])));
        PluginPackage target = PluginPackage.read(zip("doplnek.json", (String) imports.get("manifest"), "main.js", ""));
        for (Object o : (List<?>) imports.get("pripady")) {
            Map<?, ?> m = (Map<?, ?>) o;
            String got;
            try {
                got = "ok " + PluginImport.read(((String) m.get("soubor")).getBytes(StandardCharsets.UTF_8), target).size();
            } catch (IOException e) { got = e.getMessage(); }
            check(got.equals(m.get("vysledek")), "data: " + m.get("nazev") + " = " + got);
        }
        fails("velká hodnota", "velká", () -> PluginImport.read(("{\"format\":\"notes-plugin-data/1\",\"plugin\":\"jan.lide\",\"records\":"
                + "[{\"collection\":\"osoby\",\"key\":\"a\",\"json\":\"" + "1".repeat(180_001) + "\"}]}").getBytes(), target));
        fails("velký soubor", "velký", () -> PluginImport.read(new byte[PluginImport.MAX_FILE + 1], target));
        byte[] other = Base64.getDecoder().decode((String) ((Map<?, ?>) ((List<?>) signed.get("balicky")).get(0)).get("zip"));
        fails("podpis jiným klíčem", "nesouhlasí", () -> PluginPackage.read(other));
        String good = manifest("1", "0.9.10", "android");
        for (String n : new String[]{"../x", "/x", "a//b", "a\\b", "A.js", "a/../b", ".x", "c:x"}) {
            fails("cesta " + n, "název", () -> PluginPackage.read(zip("doplnek.json", good, "main.js", "", n, "")));
        }
        fails("není zip", "chybí", () -> PluginPackage.read(new byte[]{1, 2, 3}));
        fails("bomba", "velký", () -> PluginPackage.read(zip("doplnek.json", good, "main.js", "a".repeat(10_000_001))));
        String[] many = new String[404];
        for (int i = 0; i < 202; i++) { many[2 * i] = "f" + i; many[2 * i + 1] = ""; }
        fails("moc souborů", "mnoho", () -> PluginPackage.read(zip(many)));
        check(PluginPackage.compareVersions("0.9.10", "0.9.9") > 0 && PluginPackage.compareVersions("1.0", "1") == 0
                && PluginPackage.compareVersions("0.9.10-lite", "0.9.10") == 0, "verze");

        File dir = new File(a[2], "doplnky");
        PluginStore s = new PluginStore(dir, "0.9.10", "android");
        check(s.list().isEmpty(), "prázdno");
        fails("platforma", "zařízení", () -> s.install(zip("doplnek.json", manifest("1", "0.9.10", "windows"), "main.js", "")));
        fails("stará aplikace", "0.9.11", () -> s.install(zip("doplnek.json", manifest("1", "0.9.11", "android"), "main.js", "")));
        check(s.list().isEmpty(), "odmítnuté se neuloží");
        PluginStore.Installed p = s.install(pkg("1.9"));
        check(p.enabled && p.spaceId.matches("[0-9a-f]{32}"), "instalace");
        s.setEnabled("con", false);
        check(s.install(pkg("1.10")).spaceId.equals(p.spaceId), "aktualizace drží prostor");
        PluginStore.Installed q = new PluginStore(dir, "0.9.10", "android").list().get(0);
        check(!q.enabled && q.pkg.version.equals("1.10") && Arrays.equals(q.pkg.file("main.js"), "// 1.10".getBytes()), "po restartu");
        fails("starší verze", "novější", () -> s.install(pkg("1.9")));
        s.setLocal("con", "k", "\"ž\"");
        s.setLocal("con", "x", "1");
        s.setLocal("con", "x", null);
        s.uninstall("con", false);
        if (!"\"ž\"".equals(s.getLocal("con", "k")) || s.getLocal("con", "x") != null) throw new AssertionError("místní hodnoty");
        check(s.get("con") == null, "odinstalace");
        fails("zapnout neexistující", "není", () -> s.setEnabled("con", true));
        p = s.install(pkg("1.9"));
        check(p.enabled && p.spaceId.equals(q.spaceId), "data se po instalaci najdou");
        String shared = "ab".repeat(16);
        s.setSpace("con", shared);
        check(s.get("con").spaceId.equals(shared), "jiný prostor");
        fails("neplatný prostor", "prostor", () -> s.setSpace("con", "x"));
        Path state = new File(dir, "p-con.json").toPath();
        byte[] saved = Files.readAllBytes(state);
        Files.write(state, new byte[0]);
        check(s.get("con") == null, "poškozený stav");
        fails("poškozený stav se nepřepíše", "", () -> s.install(pkg("2")));
        Files.write(state, saved);
        s.uninstall("con", true);
        if (s.getLocal("con", "k") != null) throw new AssertionError("místní hodnoty po smazání dat");
        check(dir.list().length == 0, "nic nezbylo");
        check(!s.install(pkg("1")).spaceId.equals(shared), "nový prostor");
        System.out.println("PluginStoreTest: " + checks + " kontrol OK");
    }
}
