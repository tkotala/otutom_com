package com.otutom.notes.service;

import android.app.Service;
import android.content.Context;
import com.otutom.notes.LangContext;
import android.content.Intent;
import android.os.Build;
import android.os.Handler;
import android.os.IBinder;
import android.os.Looper;
import android.util.Log;

import com.otutom.notes.App;
import com.otutom.notes.LogStore;
import com.otutom.notes.Prefs;
import com.otutom.notes.R;
import com.otutom.notes.net.Engine;

/** Trvalá služba, která drží síťový engine při zavřené aplikaci. */
public final class NetService extends Service {
    private static final String TAG = "VatraService";
    public static final String ACTION_START = "com.otutom.notes.START";
    public static final String ACTION_STOP = "com.otutom.notes.STOP";

    /** Služba právě běží na popředí. */
    public static volatile boolean running;

    private Handler handler;
    private Engine engine;
    private boolean foregroundStarted;

    public static void start(Context ctx) {
        try {
            Intent i = new Intent(ctx, NetService.class).setAction(ACTION_START);
            if (Build.VERSION.SDK_INT >= 26) ctx.startForegroundService(i);
            else ctx.startService(i);
        } catch (Throwable t) {
            Log.w(TAG, "start", t);
            LogStore.warn(TAG, "service start failed", t);
        }
    }

    public static void stop(Context ctx) {
        try {
            ctx.stopService(new Intent(ctx, NetService.class));
        } catch (Throwable ignored) {}
    }

    @Override
    protected void attachBaseContext(Context base) { super.attachBaseContext(new LangContext(base)); }

    @Override
    public void onCreate() {
        super.onCreate();
        engine = App.get(this).engine;
        handler = new Handler(Looper.getMainLooper());
        Notifier.init(this);
    }

    @Override
    public int onStartCommand(Intent intent, int flags, int startId) {
        if (intent != null && ACTION_STOP.equals(intent.getAction())) {
            Prefs prefs = App.get(this).prefs;
            prefs.setServiceEnabled(false);
            stopSelf();
            return START_NOT_STICKY;
        }
        if (!enterForeground()) {
            // Bez služby na popředí by systém aplikaci po pár sekundách
            // shodil (startForegroundService bez startForeground); síť
            // dál běží, dokud je aplikace otevřená.
            stopSelf();
            return START_NOT_STICKY;
        }
        foregroundStarted = true;
        running = true;
        RunWatch.schedule(this);
        LogStore.log(TAG, "foreground service start");
        engine.setStateListener(count -> handler.post(() -> {
            if (!foregroundStarted) return;
            try {
                android.app.NotificationManager nm =
                        (android.app.NotificationManager) getSystemService(NOTIFICATION_SERVICE);
                if (nm != null) nm.notify(Notifier.SERVICE_ID,
                        Notifier.foreground(this, count));
            } catch (Throwable ignored) {}
        }));
        engine.start();
        return START_STICKY;
    }

    /**
     * Přejde na popředí. Na Androidu 14+ může typ connectedDevice selhat
     * (chybí oprávnění Bluetooth); pak se zkusí jen remoteMessaging.
     * Výjimka by jinak shodila celou aplikaci.
     */
    private boolean enterForeground() {
        android.app.Notification n = Notifier.foreground(this, engine.connectionCount());
        try {
            startForeground(Notifier.SERVICE_ID, n);
            return true;
        } catch (Throwable t) {
            LogStore.warn(TAG, "startForeground failed", t);
        }
        if (Build.VERSION.SDK_INT >= 34) {
            try {
                startForeground(Notifier.SERVICE_ID, n,
                        android.content.pm.ServiceInfo.FOREGROUND_SERVICE_TYPE_REMOTE_MESSAGING);
                return true;
            } catch (Throwable t) {
                LogStore.warn(TAG, "startForeground remoteMessaging failed", t);
            }
        }
        return false;
    }

    @Override
    public void onDestroy() {
        engine.setStateListener(null);
        engine.stop();
        foregroundStarted = false;
        running = false;
        if (!App.get(this).prefs.serviceEnabled()) RunWatch.cancel(this);
        LogStore.log(TAG, "foreground service stop");
        super.onDestroy();
    }

    @Override
    public IBinder onBind(Intent intent) {
        return null;
    }
}
