package com.otutom.notes.net;

import android.Manifest;
import android.bluetooth.BluetoothAdapter;
import android.bluetooth.BluetoothDevice;
import android.bluetooth.BluetoothGatt;
import android.bluetooth.BluetoothGattCallback;
import android.bluetooth.BluetoothGattCharacteristic;
import android.bluetooth.BluetoothGattDescriptor;
import android.bluetooth.BluetoothGattServer;
import android.bluetooth.BluetoothGattServerCallback;
import android.bluetooth.BluetoothGattService;
import android.bluetooth.BluetoothManager;
import android.bluetooth.le.AdvertiseCallback;
import android.bluetooth.le.AdvertiseData;
import android.bluetooth.le.AdvertiseSettings;
import android.bluetooth.le.BluetoothLeAdvertiser;
import android.bluetooth.le.BluetoothLeScanner;
import android.bluetooth.le.ScanCallback;
import android.bluetooth.le.ScanFilter;
import android.bluetooth.le.ScanRecord;
import android.bluetooth.le.ScanResult;
import android.bluetooth.le.ScanSettings;
import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.content.IntentFilter;
import android.content.pm.PackageManager;
import android.os.Build;
import android.os.ParcelUuid;
import android.os.SystemClock;
import android.util.Log;

import java.io.Closeable;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collections;
import java.util.HashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.UUID;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.concurrent.atomic.AtomicInteger;

import com.otutom.notes.core.ChunkInput;
import com.otutom.notes.IdentityStore;
import com.otutom.notes.LogStore;
import com.otutom.notes.core.Backoff;

/**
 * Skutečné BLE (GATT) spojení. Každé zařízení vystupuje současně jako
 * periferní (GATT server + advertising) i centrální (skener + GATT klient).
 *
 * <p>Data tečou po jedné charakteristice: centrální zapisuje do RX,
 * periferní posílá notifikace na TX. Zápisy i notifikace jsou dělené podle
 * vyjednaného MTU a obě strany je posílají po jednom, takže se bajty na
 * příjemci skládají ve správném pořadí. Šifrování řeší až vrstva
 * {@link Connection} (ECDH + AES-GCM), stejně jako u LAN.</p>
 *
 * <p>BLE je jediná Bluetooth cesta aplikace; LAN/Tailscale zůstává
 * primární, když je dostupná.</p>
 */
public final class BleTransport {
    /** Služba a její charakteristiky; liší párovaná zařízení od Vysílání. */
    public static final class Service {
        final UUID service;
        final UUID rx;
        final UUID tx;

        Service(String service, String rx, String tx) {
            this.service = UUID.fromString(service);
            this.rx = UUID.fromString(rx);
            this.tx = UUID.fromString(tx);
        }
    }

    private static final Service DEVICES = new Service("6b3d2f4e-8a71-4c1d-9b62-2f7e5a1c8d41",
            "6b3d2f4e-8a71-4c1d-9b62-2f7e5a1c8d42", "6b3d2f4e-8a71-4c1d-9b62-2f7e5a1c8d43");
    public static final Service CAST = new Service("6b3d2f4e-8a71-4c1d-9b62-2f7e5a1c8d51",
            "6b3d2f4e-8a71-4c1d-9b62-2f7e5a1c8d52", "6b3d2f4e-8a71-4c1d-9b62-2f7e5a1c8d53");
    private static final UUID CCCD_UUID =
            UUID.fromString("00002902-0000-1000-8000-00805f9b34fb");

    private static final int COMPANY_ID = 0xFFFF;
    private static final int PREFERRED_MTU = 517;
    private static final int MIN_MTU = 23;
    /**
     * Nejdelší hodnota atributu podle specifikace GATT. Android 13+ delší
     * zápis i notifikaci odmítne (při MTU 517 by blok měl 514 B), takže
     * se každý rámec nad 512 B dříve skončil „writeCharacteristic odmítnuto“.
     */
    private static final int MAX_ATTR_LEN = 512;
    private static final long WRITE_TIMEOUT_MS = 6000;
    /** Jak dlouho opakovat zápis, který Android odmítl jako zaneprázdněný. */
    private static final long BUSY_RETRY_MS = 3000;
    private static final long BUSY_RETRY_STEP_MS = 15;
    private static final long CONNECT_TIMEOUT_MS = 15000;
    /**
     * Pojistka pro link bez příchozích dat. Měří se v čase běhu CPU
     * (uptime), aby spánek telefonu neuzavíral zdravá spojení; musí být
     * delší než tolerance Enginu v úsporném režimu (240 s).
     */
    private static final long LINK_IDLE_TIMEOUT_MS = 300_000;
    /** BluetoothStatusCodes.ERROR_GATT_WRITE_REQUEST_BUSY (API 33+). */
    private static final int ERROR_BUSY = 201;
    /** BluetoothStatusCodes.ERROR_UNKNOWN (API 31+). */
    private static final int ERROR_UNKNOWN = Integer.MAX_VALUE;
    /** Signál „tvoje BLE relace u nás neexistuje“ – délka rámce mimo rozsah. */
    private static final byte[] SESSION_RESET = {0x7F, (byte) 0xFF, (byte) 0xFF, (byte) 0xFF};
    private static final long SESSION_RESET_INTERVAL_MS = 5000;
    private static final long NEARBY_THROTTLE_MS = 2000;
    private static final long SKIP_LOG_INTERVAL_MS = 60_000;

    public interface BleStream extends Closeable {
        InputStream input();
        OutputStream output();
        String mac();
        boolean initiator();
    }

    public interface Listener {
        /** Nové obousměrné BLE spojení; Engine na něm spustí handshake. */
        void onBleStream(BleStream stream, String mac, boolean initiator);
        /** Už je s tímto MAC navázané handshaken BLE spojení? */
        boolean isBleConnected(String mac);
        /** Patří čtyřbajtový reklamní tag některému našemu kontaktu? */
        boolean isKnownBleTag(int tag);
        /** Reklama v okolí – Engine se rozhodne, zda se připojit. */
        void onBleNearby(String mac, int tag, int rssi);
        /** Jak dlouho teď čekat mezi skeny; do 10 s = aplikace je na obrazovce a hledá se naplno. */
        long scanPauseMs();
    }

