package com.otutom.notes.plugin;

import com.otutom.notes.core.Crypto;
import com.otutom.notes.core.Lang;

import java.io.File;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.Paths;
import java.security.KeyPair;
import java.security.interfaces.ECPrivateKey;
import java.security.interfaces.ECPublicKey;
import java.util.Arrays;
import java.util.TreeMap;

/** Jazyky: výběr podle systému, podepsaný balíček, poškozený soubor (stejně LangStoreTests.cs). Argument: vestavěná angličtina. */
public final class LangStoreTest {
    private static KeyPair key;

    private static byte[] pack(String id, String lang, String min, String json) throws Exception {
        String m = "{\"id\":\"" + id + "\",\"nazev\":\"Deutsch\",\"verze\":\"0.9.49\",\"autor\":\"A\",\"minAplikace\":\"" + min
                + "\",\"platformy\":[\"android\",\"windows\"],\"jazyk\":\"" + lang + "\",\"vstup\":\"jazyk.json\"}";
        TreeMap<String, byte[]> f = new TreeMap<>();
        f.put("doplnek.json", m.getBytes(StandardCharsets.UTF_8));
        f.put("jazyk.json", json.getBytes(StandardCharsets.UTF_8));
        byte[] sig = Crypto.sign((ECPrivateKey) key.getPrivate(), PluginPackage.signedData(f));
        java.io.ByteArrayOutputStream o = new java.io.ByteArrayOutputStream();
        try (java.util.zip.ZipOutputStream z = new java.util.zip.ZipOutputStream(o)) {
            f.put("podpis", sig);
            for (java.util.Map.Entry<String, byte[]> e : f.entrySet()) {
                z.putNextEntry(new java.util.zip.ZipEntry(e.getKey()));
                z.write(e.getValue());
            }
        }
        return o.toByteArray();
    }

    private static PluginPackage read(byte[] zip) throws Exception {
        return PluginPackage.read(zip, Crypto.hex(Crypto.encodePublic((ECPublicKey) key.getPublic())));
    }

    public static void main(String[] a) throws Exception {
        key = Crypto.generateKeyPair();
        Path dir = Files.createTempDirectory("jazyky");
        try {
            String en = new String(Files.readAllBytes(Paths.get(a[0])), StandardCharsets.UTF_8);
            LangStore s = new LangStore(new File(dir.toFile(), "j"));
            PluginStoreTest.check(s.resolve("", "cs-CZ").equals("cs") && s.resolve("", "sk-SK").equals("cs") && s.resolve("", "de-AT").equals("en")
                    && s.resolve("de", "cs").equals("cs") && s.resolve("en", "cs").equals("en"), "výběr bez balíčků");
            PluginStoreTest.check(LangStore.system("nb-NO").equals("no") && LangStore.system("pt_BR").equals("pt") && LangStore.system(null).isEmpty(), "kód systému");
            PluginStoreTest.check(LangStore.onWeb().equals(Arrays.asList("da", "de", "es", "fr", "it", "nl", "no", "pl", "pt", "ro", "sk", "fi", "sv")) && "Svenska".equals(LangStore.name("sv")), "nabídka jen hotových");
            String de = "{\"kod\":\"de\",\"nazev\":\"Deutsch\",\"verze\":\"0.9.49\",\"texty\":{\"Zpět\":\"Zurück\"}}";
            PluginPackage p = read(pack("otutom.jazyk.de", "de", "0.9.49", de));
            PluginStoreTest.fails("starší aplikace", "0.9.49", () -> s.install(p, "0.9.48"));
            PluginStoreTest.check(s.install(p, "0.9.49").equals("de") && s.installed().equals(Arrays.asList("de")) && "0.9.49".equals(s.version("de")), "instalace");
            PluginStoreTest.check(s.resolve("", "de-AT").equals("de") && s.resolve("cs", "de").equals("cs"), "výběr s balíčkem");
            s.apply("de", en);
            PluginStoreTest.check(Lang.t("Zpět").equals("Zurück") && Lang.t("Zavřít").equals("Close"), "němčina a záložní angličtina");
            PluginStoreTest.fails("jiný kód uvnitř", "language pack", () -> s.install(read(pack("otutom.jazyk.de", "de", "0.9.49", de.replace("\"de\"", "\"fr\""))), "0.9.49"));
            PluginStoreTest.fails("cizí id", "jazyk", () -> read(pack("otutom.neco", "de", "0.9.49", de)));
            Files.write(new File(dir.toFile(), "j/de.json").toPath(), new byte[]{'{'});
            PluginStoreTest.fails("poškozený soubor", "jazyk de", () -> s.apply("de", en));
            PluginStoreTest.check(Lang.code().equals("en") && Lang.t("Zavřít").equals("Close") && s.version("de") == null, "po poškození angličtina");
            s.apply("cs", en);
            PluginStoreTest.check(Lang.t("Zavřít").equals("Zavřít"), "čeština");
        } finally {
            try (java.util.stream.Stream<Path> w = Files.walk(dir)) {
                w.sorted(java.util.Comparator.reverseOrder()).forEach(x -> x.toFile().delete());
            }
        }
        System.out.println("Jazyky OK");
    }
}
