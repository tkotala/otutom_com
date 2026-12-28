package com.otutom.notes;

import com.otutom.notes.core.MenuLayout;
import android.content.Context;
import android.content.SharedPreferences;
import android.content.res.Configuration;

import java.util.ArrayList;
import java.util.List;
import java.util.Locale;

public final class Prefs {
    private static final String FILE = "vatra";
    private static final String K_NAME = "name";
    private static final String K_ID = "identity_id";
    private static final String K_PUB = "identity_pub";
    private static final String K_PRIV = "identity_priv";
    private static final String K_ONBOARDED = "onboarded";
    private static final String K_LAN = "lan_enabled";
    private static final String K_BT = "bt_enabled";
    private static final String K_ECO = "eco";
    private static final String K_SERVICE = "service_enabled";
    private static final String K_TAILSCALE = "tailscale_host";
    private static final String K_CUSTOM_ADDRESSES = "custom_addresses";
    private static final String K_CUSTOM_MIGRATED = "custom_addresses_migrated";
    private static final String K_LOG_ROOT = "log_root";
    private static final String K_DIAGNOSTICS = "diagnostics_enabled";
    private static final String K_PLAIN = "identity_plain";
    private static final String K_START = "start_screen";
    private static final String K_LAST_TAB = "last_tab";
    private static final String K_MENU_ORDER = "menu_poradi";
    private static final String K_MENU_HIDDEN = "menu_skryte";
    private static final String K_START_KEY = "uvod";
    private static final String K_LAST_KEY = "posledni_sekce";
    private static final String K_FONT = "font_percent";
    private static final String K_THEME = "theme";
    private static final String K_LANG = "lang", K_LANG_OFFER = "lang_offer";
    private static final String K_LIMIT_IMAGE = "attachment_limit_image";
    private static final String K_LIMIT_FILE = "attachment_limit_file";
    private static final String K_NOTE_FONT = "note_font_sp";
    private static final String K_NOTE_HEADING_STEP = "note_heading_step";
    private static final String K_NOTE_HEADING_SPACE = "note_heading_space";
    private static final String K_NOTE_BLOCK_SPACE = "note_block_space";
    private static final String K_NOTES_ALPHA = "notes_alphabetical";
    private static final String K_NOTES_GRID = "notes_grid";
    public static final int DEFAULT_NOTE_FONT = 16;
    public static final int DEFAULT_NOTE_HEADING_STEP = 4;
    public static final int DEFAULT_NOTE_HEADING_SPACE = 12;
    public static final int DEFAULT_NOTE_BLOCK_SPACE = 8;
    public static final String THEME_LIGHT = "light";
    public static final String THEME_DARK = "dark";
    public static final String THEME_SYSTEM = "system";
    private static final int MAX_CUSTOM_ADDRESSES = 20;
    public static final String DEFAULT_LOG_ROOT = "Quick Share/Logy";
    /** Ruční strop příloh lze nastavit od 10 kB do technického maxima protokolu. */
    public static final int MIN_ATTACHMENT_LIMIT = 10_000;
    public static final int MAX_ATTACHMENT_LIMIT =
            com.otutom.notes.core.Protocol.MAX_ATTACHMENT_SETTING;
    public static final int DEFAULT_IMAGE_LIMIT =
            com.otutom.notes.core.Protocol.DEFAULT_ATTACHMENT_LIMIT;
    public static final int DEFAULT_FILE_LIMIT =
            com.otutom.notes.core.Protocol.DEFAULT_ATTACHMENT_LIMIT;

    private final SharedPreferences sp;
    private final Context ctx;

    public Prefs(Context ctx) {
        this.ctx = ctx.getApplicationContext();
        sp = this.ctx.getSharedPreferences(FILE, Context.MODE_PRIVATE);
    }

    public SharedPreferences raw() { return sp; }