    private final Context ctx;
    private final Listener listener;
    private final Service uuids;
    private final String logTag;
    /** null = trvalá identita aplikace. */
    private final String ownId;
    private final ExecutorService control;
    private final Map<String, Link> centralLinks = new ConcurrentHashMap<>();
    private final Map<String, Link> peripheralLinks = new ConcurrentHashMap<>();
    /** Poslední vyjednané MTU periferního spojení podle MAC. */
    private final Map<String, Integer> peripheralMtu = new ConcurrentHashMap<>();
    private final Map<BluetoothGatt, Link> gattLinks = new ConcurrentHashMap<>();
    private final Map<String, Long> attempts = new ConcurrentHashMap<>();
    /** Pokusy o MAC bez navázaného linku. Adresy se střídají, stará už nikdy neodpoví. */
    private final Map<String, Integer> misses = new ConcurrentHashMap<>();
    private static final int STALE_AFTER = 3;
    private static final long STALE_RETRY_MS = 10 * 60_000L;
    private static final long NEARBY_FRESH_MS = 60_000L;
    private final Set<String> notedDevices = Collections.newSetFromMap(new ConcurrentHashMap<String, Boolean>());
    /** Poslední předání reklamy Enginu podle MAC (skener hlásí i 10× za s). */
    private final Map<String, Long> lastNearby = new ConcurrentHashMap<>();
    /** Poslední zápis „link už existuje“ do logu podle MAC. */
    private final Map<String, Long> lastSkipLog = new ConcurrentHashMap<>();
    /** Poslední reset relace poslaný zařízení, které zapisuje bez odběru. */
    private final Map<String, Long> lastReset = new ConcurrentHashMap<>();
    /** Starší Android: hodnota sdílené TX charakteristiky se nastavuje a posílá naráz. */
    private final Object legacyTxLock = new Object();
    private final Object scanLock = new Object();
    private boolean scanWake;

    private volatile boolean running;
    private volatile boolean advertising;
    private volatile boolean serverReady;
    /** Založení serveru a úklid po vypnutí Bluetooth se nesmějí překrýt. */
    private final Object setupLock = new Object();
    private volatile BluetoothAdapter adapter;
    private BluetoothGattServer server;
    private BluetoothLeAdvertiser advertiser;
    private BluetoothLeScanner scanner;
    private Thread scanThread;
    private Thread monitorThread;

    private final Object serverLock = new Object();
    private volatile CountDownLatch serviceAddedLatch;

    public BleTransport(Context ctx, Listener listener) {
        this(ctx, listener, DEVICES, "VatraBLE", null);
    }

    public BleTransport(Context ctx, Listener listener, Service uuids, String logTag, String ownId) {
        this.uuids = uuids;
        this.logTag = logTag;
        this.ownId = ownId;
        this.ctx = ctx.getApplicationContext();
        this.listener = listener;
        this.control = Executors.newCachedThreadPool(r -> {
            Thread t = new Thread(r, "vatra-ble");
            t.setDaemon(true);
            return t;
        });
    }

    // ------------------------------------------------------------------ oprávnění a start

    public boolean hasPermissions() {
        if (Build.VERSION.SDK_INT >= 31) {
            return granted(Manifest.permission.BLUETOOTH_CONNECT)
                    && granted(Manifest.permission.BLUETOOTH_SCAN)
                    && granted(Manifest.permission.BLUETOOTH_ADVERTISE);
        }
        return granted(Manifest.permission.BLUETOOTH)
                && granted(Manifest.permission.ACCESS_FINE_LOCATION);
    }

    private boolean granted(String p) {
        try {
            return ctx.checkSelfPermission(p) == PackageManager.PERMISSION_GRANTED;
        } catch (Throwable t) {
            return false;
        }
    }

    public boolean isAvailable() {
        try {
            BluetoothManager bm = (BluetoothManager) ctx.getSystemService(Context.BLUETOOTH_SERVICE);
            adapter = bm == null ? null : bm.getAdapter();
            return adapter != null && adapter.isEnabled()
                    && ctx.getPackageManager().hasSystemFeature(PackageManager.FEATURE_BLUETOOTH_LE)
                    && hasPermissions();
        } catch (Throwable t) {
            return false;
        }
    }

    public boolean isReady() {
        return running && serverReady && isAvailable();
    }

    public synchronized void start() {
        if (running) return;
        if (!hasPermissions()) {
            LogStore.log(logTag, "BLE (GATT) start přeskočen | důvod: chybí oprávnění"
                    + (Build.VERSION.SDK_INT >= 31
                    ? " BLUETOOTH_SCAN/ADVERTISE/CONNECT"
                    : " BLUETOOTH + ACCESS_FINE_LOCATION"));
            return;
        }
        if (!isAvailable()) {
            LogStore.log(logTag, "BLE (GATT) start přeskočen | důvod: adaptér vypnutý,"
                    + " nepodporuje LE, nebo chybí oprávnění");
            return;
        }
        running = true;
        LogStore.log(logTag, "BLE (GATT) start | služba " + uuids.service
                + ", advertising=" + (adapter.isMultipleAdvertisementSupported() ? "ano" : "ne")
                + ", vlastní tag=" + Integer.toHexString(ownTag()));
        control.execute(this::setupServer);
        scanThread = new Thread(this::scanLoop, "vatra-ble-scan");
        scanThread.setDaemon(true);
        scanThread.start();
        monitorThread = new Thread(this::monitorLoop, "vatra-ble-monitor");
        monitorThread.setDaemon(true);
        monitorThread.start();
        try {
            ctx.registerReceiver(adapterState, new IntentFilter(BluetoothAdapter.ACTION_STATE_CHANGED));
        } catch (Throwable t) {
            LogStore.warn(logTag, "BLE: stav adaptéru nelze sledovat", t);
        }
    }

    /** Vypnutím Bluetooth server i reklama zaniknou, po zapnutí se musí založit znovu. */
    private final BroadcastReceiver adapterState = new BroadcastReceiver() {
        @Override
        public void onReceive(Context c, Intent intent) {
            int state = intent.getIntExtra(BluetoothAdapter.EXTRA_STATE, BluetoothAdapter.ERROR);
            if (state == BluetoothAdapter.STATE_TURNING_OFF || state == BluetoothAdapter.STATE_OFF) {
                control.execute(BleTransport.this::adapterOff);
            } else if (state == BluetoothAdapter.STATE_ON) {
                control.execute(() -> {
                    adapterOff();
                    setupServer();
                    wakeScan();
                });
            }
        }
    };

    private void adapterOff() {
        synchronized (setupLock) {
            if (!running) return;
            boolean was = serverReady || advertising;
            stopAdvertising();
            closeServer();
            for (Link l : allLinks()) l.closeQuietly("Bluetooth vypnuto");
            if (was) LogStore.log(logTag, "BLE: adaptér vypnut, spojení se ukončují");
        }
    }

    private void closeServer() {
        synchronized (serverLock) {
            if (server != null) {
                try { server.clearServices(); } catch (Throwable ignored) {}
                try { server.close(); } catch (Throwable ignored) {}
                server = null;
            }
            serverReady = false;
        }
    }

