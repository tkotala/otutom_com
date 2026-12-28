package com.otutom.notes.plugin;

import com.otutom.notes.core.Lang;
import java.io.File;
import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.StandardCopyOption;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;
import java.util.Map;
import java.util.TreeMap;

import com.otutom.notes.core.Crypto;
import com.otutom.notes.core.Json;

/**
 * Nainstalované doplňky. Balíček se nerozbaluje, zůstává jako jeden ověřený soubor;
 * vedle něj je stav (zapnuto, prostor dat). Stav přežije odinstalaci bez smazání dat,
 * aby se data po nové instalaci znovu našla.
 */
public final class PluginStore {
    public static final class Installed {
        public final PluginPackage pkg;
        public final boolean enabled;
        public final String spaceId;

        Installed(PluginPackage pkg, boolean enabled, String spaceId) {
            this.pkg = pkg;
            this.enabled = enabled;
            this.spaceId = spaceId;
        }
    }

    static final int MAX_LOCAL = 1_000_000;
    private final File dir;
    private final String appVersion;
    private final String platform;

    public PluginStore(File dir, String appVersion, String platform) {
        this.dir = dir;
        this.appVersion = appVersion;
        this.platform = platform;
    }

    /** Ověří balíček i to, zda ho lze nainstalovat; nic neukládá (podklad pro dialog). */
    public synchronized PluginPackage inspect(byte[] zip) throws IOException {
        PluginPackage p = PluginPackage.read(zip);
        if (p.language != null) throw new IOException(Lang.t("Jazykový balíček otevřete samostatně"));
        if (!p.platforms.contains(platform)) throw new IOException(Lang.t("Doplněk není pro toto zařízení"));
        if (PluginPackage.compareVersions(appVersion, p.minApp) < 0) {
            throw new IOException(Lang.t("Doplněk potřebuje Notes OtuTom {0} nebo novější", p.minApp));
        }
        Installed old = get(p.id);
        if (old != null && PluginPackage.compareVersions(p.version, old.pkg.version) < 0) {
            throw new IOException(Lang.t("Je nainstalovaná novější verze {0}", old.pkg.version));
        }
        return p;
    }

    /** Nainstaluje nebo aktualizuje. Nový doplněk je zapnutý, aktualizace stav nemění. */
    public synchronized Installed install(byte[] zip) throws IOException {
        PluginPackage p = inspect(zip);
        boolean update = packageFile(p.id).isFile();
        Object[] st = state(p.id);
        boolean enabled = !update || (Boolean) st[0];
        String space = st[1] == null ? Crypto.hex(Crypto.random(16)) : (String) st[1];
        saveState(p.id, enabled, space);
        write(packageFile(p.id), zip);
        return new Installed(p, enabled, space);
    }

    /** Nainstalovaný doplněk, null = není nebo je balíček poškozený. */
    public synchronized Installed get(String id) {
        if (!validId(id) || !packageFile(id).isFile()) return null;
        try {
            PluginPackage p = PluginPackage.read(Files.readAllBytes(packageFile(id).toPath()));
            Object[] st = state(id);
            if (!p.id.equals(id) || st[1] == null) return null;
            return new Installed(p, (Boolean) st[0], (String) st[1]);
        } catch (IOException e) {
            return null;
        }
    }

    /** Balíček nainstalovaného doplňku tak, jak přišel (i s podpisem autora). */
    public synchronized byte[] packageBytes(String id) throws IOException {
        require(id);
        return Files.readAllBytes(packageFile(id).toPath());
    }

    public synchronized List<Installed> list() {
        List<Installed> out = new ArrayList<>();
        String[] names = dir.list();
        if (names == null) return out;
        List<String> ids = new ArrayList<>();
        for (String n : names) {
            if (n.startsWith("p-") && n.endsWith(".notesplugin")) ids.add(n.substring(2, n.length() - 12));
        }
        Collections.sort(ids);
        for (String id : ids) {
            Installed p = get(id);
            if (p != null) out.add(p);
        }
        return out;
    }

    public synchronized void setEnabled(String id, boolean enabled) throws IOException {
        saveState(id, enabled, require(id).spaceId);
    }

    /** Přepne doplněk na jiný prostor dat (například sdílený někým jiným). */
    public synchronized void setSpace(String id, String spaceId) throws IOException {
        if (spaceId == null || !spaceId.matches("[0-9a-f]{32}")) throw new IOException(Lang.t("Neplatný prostor doplňku"));
        saveState(id, require(id).enabled, spaceId);
    }