    public String name() { return sp.getString(K_NAME, ""); }
    public void setName(String name) { sp.edit().putString(K_NAME, name).apply(); }
    public boolean onboarded() { return sp.getBoolean(K_ONBOARDED, false) && getIdentityId() != null; }
    public void setOnboarded(boolean b) { sp.edit().putBoolean(K_ONBOARDED, b).apply(); }

    public boolean lanEnabled() { return sp.getBoolean(K_LAN, true); }
    public void setLanEnabled(boolean b) { sp.edit().putBoolean(K_LAN, b).apply(); }
    public boolean btEnabled() { return sp.getBoolean(K_BT, true); }
    public void setBtEnabled(boolean b) { sp.edit().putBoolean(K_BT, b).apply(); }
    public boolean eco() { return sp.getBoolean(K_ECO, true); }
    public void setEco(boolean b) { sp.edit().putBoolean(K_ECO, b).apply(); }
    public boolean serviceEnabled() { return sp.getBoolean(K_SERVICE, true); }
    public void setServiceEnabled(boolean b) { sp.edit().putBoolean(K_SERVICE, b).apply(); }
    /**
     * Vlastní adresy tohoto zařízení (Tailscale hostname, IP, případně host:port).
     * Posílají se v pozvánkách a při spojení se zkoušejí přednostně.
     */
    public List<String> customAddresses() {
        List<String> out = new ArrayList<>();
        String raw = sp.getString(K_CUSTOM_ADDRESSES, null);
        if (raw == null) {
            // Migrace původního jednoho pole.
            String legacy = sp.getString(K_TAILSCALE, "");
            if (legacy != null && !legacy.trim().isEmpty()) out.add(legacy.trim());
            return out;
        }
        for (String line : raw.split("\\n")) {
            String s = line.trim();
            if (!s.isEmpty() && !containsIgnoreCase(out, s)) out.add(s);
        }
        return out;
    }

    public String lastNotebook() {
        return sp.getString("last_notebook", null);
    }

    public void setLastNotebook(String id) {
        sp.edit().putString("last_notebook", id).apply();
    }

    /** Noční klid (QuietHours): pravidla „dny HH:MM-HH:MM“ oddělená „;“. */
    public String quietHours() { return sp.getString("quiet_hours", ""); }
    public void setQuietHours(String v) { sp.edit().putString("quiet_hours", v).apply(); }

    /** Tlačítka po přejetí úkolu (TaskSwipe): jména akcí oddělená mezerou. */
    public String taskSwipe(String key, String def) { return sp.getString("task_swipe_" + key, def); }
    public void setTaskSwipe(String key, String v) { sp.edit().putString("task_swipe_" + key, v).apply(); }

    /** Otevřený projekt úkolů, "" = Agenda. */
    public String tasksProject() { return sp.getString("tasks_project", ""); }
    public void setTasksProject(String space) { sp.edit().putString("tasks_project", space).apply(); }
    /** Projekt v pilulce vedle Agendy. */
    /** Na telefonu je menu připíchnuté jako pruh ikon vlevo. */
    public boolean menuRail() { return sp.getBoolean("menu_rail", true); }
    public void setMenuRail(boolean on) { sp.edit().putBoolean("menu_rail", on).apply(); }

    public String tasksLastProject() { return sp.getString("tasks_last_project", tasksProject()); }
    public void setTasksLastProject(String space) { sp.edit().putString("tasks_last_project", space).apply(); }
    public java.util.Set<String> tasksFolded() { return sp.getStringSet("tasks_folded", java.util.Collections.emptySet()); }
    public void setTasksFolded(java.util.Set<String> ids) { sp.edit().putStringSet("tasks_folded", new java.util.HashSet<>(ids)).apply(); }
    /** Do kdy už se na úkoly upozornilo. */
    public long taskReminded() { return sp.getLong("task_reminded", 0); }
    public void setTaskReminded(long at) { sp.edit().putLong("task_reminded", at).apply(); }