    public synchronized void stop() {
        if (!running) return;
        running = false;
        LogStore.log(logTag, "BLE (GATT) stop | důvod: vypnuto v nastavení nebo ukončení sítě");
        stopAdvertising();
        stopScan();
        try { ctx.unregisterReceiver(adapterState); } catch (Throwable ignored) {}
        closeServer();
        for (Link l : allLinks()) l.closeQuietly("BLE zastaveno");
        centralLinks.clear();
        peripheralLinks.clear();
        gattLinks.clear();
        attempts.clear();
        misses.clear();
        lastNearby.clear();
        lastSkipLog.clear();
        lastReset.clear();
        if (scanThread != null) scanThread.interrupt();
        if (monitorThread != null) monitorThread.interrupt();
        scanThread = monitorThread = null;
    }

    /** Příští connectTo proběhne hned; rozestupy hlídá volající. */
    public void resetAttempt(String mac) {
        if (mac == null) return;
        attempts.remove(mac.toUpperCase());
        misses.remove(mac.toUpperCase());
    }

    /** Změnila se situace (ztráta spojení, síť, obrazovka): přepočítat pauzu mezi skeny. */
    public void wakeScan() {
        synchronized (scanLock) {
            scanWake = true;
            scanLock.notifyAll();
        }
    }

    private List<Link> allLinks() {
        List<Link> out = new ArrayList<>();
        out.addAll(centralLinks.values());
        out.addAll(peripheralLinks.values());
        return out;
    }

    // ------------------------------------------------------------------ GATT server (periferní role)

    private void setupServer() {
        synchronized (setupLock) {
            if (running && !serverReady) prepareServer();
        }
    }

    private void prepareServer() {
        try {
            BluetoothManager bm = (BluetoothManager) ctx.getSystemService(Context.BLUETOOTH_SERVICE);
            if (bm == null) throw new IOException("BluetoothManager není dostupný");
            synchronized (serverLock) {
                if (server == null) {
                    server = bm.openGattServer(ctx, serverCallback);
                    if (server == null) throw new IOException("openGattServer vrátil null");
                }
                serviceAddedLatch = new CountDownLatch(1);
            }
            LogStore.log(logTag, "BLE server: přidávám GATT službu");
            BluetoothGattService service = new BluetoothGattService(
                    uuids.service, BluetoothGattService.SERVICE_TYPE_PRIMARY);
            BluetoothGattCharacteristic rx = new BluetoothGattCharacteristic(
                    uuids.rx,
                    BluetoothGattCharacteristic.PROPERTY_WRITE
                            | BluetoothGattCharacteristic.PROPERTY_WRITE_NO_RESPONSE,
                    BluetoothGattCharacteristic.PERMISSION_WRITE);
            BluetoothGattCharacteristic tx = new BluetoothGattCharacteristic(
                    uuids.tx,
                    BluetoothGattCharacteristic.PROPERTY_NOTIFY,
                    BluetoothGattCharacteristic.PERMISSION_READ);
            tx.addDescriptor(new BluetoothGattDescriptor(CCCD_UUID,
                    BluetoothGattDescriptor.PERMISSION_READ
                            | BluetoothGattDescriptor.PERMISSION_WRITE));
            service.addCharacteristic(rx);
            service.addCharacteristic(tx);
            if (!server.addService(service)) throw new IOException("addService odmítnuto");
            CountDownLatch latch = serviceAddedLatch;
            if (latch != null && !latch.await(6, TimeUnit.SECONDS)) {
                throw new IOException("addService timeout");
            }
            serverReady = true;
            com.otutom.notes.Bus.post(com.otutom.notes.Bus.CONNECTION, null);
            LogStore.log(logTag, "BLE server: GATT služba připravena");
            startAdvertising();
        } catch (Throwable t) {
            closeServer();
            LogStore.warn(logTag, "BLE server se nepodařilo připravit | důvod: "
                    + t.getMessage(), t);
        }
    }

    private final BluetoothGattServerCallback serverCallback = new BluetoothGattServerCallback() {
        @Override
        public void onServiceAdded(int status, BluetoothGattService service) {
            CountDownLatch latch = serviceAddedLatch;
            if (latch != null) latch.countDown();
            LogStore.log(logTag, "BLE server: onServiceAdded status=" + status
                    + (status == BluetoothGatt.GATT_SUCCESS ? " (OK)" : " (chyba)"));
        }

        @Override
        public void onConnectionStateChange(BluetoothDevice device, int status, int newState) {
            String mac = safeAddress(device);
            if (newState == android.bluetooth.BluetoothProfile.STATE_CONNECTED) {
                // Nové fyzické spojení od stejného MAC. Případný starý Link
                // patří předchozímu spojení a jeho šifrovací stav už neplatí
                // – kdyby zůstal, první rámec by skončil decrypt failed.
                Link stale = peripheralLinks.get(mac);
                if (stale != null) stale.retire("nahrazeno novým BLE spojením");
                peripheralMtu.put(mac, MIN_MTU);
                LogStore.log(logTag, "BLE periferní spojení navázáno mac=" + mac
                        + " status=" + status);
            } else if (newState == android.bluetooth.BluetoothProfile.STATE_DISCONNECTED) {
                Link l = peripheralLinks.remove(mac);
                if (l != null) l.onDisconnected("periferní GATT odpojeno, status=" + status);
                peripheralMtu.remove(mac);
                LogStore.log(logTag, "BLE periferní spojení ukončeno mac=" + mac
                        + " status=" + status);
            }
        }

        @Override
        public void onMtuChanged(BluetoothDevice device, int mtu) {
            String mac = safeAddress(device);
            peripheralMtu.put(mac, mtu);
            Link l = peripheralLinks.get(mac);
            if (l != null) l.setMtu(mtu);
            LogStore.log(logTag, "BLE server: MTU=" + mtu + " mac=" + mac);
        }

        @Override
        public void onDescriptorWriteRequest(BluetoothDevice device, int requestId,
                                             BluetoothGattDescriptor descriptor,
                                             boolean preparedWrite, boolean responseNeeded,
                                             int offset, byte[] value) {
            if (descriptor == null || !CCCD_UUID.equals(descriptor.getUuid())) {
                respond(device, requestId, responseNeeded);
                return;
            }
            boolean enable = value != null && value.length > 0
                    && (value[0] & 0x01) != 0;
            String mac = safeAddress(device);
            // Zápis CCCD je začátek nové relace protistrany (centrální strana
            // ho posílá jednou po každém připojení). Když se druhý telefon
            // připojí znovu přes stále živé fyzické spojení – typicky po
            // restartu nebo aktualizaci aplikace – nepřijde žádné
            // onConnectionStateChange a starý Link by dál četl data nové
            // relace starými klíči („decrypt failed“, „expected hello“).
            Link old = peripheralLinks.get(mac);
            if (old != null) {
                old.retire(enable ? "protistrana obnovila odběr (nová relace)"
                        : "protistrana vypnula notifikace");
            }
            Link l = enable ? newPeripheralLink(device) : null;
            // Stav je zapsaný dřív, než protistrana dostane potvrzení
            // a začne posílat data.
            respond(device, requestId, responseNeeded);
            LogStore.log(logTag, "BLE server: notifikace " + (enable ? "zapnuty" : "vypnuty")
                    + " mac=" + mac);
            if (l != null) l.startIfReady(false);
        }

        @Override
        public void onCharacteristicWriteRequest(BluetoothDevice device, int requestId,
                                                 BluetoothGattCharacteristic characteristic,
                                                 boolean preparedWrite, boolean responseNeeded,
                                                 int offset, byte[] value) {
            respond(device, requestId, responseNeeded);
            if (characteristic == null || !uuids.rx.equals(characteristic.getUuid())) return;
            String mac = safeAddress(device);
            Link l = peripheralLinks.get(mac);
            if (l == null || l.closed || !l.subscribed) {
                // Zapisuje centrální strana, která se u nás nepřihlásila
                // k odběru – drží starou relaci (třeba z doby před naším
                // restartem). Data nepatří žádnému spojení: zahodit a dát
                // jí vědět, ať se připojí znovu.
                sendSessionReset(device, mac);
                return;
            }
            if (value != null && value.length > 0) l.deliver(value);
        }

        @Override
        public void onNotificationSent(BluetoothDevice device, int status) {
            Link l = peripheralLinks.get(safeAddress(device));
            if (l != null) l.onNotifySent(status);
        }
    };

