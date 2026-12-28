package com.otutom.notes.service;

import com.otutom.notes.LangContext;
import android.app.Notification;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.Service;
import android.content.Context;
import android.content.Intent;
import android.graphics.Color;
import android.net.wifi.WifiManager;
import android.os.Build;
import android.os.IBinder;

import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.IOException;
import java.io.InputStream;
import java.util.List;

import com.otutom.notes.App;
import com.otutom.notes.Bus;
import com.otutom.notes.LogStore;
import com.otutom.notes.MainActivity;
import com.otutom.notes.R;
import com.otutom.notes.cast.CastHub;
import com.otutom.notes.core.Backoff;
import com.otutom.notes.core.Crypto;
import com.otutom.notes.core.Lang;
import com.otutom.notes.net.BleTransport;

/** Služba na popředí po dobu vysílání: drží Wi-Fi vzhůru a ukazuje adresu s tlačítkem Zastavit. */
public final class CastService extends Service {
    private static final String TAG = "Cast";
    private static final String ACTION_STOP = "com.otutom.notes.CAST_STOP";
    private static final int NOTIFICATION_ID = 1002;
    private static CastHub hub;

    private WifiManager.WifiLock wifiLock;
    private WifiManager.MulticastLock multicastLock;

    /** Jediný uzel aplikace; běží jen mezi start() a stop(). */
    public static synchronized CastHub hub(Context any) {
        if (hub == null) {
            Context ctx = any.getApplicationContext();
            hub = new CastHub("", "Android " + Build.VERSION.RELEASE, new File(ctx.getCacheDir(), "cast"),
                    name -> asset(ctx, name), new CastHub.Listener() {
                        @Override public void onCastChanged() { Bus.post(Bus.CAST, null); }
                        @Override public void onCastLog(String text) { LogStore.log(TAG, text); }
                    });
            hub.setRadio(new Ble(ctx, hub));
        }
        return hub;
    }

    /** Vysílání přes BLE: vlastní služba vedle té pro párovaná zařízení. Řídí se přepínačem Bluetooth v nastavení. */
    private static final class Ble implements CastHub.Radio, BleTransport.Listener {
        private final Context ctx;
        private final CastHub hub;
        private BleTransport ble;

        Ble(Context ctx, CastHub hub) {
            this.ctx = ctx;
            this.hub = hub;
        }

        @Override public synchronized void start(String nodeHex) {
            if (!App.get(ctx).prefs.btEnabled()) return;
            if (ble == null) ble = new BleTransport(ctx, this, BleTransport.CAST, "CastBLE", nodeHex);
            ble.start();
        }

        @Override public synchronized void stop() { if (ble != null) ble.stop(); }
        @Override public synchronized void connect(String mac) { if (ble != null) ble.connectTo(mac); }

        @Override public void onBleStream(BleTransport.BleStream s, String mac, boolean initiator) {
            hub.bleStream(s.input(), s.output(), s, mac, initiator);
        }

        @Override public void onBleNearby(String mac, int tag, int rssi) { hub.bleNearby(mac, tag); }
        @Override public boolean isBleConnected(String mac) { return false; }
        @Override public boolean isKnownBleTag(int tag) { return false; }
        @Override public long scanPauseMs() { return Backoff.scanPause(true, false, 0); }
    }

    /** Spustí vysílání (když neběží) a přidá kanál. Mimo UI vlákno. false = plno nebo stejné heslo. */
    public static boolean open(Context ctx, String password) throws IOException {
        CastHub h = hub(ctx);
        boolean fresh = !h.isRunning();
        h.setName(App.get(ctx).prefs.name());
        h.start();
        // Bluetooth nebo oprávnění mohly přibýt až po spuštění.
        h.startRadio();
        boolean added = false;
        try {
            added = h.addChannel(password) != null;
        } finally {
            if (fresh && !added) h.stop();
        }
        if (added) {
            try {
                ctx.startForegroundService(new Intent(ctx, CastService.class));
            } catch (RuntimeException e) {
                // Vysílání běží dál, jen ho systém může na pozadí ukončit.
                LogStore.warn(TAG, "služba nejde spustit", e);
            }
        }
        return added;
    }

