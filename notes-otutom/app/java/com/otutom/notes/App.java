package com.otutom.notes;

import android.app.Application;
import android.content.Context;

import com.otutom.notes.data.Db;
import com.otutom.notes.net.Engine;
import com.otutom.notes.plugin.PluginStore;

public final class App extends Application {
    private static App instance;
    public Prefs prefs;
    public Db db;
    public Engine engine;
    public PluginStore plugins;

    private LangContext texts;

    /** Základ aplikace musí zůstat neobalený: systém ho u přijímačů z manifestu přetypuje na ContextImpl a jinak aplikace spadne. */
    @Override
    protected void attachBaseContext(Context base) {
        LangSettings.load(base);
        super.attachBaseContext(base);
        texts = new LangContext(base);
    }

    @Override
    public android.content.res.Resources getResources() { return texts == null ? super.getResources() : texts.getResources(); }

    @Override
    public void onCreate() {
        super.onCreate();
        instance = this;
        prefs = new Prefs(this);
        LogStore.init(this);
        installCrashHandler();
        db = Db.get(this);
        engine = new Engine(this);
        plugins = new PluginStore(new java.io.File(getFilesDir(), "doplnky"), versionName(this), "android");
        PluginSettings.bundled(this);
        com.otutom.notes.service.TaskReminders.changed(this);
        com.otutom.notes.service.JwServerJob.ensure(this);
        LogStore.log("App", versionLabel(this) + " připraven");
        com.otutom.notes.service.RunWatch.started(this);
        com.otutom.notes.service.ShizukuHold.started(this);
    }

    private void installCrashHandler() {
        final Thread.UncaughtExceptionHandler previous =
                Thread.getDefaultUncaughtExceptionHandler();
        Thread.setDefaultUncaughtExceptionHandler((thread, error) -> {
            try {
                LogStore.crash(thread, error);
            } catch (Throwable ignored) {
            }
            if (previous != null) previous.uncaughtException(thread, error);
        });
    }

    public static App get(Context ctx) {
        if (instance == null && ctx != null) {
            Context app = ctx.getApplicationContext();
            if (app instanceof App) instance = (App) app;
        }
        return instance;
    }

    /** Verze z manifestu, např. „0.4.2“. */
    public static String versionName(Context ctx) {
        try {
            return ctx.getPackageManager()
                    .getPackageInfo(ctx.getPackageName(), 0).versionName;
        } catch (Throwable t) {
            return "";
        }
    }

    /**
     * Porovná verze typu 0.7.0. Neznámá verze je „starší“, aby se APK
     * poslalo i kontaktům, které se ještě neozvaly.
     */
    /** Aplikaci nainstaloval Obchod Play: novou verzi pak nabízí jen obchod, jinak web. */
    public static boolean fromPlay(Context c) {
        try {
            String by = android.os.Build.VERSION.SDK_INT >= 30 ? c.getPackageManager().getInstallSourceInfo(c.getPackageName()).getInstallingPackageName()
                    : c.getPackageManager().getInstallerPackageName(c.getPackageName());
            return "com.android.vending".equals(by);
        } catch (android.content.pm.PackageManager.NameNotFoundException | RuntimeException e) {
            return false;
        }
    }

    /** Kde si tohle zařízení vezme novou verzi. */
    public static String updateUrl(Context c) {
        return fromPlay(c) ? "https://play.google.com/store/apps/details?id=" + c.getPackageName() : com.otutom.notes.net.Engine.WEB_URL;
    }

    /** Novější verze, kterou ohlásilo jiné zařízení, nebo null. */
    public String newerVersion() {
        String v = prefs.raw().getString("newer_version", null);
        return v != null && versionOlder(versionName(this), v) ? v : null;
    }

    public static boolean versionOlder(String other, String current) {
        if (other == null || other.trim().isEmpty()) return true;
        int[] a = parseVersion(other);
        int[] b = parseVersion(current);
        for (int i = 0; i < Math.max(a.length, b.length); i++) {
            int av = i < a.length ? a[i] : 0;
            int bv = i < b.length ? b[i] : 0;
            if (av != bv) return av < bv;
        }
        return false;
    }

    private static int[] parseVersion(String v) {
        String clean = v.trim();
        int dash = clean.indexOf('-');
        if (dash > 0) clean = clean.substring(0, dash);
        String[] parts = clean.split("\\.");
        int[] out = new int[parts.length];
        for (int i = 0; i < parts.length; i++) {
            try {
                out[i] = Integer.parseInt(parts[i].replaceAll("[^0-9]", ""));
            } catch (Throwable t) {
                out[i] = 0;
            }
        }
        return out;
    }

    /** Číslo verze z manifestu pro porovnání aktualizací. */
    public static int versionCode(Context ctx) {
        try {
            return ctx.getPackageManager()
                    .getPackageInfo(ctx.getPackageName(), 0).versionCode;
        } catch (Throwable t) {
            return 0;
        }
    }

    /** „NotesOtuTom 0.4.2“ pro Nastavení, patičku menu i logy. */
    public static String versionLabel(Context ctx) {
        String v = versionName(ctx);
        return v == null || v.isEmpty() ? "Notes OtuTom" : "Notes OtuTom " + v;
    }
}