    /** Nový periferní Link pro relaci, která právě zapnula notifikace. */
    private Link newPeripheralLink(BluetoothDevice device) {
        String mac = safeAddress(device);
        Link l = new Link(mac, device, false, null);
        // MTU mohlo být vyjednáno dřív, než vznikl Link (CCCD přichází
        // až po něm); bez uložené hodnoty by se posílalo po 20 bajtech.
        Integer mtu = peripheralMtu.get(mac);
        if (mtu != null) l.setMtu(mtu);
        l.subscribed = true;
        Link prev = peripheralLinks.put(mac, l);
        if (prev != null && prev != l) prev.retire("nahrazeno novou relací");
        LogStore.log(logTag, "BLE server: vytvářím link pro mac=" + mac
                + " MTU=" + l.mtu);
        return l;
    }

    private void respond(BluetoothDevice device, int requestId, boolean responseNeeded) {
        if (!responseNeeded) return;
        BluetoothGattServer s = server;
        if (s == null) return;
        try {
            s.sendResponse(device, requestId, BluetoothGatt.GATT_SUCCESS, 0, null);
        } catch (Throwable ignored) {}
    }

    /**
     * Pošle zařízení se starou relací notifikaci s nesmyslnou délkou rámce.
     * Jeho spojení ji nepřečte a hned se uzavře, takže se během pár sekund
     * připojí znovu – místo čekání minuty na watchdog. Zdravé relace to
     * nezasáhne: ty se vždy nejdřív přihlásí k odběru.
     */
    private void sendSessionReset(BluetoothDevice device, String mac) {
        long now = SystemClock.uptimeMillis();
        Long last = lastReset.get(mac);
        if (last != null && now - last < SESSION_RESET_INTERVAL_MS) return;
        lastReset.put(mac, now);
        BluetoothGattServer s = server;
        BluetoothGattCharacteristic t = s == null ? null : serverTx(s);
        int rc = -1;
        try {
            if (t != null) rc = notifyRaw(s, device, t, SESSION_RESET);
        } catch (Throwable ignored) {}
        LogStore.log(logTag, "BLE zápis od mac=" + mac + " bez odběru (stará relace"
                + " protistrany) → data zahozena, posílám reset relace (kód " + rc + ")");
    }

    private BluetoothGattCharacteristic serverTx(BluetoothGattServer s) {
        BluetoothGattService svc = s.getService(uuids.service);
        return svc == null ? null : svc.getCharacteristic(uuids.tx);
    }

    /** Notifikace s hodnotou předanou přímo; vrací kód BluetoothStatusCodes (0 = OK). */
    private int notifyRaw(BluetoothGattServer s, BluetoothDevice device,
                          BluetoothGattCharacteristic t, byte[] value) {
        if (Build.VERSION.SDK_INT >= 33) {
            return s.notifyCharacteristicChanged(device, t, false, value);
        }
        // Do API 32 jde hodnota jen přes sdílenou charakteristiku – nastavit
        // a odeslat musí jedno vlákno naráz, jinak by si linky přepsaly data.
        synchronized (legacyTxLock) {
            t.setValue(value);
            return s.notifyCharacteristicChanged(device, t, false) ? 0 : -1;
        }
    }

    // ------------------------------------------------------------------ advertising

    private void startAdvertising() {
        if (!running || advertising) return;
        try {
            BluetoothManager bm = (BluetoothManager) ctx.getSystemService(Context.BLUETOOTH_SERVICE);
            adapter = bm == null ? null : bm.getAdapter();
            if (adapter == null || !adapter.isEnabled()) return;
            if (!adapter.isMultipleAdvertisementSupported()) {
                LogStore.log(logTag, "BLE advertising není podporován |"
                        + " důvod: adaptér neumí periferní roli, zůstává jen centrální");
                return;
            }
            advertiser = adapter.getBluetoothLeAdvertiser();
            if (advertiser == null) {
                LogStore.log(logTag, "BLE advertising není dostupný | důvod: advertiser je null");
                return;
            }
            AdvertiseSettings settings = new AdvertiseSettings.Builder()
                    // Reklama běží pořád; 250 ms stačí i úspornému skenu druhého zařízení.
                    .setAdvertiseMode(ownId == null ? AdvertiseSettings.ADVERTISE_MODE_BALANCED
                            : AdvertiseSettings.ADVERTISE_MODE_LOW_LATENCY)
                    .setTxPowerLevel(AdvertiseSettings.ADVERTISE_TX_POWER_MEDIUM)
                    .setConnectable(true)
                    .setTimeout(0)
                    .build();
            // Název zařízení záměrně neposíláme – Android setName() při
            // stejném názvu nevyšle broadcast a advertising by se zasekl.
            AdvertiseData data = new AdvertiseData.Builder()
                    .addServiceUuid(new ParcelUuid(uuids.service))
                    .addManufacturerData(COMPANY_ID, tagBytes(ownTag()))
                    .setIncludeDeviceName(false)
                    .build();
            advertising = true;
            advertiser.startAdvertising(settings, data, advertiseCallback);
        } catch (Throwable t) {
            advertising = false;
            LogStore.warn(logTag, "BLE advertising nelze spustit", t);
        }
    }

    private void stopAdvertising() {
        advertising = false;
        try {
            if (advertiser != null) advertiser.stopAdvertising(advertiseCallback);
        } catch (Throwable ignored) {}
        advertiser = null;
    }