    /** Doplněk při posledním běhu nabídl vlastní nastavení (notes.settings, od 0.9.25). */
    public boolean pluginHasSettings(String id) { return sp.getBoolean("plugin_settings_" + id, false); }
    public void setPluginHasSettings(String id, boolean has) { sp.edit().putBoolean("plugin_settings_" + id, has).apply(); }

    /** Členové („skupina:zařízení“), kterým je po importu zpráv ještě potřeba dodat historii skupiny. */
    public synchronized java.util.Set<String> historyDebts() {
        return new java.util.HashSet<>(sp.getStringSet("history_debts", java.util.Collections.emptySet()));
    }
    public synchronized void setHistoryDebt(String key, boolean owed) {
        java.util.Set<String> s = historyDebts();
        if (owed ? s.add(key) : s.remove(key)) sp.edit().putStringSet("history_debts", s).apply();
    }

    /** Jednorázové příznaky (migrace, úklidy). */
    public boolean flag(String key) {
        return sp.getBoolean("flag_" + key, false);
    }

    public void setFlag(String key) {
        sp.edit().putBoolean("flag_" + key, true).apply();
    }

    public boolean customAddressesMigrated() {
        return sp.getBoolean(K_CUSTOM_MIGRATED, false);
    }

    public void setCustomAddressesMigrated() {
        sp.edit().putBoolean(K_CUSTOM_MIGRATED, true).apply();
    }

    public boolean addCustomAddress(String address) {
        if (address == null) return false;
        String s = address.trim();
        if (s.isEmpty()) return false;
        List<String> list = customAddresses();
        if (containsIgnoreCase(list, s)) return false;
        if (list.size() >= MAX_CUSTOM_ADDRESSES) return false;
        list.add(s);
        saveCustomAddresses(list);
        return true;
    }

    public void removeCustomAddress(String address) {
        if (address == null) return;
        List<String> list = customAddresses();
        for (int i = list.size() - 1; i >= 0; i--) {
            if (list.get(i).equalsIgnoreCase(address.trim())) list.remove(i);
        }
        saveCustomAddresses(list);
    }

    public void setCustomAddresses(List<String> addresses) {
        List<String> list = new ArrayList<>();
        if (addresses != null) {
            for (String a : addresses) {
                if (a == null) continue;
                String s = a.trim();
                if (!s.isEmpty() && !containsIgnoreCase(list, s)) list.add(s);
                if (list.size() >= MAX_CUSTOM_ADDRESSES) break;
            }
        }
        saveCustomAddresses(list);
    }

    private void saveCustomAddresses(List<String> list) {
        sp.edit().putString(K_CUSTOM_ADDRESSES, String.join("\n", list))
                .remove(K_TAILSCALE).apply();
    }

    private static boolean containsIgnoreCase(List<String> list, String s) {
        for (String x : list) if (x.equalsIgnoreCase(s)) return true;
        return false;
    }

    /** Kompatibilita se starším nastavením – první vlastní adresa. */
    public String tailscaleHost() {
        List<String> list = customAddresses();
        return list.isEmpty() ? "" : list.get(0);
    }

    public void setTailscaleHost(String s) {
        List<String> list = new ArrayList<>();
        if (s != null && !s.trim().isEmpty()) list.add(s.trim());
        setCustomAddresses(list);
    }

    /** Hlavní složka logů v Download (od 0.9.42); podsložku aplikace přidává LogStore. */
    public String logRoot() {
        return sp.getString(K_LOG_ROOT, DEFAULT_LOG_ROOT);
    }

    public void setLogRoot(String dir) {
        String s = dir == null ? "" : dir.trim();
        while (s.startsWith("/")) s = s.substring(1);
        if (s.startsWith("Download/")) s = s.substring(9);
        while (s.endsWith("/")) s = s.substring(0, s.length() - 1);
        if (s.isEmpty() || s.contains("..") || s.contains("\\") || s.length() > 160) s = DEFAULT_LOG_ROOT;
        sp.edit().putString(K_LOG_ROOT, s).apply();
    }

