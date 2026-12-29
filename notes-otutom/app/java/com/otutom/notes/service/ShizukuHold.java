package com.otutom.notes.service;

import android.content.Context;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.net.Uri;
import android.os.Build;
import android.os.Handler;
import android.os.Looper;

import com.otutom.notes.App;
import com.otutom.notes.LogStore;

import java.io.ByteArrayOutputStream;
import java.io.InputStream;
import java.lang.reflect.Method;
import java.util.ArrayList;
import java.util.List;
import java.util.Locale;
import java.util.function.Consumer;

import rikka.shizuku.Shizuku;

/**
 * Držení na pozadí přes Shizuku (0.9.35, volitelné): aplikace si s právy ADB nastaví výjimky z omezení běhu na pozadí a po čase je obnoví,
 * protože některé telefony je ruší. Bez Shizuku funguje všechno jako dřív.
 */
public final class ShizukuHold {
    private static final String TAG = "Shizuku", PKG = "moe.shizuku.privileged.api", ON = "shizuku_hold", AT = "shizuku_hold_at";
    private static final int REQUEST = 4711;
    private static final long RENEW = 12 * 3600_000L;

    /** Verze pro Obchod Play má místo této třídy nastroje/play/ShizukuHold.java, která nic nenabízí. */
    public static final boolean OFFERED = true;

    public enum State { MISSING, STOPPED, DENIED, READY }

    private ShizukuHold() {}

    public static State state(Context c) {
        try {
            if (Shizuku.pingBinder()) {
                return !Shizuku.isPreV11() && Shizuku.checkSelfPermission() == PackageManager.PERMISSION_GRANTED ? State.READY : State.DENIED;
            }
        } catch (Throwable t) {
            LogStore.warn(TAG, "stav", t);
        }
        try {
            c.getPackageManager().getPackageInfo(PKG, 0);
            return State.STOPPED;
        } catch (PackageManager.NameNotFoundException e) {
            return State.MISSING;
        }
    }

    /** Uživatel držení zapnul. */
    public static boolean on(App app) { return app.prefs.raw().getBoolean(ON, false); }

    public static void setOn(App app, boolean on) { app.prefs.raw().edit().putBoolean(ON, on).apply(); }

    /** Aplikace Shizuku, nebo stránka, odkud ji stáhnout. */
    public static void openApp(Context c) {
        Intent i = c.getPackageManager().getLaunchIntentForPackage(PKG);
        c.startActivity(i != null ? i : new Intent(Intent.ACTION_VIEW, Uri.parse("https://shizuku.rikka.app/download/")));
    }

    /** Požádá Shizuku o přístup; odpověď přijde na hlavním vlákně. */
    public static void request(Consumer<Boolean> done) {
        Shizuku.OnRequestPermissionResultListener[] l = new Shizuku.OnRequestPermissionResultListener[1];
        l[0] = (code, result) -> {
            if (code != REQUEST) return;
            Shizuku.removeRequestPermissionResultListener(l[0]);
            done.accept(result == PackageManager.PERMISSION_GRANTED);
        };
        Shizuku.addRequestPermissionResultListener(l[0]);
        try {
            Shizuku.requestPermission(REQUEST);
        } catch (Throwable t) {
            Shizuku.removeRequestPermissionResultListener(l[0]);
            LogStore.warn(TAG, "žádost o přístup", t);
            done.accept(false);
        }
    }

    /** Start aplikace: jakmile je Shizuku dostupné, jednou za 12 hodin nastavení obnoví. */
    public static void started(App app) {
        if (!on(app)) return;
        try {
            Shizuku.addBinderReceivedListenerSticky(() -> {
                if (!on(app) || state(app) != State.READY) return;
                if (System.currentTimeMillis() - app.prefs.raw().getLong(AT, 0) < RENEW) return;
                apply(app, null);
            });
        } catch (Throwable t) {
            LogStore.warn(TAG, "obnovení", t);
        }
    }

    /** Provede nastavení mimo hlavní vlákno; done dostane na hlavním vlákně řádky „✓ název“ / „✗ název“. */
    public static void apply(App app, Consumer<List<String>> done) {
        app.prefs.raw().edit().putLong(AT, System.currentTimeMillis()).apply();
        new Thread(() -> {
            String p = app.getPackageName();
            List<String> out = new ArrayList<>();
            out.add(step("Výjimka z úspory baterie", "dumpsys deviceidle whitelist +" + p));
            out.add(step("Neomezený běh na pozadí", "cmd appops set " + p + " RUN_ANY_IN_BACKGROUND allow && cmd appops set " + p + " RUN_IN_BACKGROUND allow"));
            out.add(step("Mezi aktivními aplikacemi", "am set-standby-bucket " + p + " active"));
            if (Build.VERSION.SDK_INT >= 30) out.add(step("Neodebírat oprávnění při nepoužívání", "cmd appops set " + p + " AUTO_REVOKE_PERMISSIONS_IF_UNUSED ignore"));
            String maker = Build.MANUFACTURER.toLowerCase(Locale.ROOT);
            // 10008 = automatické spouštění v MIUI a HyperOS.
            if (maker.equals("xiaomi") || maker.equals("redmi") || maker.equals("poco")) out.add(step("Automatické spouštění (Xiaomi)", "cmd appops set " + p + " 10008 allow"));
            if (done != null) new Handler(Looper.getMainLooper()).post(() -> done.accept(out));
        }, "shizuku").start();
    }

    private static String step(String label, String cmd) {
        boolean ok = false;
        String text;
        try {
            // newProcess je v knihovně 13 soukromá, jiná cesta k příkazu bez vlastní služby není.
            Method m = Shizuku.class.getDeclaredMethod("newProcess", String[].class, String[].class, String.class);
            m.setAccessible(true);
            Process p = (Process) m.invoke(null, new String[]{"sh", "-c", "(" + cmd + ") 2>&1"}, null, null);
            ByteArrayOutputStream b = new ByteArrayOutputStream();
            byte[] buf = new byte[4096];
            try (InputStream in = p.getInputStream()) {
                for (int n; (n = in.read(buf)) > 0; ) b.write(buf, 0, n);
            }
            text = b.toString("UTF-8").trim();
            String low = text.toLowerCase(Locale.ROOT);
            ok = p.waitFor() == 0 && !low.contains("error") && !low.contains("exception") && !low.contains("unknown") && !low.contains("denied");
        } catch (Throwable t) {
            text = String.valueOf(t.getCause() == null ? t : t.getCause());
        }
        LogStore.log(TAG, (ok ? "OK " : "NEPROŠLO ") + cmd + " → " + text.substring(0, Math.min(200, text.length())));
        return (ok ? "✓ " : "✗ ") + label;
    }
}