    private final AdvertiseCallback advertiseCallback = new AdvertiseCallback() {
        @Override
        public void onStartSuccess(AdvertiseSettings settingsInEffect) {
            LogStore.log(logTag, "BLE advertising běží | služba=" + uuids.service
                    + ", tag=" + Integer.toHexString(ownTag()));
        }

        @Override
        public void onStartFailure(int errorCode) {
            advertising = false;
            LogStore.log(logTag, "BLE advertising selhal | kód=" + errorCode
                    + " (" + advertiseError(errorCode) + ")");
        }
    };

    private static String advertiseError(int code) {
        switch (code) {
            case AdvertiseCallback.ADVERTISE_FAILED_DATA_TOO_LARGE:
                return "data jsou příliš velká";
            case AdvertiseCallback.ADVERTISE_FAILED_TOO_MANY_ADVERTISERS:
                return "příliš mnoho advertiserů";
            case AdvertiseCallback.ADVERTISE_FAILED_ALREADY_STARTED:
                return "už běží";
            case AdvertiseCallback.ADVERTISE_FAILED_INTERNAL_ERROR:
                return "interní chyba";
            case AdvertiseCallback.ADVERTISE_FAILED_FEATURE_UNSUPPORTED:
                return "funkce není podporována";
            default:
                return "neznámá chyba";
        }
    }

    // ------------------------------------------------------------------ skenování (centrální role)

    private void scanLoop() {
        // Nejdřív necháme doběhnout advertising, aby se obě role nepraly.
        try { Thread.sleep(2500); } catch (InterruptedException e) { return; }
        boolean logNext = true;
        int scans = 0;
        long scanned = 0, since = SystemClock.elapsedRealtime();
        while (running) {
            try {
                BluetoothManager bm = (BluetoothManager) ctx.getSystemService(Context.BLUETOOTH_SERVICE);
                adapter = bm == null ? null : bm.getAdapter();
                if (adapter == null || !adapter.isEnabled() || !hasPermissions()) {
                    Thread.sleep(5000);
                    continue;
                }
                scanner = adapter.getBluetoothLeScanner();
                if (scanner == null) {
                    LogStore.log(logTag, "BLE skenování není dostupné | důvod: scanner je null");
                    Thread.sleep(10000);
                    continue;
                }
                ScanFilter filter = new ScanFilter.Builder()
                        .setServiceUuid(new ParcelUuid(uuids.service))
                        .build();
                boolean full = listener.scanPauseMs() <= 10_000L;
                ScanSettings settings = new ScanSettings.Builder()
                        .setScanMode(full ? ScanSettings.SCAN_MODE_LOW_LATENCY
                                : ScanSettings.SCAN_MODE_LOW_POWER)
                        .setReportDelay(0)
                        .build();
                scanner.startScan(Collections.singletonList(filter), settings, scanCallback);
                long begun = SystemClock.elapsedRealtime();
                if (logNext) {
                    LogStore.log(logTag, "BLE skenování běží (" + (full ? "naplno" : "úsporně")
                            + ") | hledám službu " + uuids.service);
                    logNext = false;
                }
                Thread.sleep(full ? Backoff.SCAN_VISIBLE_MS : Backoff.SCAN_BACKGROUND_MS);
                stopScan();
                long stopped = SystemClock.elapsedRealtime();
                scans++;
                scanned += stopped - begun;
                if (stopped - since >= 3_600_000L) {
                    LogStore.log(logTag, "BLE skenování za " + (stopped - since) / 60_000L + " min: "
                            + scans + "×, celkem " + scanned / 1000 + " s");
                    scans = 0;
                    scanned = 0;
                    since = stopped;
                }
                pauseScan(stopped);
            } catch (InterruptedException e) {
                return;
            } catch (Throwable t) {
                stopScan();
                logNext = true;
                LogStore.warn(logTag, "BLE skenování selhalo", t);
                try { Thread.sleep(5000); } catch (InterruptedException e) { return; }
            }
        }
    }

    /** Pauza se přepočítá po wakeScan() a nejpozději za minutu (čas ve spánku procesoru se jinak nepočítá). */
    private void pauseScan(long from) throws InterruptedException {
        while (running) {
            synchronized (scanLock) {
                scanWake = false;
            }
            long left = from + listener.scanPauseMs() - SystemClock.elapsedRealtime();
            if (left <= 0) return;
            synchronized (scanLock) {
                if (!scanWake) scanLock.wait(Math.min(left, 60_000L));
            }
        }
    }

    private void stopScan() {
        try {
            if (scanner != null) scanner.stopScan(scanCallback);
        } catch (Throwable ignored) {}
        scanner = null;
    }

    private final ScanCallback scanCallback = new ScanCallback() {
        @Override
        public void onScanResult(int callbackType, ScanResult result) {
            if (result == null || result.getDevice() == null) return;
            BluetoothDevice dev = result.getDevice();
            String mac = safeAddress(dev);
            int tag = tagFrom(result.getScanRecord());
            if (notedDevices.add(mac)) {
                LogStore.log(logTag, "BLE v okolí: mac=" + mac
                        + " tag=" + (tag == 0 ? "?" : Integer.toHexString(tag))
                        + " rssi=" + result.getRssi()
                        + (listener.isKnownBleTag(tag) ? " (známý kontakt)" : " (neznámý)"));
            }
            // Skener hlásí každou reklamu (i desetkrát za sekundu); Engine
            // u každé čte kontakty z databáze, stačí mu jedna za 2 s.
            long now = SystemClock.uptimeMillis();
            Long last = lastNearby.get(mac);
            if (last != null && now - last < NEARBY_THROTTLE_MS) return;
            lastNearby.put(mac, now);
            listener.onBleNearby(mac, tag, result.getRssi());
        }

        @Override
        public void onScanFailed(int errorCode) {
            LogStore.log(logTag, "BLE skenování selhalo | kód=" + errorCode);
        }
    };

    private static int tagFrom(ScanRecord record) {
        if (record == null) return 0;
        byte[] data = null;
        try {
            data = record.getManufacturerSpecificData(COMPANY_ID);
        } catch (Throwable ignored) {}
        if (data == null || data.length < 4) return 0;
        return ((data[0] & 0xFF) << 24) | ((data[1] & 0xFF) << 16)
                | ((data[2] & 0xFF) << 8) | (data[3] & 0xFF);
    }

    // ------------------------------------------------------------------ centrální připojení