    /** Kolik dnů provozu nechat. */
    public int logDays() { return sp.getInt("log_days", com.otutom.notes.core.LogBook.DAYS); }
    public void setLogDays(int n) { sp.edit().putInt("log_days", n).apply(); }

    /** Ukládat logy (výchozí zapnuto). */
    public boolean diagnosticsEnabled() { return sp.getBoolean(K_DIAGNOSTICS, true); }
    public void setDiagnosticsEnabled(boolean b) {
        sp.edit().putBoolean(K_DIAGNOSTICS, b).apply();
    }

    /** Pořadí položek menu (MenuLayout), prázdné = výchozí. */
    public String menuOrder() { return sp.getString(K_MENU_ORDER, ""); }
    public void setMenuOrder(String v) { sp.edit().putString(K_MENU_ORDER, v).apply(); }
    public String menuHidden() { return sp.getString(K_MENU_HIDDEN, ""); }
    public void setMenuHidden(String v) { sp.edit().putString(K_MENU_HIDDEN, v).apply(); }

    /** Úvodní obrazovka: klíč MenuLayout nebo „posledni“; ze starého čísla 0/1/2 se převede. */
    public String startKey() {
        String v = sp.getString(K_START_KEY, null);
        if (v != null) return v;
        int old = sp.getInt(K_START, 0);
        return old == 1 ? MenuLayout.GROUPS : old == 2 ? MenuLayout.LAST : MenuLayout.DEVICES;
    }
    public void setStartKey(String v) { sp.edit().putString(K_START_KEY, v).apply(); }

    /** Naposledy otevřená obrazovka (klíč MenuLayout). */
    public String lastKey() {
        String v = sp.getString(K_LAST_KEY, null);
        if (v != null) return v;
        return sp.getInt(K_LAST_TAB, 0) == 1 ? MenuLayout.GROUPS : MenuLayout.DEVICES;
    }
    public void setLastKey(String v) {
        if (!v.equals(sp.getString(K_LAST_KEY, null))) sp.edit().putString(K_LAST_KEY, v).apply();
    }

    /** Velikost písma v procentech, po krocích 10 od 80 do 200. */
    public int fontPercent() {
        int v = sp.getInt(K_FONT, 100);
        if (v < 80) v = 80;
        if (v > 200) v = 200;
        return (v / 10) * 10;
    }

    public void setFontPercent(int percent) {
        int v = Math.max(80, Math.min(200, (percent / 10) * 10));
        sp.edit().putInt(K_FONT, v).apply();
    }

    /** Volba vzhledu: light / dark / system (podle systému). */
    public String theme() {
        String t = sp.getString(K_THEME, THEME_SYSTEM);
        if (THEME_LIGHT.equals(t) || THEME_DARK.equals(t)) return t;
        return THEME_SYSTEM;
    }

    public void setTheme(String theme) {
        String t = THEME_DARK.equals(theme) ? THEME_DARK
                : THEME_LIGHT.equals(theme) ? THEME_LIGHT : THEME_SYSTEM;
        sp.edit().putString(K_THEME, t).apply();
    }

    /**
     * Strop pro odesílané obrázky v bajtech. Větší obrázky se automaticky
     * zmenší (JPEG) tak, aby se do stropu vešly.
     */
    public int imageLimit() {
        return clampLimit(sp.getInt(K_LIMIT_IMAGE, DEFAULT_IMAGE_LIMIT));
    }

    public void setImageLimit(int bytes) {
        sp.edit().putInt(K_LIMIT_IMAGE, clampLimit(bytes)).apply();
    }

    /** Strop pro ostatní odesílané přílohy v bajtech. */
    public int fileLimit() {
        return clampLimit(sp.getInt(K_LIMIT_FILE, DEFAULT_FILE_LIMIT));
    }

