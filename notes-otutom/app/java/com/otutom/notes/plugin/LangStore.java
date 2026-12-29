package com.otutom.notes.plugin;

import com.otutom.notes.core.Json;
import com.otutom.notes.core.Lang;

import java.io.File;
import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.StandardCopyOption;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.List;
import java.util.Map;

/**
 * Jazyk aplikace (stejně LangStore.cs). Čeština je v kódu, angličtina je součástí aplikace, další jazyky jsou podepsané
 * balíčky .notesplugin s údajem „jazyk“ a souborem jazyk.json. Balíček nemá kód ani oprávnění a mezi doplňky se neukazuje.
 */
public final class LangStore {
    public static final String SYSTEM = "", CS = "cs", EN = "en";
    public static final String FILE = "jazyk.json";
    /** Balíčky, které na webu opravdu jsou (stejně LangStore.cs). Doplnit až s nahraným balíčkem, jinak odkaz nikam nevede. */
    private static final List<String> READY = Arrays.asList("da", "de", "es", "fr", "it", "nl", "no", "pl", "pt", "ro", "sk", "fi", "sv");
    /** Kód a název v tom jazyce. */
    private static final String[][] NAMES = {{"da", "Dansk"}, {"de", "Deutsch"}, {"es", "Español"}, {"fr", "Français"},
            {"it", "Italiano"}, {"nl", "Nederlands"}, {"no", "Norsk"}, {"pl", "Polski"}, {"pt", "Português"}, {"ro", "Română"},
            {"sk", "Slovenčina"}, {"fi", "Suomi"}, {"sv", "Svenska"}};

    /** Texty jazyka přibaleného v aplikaci. */
    public interface Bundled { byte[] read(String code) throws IOException; }

    private final File dir;
    private final Bundled bundled;

    public LangStore(File dir) { this(dir, null); }

    public LangStore(File dir, Bundled bundled) {
        this.dir = dir;
        this.bundled = bundled;
    }

    /** Přibalené jsou právě všechny hotové jazyky, balíček se pro ně nestahuje. */
    private boolean inside(String code) { return bundled != null && READY.contains(code); }

    public static String url(String code) { return "https://notes.otutom.com/jazyky/" + code + PluginPackage.EXTENSION; }

    /** Název jazyka v něm samém, null = neznámý. */
    public static String name(String code) {
        if (CS.equals(code)) return "Čeština";
        if (EN.equals(code)) return "English";
        for (String[] w : NAMES) if (w[0].equals(code)) return w[1];
        return null;
    }

    public static List<String> onWeb() {
        List<String> out = new ArrayList<>();
        for (String[] w : NAMES) if (READY.contains(w[0])) out.add(w[0]);
        return out;
    }

    /** Kód jazyka systému tak, jak ho používají balíčky. */
    public static String system(String tag) {
        String c = tag == null ? "" : tag.toLowerCase(java.util.Locale.ROOT).split("[-_]")[0];
        return c.equals("nb") || c.equals("nn") ? "no" : c;
    }

    /** Který jazyk opravdu použít. Bez balíčku má slovenský systém češtinu, ostatní angličtinu. */
    public String resolve(String choice, String systemTag) {
        if (available(choice)) return choice;
        String s = system(systemTag);
        return available(s) ? s : s.equals("sk") ? CS : EN;
    }

    private boolean available(String code) { return CS.equals(code) || EN.equals(code) || installed(code); }

    public boolean installed(String code) { return inside(code) || validCode(code) && file(code).isFile(); }

    public List<String> installed() {
        List<String> out = bundled == null ? new ArrayList<>() : onWeb();
        String[] names = dir.list();
        if (names == null) return out;
        Arrays.sort(names);
        for (String n : names) if (n.endsWith(".json") && !inside(n.substring(0, n.length() - 5)) && validCode(n.substring(0, n.length() - 5))) out.add(n.substring(0, n.length() - 5));
        return out;
    }

    /** Verze nainstalovaného balíčku, null = není nebo je jazyk přibalený. */
    public String version(String code) {
        try {
            Object v = !inside(code) && installed(code) ? ((Map<?, ?>) Json.parse(text(code))).get("verze") : null;
            return v instanceof String ? (String) v : null;
        } catch (IOException | RuntimeException e) {
            return null;
        }
    }

    /** Uloží ověřený balíček a vrátí kód jazyka. */
    public String install(PluginPackage p, String appVersion) throws IOException {
        if (p.language == null) throw new IOException(Lang.t("Soubor není jazykový balíček"));
        if (PluginPackage.compareVersions(appVersion, p.minApp) < 0) {
            throw new IOException(Lang.t("Jazyk potřebuje Notes OtuTom {0} nebo novější", p.minApp));
        }
        byte[] data = p.file(FILE);
        if (data == null) throw new IOException(Lang.t("V balíčku chybí {0}", FILE));
        if (!p.language.equals(Lang.check(PluginPackage.utf8(data)))) throw new IOException(Lang.t("Soubor není jazykový balíček"));
        Files.createDirectories(dir.toPath());
        File tmp = new File(dir, p.language + ".tmp");
        Files.write(tmp.toPath(), data);
        Files.move(tmp.toPath(), file(p.language).toPath(), StandardCopyOption.REPLACE_EXISTING, StandardCopyOption.ATOMIC_MOVE);
        return p.language;
    }

    /** Přepne texty aplikace. Poškozený balíček nesmí aplikaci zastavit: zůstane angličtina. */
    public void apply(String code, String english) throws IOException {
        if (CS.equals(code)) {
            Lang.load(null, null);
            return;
        }
        if (!EN.equals(code)) {
            try {
                Lang.load(text(code), english);
                return;
            } catch (IOException | RuntimeException e) {
                Lang.load(english, null);
                throw new IOException("jazyk " + code, e);
            }
        }
        Lang.load(english, null);
    }

    private String text(String code) throws IOException { return PluginPackage.utf8(inside(code) ? bundled.read(code) : Files.readAllBytes(file(code).toPath())); }

    private File file(String code) { return new File(dir, code + ".json"); }

    static boolean validCode(String c) { return c != null && c.matches("[a-z]{2,3}(-[a-z0-9]{2,8})?"); }
}