    public void connectTo(final String mac) {
        final String key = mac == null ? null : mac.toUpperCase();
        if (key == null || key.isEmpty()) return;
        if (!running) {
            LogStore.log(logTag, "BLE připojení " + key + " přeskočeno | důvod: BLE není spuštěno");
            return;
        }
        if (!hasPermissions() || adapter == null || !adapter.isEnabled()) {
            LogStore.log(logTag, "BLE připojení " + key + " přeskočeno | důvod: chybí oprávnění nebo adaptér");
            return;
        }
        Link existing = centralLinks.get(key);
        if (existing != null && !existing.closed) {
            long t = SystemClock.uptimeMillis();
            Long logged = lastSkipLog.get(key);
            if (logged == null || t - logged >= SKIP_LOG_INTERVAL_MS) {
                lastSkipLog.put(key, t);
                LogStore.log(logTag, "BLE připojení " + key + " přeskočeno | důvod: link už existuje"
                        + " (" + (existing.ready ? "připraven" : "navazuje se") + ")");
            }
            return;
        }
        long now = System.currentTimeMillis();
        Long last = attempts.get(key);
        if (last != null && now - last < 12_000) {
            return;
        }
        Long nearby = lastNearby.get(key);
        if (nearby != null && SystemClock.uptimeMillis() - nearby < NEARBY_FRESH_MS) misses.remove(key);
        int missed = misses.getOrDefault(key, 0);
        if (missed >= STALE_AFTER && last != null && now - last < STALE_RETRY_MS) return;
        misses.put(key, missed + 1);
        attempts.put(key, now);
        control.execute(() -> {
            BluetoothGatt gatt = null;
            try {
                BluetoothDevice dev = adapter.getRemoteDevice(key);
                LogStore.log(logTag, "BLE připojuji " + key + " (centrální role)");
                gatt = dev.connectGatt(ctx, false, gattCallback, BluetoothDevice.TRANSPORT_LE);
                if (gatt == null) throw new IOException("connectGatt vrátil null");
                Link l = new Link(key, dev, true, gatt);
                centralLinks.put(key, l);
                gattLinks.put(gatt, l);
                final BluetoothGatt fg = gatt;
                control.execute(() -> timeoutConnect(key, fg));
            } catch (Throwable t) {
                if (gatt != null) {
                    try { gatt.close(); } catch (Throwable ignored) {}
                }
                LogStore.log(logTag, "BLE připojení " + key + " selhalo | důvod: " + t.getMessage());
            }
        });
    }

    private void timeoutConnect(String mac, BluetoothGatt gatt) {
        try { Thread.sleep(CONNECT_TIMEOUT_MS); } catch (InterruptedException e) { return; }
        Link l = gattLinks.get(gatt);
        if (l != null && !l.ready && !l.closed) {
            LogStore.log(logTag, "BLE spojení " + mac + " timeout po "
                    + (CONNECT_TIMEOUT_MS / 1000) + " s | stav: GATT navázáno="
                    + l.connected + ", služby=" + l.servicesFound);
            l.closeQuietly("GATT timeout");
        }
    }

    private final BluetoothGattCallback gattCallback = new BluetoothGattCallback() {
        @Override
        public void onConnectionStateChange(BluetoothGatt gatt, int status, int newState) {
            Link l = gattLinks.get(gatt);
            if (l == null) return;
            l.connected = newState == android.bluetooth.BluetoothProfile.STATE_CONNECTED;
            LogStore.log(logTag, "BLE centrální stav " + l.mac + ": "
                    + (l.connected ? "připojeno" : "odpojeno") + " status=" + status);
            if (l.connected) {
                try { gatt.requestConnectionPriority(BluetoothGatt.CONNECTION_PRIORITY_HIGH); } catch (Throwable ignored) {}
                if (!gatt.requestMtu(PREFERRED_MTU)) {
                    LogStore.log(logTag, "BLE " + l.mac + ": requestMtu odmítnut, zkouším discovery");
                    l.discoverServices();
                }
            } else {
                l.onDisconnected("centrální GATT odpojeno, status=" + status);
            }
        }

        @Override
        public void onMtuChanged(BluetoothGatt gatt, int mtu, int status) {
            Link l = gattLinks.get(gatt);
            if (l == null) return;
            l.setMtu(mtu);
            LogStore.log(logTag, "BLE " + l.mac + ": MTU=" + mtu + " status=" + status);
            l.discoverServices();
        }

        @Override
        public void onServicesDiscovered(BluetoothGatt gatt, int status) {
            Link l = gattLinks.get(gatt);
            if (l == null) return;
            l.servicesFound = true;
            if (status != BluetoothGatt.GATT_SUCCESS) {
                l.closeQuietly("discovery status=" + status);
                return;
            }
            BluetoothGattService svc = gatt.getService(uuids.service);
            BluetoothGattCharacteristic rx = svc == null ? null : svc.getCharacteristic(uuids.rx);
            if (rx == null) {
                l.closeQuietly("chybí RX charakteristika");
                return;
            }
            l.tx = svc.getCharacteristic(uuids.tx);
            subscribe(l, gatt, 0);
        }

        /**
         * Zapne notifikace TX charakteristiky. Android GATT občas odmítne
         * zápis CCCD, pokud ještě běží jiná operace – zkusí se proto znovu.
         */
        private void subscribe(Link l, BluetoothGatt gatt, int attempt) {
            if (l == null || l.closed || l.subscribed) return;
            BluetoothGattService svc = gatt.getService(uuids.service);
            BluetoothGattCharacteristic tx = svc == null ? null : svc.getCharacteristic(uuids.tx);
            if (tx == null) {
                l.closeQuietly("chybí TX charakteristika");
                return;
            }
            l.tx = tx;
            gatt.setCharacteristicNotification(tx, true);
            BluetoothGattDescriptor cccd = tx.getDescriptor(CCCD_UUID);
            if (cccd == null) {
                l.closeQuietly("chybí CCCD descriptor");
                return;
            }
            cccd.setValue(BluetoothGattDescriptor.ENABLE_NOTIFICATION_VALUE);
            if (gatt.writeDescriptor(cccd)) return;
            if (attempt >= 2) {
                l.closeQuietly("writeDescriptor odmítnuto");
                return;
            }
            LogStore.log(logTag, "BLE " + l.mac + ": writeDescriptor odmítnut, opakuji ("
                    + (attempt + 2) + "/3)");
            final int next = attempt + 1;
            control.execute(() -> {
                try { Thread.sleep(400); } catch (InterruptedException e) { return; }
                subscribe(l, gatt, next);
            });
        }

        @Override
        public void onDescriptorWrite(BluetoothGatt gatt, BluetoothGattDescriptor descriptor, int status) {
            Link l = gattLinks.get(gatt);
            if (l == null) return;
            if (descriptor == null || !CCCD_UUID.equals(descriptor.getUuid())) return;
            if (status != BluetoothGatt.GATT_SUCCESS) {
                l.closeQuietly("CCCD status=" + status);
                return;
            }
            l.subscribed = true;
            LogStore.log(logTag, "BLE " + l.mac + ": notifikace zapnuty, link připraven");
            l.startIfReady(true);
        }

        @Override
        public void onCharacteristicWrite(BluetoothGatt gatt, BluetoothGattCharacteristic ch, int status) {
            Link l = gattLinks.get(gatt);
            if (l != null && ch != null && uuids.rx.equals(ch.getUuid())) {
                l.onWriteComplete(status);
            }
        }

        @Override
        public void onCharacteristicChanged(BluetoothGatt gatt, BluetoothGattCharacteristic ch) {
            Link l = gattLinks.get(gatt);
            if (l != null && ch != null && uuids.tx.equals(ch.getUuid())) {
                l.deliver(ch.getValue());
            }
        }

        @Override
        public void onCharacteristicChanged(BluetoothGatt gatt, BluetoothGattCharacteristic ch,
                                            byte[] value) {
            Link l = gattLinks.get(gatt);
            if (l != null && ch != null && uuids.tx.equals(ch.getUuid())) {
                l.deliver(value);
            }
        }
    };