    public void setFileLimit(int bytes) {
        sp.edit().putInt(K_LIMIT_FILE, clampLimit(bytes)).apply();
    }

    public boolean notesAlphabetical() { return sp.getBoolean(K_NOTES_ALPHA, false); }
    public void setNotesAlphabetical(boolean b) { sp.edit().putBoolean(K_NOTES_ALPHA, b).apply(); }

    public boolean notesGrid() { return sp.getBoolean(K_NOTES_GRID, false); }
    public void setNotesGrid(boolean b) { sp.edit().putBoolean(K_NOTES_GRID, b).apply(); }

    public int noteFontSp() { return clamp(sp.getInt(K_NOTE_FONT, DEFAULT_NOTE_FONT), 10, 32); }
    public void setNoteFontSp(int v) { sp.edit().putInt(K_NOTE_FONT, clamp(v, 10, 32)).apply(); }

    public int noteHeadingStep() {
        return clamp(sp.getInt(K_NOTE_HEADING_STEP, DEFAULT_NOTE_HEADING_STEP), 1, 16);
    }
    public void setNoteHeadingStep(int v) {
        sp.edit().putInt(K_NOTE_HEADING_STEP, clamp(v, 1, 16)).apply();
    }

    public int noteHeadingSpace() {
        return clamp(sp.getInt(K_NOTE_HEADING_SPACE, DEFAULT_NOTE_HEADING_SPACE), 0, 50);
    }
    public void setNoteHeadingSpace(int v) {
        sp.edit().putInt(K_NOTE_HEADING_SPACE, clamp(v, 0, 50)).apply();
    }

    public int noteBlockSpace() {
        return clamp(sp.getInt(K_NOTE_BLOCK_SPACE, DEFAULT_NOTE_BLOCK_SPACE), 0, 50);
    }
    public void setNoteBlockSpace(int v) {
        sp.edit().putInt(K_NOTE_BLOCK_SPACE, clamp(v, 0, 50)).apply();
    }

    private static int clamp(int v, int min, int max) {
        return Math.max(min, Math.min(max, v));
    }

    public void resetAttachmentLimits() {
        sp.edit().remove(K_LIMIT_IMAGE).remove(K_LIMIT_FILE).apply();
    }

    private static int clampLimit(int bytes) {
        return Math.max(MIN_ATTACHMENT_LIMIT, Math.min(MAX_ATTACHMENT_LIMIT, bytes));
    }

    /**
     * Zpracuje ručně zadaný strop: číslo s volitelnou jednotkou
     * (B, kB, MB). Bez jednotky se bere MB, např. „1,5“ = 1,5 MB.
     * Vrací -1, když zadání nelze přečíst.
     */
    public static long parseAttachmentLimit(String raw) {
        if (raw == null) return -1;
        String s = raw.trim().toLowerCase(Locale.ROOT).replace(',', '.');
        if (s.isEmpty()) return -1;
        double factor = 1_000_000d;
        if (s.endsWith("mb")) {
            factor = 1_000_000d;
            s = s.substring(0, s.length() - 2).trim();
        } else if (s.endsWith("kb")) {
            factor = 1_000d;
            s = s.substring(0, s.length() - 2).trim();
        } else if (s.endsWith("b")) {
            factor = 1d;
            s = s.substring(0, s.length() - 1).trim();
        }
        s = s.replace(" ", "");
        if (s.isEmpty()) return -1;
        try {
            double v = Double.parseDouble(s) * factor;
            if (v <= 0) return -1;
            return Math.round(v);
        } catch (NumberFormatException e) {
            return -1;
        }
    }

    /** Lidsky čitelný strop, např. „1,0 MB“ nebo „800 kB“. */
    public static String formatAttachmentLimit(int bytes) {
        if (bytes >= 1_000_000) {
            return String.format(Locale.ROOT, "%.1f MB", bytes / 1_000_000d);
        }
        if (bytes >= 1_000) {
            return String.format(Locale.ROOT, "%.0f kB", bytes / 1_000d);
        }
        return bytes + " B";
    }

