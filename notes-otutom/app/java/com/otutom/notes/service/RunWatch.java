package com.otutom.notes.service;

import android.app.ActivityManager;
import android.app.AlarmManager;
import android.app.ApplicationExitInfo;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.os.Build;
import android.os.PowerManager;
import android.os.SystemClock;

import com.otutom.notes.App;
import com.otutom.notes.LogStore;
import com.otutom.notes.core.RunHistory;

import java.util.ArrayList;
import java.util.List;

/** Hlídání běhu na pozadí (0.9.35): budík, který ukončenou službu znovu spustí, a historie ukončení pro Nastavení. */
public final class RunWatch {
    private static final String TAG = "Beh", SEEN = "run_seen", HISTORY = "run_history", DISMISSED = "run_dismissed";
    private static final long INTERVAL = 15 * 60_000L;

    private RunWatch() {}

    /** Start procesu: zapíše, proč skončil ten minulý (Android 11+). */
    public static void started(App app) {
        if (Build.VERSION.SDK_INT < 30) return;
        long now = System.currentTimeMillis();
        new Thread(() -> {
            try {
                record(app, now);
            } catch (Throwable t) {
                LogStore.warn(TAG, "historie ukončení", t);
            }
        }, "run-watch").start();
    }

    private static void record(App app, long now) {
        SharedPreferences sp = app.prefs.raw();
        long seen = sp.getLong(SEEN, 0);
        if (seen == 0) { // sleduje se až od této verze
            sp.edit().putLong(SEEN, now).apply();
            return;
        }
        List<ApplicationExitInfo> all = app.getSystemService(ActivityManager.class).getHistoricalProcessExitReasons(null, 0, 0);
        List<RunHistory.Entry> add = new ArrayList<>();
        long last = seen;
        for (int i = all.size() - 1; i >= 0; i--) { // systém vrací nejnovější první
            ApplicationExitInfo x = all.get(i);
            // Jen hlavní proces; WebView doplňků má vlastní, ten systém ukončuje běžně.
            if (x.getTimestamp() <= seen || !app.getPackageName().equals(x.getProcessName())) continue;
            last = Math.max(last, x.getTimestamp());
            boolean running = app.prefs.serviceEnabled() && x.getImportance() <= ActivityManager.RunningAppProcessInfo.IMPORTANCE_PERCEPTIBLE;
            String cause = RunHistory.cause(x.getReason(), x.getStatus(), running, ActivityManager.isLowMemoryKillReportSupported());
            LogStore.log(TAG, "minulý běh skončil " + new java.util.Date(x.getTimestamp()) + ": důvod " + x.getReason() + ", kód " + x.getStatus()
                    + ", důležitost " + x.getImportance() + ", závada " + (cause == null ? "ne" : cause) + ", " + x.getDescription());
            if (RunHistory.CRASH.equals(cause) || RunHistory.ANR.equals(cause)) LogStore.crashed();
            if (cause != null) add.add(new RunHistory.Entry(x.getTimestamp(), now, cause, hidden(app)));
        }
        if (last == seen) return;
        List<RunHistory.Entry> h = RunHistory.parse(sp.getString(HISTORY, ""));
        h.addAll(add);
        sp.edit().putLong(SEEN, last).putString(HISTORY, RunHistory.format(h, now)).apply();
    }

    public static RunHistory.Advice advice(App app) {
        SharedPreferences sp = app.prefs.raw();
        return RunHistory.advice(RunHistory.parse(sp.getString(HISTORY, "")), System.currentTimeMillis(), sp.getLong(DISMISSED, 0),
                batteryFree(app), ShizukuHold.on(app));
    }

    /** Uživatel upozornění skryl: další závady se počítají znovu. */
    public static void dismiss(App app) {
        app.prefs.raw().edit().putLong(DISMISSED, System.currentTimeMillis()).apply();
    }

    public static boolean batteryFree(Context c) {
        PowerManager pm = (PowerManager) c.getSystemService(Context.POWER_SERVICE);
        return pm != null && pm.isIgnoringBatteryOptimizations(c.getPackageName());
    }

    /** Stálé oznámení není vidět: uživatel vypnul jeho kanál, nebo oznámení celé aplikace. Služba běží stejně. */
    public static boolean hidden(Context c) {
        NotificationManager nm = (NotificationManager) c.getSystemService(Context.NOTIFICATION_SERVICE);
        if (nm == null) return false;
        NotificationChannel ch = nm.getNotificationChannel(Notifier.CH_SERVICE);
        return !nm.areNotificationsEnabled() || ch != null && ch.getImportance() == NotificationManager.IMPORTANCE_NONE;
    }

    // ---- budík ----

    private static PendingIntent alarm(Context c) {
        return PendingIntent.getBroadcast(c, 0, new Intent(c, BootReceiver.class).setAction("com.otutom.notes.HLIDAC"),
                PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE);
    }

    /** Další kontrola asi za 15 minut (nepřesný budík, funguje i v úsporném režimu). */
    static void schedule(Context c) {
        try {
            AlarmManager am = (AlarmManager) c.getSystemService(Context.ALARM_SERVICE);
            am.setAndAllowWhileIdle(AlarmManager.ELAPSED_REALTIME_WAKEUP, SystemClock.elapsedRealtime() + INTERVAL, alarm(c));
        } catch (Throwable t) {
            LogStore.warn(TAG, "budík", t);
        }
    }

    static void cancel(Context c) {
        try {
            ((AlarmManager) c.getSystemService(Context.ALARM_SERVICE)).cancel(alarm(c));
        } catch (Throwable ignored) {
        }
    }
}