    // ------------------------------------------------------------------ hlídání

    private void monitorLoop() {
        while (running) {
            try {
                Thread.sleep(30_000L);
                if (!running) return;
                BluetoothManager bm = (BluetoothManager) ctx.getSystemService(Context.BLUETOOTH_SERVICE);
                adapter = bm == null ? null : bm.getAdapter();
                if (adapter == null || !adapter.isEnabled()) {
                    if (advertising || serverReady) adapterOff();
                    continue;
                }
                if (!serverReady) {
                    control.execute(this::setupServer);
                } else if (!advertising) {
                    control.execute(this::startAdvertising);
                }
                long now = SystemClock.uptimeMillis();
                for (Link l : allLinks()) {
                    if (!l.closed && now - l.lastInbound > LINK_IDLE_TIMEOUT_MS) {
                        l.closeQuietly("žádná data " + (LINK_IDLE_TIMEOUT_MS / 1000)
                                + " s (watchdog)");
                    }
                }
            } catch (InterruptedException e) {
                return;
            } catch (Throwable t) {
                Log.w(logTag, "BLE monitor", t);
            }
        }
    }

    // ------------------------------------------------------------------ spojení a přenos

    private final class Link implements BleStream {
        final String mac;
        final BluetoothDevice device;
        final boolean central;
        final BluetoothGatt gatt;
        final ChunkInput in = new ChunkInput();
        final Out out = new Out(this);
        final AtomicBoolean started = new AtomicBoolean(false);
        final Object writeLock = new Object();
        volatile BluetoothGattCharacteristic tx;
        volatile int mtu = MIN_MTU;
        volatile boolean subscribed;
        volatile boolean connected;
        volatile boolean servicesFound;
        volatile boolean ready;
        volatile boolean closed;
        volatile long lastInbound = SystemClock.uptimeMillis();
        private volatile CountDownLatch pending;
        private volatile int pendingStatus = -1;

        Link(String mac, BluetoothDevice device, boolean central, BluetoothGatt gatt) {
            this.mac = mac;
            this.device = device;
            this.central = central;
            this.gatt = gatt;
        }

        @Override public InputStream input() { return in; }
        @Override public OutputStream output() { return out; }
        @Override public String mac() { return mac; }
        @Override public boolean initiator() { return central; }

        void setMtu(int value) {
            mtu = Math.max(MIN_MTU, value);
        }

        int maxPayload() {
            return Math.min(MAX_ATTR_LEN, Math.max(20, mtu - 3));
        }

        void startIfReady(boolean centralReady) {
            if (closed) return;
            if (!subscribed) return;
            if (central && !centralReady) return;
            if (!started.compareAndSet(false, true)) return;
            ready = true;
            if (central) misses.remove(mac);
            LogStore.log(logTag, "BLE link připraven mac=" + mac
                    + " role=" + (central ? "centrální" : "periferní")
                    + " MTU=" + mtu);
            try {
                listener.onBleStream(this, mac, central);
            } catch (Throwable t) {
                LogStore.warn(logTag, "BLE link " + mac + " nelze předat enginu", t);
                closeQuietly("engine odmítl link");
            }
        }

        void discoverServices() {
            if (gatt == null || closed || servicesFound) return;
            if (!gatt.discoverServices()) {
                closeQuietly("discoverServices odmítnuto");
            }
        }

        void deliver(byte[] value) {
            if (closed || value == null || value.length == 0) return;
            lastInbound = SystemClock.uptimeMillis();
            in.offer(Arrays.copyOf(value, value.length));
        }

        void onWriteComplete(int status) {
            CountDownLatch l = pending;
            if (l == null) return;
            pendingStatus = status;
            l.countDown();
        }

        void onNotifySent(int status) {
            CountDownLatch l = pending;
            if (l == null) return;
            pendingStatus = status;
            l.countDown();
        }

        void sendChunk(byte[] chunk) throws IOException {
            if (chunk.length > MAX_ATTR_LEN) {
                throw new IOException("BLE blok " + chunk.length + " B je delší než "
                        + MAX_ATTR_LEN + " B");
            }
            synchronized (writeLock) {
                long deadline = SystemClock.uptimeMillis() + BUSY_RETRY_MS;
                int tries = 0;
                CountDownLatch latch;
                while (true) {
                    if (closed) throw new IOException("BLE link uzavřen");
                    if (!subscribed) throw new IOException("BLE notifikace nejsou zapnuté");
                    latch = new CountDownLatch(1);
                    pending = latch;
                    pendingStatus = -1;
                    tries++;
                    int rc;
                    try {
                        rc = submit(chunk);
                    } catch (IOException e) {
                        pending = null;
                        throw e;
                    }
                    if (rc == 0) break;
                    pending = null;
                    // Android odmítá zápis, dokud nedoběhne předchozí GATT
                    // operace (kód 201 = zaneprázdněno, u notifikací často
                    // jen „neznámá chyba“; starší API vrací jen false).
                    // Krátce počkat a zkusit znovu místo shození celého linku.
                    boolean retryable = rc == -1 || rc == ERROR_BUSY || rc == ERROR_UNKNOWN;
                    if (!retryable || SystemClock.uptimeMillis() >= deadline) {
                        throw new IOException((central ? "writeCharacteristic odmítnuto"
                                : "notifyCharacteristicChanged odmítnuto")
                                + " (kód " + rc + ", pokusů " + tries + ")");
                    }
                    try {
                        Thread.sleep(BUSY_RETRY_STEP_MS);
                    } catch (InterruptedException e) {
                        Thread.currentThread().interrupt();
                        throw new IOException("BLE zápis přerušen");
                    }
                }
                try {
                    if (!latch.await(WRITE_TIMEOUT_MS, TimeUnit.MILLISECONDS)) {
                        pending = null;
                        throw new IOException("BLE zápis timeout " + WRITE_TIMEOUT_MS + " ms");
                    }
                } catch (InterruptedException e) {
                    Thread.currentThread().interrupt();
                    pending = null;
                    throw new IOException("BLE zápis přerušen");
                }
                pending = null;
                if (closed) throw new IOException("BLE link uzavřen během zápisu");
                if (pendingStatus != BluetoothGatt.GATT_SUCCESS) {
                    throw new IOException("BLE zápis status=" + pendingStatus);
                }
            }
        }