    /** Odebere balíček; forgetData zapomene i prostor (záznamy v databázi maže volající). */
    public synchronized void uninstall(String id, boolean forgetData) throws IOException {
        if (!validId(id)) throw new IOException(Lang.t("Neplatné id doplňku"));
        Files.deleteIfExists(packageFile(id).toPath());
        if (!forgetData) return;
        Files.deleteIfExists(stateFile(id).toPath());
        Files.deleteIfExists(localFile(id).toPath());
    }

    /** Místní hodnota doplňku (JSON), null = není. Nesdílí se. */
    public synchronized String getLocal(String id, String key) {
        return (String) localValues(id).get(key);
    }

    /** json null = smazat. */
    public synchronized void setLocal(String id, String key, String json) throws IOException {
        if (!validId(id)) throw new IOException(Lang.t("Neplatné id doplňku"));
        Map<String, Object> m = localValues(id);
        if (json == null) m.remove(key);
        else m.put(key, json);
        StringBuilder b = new StringBuilder("{");
        for (Map.Entry<String, Object> e : m.entrySet()) {
            if (b.length() > 1) b.append(',');
            b.append(Json.quote(e.getKey())).append(':').append(Json.quote((String) e.getValue()));
        }
        byte[] data = Crypto.utf8(b.append('}').toString());
        if (data.length > MAX_LOCAL) throw new IOException(Lang.t("Místní úložiště doplňku je plné"));
        write(localFile(id), data);
    }

    /** Jen pomocné hodnoty: nečitelný soubor se bere jako prázdný. */
    private Map<String, Object> localValues(String id) {
        Map<String, Object> out = new TreeMap<>();
        if (!validId(id) || !localFile(id).isFile()) return out;
        try {
            Object o = Json.parse(PluginPackage.utf8(Files.readAllBytes(localFile(id).toPath())));
            if (o instanceof Map) {
                for (Map.Entry<?, ?> e : ((Map<?, ?>) o).entrySet()) {
                    if (e.getValue() instanceof String) out.put((String) e.getKey(), e.getValue());
                }
            }
        } catch (IOException e) {
            out.clear();
        }
        return out;
    }

    private Installed require(String id) throws IOException {
        Installed p = get(id);
        if (p == null) throw new IOException(Lang.t("Doplněk není nainstalovaný"));
        return p;
    }

    private static boolean validId(String id) {
        return id != null && id.matches("[a-z0-9][a-z0-9.-]{0,63}");
    }

    // Předpona kvůli názvům, které si Windows vyhrazuje (con, nul…).
    private File packageFile(String id) { return new File(dir, "p-" + id + ".notesplugin"); }
    private File stateFile(String id) { return new File(dir, "p-" + id + ".json"); }
    private File localFile(String id) { return new File(dir, "p-" + id + ".mistni"); }

    /** {zapnuto, prostor}; bez souboru {false, null}. Poškozený stav je chyba, aby se data neztratila z dohledu. */
    private Object[] state(String id) throws IOException {
        File f = stateFile(id);
        if (!f.isFile()) return new Object[]{false, null};
        Object o = Json.parse(PluginPackage.utf8(Files.readAllBytes(f.toPath())));
        if (o instanceof Map) {
            Object on = ((Map<?, ?>) o).get("zapnuto"), space = ((Map<?, ?>) o).get("prostor");
            if (on instanceof Boolean && space instanceof String && ((String) space).matches("[0-9a-f]{32}")) {
                return new Object[]{on, space};
            }
        }
        throw new IOException(Lang.t("Poškozený stav doplňku {0}", id));
    }

    private void saveState(String id, boolean enabled, String space) throws IOException {
        write(stateFile(id), Crypto.utf8("{\"zapnuto\":" + enabled + ",\"prostor\":" + Json.quote(space) + "}"));
    }

    private void write(File target, byte[] data) throws IOException {
        Files.createDirectories(dir.toPath());
        File tmp = new File(dir, target.getName() + ".tmp");
        Files.write(tmp.toPath(), data);
        Files.move(tmp.toPath(), target.toPath(), StandardCopyOption.REPLACE_EXISTING, StandardCopyOption.ATOMIC_MOVE);
    }
}