    public static void close(Context ctx) {
        hub(ctx).stop();
        ctx.stopService(new Intent(ctx, CastService.class));
    }

    private static byte[] asset(Context ctx, String name) throws IOException {
        try (InputStream in = ctx.getAssets().open("cast/" + name)) {
            ByteArrayOutputStream out = new ByteArrayOutputStream();
            byte[] buf = new byte[16 * 1024];
            int n;
            while ((n = in.read(buf)) > 0) out.write(buf, 0, n);
            return name.endsWith(".css") ? out.toByteArray() : Crypto.utf8(Lang.asset(name, out.toString("UTF-8")));
        }
    }

    @Override
    protected void attachBaseContext(Context base) { super.attachBaseContext(new LangContext(base)); }

    @Override
    public int onStartCommand(Intent intent, int flags, int startId) {
        boolean shown = enterForeground();
        if (intent != null && ACTION_STOP.equals(intent.getAction())) {
            // Ukončení čeká na disk a zámky, proto mimo hlavní vlákno.
            new Thread(() -> close(this), "cast-stop").start();
            return START_NOT_STICKY;
        }
        if (!shown || !hub(this).isRunning()) {
            stopSelf();
            return START_NOT_STICKY;
        }
        acquire();
        return START_NOT_STICKY;
    }

    private boolean enterForeground() {
        Notifier.init(this);
        Notification n = notification();
        try {
            startForeground(NOTIFICATION_ID, n);
            return true;
        } catch (RuntimeException e) {
            LogStore.warn(TAG, "startForeground", e);
            return false;
        }
    }

    private Notification notification() {
        List<String> urls = hub(this).urls();
        PendingIntent open = PendingIntent.getActivity(this, 20,
                new Intent(this, MainActivity.class).putExtra(MainActivity.EXTRA_CAST, true),
                PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE);
        PendingIntent stop = PendingIntent.getService(this, 21,
                new Intent(this, CastService.class).setAction(ACTION_STOP),
                PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE);
        return new Notification.Builder(this, Notifier.CH_CAST)
                .setSmallIcon(R.drawable.ic_cast)
                .setContentTitle(getString(R.string.cast_running))
                .setContentText(urls.isEmpty() ? getString(R.string.cast_no_network) : urls.get(0))
                .setContentIntent(open)
                .setOngoing(true)
                .setOnlyAlertOnce(true)
                .setCategory(Notification.CATEGORY_SERVICE)
                .setColor(Color.rgb(124, 179, 66))
                .addAction(0, getString(R.string.cast_stop), stop)
                .build();
    }

    /** Obnoví adresu v oznámení, když se změní síť. */
    public static void refreshNotification(Context ctx, String url) {
        if (url.equals(shownUrl)) return;
        shownUrl = url;
        if (!hub(ctx).isRunning()) return;
        try {
            ctx.startService(new Intent(ctx, CastService.class));
        } catch (RuntimeException e) {
            LogStore.warn(TAG, "oznámení", e);
        }
    }

    private static String shownUrl = "";

    @SuppressWarnings("deprecation")
    private void acquire() {
        if (wifiLock != null) return;
        try {
            WifiManager wm = (WifiManager) getApplicationContext().getSystemService(WIFI_SERVICE);
            wifiLock = wm.createWifiLock(WifiManager.WIFI_MODE_FULL_HIGH_PERF, "otn-cast");
            wifiLock.setReferenceCounted(false);
            wifiLock.acquire();
            multicastLock = wm.createMulticastLock("otn-cast");
            multicastLock.setReferenceCounted(false);
            multicastLock.acquire();
        } catch (RuntimeException e) {
            LogStore.warn(TAG, "zámek Wi-Fi", e);
        }
    }

    @Override
    public void onDestroy() {
        if (wifiLock != null && wifiLock.isHeld()) wifiLock.release();
        if (multicastLock != null && multicastLock.isHeld()) multicastLock.release();
        NotificationManager nm = (NotificationManager) getSystemService(NOTIFICATION_SERVICE);
        if (nm != null) nm.cancel(NOTIFICATION_ID);
        super.onDestroy();
    }

    @Override
    public IBinder onBind(Intent intent) { return null; }
}