    public boolean isDarkTheme() {
        return resolveDark(theme(), ctx.getResources().getConfiguration());
    }

    /** Statické čtení pro Activity ještě před plným vytvořením. */
    public static boolean dark(Context ctx) {
        try {
            SharedPreferences p = ctx.getSharedPreferences(FILE, Context.MODE_PRIVATE);
            String t = p.getString(K_THEME, THEME_SYSTEM);
            return resolveDark(t, ctx.getResources().getConfiguration());
        } catch (Throwable t) {
            return false;
        }
    }

    private static boolean resolveDark(String theme, Configuration cfg) {
        if (THEME_DARK.equals(theme)) return true;
        if (THEME_LIGHT.equals(theme)) return false;
        int mode = cfg.uiMode & Configuration.UI_MODE_NIGHT_MASK;
        return mode == Configuration.UI_MODE_NIGHT_YES;
    }

    /** Jazyk: "" = podle systému. Kdo aplikaci používal před volbou jazyka (0.9.49), tomu zůstane čeština. */
    public static String lang(Context ctx) {
        SharedPreferences p = ctx.getSharedPreferences(FILE, Context.MODE_PRIVATE);
        String v = p.getString(K_LANG, null);
        if (v == null) p.edit().putString(K_LANG, v = p.getBoolean(K_ONBOARDED, false) ? "cs" : "").apply();
        return v;
    }

    public static void setLang(Context ctx, String code) {
        ctx.getSharedPreferences(FILE, Context.MODE_PRIVATE).edit().putString(K_LANG, code).apply();
    }

    /** true = balíček tohoto jazyka se ještě nenabízel. */
    public static boolean offerLang(Context ctx, String code) {
        SharedPreferences p = ctx.getSharedPreferences(FILE, Context.MODE_PRIVATE);
        if (code.equals(p.getString(K_LANG_OFFER, null))) return false;
        p.edit().putString(K_LANG_OFFER, code).apply();
        return true;
    }

    /** Statické čtení pro attachBaseContext, než je Activity plně vytvořená. */
    public static int fontPercent(Context ctx) {
        try {
            int v = ctx.getSharedPreferences(FILE, Context.MODE_PRIVATE)
                    .getInt(K_FONT, 100);
            if (v < 80) v = 80;
            if (v > 200) v = 200;
            return (v / 10) * 10;
        } catch (Throwable t) {
            return 100;
        }
    }

    public String getIdentityId() { return sp.getString(K_ID, null); }
    public byte[] getIdentityPub() {
        String s = sp.getString(K_PUB, null);
        if (s == null) return null;
        try { return com.otutom.notes.core.Crypto.unb64(s); } catch (Exception e) { return null; }
    }
    public String getIdentityPriv() { return sp.getString(K_PRIV, null); }
    public boolean identityPlain() { return sp.getBoolean(K_PLAIN, false); }

    public void saveIdentity(String id, byte[] pub, String priv, boolean plain) {
        // commit: identita se musí zapsat hned, ne až někdy na pozadí
        sp.edit().putString(K_ID, id)
                .putString(K_PUB, com.otutom.notes.core.Crypto.b64(pub))
                .putString(K_PRIV, priv)
                .putBoolean(K_PLAIN, plain)
                .commit();
    }

    /** Schová starou identitu (pro případné ruční obnovení) před založením nové. */
    public void backupIdentity() {
        String suffix = "_backup_" + System.currentTimeMillis();
        sp.edit().putString(K_ID + suffix, getIdentityId())
                .putString(K_PUB + suffix, sp.getString(K_PUB, null))
                .putString(K_PRIV + suffix, getIdentityPriv())
                .putBoolean(K_PLAIN + suffix, identityPlain())
                .commit();
    }

    public void reset() {
        sp.edit().clear().apply();
    }
}