        /**
         * Odešle jeden blok; vrací 0 = přijato ke zpracování, jinak kód
         * BluetoothStatusCodes (−1 = starší API vrátilo false). Od API 33 se
         * hodnota předává přímo – sdílená charakteristika se nepřepisuje.
         */
        private int submit(byte[] chunk) throws IOException {
            try {
                if (central) {
                    if (gatt == null) throw new IOException("GATT není dostupné");
                    BluetoothGattService svc = gatt.getService(uuids.service);
                    BluetoothGattCharacteristic rx = svc == null ? null : svc.getCharacteristic(uuids.rx);
                    if (rx == null) throw new IOException("chybí RX charakteristika");
                    if (Build.VERSION.SDK_INT >= 33) {
                        return gatt.writeCharacteristic(rx, chunk, rx.getWriteType());
                    }
                    rx.setValue(chunk);
                    return gatt.writeCharacteristic(rx) ? 0 : -1;
                }
                BluetoothGattServer s = server;
                if (s == null) throw new IOException("GATT server není dostupný");
                BluetoothGattCharacteristic t = tx;
                if (t == null) {
                    t = serverTx(s);
                    tx = t;
                }
                if (t == null) throw new IOException("chybí TX charakteristika");
                return notifyRaw(s, device, t, chunk);
            } catch (IOException e) {
                throw e;
            } catch (SecurityException e) {
                throw new IOException("chybí oprávnění Bluetooth: " + e.getMessage(), e);
            } catch (RuntimeException e) {
                // Např. IllegalArgumentException u nepovolené délky – nemá
                // smysl opakovat.
                throw new IOException("BLE zápis odmítnut: " + e, e);
            }
        }

        void onDisconnected(String reason) {
            closeQuietly(reason);
        }

        /** Uzavře Link bez zásahu do GATT spojení – to už nahradilo nové. */
        void retire(String reason) {
            if (closed) return;
            closed = true;
            ready = false;
            in.eof();
            CountDownLatch l = pending;
            if (l != null) {
                pendingStatus = -1;
                l.countDown();
            }
            centralLinks.remove(mac, this);
            peripheralLinks.remove(mac, this);
            LogStore.log(logTag, "BLE link ukončen mac=" + mac
                    + (reason == null ? "" : " | důvod: " + reason));
        }

        void closeQuietly(String reason) {
            if (closed) return;
            closed = true;
            ready = false;
            in.eof();
            CountDownLatch l = pending;
            if (l != null) {
                pendingStatus = -1;
                l.countDown();
            }
            centralLinks.remove(mac, this);
            peripheralLinks.remove(mac, this);
            if (gatt != null) {
                gattLinks.remove(gatt);
                try { gatt.disconnect(); } catch (Throwable ignored) {}
                try { gatt.close(); } catch (Throwable ignored) {}
            }
            if (!central) {
                // Fyzické spojení může sdílet i náš centrální link ke
                // stejnému zařízení – ten by cancelConnection shodil taky.
                Link sibling = centralLinks.get(mac);
                boolean siblingAlive = sibling != null && !sibling.closed;
                if (!siblingAlive) {
                    try { if (server != null) server.cancelConnection(device); } catch (Throwable ignored) {}
                }
            }
            LogStore.log(logTag, "BLE link uzavřen mac=" + mac
                    + (reason == null ? "" : " | důvod: " + reason));
        }

        @Override
        public void close() {
            closeQuietly(null);
        }
    }

    /** Výstupní proud: skládá bajty a posílá je v chuncích podle MTU. */
    private static final class Out extends OutputStream {
        private final Link link;
        private final byte[] small = new byte[32];
        private int smallLen;

        Out(Link link) {
            this.link = link;
        }

        @Override
        public void write(int b) throws IOException {
            if (smallLen == small.length) flushSmall();
            small[smallLen++] = (byte) b;
        }

        @Override
        public void write(byte[] b, int off, int len) throws IOException {
            if (b == null) throw new NullPointerException();
            if (off < 0 || len < 0 || off + len > b.length) throw new IndexOutOfBoundsException();
            if (len == 0) return;
            if (smallLen > 0) {
                // Délka rámce (4 B přes write(int)) jde v jednom bloku s daty
                // – dřív to byl samostatný GATT zápis navíc u každého rámce.
                byte[] joined = new byte[smallLen + len];
                System.arraycopy(small, 0, joined, 0, smallLen);
                System.arraycopy(b, off, joined, smallLen, len);
                smallLen = 0;
                send(joined, 0, joined.length);
                return;
            }
            send(b, off, len);
        }

        private void flushSmall() throws IOException {
            if (smallLen == 0) return;
            byte[] out = Arrays.copyOf(small, smallLen);
            smallLen = 0;
            send(out, 0, out.length);
        }

        private void send(byte[] b, int off, int len) throws IOException {
            if (link.closed) throw new IOException("BLE link uzavřen");
            // MTU se mohlo změnit – velikost bloku se čte při každém odeslání.
            int chunk = link.maxPayload();
            while (len > 0) {
                int n = Math.min(chunk, len);
                link.sendChunk(Arrays.copyOfRange(b, off, off + n));
                off += n;
                len -= n;
            }
        }

        @Override
        public void flush() throws IOException {
            flushSmall();
        }

        @Override
        public void close() throws IOException {
            flushSmall();
        }
    }

    // ------------------------------------------------------------------ pomocné

    private int ownTag() {
        try {
            return tagOf(ownId != null ? ownId : IdentityStore.get(ctx).id);
        } catch (Throwable t) {
            return 0;
        }
    }

    /** První čtyři bajty peer ID – stejný výpočet používá Engine u kontaktů. */
    public static int tagOf(String peerId) {
        if (peerId == null || peerId.length() < 8) return 0;
        try {
            return (int) Long.parseLong(peerId.substring(0, 8), 16);
        } catch (Throwable t) {
            return 0;
        }
    }

    public static byte[] tagBytes(int tag) {
        return new byte[]{(byte) (tag >>> 24), (byte) (tag >>> 16),
                (byte) (tag >>> 8), (byte) tag};
    }

    private static String safeAddress(BluetoothDevice device) {
        try {
            String a = device.getAddress();
            return a == null ? "?" : a.toUpperCase();
        } catch (Throwable t) {
            return "?";
        }
    }
}
