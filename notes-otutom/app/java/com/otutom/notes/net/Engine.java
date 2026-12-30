package com.otutom.notes.net;

import com.otutom.notes.core.Lang;
import android.content.Context;
import android.util.Log;

import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.net.InetSocketAddress;
import java.net.ServerSocket;
import java.net.Socket;
import java.security.MessageDigest;
import java.security.interfaces.ECPrivateKey;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.atomic.AtomicInteger;

import com.otutom.notes.App;
import com.otutom.notes.Bus;
import com.otutom.notes.IdentityStore;
import com.otutom.notes.LogStore;
import com.otutom.notes.R;
import com.otutom.notes.core.Backoff;
import com.otutom.notes.core.Crypto;
import com.otutom.notes.core.Invite;
import com.otutom.notes.core.Protocol;
import com.otutom.notes.core.DeviceSets;
import com.otutom.notes.core.SetRoster;
import com.otutom.notes.core.TagSync;
import com.otutom.notes.core.Wire;
import com.otutom.notes.data.Contact;
import com.otutom.notes.data.Db;
import com.otutom.notes.data.Group;
import com.otutom.notes.data.Member;
import com.otutom.notes.data.Message;
import com.otutom.notes.data.Note;
import com.otutom.notes.core.PluginSpaces;
import com.otutom.notes.data.PluginRecord;
import com.otutom.notes.data.PendingRequest;
import com.otutom.notes.media.AttachmentStore;
import com.otutom.notes.media.PreparedAttachment;
import com.otutom.notes.service.Notifier;

/** Síťový engine: TCP (LAN/Tailscale), Bluetooth, kontaktní protokol, skupiny a soubory. */
public final class Engine implements Connection.Host {
    private static final String TAG = "VatraEngine";

    public interface StateListener {
        void onConnectionsChanged(int count);
    }

    private final Context ctx;
    private final App app;
    private final ExecutorService pool;
    /** Handshake čeká na protistranu i desítky sekund, proto nesmí brát vlákna sdílenému fondu. */
    private final ExecutorService handshakes;
    /** Síťové start/stop operace nesmí běžet na hlavním (UI) vlákně. */
    private final ExecutorService control;
    /** Primární datové spojení: LAN/Tailscale má přednost, jinak Bluetooth. */
    private final Map<String, Connection> connections = new ConcurrentHashMap<>();
    /** Trvale otevřené BLE GATT spojení (nejvýš jedno na peer). */
    private final Map<String, Connection> bleConnections = new ConcurrentHashMap<>();
    private final Map<String, SeenPeer> seen = new ConcurrentHashMap<>();
    /** Neznámá BLE zařízení, která neodpověděla na handshake: MAC → {počet, odloženo do, poslední pokus}. */
    private final Map<String, long[]> bleUnknownFail = new ConcurrentHashMap<>();
    private static final long BLE_UNKNOWN_BACKOFF_MS = 10 * 60_000L;
    private static final long BLE_UNKNOWN_RETRY_MS = 30_000L;
    private static final String UNTAGGED = "ble bez značky";
    private final Map<String, Long> connectAttempts = new ConcurrentHashMap<>();
    /** Zařízení, u kterých se právě zkoušejí adresy; nedostupných bývá víc a každá trvá až 8 s. */
    private final Set<String> connecting = ConcurrentHashMap.newKeySet();
    /** Rozestupy pokusů: klíč je adresa, u Bluetooth bleKey(peerId). */
    private final Backoff backoff = new Backoff();
    /** Kdy naposledy některé zařízení přišlo o spojení nebo se změnila síť. */
    private volatile long lastChange;
    private volatile long lastNetwork, lastVisible;
    private boolean networkPending;
    private android.net.ConnectivityManager.NetworkCallback networkCallback;
    private final Bus.Listener visibility = (event, data) -> {
        if (Bus.VISIBLE.equals(event)) onVisible();
    };
    private final Map<String, Long> lanUpgrades = new ConcurrentHashMap<>();
    /** ID zpráv čekajících na potvrzení → [nejbližší pokus, počet pokusů]. */
    private final Map<String, long[]> receiptRetries = new ConcurrentHashMap<>();
    private final Map<String, Long> syncTimes = new ConcurrentHashMap<>();
    private final Map<String, Long> fileRequests = new ConcurrentHashMap<>();
    private final Map<String, Transfer> transfers = new ConcurrentHashMap<>();
    private final Map<String, Long> noteFileRequests = new ConcurrentHashMap<>();
    private final Map<String, Transfer> noteTransfers = new ConcurrentHashMap<>();
    private final Set<String> backfills = ConcurrentHashMap.newKeySet();
    /** Běží příjem historické dávky: klíč peerId:groupId. */
    private final Set<String> historyIncoming = ConcurrentHashMap.newKeySet();
    private final Map<String, Long> historyUiRefresh = new ConcurrentHashMap<>();
    private final Map<String, TransferProgress> transferProgress = new ConcurrentHashMap<>();
    /** Odchozí přenosy podle „zpráva:zařízení“ – Fronta ukazuje, komu a kolik. */
    /** Kolik bajtů souboru smí čekat ve frontě zápisu (BLE i LAN). */
    private static final long STREAM_WINDOW = 256 * 1024;
    private final Map<String, TransferProgress> outgoingProgress = new ConcurrentHashMap<>();
    private final Map<String, SeenPeer> nearbyIntent = new ConcurrentHashMap<>();
    /** Právě odesílané soubory (id:peer) – druhá žádost o totéž nespustí souběžný proud. */
    private final Set<String> outgoingStreams = ConcurrentHashMap.newKeySet();
    private final Set<String> manualHosts = ConcurrentHashMap.newKeySet();
    /** Probíhající párování podle peerId (nebo "host:" + IP, dokud není handshake). */
    private final Map<String, Pairing> pairings = new ConcurrentHashMap<>();
    private final android.os.Handler handler = new android.os.Handler(android.os.Looper.getMainLooper());
    /** Poslední výsledek TCP pokusu podle hostu: kladný čas = úspěch, záporný = selhání. */
    private final Map<String, Long> hostResults = new ConcurrentHashMap<>();

    private volatile boolean running;
    private ServerSocket server;
    private Discovery discovery;
    private BleTransport ble;
    private volatile StateListener listener;
    private Thread acceptThread;
    private Thread keepaliveThread;
    private Thread retryThread;

    public Engine(Context ctx) {
        this.ctx = ctx.getApplicationContext();
        this.app = App.get(ctx);
        AtomicInteger n = new AtomicInteger(1);
        this.pool = Executors.newFixedThreadPool(8, r -> {
            Thread t = new Thread(r, "vatra-net-" + n.getAndIncrement());
            t.setDaemon(true);
            return t;
        });
        this.handshakes = new java.util.concurrent.ThreadPoolExecutor(0, 64, 30, java.util.concurrent.TimeUnit.SECONDS,
                new java.util.concurrent.SynchronousQueue<>(), r -> {
            Thread t = new Thread(r, "vatra-handshake");
            t.setDaemon(true);
            return t;
        });
        this.control = Executors.newSingleThreadExecutor(r -> {
            Thread t = new Thread(r, "vatra-control");
            t.setDaemon(true);
            return t;
        });
        app.db.setTagListener(rows -> pool.execute(() -> shareTags(rows, null)));
    }

    public void setStateListener(StateListener l) {
        listener = l;
    }

    // ------------------------------------------------------------------ životní cyklus

    public synchronized void start() {
        if (running) return;
        IdentityStore.Identity id;
        try {
            id = IdentityStore.get(ctx);
        } catch (Throwable t) {
            Log.e(TAG, "Bez identity nelze spustit síť", t);
            return;
        }
        Notifier.init(ctx);
        try {
            migrateCustomAddresses();
        } catch (Throwable t) {
            LogStore.warn(TAG, "převod vlastních adres", t);
        }
        try {
            cleanupOrphanMembers();
        } catch (Throwable t) {
            LogStore.warn(TAG, "úklid členů", t);
        }
        running = true;
        acceptThread = new Thread(this::acceptLoop, "vatra-tcp-server");
        acceptThread.setDaemon(true);
        acceptThread.start();
        keepaliveThread = new Thread(this::keepaliveLoop, "vatra-keepalive");
        keepaliveThread.setDaemon(true);
        keepaliveThread.start();
        retryThread = new Thread(this::receiptRetryLoop, "vatra-receipt-retry");
        retryThread.setDaemon(true);
        retryThread.start();
        try {
            for (Message m : app.db.getUnconfirmedOutgoing(300)) scheduleReceiptRetry(m.id);
        } catch (Throwable t) {
            Log.w(TAG, "obnova čekajících potvrzení", t);
        }
        lastChange = monotonic();
        Bus.register(visibility);
        watchNetwork();
        applySettings();
        app.db.cleanupInvites();
        schedulePluginMerge();
        Log.i(TAG, "Engine spuštěn, ID " + id.id);
        LogStore.log(TAG, "engine start, " + App.versionLabel(ctx) + ", ID " + id.id);
    }

    public synchronized void stop() {
        if (!running) return;
        running = false;
        Bus.unregister(visibility);
        unwatchNetwork();
        try { if (server != null) server.close(); } catch (Throwable ignored) {}
        server = null;
        if (discovery != null) discovery.stop();
        discovery = null;
        if (ble != null) ble.stop();
        ble = null;
        if (acceptThread != null) acceptThread.interrupt();
        if (keepaliveThread != null) keepaliveThread.interrupt();
        if (retryThread != null) retryThread.interrupt();
        for (Connection c : connections.values()) c.close(null);
        connections.clear();
        for (Connection c : bleConnections.values()) c.close(null);
        bleConnections.clear();
        notifyConnections();
        Log.i(TAG, "Engine zastaven");
        LogStore.log(TAG, "engine stop");
    }

    public boolean isRunning() {
        return running;
    }

    /** Reaguje na změnu přepínačů v nastavení (vždy mimo hlavní vlákno). */
    public void applySettings() {
        try {
            control.execute(this::applySettingsNow);
        } catch (Throwable t) {
            Log.w(TAG, "applySettings", t);
        }
    }

    private synchronized void applySettingsNow() {
        if (!running) return;
        if (app.prefs.lanEnabled()) {
            startDiscovery();
        } else {
            if (discovery != null) discovery.stop();
            discovery = null;
        }
        if (app.prefs.btEnabled()) {
            startBluetooth();
        } else {
            if (ble != null) ble.stop();
            ble = null;
            // Vypnutí přepínače musí ukončit i už otevřená BLE spojení.
            for (Connection c : bleConnections.values()) {
                c.close(new IOException("Bluetooth vypnuto v nastavení"));
            }
        }
        if (discovery != null) {
            discovery.setInterval(app.prefs.eco() ? 90 : 30);
            discovery.setExtraAddresses(app.prefs.customAddresses());
        }
        LogStore.log(TAG, "nastavení sítě: LAN=" + (app.prefs.lanEnabled() ? "zap" : "vyp")
                + " Bluetooth=" + (app.prefs.btEnabled() ? "zap" : "vyp")
                + " režim=" + (app.prefs.eco() ? "úsporný" : "normální")
                + " adresy=" + app.prefs.customAddresses().size()
                + " | důvod: " + (app.prefs.lanEnabled()
                ? "LAN/Tailscale má přednost pro data; " : "LAN vypnuta v nastavení; ")
                + (app.prefs.btEnabled()
                ? "BLE běží souběžně s LAN" : "Bluetooth vypnuto v nastavení"));
        refreshEndpoints();
    }

    /** Po změně vlastních adres je pošleme připojeným kontaktům. */
    private void refreshEndpoints() {
        for (Connection c : connections.values()) {
            Contact ct = app.db.getContact(c.peerId);
            if (ct != null && ct.accepted() && c.handshaken) sendContactAccept(c);
        }
    }

    private void startDiscovery() {
        if (discovery != null) return;
        IdentityStore.Identity id = IdentityStore.get(ctx);
        try {
            discovery = new Discovery(ctx, id.id, app.prefs.name(), NetInfo.DEFAULT_PORT, peer -> {
                SeenPeer old = seen.get(peer.id);
                seen.put(peer.id, old == null ? peer : old.merge(peer));
                Contact ct = app.db.getContact(peer.id);
                if (ct != null) {
                    if (peer.addresses != null && !peer.addresses.isEmpty()) {
                        app.db.mergeContactEndpoints(peer.id, peer.addresses, null);
                    }
                    if (ct.accepted()) {
                        dialHeard(peer);
                    }
                }
                Bus.post(Bus.REFRESH, null);
            });
            discovery.setExtraAddresses(app.prefs.customAddresses());
            discovery.start();
        } catch (Throwable t) {
            Log.w(TAG, "Discovery", t);
            discovery = null;
        }
    }

    private boolean pairingWatched;

    /**
     * Notes OtuTom párování v systému nepoužívá (šifruje si samo). Když ho přesto systém nabídne,
     * okno ukáže jen MAC adresu – zapíšeme a řekneme, kterého zařízení se týká.
     */
    private synchronized void watchSystemPairing() {
        if (pairingWatched) return;
        android.content.IntentFilter filter = new android.content.IntentFilter();
        filter.addAction(android.bluetooth.BluetoothDevice.ACTION_PAIRING_REQUEST);
        filter.addAction(android.bluetooth.BluetoothDevice.ACTION_BOND_STATE_CHANGED);
        android.content.BroadcastReceiver receiver = new android.content.BroadcastReceiver() {
            @Override
            public void onReceive(Context context, android.content.Intent intent) {
                try {
                    onSystemPairing(intent);
                } catch (Throwable t) {
                    LogStore.warn(TAG, "párování v systému", t);
                }
            }
        };
        try {
            // Vysílá proces Bluetooth, ne systém: s NOT_EXPORTED by zpráva nedorazila. Jde o chráněné akce.
            if (android.os.Build.VERSION.SDK_INT >= 33) {
                ctx.registerReceiver(receiver, filter, Context.RECEIVER_EXPORTED);
            } else {
                ctx.registerReceiver(receiver, filter);
            }
            pairingWatched = true;
        } catch (Throwable t) {
            LogStore.warn(TAG, "sledování párování v systému", t);
        }
    }

    private void onSystemPairing(android.content.Intent intent) {
        android.bluetooth.BluetoothDevice dev =
                intent.getParcelableExtra(android.bluetooth.BluetoothDevice.EXTRA_DEVICE);
        if (dev == null) return;
        String mac = dev.getAddress();
        String known = null;
        for (Connection c : bleConnections.values()) {
            if (mac.equalsIgnoreCase(c.btMac)) known = c.peerName;
        }
        for (Contact ct : app.db.getContacts()) {
            if (known == null && mac.equalsIgnoreCase(ct.btAddress)) known = ct.name;
        }
        for (SeenPeer p : seen.values()) {
            if (known == null && mac.equalsIgnoreCase(p.btMac)) known = p.name;
        }
        String system = null;
        try { system = dev.getName(); } catch (SecurityException ignored) {}
        boolean request = android.bluetooth.BluetoothDevice.ACTION_PAIRING_REQUEST.equals(intent.getAction());
        LogStore.log(TAG, "párování v systému: " + (request ? "žádost" : "stav "
                + intent.getIntExtra(android.bluetooth.BluetoothDevice.EXTRA_PREVIOUS_BOND_STATE, -1) + "→"
                + intent.getIntExtra(android.bluetooth.BluetoothDevice.EXTRA_BOND_STATE, -1))
                + " mac=" + mac + " | v Notes OtuTom: " + (known == null ? "neznámé" : known)
                + " | název v systému: " + (system == null ? "není" : system));
        if (request && known != null) Bus.toast(ctx.getString(R.string.bt_pairing_unneeded, known));
    }

    private void startBluetooth() {
        watchSystemPairing();
        if (ble == null) {
            ble = new BleTransport(ctx, new BleTransport.Listener() {
                @Override
                public void onBleStream(BleTransport.BleStream stream, String mac, boolean initiator) {
                    try {
                        Connection c = new Connection(stream, stream.input(), stream.output(),
                                "BLE", null, mac, initiator, IdentityStore.get(ctx), Engine.this);
                        c.startWithHello(handshakes, hello(Protocol.FLAG_BT));
                    } catch (Throwable t) {
                        try { stream.close(); } catch (Throwable ignored) {}
                    }
                }

                @Override
                public boolean isBleConnected(String mac) {
                    return hasBleMac(mac);
                }

                @Override
                public boolean isKnownBleTag(int tag) {
                    return tag != 0 && contactIdForTag(tag) != null;
                }

                @Override
                public void onBleNearby(String mac, int tag, int rssi) {
                    // Zařízení s touto MAC už známe z handshake: obnovit „naposledy viděno“,
                    // aby v seznamu okolí zůstalo, dokud vysílá.
                    long seenNow = System.currentTimeMillis();
                    for (SeenPeer sp : seen.values()) {
                        if (sp.btMac != null && sp.btMac.equalsIgnoreCase(mac)
                                && seenNow - sp.lastSeen > 30_000L) {
                            seen.put(sp.id, sp.touched(seenNow));
                        }
                    }
                    // S tímto MAC už běží hotové BLE spojení – nic dalšího.
                    if (hasBleMac(mac)) return;
                    String pid = tag == 0 ? null : contactIdForTag(tag);
                    Contact ct = pid == null ? null : app.db.getContact(pid);
                    if (ct != null) {
                        if (ct.accepted()) {
                            // BLE adresa se může měnit (randomizace), uložíme
                            // tu aktuální, ze které se dá znovu připojit.
                            String old = ct.btAddress == null ? "" : ct.btAddress;
                            if (!mac.equalsIgnoreCase(old)) {
                                app.db.mergeContactEndpoints(pid, null, mac);
                            }
                            long t = monotonic();
                            if (!hasBleConnection(pid) && backoff.ready(bleKey(pid), t, Backoff.NEARBY)) {
                                backoff.tried(bleKey(pid), t);
                                ble.connectTo(mac);
                            }
                        }
                        return;
                    }
                    // Neznámé zařízení s naší službou: spojíme se a handshake
                    // zjistí identitu. Zařízení se pak objeví v „Zařízení v okolí“.
                    // Když už bylo v poslední době objevené, neopakujeme spojení
                    // kvůli spotřebě – stačí, že je v seznamu.
                    if (!recentlyDiscoveredBle(mac)) {
                        // Windows značku nevysílají a adresu mění asi po 10 minutách. Když za ní bylo
                        // zařízení, se kterým už spojení je, na pozadí ji zjišťujeme jen občas. Jiný počítač
                        // se mezitím připojí sám: hledá pořád a nás podle značky pozná.
                        if (tag == 0 && !Bus.isAppVisible()
                                && !backoff.ready(UNTAGGED, monotonic(), Backoff.UNTAGGED)) return;
                        long now = System.currentTimeMillis();
                        long[] f = bleUnknownFail.computeIfAbsent(mac.toUpperCase(), k -> new long[3]);
                        // Odložené zařízení (opakovaně bez handshake) a pokus, který
                        // ještě běží, nezkoušíme znovu – skener hlásí MAC každé 2 s.
                        if (now < f[1] || now - f[2] < BLE_UNKNOWN_RETRY_MS) return;
                        f[2] = now;
                        LogStore.log(TAG, "BLE v okolí: neznámé zařízení mac=" + mac
                                + " → zjišťuji identitu");
                        ble.connectTo(mac);
                    }
                }

                @Override
                public long scanPauseMs() {
                    boolean visible = Bus.isAppVisible(), all = true;
                    if (!visible) {
                        for (Contact ct : app.db.getContacts()) {
                            if (ct.accepted() && !isOnline(ct.id)) all = false;
                        }
                    }
                    return Backoff.scanPause(visible, all, monotonic() - lastChange);
                }
            });
        }
        ble.start();
    }

    /**
     * Neznámé zařízení s naší BLE službou neodpovědělo na úvodní handshake. Po druhém
     * neúspěchu ho na 10 minut odložíme, ať se baterie a log nezahltí opakováním.
     */
    private void noteUnknownBleFailure(String mac) {
        long[] f = bleUnknownFail.computeIfAbsent(mac.toUpperCase(), k -> new long[3]);
        f[0]++;
        if (f[0] >= 2) {
            f[1] = System.currentTimeMillis() + BLE_UNKNOWN_BACKOFF_MS;
            LogStore.log(TAG, "BLE zařízení mac=" + mac + " odloženo na 10 min | důvod: "
                    + f[0] + "× bez úvodního handshake – nejspíš jiná aplikace nebo starší verze"
                    + " (např. BriarTK) se stejnou službou, nebo zařízení v Notes OtuTom není spárované"
                    + " | další krok: spárujte ho přes Přidat zařízení, případně aktualizujte aplikaci");
            f[0] = 0;
        }
    }

    /** Je s daným MAC navázané handshaken BLE spojení? */
    private boolean hasBleMac(String mac) {
        if (mac == null) return false;
        for (Connection c : bleConnections.values()) {
            if (!c.isClosed() && c.handshaken && mac.equalsIgnoreCase(c.btMac)) return true;
        }
        return false;
    }

    /** Bylo tohle BLE zařízení v posledních 10 minutách už objevené? */
    private boolean recentlyDiscoveredBle(String mac) {
        if (mac == null) return false;
        long now = System.currentTimeMillis();
        for (SeenPeer p : seen.values()) {
            if (p.btMac != null && p.btMac.equalsIgnoreCase(mac)
                    && now - p.lastSeen < 10 * 60_000L) {
                return true;
            }
        }
        return false;
    }

    /** Najde kontakt podle prvních čtyř bajtů jeho peer ID (BLE reklamní tag). */
    private String contactIdForTag(int tag) {
        if (tag == 0) return null;
        for (Contact ct : app.db.getContacts()) {
            if (ct.accepted() && BleTransport.tagOf(ct.id) == tag) return ct.id;
        }
        return null;
    }

    private void acceptLoop() {
        try {
            ServerSocket ss = new ServerSocket();
            ss.setReuseAddress(true);
            ss.bind(new InetSocketAddress(NetInfo.DEFAULT_PORT));
            server = ss;
            Bus.post(Bus.CONNECTION, null);
            while (running) {
                Socket s = ss.accept();
                try {
                    s.setTcpNoDelay(true);
                } catch (Throwable ignored) {}
                String rh = s.getInetAddress() == null ? null : s.getInetAddress().getHostAddress();
                try {
                    Connection c = new Connection(s, s.getInputStream(), s.getOutputStream(),
                            NetInfo.isTailscaleIp(rh) ? "Tailscale" : "LAN", rh,
                            null, false, IdentityStore.get(ctx), this);
                    c.startWithHello(handshakes, hello(Protocol.FLAG_LAN));
                } catch (Throwable t) {
                    // Jedno vadné spojení nesmí ukončit příjem ostatních.
                    LogStore.warn(TAG, "příchozí spojení", t);
                    try { s.close(); } catch (Throwable ignored) {}
                }
            }
        } catch (Throwable t) {
            if (running) Log.w(TAG, "TCP server: " + t.getMessage(), t);
        }
    }

    private int lastReady = -1;

    private void keepaliveLoop() {
        while (running) {
            try {
                Thread.sleep(app.prefs.eco() ? 60_000L : 30_000L);
            } catch (InterruptedException e) {
                return;
            }
            if (!running) return;
            // Po zapnutí adaptéru / udělení oprávnění se služby samy nastartují.
            if (app.prefs.lanEnabled() && discovery == null) startDiscovery();
            if (app.prefs.btEnabled()) startBluetooth();
            // Wi-Fi nebo Bluetooth mohl vypnout systém: ikony v menu se mají přebarvit.
            int ready = (lanReady() ? 1 : 0) + (btReady() ? 2 : 0);
            if (ready != lastReady) {
                // Přibyla LAN nebo Bluetooth: nečekat na rozestupy z doby, kdy to nešlo.
                if (lastReady >= 0 && (ready & ~lastReady) != 0) connectAll();
                lastReady = ready;
                Bus.post(Bus.CONNECTION, null);
            }
            // Ticho se měří v čase běhu CPU: po probuzení telefonu ze spánku
            // by nástěnný čas ukázal minuty „ticha“ a zdravá spojení by se
            // zbytečně zavírala.
            long now = Connection.clock();
            long silentLimit = app.prefs.eco() ? 240_000L : 100_000L;
            List<Connection> all = new ArrayList<>(connections.values());
            for (Connection c : bleConnections.values()) {
                if (!all.contains(c)) all.add(c);
            }
            for (Connection c : all) {
                if (c.isClosed() || !c.handshaken) continue;
                if (now - c.lastActivity > silentLimit) {
                    // Mrtvý socket: zápisy procházejí do bufferu, ale protistrana
                    // neodpovídá. Ukončit, aby data převzala druhá cesta.
                    LogStore.log(TAG, "spojení " + c.transport + " mlčí "
                            + ((now - c.lastActivity) / 1000) + " s"
                            + " peer=" + NetInfo.shortId(c.peerId)
                            + " → uzavírám, data převezme druhá cesta");
                    c.close(new IOException("peer dlouho neodpovídá"));
                    continue;
                }
                try { c.ping(); } catch (Throwable ignored) {}
            }
            // Trvalé spojení: doplní chybějící BLE i při aktivní LAN.
            try {
                for (Contact ct : app.db.getContacts()) {
                    if (!ct.accepted()) continue;
                    ensureConnected(ct.id);
                }
            } catch (Throwable t) {
                Log.w(TAG, "keepalive kontakty", t);
            }
            // Když jedeme přes Bluetooth, zkusíme na pozadí lepší přímé IP.
            for (Connection c : connections.values()) {
                if (c.isClosed() || !c.handshaken) continue;
                if (isBtTransport(c.transport) && c.peerId != null) {
                    tryLanUpgrade(c.peerId);
                }
            }
        }
    }

    private Wire.Hello hello(int flags) {
        IdentityStore.Identity id = IdentityStore.get(ctx);
        return new Wire.Hello(id.pub, app.prefs.name(), NetInfo.DEFAULT_PORT,
                Crypto.random(16), flags);
    }

    // ------------------------------------------------------------------ Connection.Host

    private static final long SIMULTANEOUS_MS = 15_000L;
    private static final long BLE_SILENT_MS = 75_000L;

    /**
     * Má nové spojení nahradit dosavadní? Při současném navázání z obou stran rozhoduje směr.
     * Jinak druhé zařízení volá proto, že staré spojení už nemá (restart, změna sítě) – u nás
     * by přitom ještě minuty vypadalo živě.
     */
    private static boolean replaces(Connection old, Connection c, String selfId) {
        if (old.isClosed()) return true;
        if (c.initiator == (selfId.compareTo(c.peerId) < 0)) return true;
        if (isBtTransport(c.transport)) return Connection.clock() - old.lastActivity > BLE_SILENT_MS;
        return !c.initiator && System.currentTimeMillis() - old.connectedAt > SIMULTANEOUS_MS;
    }

    @Override
    public void onHandshake(Connection c, Wire.Hello hello) {
        if (!running) {
            c.close(null);
            return;
        }
        String pid = c.peerId;
        if (pid == null) {
            c.close(null);
            return;
        }
        IdentityStore.Identity id = IdentityStore.get(ctx);
        boolean newBt = isBtTransport(c.transport);
        if (newBt) {
            // BLE držíme otevřené současně s LAN. Duplicitu řeší směr,
            // aby se obě strany nerozhodly připojit současně.
            Connection oldBt = bleConnections.get(pid);
            boolean oldWasPrimary = oldBt != null && connections.get(pid) == oldBt;
            if (oldBt != null && oldBt != c) {
                boolean keepNew = replaces(oldBt, c, id.id);
                // Volali jsme zařízení, se kterým už spojení je: jen kvůli reklamě bez značky.
                if (c.initiator && !oldBt.isClosed()) backoff.tried(UNTAGGED, monotonic());
                if (!keepNew) {
                    LogStore.log(TAG, "duplicitní BLE spojení uzavřeno peer="
                            + NetInfo.shortId(pid) + " mac=" + c.btMac
                            + " | důvod: BLE spojení už existuje,"
                            + " rozhodl směr (initiator=" + c.initiator + ")");
                    c.close(new IOException("duplicitní BLE spojení"));
                    return;
                }
                bleConnections.put(pid, c);
                if (oldWasPrimary) connections.put(pid, c);
                LogStore.log(TAG, "BLE spojení nahrazeno peer="
                        + NetInfo.shortId(pid) + " mac=" + c.btMac
                        + " | důvod: novější socket od stejného zařízení");
                oldBt.close(new IOException("nahrazeno novějším BLE spojením"));
            } else {
                bleConnections.put(pid, c);
            }
            // Primární spojení zůstává LAN, případně první navázané BLE.
            Connection primary = connections.get(pid);
            if (primary == null || primary.isClosed()) {
                connections.put(pid, c);
            }
        } else {
            // LAN/Tailscale je primární datový kanál. Případné Bluetooth
            // spojení zůstává otevřené jako trvalá záloha.
            Connection existing = connections.get(pid);
            if (existing != null && existing != c && isLanTransport(existing.transport)) {
                boolean keepNew = replaces(existing, c, id.id);
                if (!keepNew) {
                    LogStore.log(TAG, "LAN duplicitní spojení uzavřeno peer="
                            + NetInfo.shortId(pid) + " host=" + c.remoteHost
                            + " | důvod: už existuje LAN spojení, rozhodl směr"
                            + " (initiator=" + c.initiator + ")");
                    c.close(new IOException("duplicitní spojení"));
                    return;
                }
                connections.put(pid, c);
                LogStore.log(TAG, "LAN spojení nahrazeno novějším peer="
                        + NetInfo.shortId(pid) + " host=" + c.remoteHost
                        + " | důvod: novější TCP socket od stejného zařízení");
                existing.close(new IOException("nahrazeno lepším spojením"));
            } else {
                connections.put(pid, c);
            }
        }
        if (c.isClosed()) {
            // Zavřelo se během handshaku, onClosed ho tu ještě nenašlo.
            bleConnections.remove(pid, c);
            connections.remove(pid, c);
            return;
        }
        boolean primary = connections.get(pid) == c;
        Connection primaryConn = connections.get(pid);
        String usedForData = primary ? "přes toto spojení"
                : (primaryConn == null ? "žádné" : "přes " + primaryConn.transport);
        LogStore.log(TAG, c.transport + " spojení navázáno"
                + " peer=" + NetInfo.shortId(pid)
                + " name=" + hello.name
                + " transport=" + c.transport
                + (c.remoteHost == null ? "" : " host=" + c.remoteHost)
                + (c.btMac == null ? "" : " mac=" + c.btMac)
                + " | LAN: " + lanState(pid)
                + " | Bluetooth: " + btState(pid)
                + " | data: " + usedForData
                + " | důvod: " + transportReason(pid));
        SeenPeer sp = new SeenPeer(pid, hello.name, hello.pub, c.remoteHost, hello.tcpPort,
                c.btMac, c.transport, System.currentTimeMillis());
        SeenPeer old = seen.get(pid);
        seen.put(pid, old == null ? sp : old.merge(sp));

        List<String> endpoints = new ArrayList<>();
        SeenPeer advertised = seen.get(pid);
        if (advertised != null && advertised.addresses != null) {
            endpoints.addAll(advertised.addresses);
        }
        if (c.remoteHost != null && hello.tcpPort > 0) {
            String observed = NetInfo.formatHostPort(c.remoteHost, hello.tcpPort);
            if (!endpoints.contains(observed)) endpoints.add(observed);
        }
        Contact ct = app.db.getContact(pid);
        if (ct == null) {
            SeenPeer intent = nearbyIntent.remove(pid);
            if (intent != null) {
                app.db.addContact(pid, hello.name, hello.pub, Protocol.CONTACT_PENDING,
                        endpoints, c.btMac);
                ct = app.db.getContact(pid);
            } else if (c.remoteHost != null && manualHosts.contains(c.remoteHost)) {
                manualHosts.remove(c.remoteHost);
                app.db.addContact(pid, hello.name, hello.pub, Protocol.CONTACT_PENDING,
                        endpoints, c.btMac);
                ct = app.db.getContact(pid);
            }
        }
        Pairing hostPair = c.remoteHost == null ? null : pairings.remove("host:" + c.remoteHost);
        if (hostPair != null) {
            hostPair.peerId = pid;
            pairings.put(pid, hostPair);
        }
        Pairing pair = pairings.get(pid);
        if (pair != null && pair.initiator && pair.state == Pairing.CONNECTING) {
            beginPairing(c, pair);
        }
        if (ct != null) {
            app.db.mergeContactEndpoints(pid, endpoints, c.btMac);
            app.db.touchContact(pid, hello.name);
            if (primary && ct.status == Protocol.CONTACT_PENDING) {
                sendContactRequest(c);
            } else if (primary && ct.status == Protocol.CONTACT_ACCEPTED) {
                acceptedConnected(c);
            } else if (ct.status == Protocol.CONTACT_ACCEPTED) {
                // Dorazila další cesta (typicky BLE) – znovu odešleme zprávy,
                // které ještě nemají potvrzení, aby nezůstaly viset na LAN.
                resendUndelivered(c);
            }
        }
        notifyConnections();
        if (c.btMac != null) bleUnknownFail.remove(c.btMac.toUpperCase());
        String key = pathKey(c);
        if (key != null) backoff.forget(key);
        LogStore.log(TAG, "handshake " + c.transport + " peer=" + NetInfo.shortId(pid)
                + " name=" + hello.name);
        Bus.post(Bus.CONNECTION, null);
        Bus.post(Bus.REFRESH, null);
    }

    @Override
    public void onFrame(Connection c, int type, byte[] payload) {
        try {
            if (needsContact(type)) noticeIfRemoved(c);
            switch (type) {
                case Protocol.PING: {
                    c.send(Protocol.PONG, payload);
                    break;
                }
                case Protocol.PONG:
                    break;
                case Protocol.PROFILE:
                    handleProfile(c, payload);
                    break;
                case Protocol.CONTACT_REQUEST:
                    handleContactRequest(c, payload);
                    break;
                case Protocol.CONTACT_ACCEPT:
                    handleContactAccept(c, payload);
                    break;
                case Protocol.CONTACT_DECLINE:
                    handleContactDecline(c, payload);
                    break;
                case Protocol.PAIR_COMMIT:
                    handlePairCommit(c, payload);
                    break;
                case Protocol.PAIR_NONCE:
                    handlePairNonce(c, payload);
                    break;
                case Protocol.PAIR_REVEAL:
                    handlePairReveal(c, payload);
                    break;
                case Protocol.PAIR_CANCEL:
                    handlePairCancel(c);
                    break;
                case Protocol.PAIR_CONFIRM:
                    handlePairConfirm(c);
                    break;
                case Protocol.CONTACT_REMOVED_FRAME:
                    handleContactRemoved(c);
                    break;
                case Protocol.TEXT:
                    handleText(c, payload);
                    break;
                case Protocol.RECEIPT:
                    handleReceipt(c, payload);
                    break;
                case Protocol.GROUP_INVITE:
                    handleGroupInvite(c, payload);
                    break;
                case Protocol.GROUP_POST:
                    handleGroupPost(c, payload);
                    break;
                case Protocol.GROUP_ACCEPT:
                    handleGroupAccept(c, payload);
                    break;
                case Protocol.GROUP_MEMBERS:
                    handleGroupMembers(c, payload);
                    break;
                case Protocol.GROUP_KICK:
                    handleGroupKick(c, payload);
                    break;
                case Protocol.MESSAGE_DELETE:
                    handleMessageDelete(c, payload);
                    break;
                case Protocol.GROUP_LEAVE:
                    handleGroupLeave(c, payload);
                    break;
                case Protocol.GROUP_HISTORY_BEGIN:
                    handleHistoryBegin(c, payload);
                    break;
                case Protocol.GROUP_HISTORY_END:
                    handleHistoryEnd(c, payload);
                    break;
                case Protocol.SYNC_REQUEST:
                    handleSyncRequest(c, payload);
                    break;
                case Protocol.APP_INFO:
                    handleAppInfo(c, payload);
                    break;
                case Protocol.NOTE_DATA:
                    handleNoteData(c, payload);
                    break;
                case Protocol.NOTE_SYNC_REQUEST:
                    handleNoteSyncRequest(c, payload);
                    break;
                case Protocol.NOTE_FILE_REQUEST:
                    handleNoteFileRequest(c, payload);
                    break;
                case Protocol.NOTE_FILE_CHUNK:
                    handleNoteFileChunk(c, payload);
                    break;
                case Protocol.NOTE_FILE_END:
                    handleNoteFileEnd(c, payload);
                    break;
                case Protocol.NOTE_FILE_ERROR:
                    handleNoteFileError(c, payload);
                    break;
                case Protocol.FILE_REQUEST:
                    handleFileRequest(c, payload);
                    break;
                case Protocol.FILE_CHUNK:
                    handleFileChunk(c, payload);
                    break;
                case Protocol.FILE_END:
                    handleFileEnd(c, payload);
                    break;
                case Protocol.FILE_ERROR:
                    handleFileError(c, payload);
                    break;
                case Protocol.PLUGIN_DATA:
                    handlePluginData(c, payload);
                    break;
                case Protocol.PLUGIN_SYNC_REQUEST:
                    handlePluginSync(c, payload);
                    break;
                case Protocol.PLUGIN_VERSIONS:
                    handlePluginVersions(c, payload);
                    break;
                case Protocol.PLUGIN_WANT:
                    handlePluginWant(c, payload);
                    break;
                case Protocol.TAG_STATE:
                    handleTagState(c, payload);
                    break;
                case Protocol.TAG_DATA:
                    handleTagData(c, payload);
                    break;
                case Protocol.MY_DEVICE:
                    handleMyDevice(c, payload);
                    break;
                case Protocol.DEVICE_SETS:
                    handleDeviceSets(c, payload);
                    break;
                case Protocol.SET_ROSTER:
                    handleSetRoster(c, payload);
                    break;
                default:
                    Log.w(TAG, "Neznámý rámec " + type);
            }
        } catch (Throwable t) {
            Log.w(TAG, "Frame " + type + " od " + c.peerId, t);
            LogStore.warn(TAG, "frame " + type + " od " + NetInfo.shortId(c.peerId), t);
        }
    }

    @Override
    public void onClosed(Connection c, Throwable error) {
        String pid = c.peerId;
        if (pid == null && isBtTransport(c.transport) && c.btMac != null && error != null
                && String.valueOf(error.getMessage()).contains("handshake")) {
            noteUnknownBleFailure(c.btMac);
        }
        boolean wasPrimary = false;
        if (pid != null) {
            if (isBtTransport(c.transport)) bleConnections.remove(pid, c);
            wasPrimary = connections.remove(pid, c);
            if (wasPrimary) {
                // Primární cesta zmizela – okamžitě pokračujeme jinou
                // otevřenou cestou (LAN > BLE).
                Connection alt = fallbackConnection(pid, c);
                if (alt != null) {
                    connections.put(pid, alt);
                    LogStore.log(TAG, "výpadek " + c.transport
                            + " → data přebírá " + alt.transport
                            + " peer=" + NetInfo.shortId(pid)
                            + (alt.btMac == null ? "" : " mac=" + alt.btMac)
                            + " | důvod: spojení skončilo, náhradní cesta byla připravená");
                    Contact ct = app.db.getContact(pid);
                    if (ct != null && ct.accepted()) acceptedConnected(alt);
                }
            }
            String prefix = pid + ":";
            historyIncoming.removeIf(k -> k.startsWith(prefix));
        }
        boolean replaced = false;
        if (error != null && error.getMessage() != null) {
            String msg = error.getMessage();
            replaced = msg.contains("duplicitní") || msg.contains("nahrazeno");
        }
        boolean btLink = isBtTransport(c.transport);
        Connection nowPrimary = pid == null ? null : connections.get(pid);
        String next;
        if (nowPrimary != null && nowPrimary != c && !nowPrimary.isClosed()) {
            next = "data přebírá " + nowPrimary.transport;
        } else if (btLink) {
            next = "BLE se zkusí znovu navázat";
        } else {
            next = hasBleConnection(pid) ? "zkusí se LAN znovu; BLE zůstává připravené"
                    : "zkusí se LAN i BLE znovu";
        }
        String state = "peer=" + NetInfo.shortId(pid)
                + " transport=" + c.transport
                + " | LAN: " + lanState(pid)
                + " | Bluetooth: " + btState(pid)
                + " | další krok: " + next
                + " | důvod: " + (replaced ? "spojení nahrazeno jiným"
                : error == null ? "spojení ukončeno"
                : String.valueOf(error.getMessage()));
        if (error != null && !replaced) {
            LogStore.warn(TAG, "spojení uzavřeno " + state, error);
        } else {
            LogStore.log(TAG, "spojení uzavřeno " + state);
        }
        // Trvalé spojení: chybějící BLE cesta se hned zkouší znovu,
        // LAN zůstává primární a obnoví se při dalším pokusu.
        if (running && pid != null && !replaced) {
            // Ztracené zařízení se může vrátit bez značky, hledá se zase hned.
            if (btLink) backoff.forget(UNTAGGED);
            Contact ct = app.db.getContact(pid);
            if (ct != null && ct.accepted()) {
                if (!isOnline(pid)) {
                    lastChange = monotonic();
                    wakeScan();
                }
                // Po delším spojení hned; když hned zase spadlo, až po rozestupu.
                boolean lived = System.currentTimeMillis() - c.connectedAt > LIVED_MS;
                String key = pathKey(c);
                if (!lived && key != null) backoff.tried(key, monotonic());
                if (!btLink) {
                    ensureConnected(pid, lived);
                } else if (lived) {
                    backoff.tried(key, monotonic());
                    reconnectBluetooth(pid, ct);
                }
            }
        }
        notifyConnections();
        Bus.post(Bus.CONNECTION, null);
        Bus.post(Bus.REFRESH, null);
    }

    private void notifyConnections() {
        StateListener l = listener;
        if (l != null) {
            try { l.onConnectionsChanged(connections.size()); } catch (Throwable ignored) {}
        }
    }

    // ------------------------------------------------------------------ diagnostika spojení

    /** Popis LAN/Tailscale spojení s daným peerem pro log. */
    private String lanState(String peerId) {
        Connection c = peerId == null ? null : connections.get(peerId);
        if (c != null && isLanTransport(c.transport) && c.handshaken && !c.isClosed()) {
            return "navázáno (" + c.transport + (c.remoteHost == null ? "" : " " + c.remoteHost) + ")";
        }
        return "není navázáno";
    }

    /** Popis BLE kanálu pro log. */
    private String btState(String peerId) {
        if (ble == null) return "vypnuto v nastavení";
        Connection c = peerId == null ? null : bleConnections.get(peerId);
        if (c == null) {
            Contact ct = peerId == null ? null : app.db.getContact(peerId);
            if (ct != null && ct.accepted() && (ct.btAddress == null || ct.btAddress.isEmpty())) {
                return "bez Bluetooth adresy kontaktu";
            }
            return "žádné spojení";
        }
        if (c.isClosed()) return "zavírá se";
        String s = c.handshaken ? "navázáno" : "čeká handshake";
        if (c.btMac != null) s += " (" + c.btMac + ")";
        return s;
    }

    /** Důvod, proč se právě používá LAN, nebo že data jdou přes BLE. */
    private String transportReason(String peerId) {
        Connection primary = peerId == null ? null : connections.get(peerId);
        boolean lan = primary != null && isLanTransport(primary.transport)
                && primary.handshaken && !primary.isClosed();
        boolean bleOk = hasBleConnection(peerId);
        if (lan) {
            return "LAN má přednost; zprávy jdou i přes BLE"
                    + " (BLE=" + (bleOk ? "navázáno" : "chybí") + ")";
        }
        if (bleOk) return "LAN není dostupná; data jdou přes BLE";
        return "není dostupné žádné datové spojení";
    }

    /** Souhrn pro semafor a log: kolik LAN a kolik Bluetooth spojení je aktivních. */
    public int lanConnectionCount() {
        int n = 0;
        for (Connection c : connections.values()) {
            if (isLanTransport(c.transport) && c.handshaken && !c.isClosed()) n++;
        }
        return n;
    }

    public int btConnectionCount() {
        return bleConnectionCount();
    }

    public int bleConnectionCount() {
        int n = 0;
        for (Connection c : bleConnections.values()) {
            if (c.handshaken && !c.isClosed()) n++;
        }
        return n;
    }

    /** Jednořádkový popis stavu sítí pro diagnostický log. */
    public String networkSummary() {
        return "LAN aktivních=" + lanConnectionCount()
                + " BLE aktivních=" + bleConnectionCount()
                + " primárních=" + connections.size();
    }

    // ------------------------------------------------------------------ připojení

    public boolean isOnline(String peerId) {
        Connection c = peerId == null ? null : connections.get(peerId);
        return c != null && !c.isClosed() && c.handshaken;
    }

    public int connectionCount() {
        return connections.size();
    }

    /** LAN je na tomto zařízení zapnutá a použitelná: naslouchá se a telefon má síťovou adresu. */
    public boolean lanReady() {
        ServerSocket s = server;
        return running && app.prefs.lanEnabled() && s != null && !s.isClosed()
                && !NetInfo.interfaceAddresses().isEmpty();
    }

    /** Bluetooth je na tomto zařízení zapnuté, povolené a připravené přijímat spojení. */
    public boolean btReady() {
        BleTransport b = ble;
        return running && app.prefs.btEnabled() && b != null && b.isReady();
    }

    /** Je navázané BLE spojení s daným peerem? */
    public boolean hasBleConnection(String peerId) {
        Connection c = peerId == null ? null : bleConnections.get(peerId);
        return c != null && c.handshaken && !c.isClosed();
    }

    public Connection connection(String peerId) {
        return peerId == null ? null : connections.get(peerId);
    }

    /** Zařízení viděná v posledních 5 minutách (starší zmizí ze seznamu „Zařízení v okolí“). */
    public List<SeenPeer> seenPeers() {
        long since = System.currentTimeMillis() - SEEN_TTL_MS;
        List<SeenPeer> out = new ArrayList<>();
        for (SeenPeer p : seen.values()) if (p.lastSeen >= since) out.add(p);
        return out;
    }

    private static final long SEEN_TTL_MS = 5 * 60_000L;

    /** Spojení kratší než tohle se po pádu neobnovuje hned dokola. */
    private static final long LIVED_MS = 60_000L;

    private static long monotonic() {
        return android.os.SystemClock.elapsedRealtime();
    }

    private static String bleKey(String peerId) {
        return "ble:" + peerId;
    }

    /** Klíč rozestupů pro cestu, kterou spojení vede. */
    private static String pathKey(Connection c) {
        return isBtTransport(c.transport) ? bleKey(c.peerId) : c.remoteHost;
    }

    /** Doplní chybějící spojení; adresy, které nedávno neodpověděly, čekají na svůj rozestup. */
    public void ensureConnected(String peerId) {
        ensureConnected(peerId, false);
    }

    /** Totéž hned a bez rozestupů: uživatel něco chce nebo se změnila situace. */
    public void connectNow(String peerId) {
        ensureConnected(peerId, true);
    }

    private void connectAll() {
        backoff.forget(UNTAGGED);
        lastChange = monotonic();
        wakeScan();
        pool.execute(() -> {
            if (!running) return;
            searchNow();
            for (Contact ct : app.db.getContacts()) if (ct.accepted()) connectNow(ct.id);
        });
    }

    private void wakeScan() {
        BleTransport b = ble;
        if (b != null) b.wakeScan();
    }

    private void onVisible() {
        wakeScan();
        long now = monotonic();
        if (lastVisible != 0 && now - lastVisible < 15_000L) return;
        lastVisible = now;
        connectAll();
    }

    /** Zařízení se ohlásilo v síti: adresa, ze které volá, má přednost před rozestupem. */
    private void dialHeard(SeenPeer peer) {
        if (peer.host == null || ipTransport(peer.id) != null) return;
        long now = monotonic();
        if (!backoff.ready(peer.host, now, Backoff.NEARBY)) return;
        backoff.tried(peer.host, now);
        pool.execute(() -> connectHost(new HostPort(peer.host, peer.port), peer.id));
    }

    /** Každá nová síť (Wi-Fi, data, VPN) = zkusit všechna zařízení; i bez internetu a pod Tailscale. */
    private void watchNetwork() {
        android.net.ConnectivityManager cm = ctx.getSystemService(android.net.ConnectivityManager.class);
        if (cm == null) return;
        networkCallback = new android.net.ConnectivityManager.NetworkCallback() {
            @Override
            public void onAvailable(android.net.Network network) {
                networkChanged();
            }
        };
        try {
            cm.registerNetworkCallback(new android.net.NetworkRequest.Builder()
                    .removeCapability(android.net.NetworkCapabilities.NET_CAPABILITY_NOT_VPN).build(), networkCallback);
        } catch (Throwable t) {
            networkCallback = null;
            LogStore.warn(TAG, "změny sítě nejde sledovat", t);
        }
    }

    private void unwatchNetwork() {
        if (networkCallback == null) return;
        try {
            ctx.getSystemService(android.net.ConnectivityManager.class).unregisterNetworkCallback(networkCallback);
        } catch (Throwable ignored) {}
        networkCallback = null;
    }

    /** Za 3 s, ať má síť adresu; při kolísání signálu nejvýš jednou za 30 s. */
    private void networkChanged() {
        long delay;
        synchronized (backoff) {
            if (networkPending) return;
            networkPending = true;
            delay = lastNetwork == 0 ? 3_000L : Math.max(3_000L, lastNetwork + 30_000L - monotonic());
        }
        handler.postDelayed(() -> {
            synchronized (backoff) {
                networkPending = false;
                lastNetwork = monotonic();
            }
            if (!running) return;
            LogStore.log(TAG, "změna sítě → zkouším všechna zařízení");
            connectAll();
        }, delay);
    }

    private void ensureConnected(String peerId, boolean urgent) {
        Contact ct = app.db.getContact(peerId);
        if (ct == null || ct.removed()) return;
        Connection primary = connections.get(peerId);
        boolean lanOk = primary != null && isLanTransport(primary.transport)
                && primary.handshaken && !primary.isClosed();
        boolean btOk = hasBleConnection(peerId);
        boolean wantBt = ble != null
                && ct.btAddress != null && !ct.btAddress.isEmpty();
        // LAN i BLE se udržují souběžně. Data jdou primárně přes LAN,
        // BLE zůstává připravené jako trvalá záloha.
        if (lanOk && (btOk || !wantBt)) return;
        long mono = monotonic();
        List<HostPort> hosts = lanOk ? new ArrayList<>() : readyHosts(peerId, ct, urgent);
        if (urgent) backoff.forget(bleKey(peerId));
        boolean dialBt = wantBt && !btOk
                && backoff.ready(bleKey(peerId), mono, lanOk ? Backoff.BACKUP : Backoff.OFFLINE);
        if (hosts.isEmpty() && !dialBt) return;
        Long last = connectAttempts.get(peerId);
        long now = System.currentTimeMillis();
        if (last != null && now - last < 10_000) return;
        if (!connecting.add(peerId)) return;
        connectAttempts.put(peerId, now);
        LogStore.log(TAG, "plán připojení peer=" + NetInfo.shortId(peerId)
                + " LAN=" + (lanOk ? "navázáno" : "chybí")
                + " Bluetooth: " + btState(peerId)
                + " → " + (lanOk ? "LAN ponecháno" : "zkusit LAN adresy: " + hosts.size())
                + (dialBt ? " + připojit Bluetooth" : "")
                + " | důvod: " + (lanOk
                ? "LAN aktivní, doplňuje se trvalé Bluetooth jako záloha"
                : "LAN není dostupná, Bluetooth je náhradní cesta"));
        pool.execute(() -> {
            try {
                dial(hosts, peerId);
                if (dialBt && !hasBleConnection(peerId)) {
                    backoff.tried(bleKey(peerId), monotonic());
                    reconnectBluetooth(peerId, ct);
                }
            } finally {
                connecting.remove(peerId);
            }
        });
    }

    /** Adresy zařízení, které už mohou přijít na řadu. */
    private List<HostPort> readyHosts(String peerId, Contact ct, boolean urgent) {
        List<HostPort> out = new ArrayList<>();
        long mono = monotonic();
        for (String a : candidateAddresses(peerId, ct)) {
            HostPort hp = NetInfo.parseHostPort(a, NetInfo.DEFAULT_PORT);
            if (hp == null) continue;
            if (urgent) backoff.forget(hp.host);
            if (backoff.ready(hp.host, mono, Backoff.OFFLINE)) out.add(hp);
        }
        return out;
    }

    private void dial(List<HostPort> hosts, String peerId) {
        for (HostPort hp : hosts) {
            backoff.tried(hp.host, monotonic());
            if (connectHost(hp, peerId)) return;
        }
    }

    /** Naváže BLE spojení s kontaktem, pokud už není otevřené. */
    private void reconnectBluetooth(String peerId, Contact ct) {
        if (ct == null || ct.btAddress == null || ct.btAddress.isEmpty()) return;
        if (ble == null) return;
        if (hasBleConnection(peerId)) return;
        ble.resetAttempt(ct.btAddress);
        ble.connectTo(ct.btAddress);
    }

    /** Všechny známé IP adresy kontaktu: inzerované, uložené a pozorované. */
    private LinkedHashSet<String> candidateAddresses(String peerId, Contact ct) {
        LinkedHashSet<String> addresses = new LinkedHashSet<>();
        // Adresy zadané uživatelem u zařízení mají přednost.
        if (ct != null && ct.saved != null) {
            for (String a : ct.saved) {
                if (a != null && !a.trim().isEmpty()) addresses.add(a.trim());
            }
        }
        SeenPeer sp = seen.get(peerId);
        if (sp != null && sp.addresses != null) {
            for (String a : sp.addresses) {
                if (a != null && !a.trim().isEmpty()) addresses.add(a.trim());
            }
        }
        if (ct != null && ct.addresses != null) {
            for (String a : ct.addresses) {
                if (a != null && !a.trim().isEmpty()) addresses.add(a.trim());
            }
        }
        if (sp != null && sp.host != null && sp.port > 0) {
            addresses.add(NetInfo.formatHostPort(sp.host, sp.port));
        }
        return addresses;
    }

    private static boolean isLanTransport(String transport) {
        return "LAN".equals(transport) || "Tailscale".equals(transport);
    }

    private static boolean isBtTransport(String transport) {
        return "BLE".equals(transport);
    }

    /**
     * Když visí spojení jen přes Bluetooth, zkusí na pozadí přímé IP spojení.
     * Fungující LAN se pak stane preferovaným kanálem.
     */
    private void tryLanUpgrade(String peerId) {
        Connection c = connections.get(peerId);
        if (c == null || c.isClosed() || !isBtTransport(c.transport)) return;
        long now = System.currentTimeMillis();
        Long last = lanUpgrades.get(peerId);
        long min = app.prefs.eco() ? 180_000L : 60_000L;
        if (last != null && now - last < min) return;
        lanUpgrades.put(peerId, now);
        Contact ct = app.db.getContact(peerId);
        if (ct == null) return;
        List<HostPort> hosts = readyHosts(peerId, ct, false);
        if (!hosts.isEmpty()) pool.execute(() -> dial(hosts, peerId));
    }

    /** Připojí se na ruční adresu a po handshaku pošle žádost o kontakt. */
    public void addManualContact(String rawAddress) {
        HostPort hp = NetInfo.parseHostPort(rawAddress, NetInfo.DEFAULT_PORT);
        if (hp == null) return;
        manualHosts.add(hp.host);
        pool.execute(() -> connectHost(hp, null));
    }

    /** Přidá zařízení z okolí; po handshaku vznikne čekající kontakt. */
    public void addNearby(SeenPeer peer) {
        if (peer == null || peer.id == null) return;
        Contact ct = app.db.getContact(peer.id);
        if (ct == null && peer.pub != null) {
            // BLE handshake už zná identitu i veřejný klíč, takže kontakt
            // můžeme založit hned; u LAN se počká na handshake.
            app.db.addContact(peer.id, peer.name, peer.pub, Protocol.CONTACT_PENDING,
                    peer.addresses, peer.btMac);
            ct = app.db.getContact(peer.id);
            LogStore.log(TAG, "přidávám zařízení z okolí peer="
                    + NetInfo.shortId(peer.id) + " transport=" + peer.transport);
        }
        nearbyIntent.put(peer.id, peer);
        boolean connecting = false;
        if (peer.host != null && peer.port > 0) {
            HostPort hp = new HostPort(peer.host, peer.port);
            pool.execute(() -> connectHost(hp, null));
            connecting = true;
        } else if (peer.btMac != null && ble != null) {
            if (hasBleConnection(peer.id)) {
                // Link z průzkumu okolí už stojí – rovnou pošleme žádost.
                Connection c = bleConnections.get(peer.id);
                if (c != null && ct != null) sendContactRequest(c);
            } else {
                ble.connectTo(peer.btMac);
            }
            connecting = true;
        }
        ct = app.db.getContact(peer.id);
        if (!connecting && ct != null && ct.status == Protocol.CONTACT_PENDING) {
            connectNow(peer.id);
        }
    }

    private boolean connectHost(HostPort hp, String expectPeer) {
        Socket s = null;
        long started = System.currentTimeMillis();
        try {
            s = new Socket();
            s.setTcpNoDelay(true);
            s.connect(new InetSocketAddress(hp.host, hp.port), 8000);
            LogStore.log(TAG, "TCP spojení otevřeno " + hp.host + ":" + hp.port
                    + " za " + (System.currentTimeMillis() - started) + " ms"
                    + " → čeká handshake");
            Connection c = new Connection(s, s.getInputStream(), s.getOutputStream(),
                    NetInfo.isTailscaleIp(hp.host) ? "Tailscale" : "LAN", hp.host, null,
                    true, IdentityStore.get(ctx), this);
            c.startWithHello(handshakes, hello(Protocol.FLAG_LAN));
            hostResults.put(hp.host, System.currentTimeMillis());
            return true;
        } catch (Throwable t) {
            hostResults.put(hp.host, -System.currentTimeMillis());
            try { if (s != null) s.close(); } catch (Throwable ignored) {}
            LogStore.log(TAG, "TCP spojení selhalo " + hp.host + ":" + hp.port
                    + " za " + (System.currentTimeMillis() - started) + " ms"
                    + " | důvod: " + t.getMessage());
            return false;
        }
    }


    // ------------------------------------------------------------------ stav pro přehled zařízení

    /** "LAN" / "Tailscale", když s peerem stojí přímé IP spojení, jinak null. */
    public String ipTransport(String peerId) {
        if (peerId == null) return null;
        for (Connection c : connections.values()) {
            if (peerId.equals(c.peerId) && isLanTransport(c.transport) && c.handshaken
                    && !c.isClosed()) {
                return NetInfo.isTailscaleIp(c.remoteHost) ? "Tailscale" : c.transport;
            }
        }
        return null;
    }

    public static final int ADDR_CONNECTED = 2;
    public static final int ADDR_TRYING = 1;
    public static final int ADDR_FAILED = 0;

    /** Stav uložené adresy zařízení: spojeno / zkouší se / nedostupná. */
    public int addressState(String peerId, String address) {
        HostPort hp = NetInfo.parseHostPort(address, NetInfo.DEFAULT_PORT);
        if (hp == null) return ADDR_FAILED;
        Connection c = peerId == null ? null : connections.get(peerId);
        if (c != null && c.handshaken && !c.isClosed() && hp.host.equalsIgnoreCase(c.remoteHost)) {
            return ADDR_CONNECTED;
        }
        Long r = hostResults.get(hp.host);
        if (r != null && r < 0) return ADDR_FAILED;
        return ADDR_TRYING;
    }

    /** Uloží adresy zařízení zadané uživatelem a hned je zkusí. */
    public void setSavedAddresses(String peerId, List<String> addresses) {
        app.db.setSavedAddresses(peerId, addresses);
        connectAttempts.remove(peerId);
        connectNow(peerId);
        Bus.post(Bus.REFRESH, null);
    }

    /** Objevování: hned ohlásit se na LAN, ať se zařízení najdou bez čekání. */
    public void searchNow() {
        Discovery d = discovery;
        if (d != null) pool.execute(d::announceNow);
    }

    /**
     * Převod starých globálních „Vlastních adres“: adresa, kterou zná některý
     * kontakt, se uloží k němu. Zbytek zůstává jako vlastní adresy zařízení.
     */
    public void migrateCustomAddresses() {
        if (app.prefs.customAddressesMigrated()) return;
        List<String> left = new ArrayList<>();
        List<String> own = NetInfo.interfaceAddresses();
        for (String a : app.prefs.customAddresses()) {
            HostPort hp = NetInfo.parseHostPort(a, NetInfo.DEFAULT_PORT);
            Contact owner = null;
            if (hp != null && !own.contains(hp.host)) {
                for (Contact ct : app.db.getContacts()) {
                    for (String x : ct.addresses) {
                        HostPort xp = NetInfo.parseHostPort(x, NetInfo.DEFAULT_PORT);
                        if (xp != null && xp.host.equalsIgnoreCase(hp.host)) owner = ct;
                    }
                }
            }
            if (owner == null) {
                left.add(a);
                continue;
            }
            List<String> saved = new ArrayList<>(owner.saved);
            if (!saved.contains(a)) saved.add(a);
            app.db.setSavedAddresses(owner.id, saved);
            LogStore.log(TAG, "vlastní adresa " + a + " převedena k zařízení "
                    + NetInfo.shortId(owner.id));
        }
        app.prefs.setCustomAddresses(left);
        app.prefs.setCustomAddressesMigrated();
    }

    // ------------------------------------------------------------------ párování s kódem

    /**
     * Párování dvou zařízení s ověřovacím kódem. Iniciátor pošle závazek
     * H(svůj klíč, nonce), druhá strana odpoví svou nonce, pak iniciátor nonce
     * odkryje. Kód vzniká z obou klíčů a obou nonce – útočník uprostřed by musel
     * trefit oba kódy bez možnosti zkoušet (šance 1 : 1 000 000).
     */
    public static final class Pairing {
        public static final int CONNECTING = 0;
        public static final int WAITING = 1;
        public static final int CODES = 2;
        public static final int DONE = 3;
        public static final int FAILED = 4;

        public volatile String peerId;
        public volatile String name;
        public volatile byte[] pub;
        public final boolean initiator;
        public final String host;
        public volatile int state;
        public volatile String myCode;
        volatile String peerCode;
        public volatile boolean peerConfirmed;
        /** Kód z druhého zařízení zadán správně (zatím nepotvrzeno). */
        public volatile boolean codeOk;
        /** Uživatel stiskl Párovat. */
        public volatile boolean localConfirmed;
        public volatile int wrong;
        public volatile String error;
        public final List<String> addresses = new java.util.concurrent.CopyOnWriteArrayList<>();
        final long started = System.currentTimeMillis();
        byte[] myNonce;
        byte[] peerCommit;

        Pairing(String peerId, String name, boolean initiator, String host) {
            this.peerId = peerId;
            this.name = name;
            this.initiator = initiator;
            this.host = host;
        }

        public boolean active() {
            return state != DONE && state != FAILED;
        }
    }

    public Pairing pairing(String peerId) {
        return peerId == null ? null : pairings.get(peerId);
    }

    /** Spáruje zařízení z okolí (LAN nebo BLE). */
    public Pairing startPairing(SeenPeer peer) {
        Pairing p = new Pairing(peer.id, peer.name, true, null);
        p.pub = peer.pub;
        rememberAddresses(p, peer);
        Pairing old = pairings.put(peer.id, p);
        if (old != null && old.active() && !old.initiator) {
            // Druhá strana už párování zahájila – pokračujeme v její výměně.
            pairings.put(peer.id, old);
            return old;
        }
        LogStore.log(TAG, "párování: start peer=" + NetInfo.shortId(peer.id)
                + " host=" + peer.host + " mac=" + peer.btMac);
        Connection c = anyConnection(peer.id);
        if (c != null) {
            beginPairing(c, p);
        } else if (peer.host != null && peer.port > 0) {
            HostPort hp = new HostPort(peer.host, peer.port);
            pool.execute(() -> {
                if (!connectHost(hp, peer.id)) failPairing(p, ctx.getString(R.string.pair_unreachable));
            });
        } else if (peer.btMac != null && ble != null) {
            ble.resetAttempt(peer.btMac);
            ble.connectTo(peer.btMac);
        } else {
            failPairing(p, ctx.getString(R.string.pair_unreachable));
        }
        schedulePairTimeout(p);
        Bus.post(Bus.PAIR, p);
        return p;
    }

    /** Spáruje zařízení podle ručně zadané IP adresy. */
    public Pairing startPairingHost(String rawAddress) {
        HostPort hp = NetInfo.parseHostPort(rawAddress, NetInfo.DEFAULT_PORT);
        if (hp == null) return null;
        Pairing p = new Pairing(null, hp.host, true, hp.host);
        p.addresses.add(rawAddress.trim());
        pairings.put("host:" + hp.host, p);
        pool.execute(() -> {
            if (!connectHost(hp, null)) failPairing(p, ctx.getString(R.string.pair_unreachable));
        });
        schedulePairTimeout(p);
        Bus.post(Bus.PAIR, p);
        return p;
    }

    public void cancelPairing(Pairing p) {
        if (p == null) return;
        if (p.active() && p.peerId != null) {
            sendPair(p.peerId, Protocol.PAIR_CANCEL, dropType(new Wire.BufOut(0).u8(1).finish()));
        }
        p.state = Pairing.FAILED;
        removePairing(p);
    }

    /** Kontrola kódu z druhého zařízení (bez dokončení). */
    public boolean checkPairCode(Pairing p, String entered) {
        if (p == null || !p.initiator || p.state != Pairing.CODES || p.peerCode == null) return false;
        String digits = entered == null ? "" : entered.replaceAll("[^0-9]", "");
        if (digits.equals(p.peerCode)) {
            p.codeOk = true;
            return true;
        }
        p.wrong++;
        LogStore.log(TAG, "párování: špatný kód peer=" + NetInfo.shortId(p.peerId)
                + " pokus=" + p.wrong);
        if (p.wrong >= 3) {
            sendPair(p.peerId, Protocol.PAIR_CANCEL, dropType(new Wire.BufOut(0).u8(1).finish()));
            failPairing(p, ctx.getString(R.string.pair_wrong_code_end));
        }
        return false;
    }

    /**
     * Potvrzení párování (od 0.9.3 jednostranný kód):
     * <ul>
     * <li>iniciátor – volá se automaticky po správně opsaném kódu druhého zařízení;</li>
     * <li>druhé zařízení – „Přijmout“: vědomý souhlas; teprve potom ukáže svůj kód.</li>
     * </ul>
     * Dokončí se, až potvrdí obě strany.
     */
    public void confirmPairing(Pairing p) {
        if (p == null || !p.active() || p.localConfirmed) return;
        if (p.initiator) {
            if (p.state != Pairing.CODES || !p.codeOk) return;
        } else if (p.state != Pairing.WAITING && p.state != Pairing.CODES) {
            return;
        }
        p.localConfirmed = true;
        LogStore.log(TAG, "párování: " + (p.initiator ? "kód opsán správně" : "přijato zde")
                + " peer=" + NetInfo.shortId(p.peerId) + " druhé=" + p.peerConfirmed);
        // Druhé zařízení, které přijalo ještě před výpočtem kódů, pošle potvrzení až s nimi.
        if (p.state == Pairing.CODES) sendPairConfirm(p);
        else Bus.post(Bus.PAIR, p);
    }

    private void sendPairConfirm(Pairing p) {
        sendPair(p.peerId, Protocol.PAIR_CONFIRM, dropType(new Wire.BufOut(0).u8(1).finish()));
        if (p.peerConfirmed) finishPairing(p);
        else Bus.post(Bus.PAIR, p);
    }

    private void handlePairConfirm(Connection c) {
        Pairing p = pairings.get(c.peerId);
        if (p == null || p.state != Pairing.CODES || p.peerConfirmed) return;
        if (!p.initiator && !p.localConfirmed) {
            // Kód se tady ukáže až po „Přijmout“ – dřívější potvrzení nemůže být opsaným kódem.
            LogStore.log(TAG, "párování: potvrzení před přijetím ignorováno peer="
                    + NetInfo.shortId(c.peerId));
            return;
        }
        p.peerConfirmed = true;
        LogStore.log(TAG, "párování: druhé zařízení potvrdilo peer=" + NetInfo.shortId(c.peerId));
        if (p.localConfirmed) finishPairing(p);
        else Bus.post(Bus.PAIR, p);
    }

    private void finishPairing(Pairing p) {
        String pid = p.peerId;
        Connection c = anyConnection(pid);
        String bt = null;
        SeenPeer sp = seen.get(pid);
        if (sp != null) bt = sp.btMac;
        if (c != null && c.btMac != null) bt = c.btMac;
        List<String> endpoints = new ArrayList<>(p.addresses);
        Contact ct = app.db.getContact(pid);
        if (ct == null) {
            app.db.addContact(pid, p.name, p.pub, Protocol.CONTACT_ACCEPTED, endpoints, bt);
        } else {
            app.db.acceptContact(pid, p.name, endpoints, bt);
        }
        app.db.removePendingRequest(pid);
        p.state = Pairing.DONE;
        LogStore.log(TAG, "párování: kód ověřen, zařízení přidáno peer=" + NetInfo.shortId(pid));
        for (Connection x : allConnections(pid)) {
            sendContactAccept(x);
        }
        Connection primary = connections.get(pid);
        if (primary != null && primary.handshaken) acceptedConnected(primary);
        connectNow(pid);
        Bus.post(Bus.PAIR, p);
        Bus.post(Bus.REFRESH, null);
    }

    private void rememberAddresses(Pairing p, SeenPeer sp) {
        if (sp == null) return;
        if (sp.host != null && sp.port > 0) {
            String a = NetInfo.formatHostPort(sp.host, sp.port);
            if (!p.addresses.contains(a)) p.addresses.add(a);
        }
        for (String a : sp.addresses) {
            if (a != null && !a.trim().isEmpty() && !p.addresses.contains(a.trim())) {
                p.addresses.add(a.trim());
            }
        }
    }


    /** Přidá k rámci párování naše adresy (starší verze je ignorují). */
    private Wire.BufOut withAddresses(Wire.BufOut b) {
        List<String> addrs = NetInfo.advertisedAddresses(ctx, app.prefs.customAddresses());
        int n = Math.min(addrs.size(), 12);
        b.u8(n);
        for (int i = 0; i < n; i++) b.str(addrs.get(i), 200);
        return b;
    }

    private static List<String> readAddresses(Wire.BufIn in) {
        List<String> out = new ArrayList<>();
        try {
            if (in.remaining() <= 0) return out;
            int n = Math.min(in.u8(), 12);
            for (int i = 0; i < n; i++) {
                String a = in.str(200).trim();
                if (!a.isEmpty() && !out.contains(a)) out.add(a);
            }
        } catch (Throwable ignored) {
        }
        return out;
    }

    /**
     * Všechny známé IP adresy zařízení (inzerované, pozorované, z párování),
     * bez portu, když je výchozí. Uložené zvlášť nevynechává.
     */
    public List<String> knownAddresses(String peerId) {
        LinkedHashSet<String> out = new LinkedHashSet<>();
        Contact ct = app.db.getContact(peerId);
        List<String> raw = new ArrayList<>();
        if (ct != null) raw.addAll(ct.addresses);
        SeenPeer sp = seen.get(peerId);
        if (sp != null) {
            raw.addAll(sp.addresses);
            if (sp.host != null) raw.add(sp.host);
        }
        Pairing p = pairings.get(peerId);
        if (p != null) raw.addAll(p.addresses);
        for (Connection c : allConnections(peerId)) if (c.remoteHost != null) raw.add(c.remoteHost);
        for (String a : raw) {
            String h = displayAddress(a);
            if (h != null) out.add(h);
        }
        List<String> v4 = new ArrayList<>();
        List<String> other = new ArrayList<>();
        for (String a : out) (a.contains(":") && !a.contains(".") ? other : v4).add(a);
        v4.addAll(other);
        return v4;
    }

    /** host:port → host, když je port výchozí; neplatné → null. */
    public static String displayAddress(String a) {
        if (a == null || a.trim().isEmpty()) return null;
        HostPort hp = NetInfo.parseHostPort(a.trim(), NetInfo.DEFAULT_PORT);
        if (hp == null || hp.host == null || hp.host.isEmpty()) return null;
        return hp.port == NetInfo.DEFAULT_PORT ? hp.host : a.trim();
    }

    private Connection anyConnection(String pid) {
        if (pid == null) return null;
        Connection c = connections.get(pid);
        if (c != null && c.handshaken && !c.isClosed()) return c;
        c = bleConnections.get(pid);
        if (c != null && c.handshaken && !c.isClosed()) return c;
        return null;
    }

    private boolean sendPair(String pid, int type, byte[] payload) {
        Connection c = anyConnection(pid);
        return c != null && c.send(type, payload);
    }

    private static final byte[] PAIR_C = Crypto.utf8("NotesOtuTom-pair-commit");
    private static final byte[] PAIR_S = Crypto.utf8("NotesOtuTom-pair-code");

    private static byte[] concat(byte[]... parts) {
        int n = 0;
        for (byte[] b : parts) n += b.length;
        byte[] out = new byte[n];
        int o = 0;
        for (byte[] b : parts) {
            System.arraycopy(b, 0, out, o, b.length);
            o += b.length;
        }
        return out;
    }

    private void beginPairing(Connection c, Pairing p) {
        p.pub = c.peerPub;
        if (c.peerName != null && !c.peerName.isEmpty()) p.name = c.peerName;
        SeenPeer sp = seen.get(c.peerId);
        rememberAddresses(p, sp);
        if (c.remoteHost != null && c.peerPort > 0) {
            String a = NetInfo.formatHostPort(c.remoteHost, c.peerPort);
            if (!p.addresses.contains(a)) p.addresses.add(a);
        }
        p.myNonce = Crypto.random(32);
        byte[] commit = Crypto.sha256(concat(PAIR_C, IdentityStore.get(ctx).pub, p.myNonce));
        p.state = Pairing.WAITING;
        c.send(Protocol.PAIR_COMMIT, dropType(withAddresses(new Wire.BufOut(0).u8(1).bytes(commit)).finish()));
        LogStore.log(TAG, "párování: závazek odeslán peer=" + NetInfo.shortId(c.peerId)
                + " přes " + c.transport);
        Bus.post(Bus.PAIR, p);
    }

    private void handlePairCommit(Connection c, byte[] payload) throws Exception {
        Wire.BufIn in = new Wire.BufIn(payload);
        if (in.u8() != 1) throw new IOException("pair verze");
        byte[] commit = in.bytes(32);
        if (commit.length != 32) throw new IOException("pair commit");
        List<String> theirAddresses = readAddresses(in);
        String pid = c.peerId;
        Pairing mine = pairings.get(pid);
        if (mine != null && mine.initiator && mine.state == Pairing.WAITING) {
            // Oba začali současně: iniciátorem zůstane menší ID.
            if (IdentityStore.get(ctx).id.compareTo(pid) < 0) return;
        }
        Pairing p = new Pairing(pid, c.peerName, false, null);
        p.pub = c.peerPub;
        rememberAddresses(p, seen.get(pid));
        if (c.remoteHost != null && c.peerPort > 0) {
            p.addresses.add(NetInfo.formatHostPort(c.remoteHost, c.peerPort));
        }
        for (String a : theirAddresses) if (!p.addresses.contains(a)) p.addresses.add(a);
        p.peerCommit = commit;
        p.myNonce = Crypto.random(32);
        p.state = Pairing.WAITING;
        pairings.put(pid, p);
        c.send(Protocol.PAIR_NONCE, dropType(withAddresses(new Wire.BufOut(0).u8(1).bytes(p.myNonce)).finish()));
        LogStore.log(TAG, "párování: žádost od peer=" + NetInfo.shortId(pid) + " přes " + c.transport);
        schedulePairTimeout(p);
        Bus.post(Bus.PAIR, p);
        showIncomingPairing(p);
    }

    private void handlePairNonce(Connection c, byte[] payload) throws Exception {
        Wire.BufIn in = new Wire.BufIn(payload);
        if (in.u8() != 1) throw new IOException("pair verze");
        byte[] nonce = in.bytes(32);
        List<String> theirAddresses = readAddresses(in);
        Pairing p = pairings.get(c.peerId);
        if (p == null || !p.initiator || p.state != Pairing.WAITING || nonce.length != 32) return;
        for (String a : theirAddresses) if (!p.addresses.contains(a)) p.addresses.add(a);
        c.send(Protocol.PAIR_REVEAL, dropType(new Wire.BufOut(0).u8(1).bytes(p.myNonce).finish()));
        computeCodes(p, IdentityStore.get(ctx).pub, c.peerPub, p.myNonce, nonce);
    }

    private void handlePairReveal(Connection c, byte[] payload) throws Exception {
        Wire.BufIn in = new Wire.BufIn(payload);
        if (in.u8() != 1) throw new IOException("pair verze");
        byte[] nonce = in.bytes(32);
        Pairing p = pairings.get(c.peerId);
        if (p == null || p.initiator || p.state != Pairing.WAITING) return;
        byte[] expect = Crypto.sha256(concat(PAIR_C, c.peerPub, nonce));
        if (!java.security.MessageDigest.isEqual(expect, p.peerCommit)) {
            LogStore.log(TAG, "párování: závazek nesouhlasí peer=" + NetInfo.shortId(c.peerId));
            failPairing(p, ctx.getString(R.string.pair_failed));
            return;
        }
        computeCodes(p, c.peerPub, IdentityStore.get(ctx).pub, nonce, p.myNonce);
    }

    private void handlePairCancel(Connection c) {
        Pairing p = pairings.get(c.peerId);
        if (p == null || !p.active()) return;
        failPairing(p, ctx.getString(R.string.pair_cancelled_peer));
    }

    private void computeCodes(Pairing p, byte[] pubI, byte[] pubR, byte[] nI, byte[] nR) {
        byte[] h = Crypto.sha256(concat(PAIR_S, pubI, pubR, nI, nR));
        String codeI = sixDigits(h, 0);
        String codeR = sixDigits(h, 4);
        p.myCode = p.initiator ? codeI : codeR;
        p.peerCode = p.initiator ? codeR : codeI;
        p.state = Pairing.CODES;
        LogStore.log(TAG, "párování: kódy připravené peer=" + NetInfo.shortId(p.peerId));
        if (!p.initiator && p.localConfirmed) sendPairConfirm(p);
        else Bus.post(Bus.PAIR, p);
    }

    private static final byte[] QR_S = Crypto.utf8("NotesOtuTom-qr-code");

    /**
     * Kontrolní kód párování přes QR: ukáže ho zařízení, které QR naskenovalo, i to,
     * které přidání potvrzuje (pozvánka je už ověřená tajným tokenem z QR).
     */
    public static String qrCheckCode(byte[] inviterPub, byte[] scannerPub) {
        if (inviterPub == null || scannerPub == null) return null;
        return sixDigits(Crypto.sha256(concat(QR_S, inviterPub, scannerPub)), 0);
    }

    static String sixDigits(byte[] h, int off) {
        long v = ((h[off] & 0xFFL) << 24) | ((h[off + 1] & 0xFFL) << 16)
                | ((h[off + 2] & 0xFFL) << 8) | (h[off + 3] & 0xFFL);
        return String.format(java.util.Locale.ROOT, "%06d", v % 1_000_000L);
    }

    private void failPairing(Pairing p, String why) {
        if (p == null || !p.active()) return;
        p.state = Pairing.FAILED;
        p.error = why;
        LogStore.log(TAG, "párování: konec peer=" + NetInfo.shortId(p.peerId) + " | důvod: " + why);
        Bus.post(Bus.PAIR, p);
        removePairing(p);
    }

    private void removePairing(Pairing p) {
        if (p.peerId != null) pairings.remove(p.peerId, p);
        if (p.host != null) pairings.remove("host:" + p.host, p);
    }

    private void schedulePairTimeout(Pairing p) {
        // Na opsání kódu je dost času; bez odezvy druhé strany párování skončí.
        handler.postDelayed(() -> {
            if (p.state == Pairing.CONNECTING || p.state == Pairing.WAITING) {
                failPairing(p, ctx.getString(R.string.pair_timeout));
            }
        }, 45_000L);
        handler.postDelayed(() -> {
            if (p.active()) failPairing(p, ctx.getString(R.string.pair_timeout));
        }, 10 * 60_000L);
    }

    /** Příchozí párování: otevřít průvodce, nebo upozornit notifikací. */
    private void showIncomingPairing(Pairing p) {
        android.content.Intent i = new android.content.Intent(ctx,
                com.otutom.notes.AddContactActivity.class)
                .putExtra(com.otutom.notes.AddContactActivity.EXTRA_PAIR, p.peerId)
                .addFlags(android.content.Intent.FLAG_ACTIVITY_NEW_TASK
                        | android.content.Intent.FLAG_ACTIVITY_SINGLE_TOP);
        if (Bus.isAppVisible() && !Bus.pairScreenOpen()) {
            try {
                ctx.startActivity(i);
                return;
            } catch (Throwable ignored) {
            }
        }
        if (!Bus.pairScreenOpen()) Notifier.pairing(ctx, p.peerId, p.name);
    }

    // ------------------------------------------------------------------ pozvánky a kontakty

    public String createInvite() {
        try {
            IdentityStore.Identity id = IdentityStore.get(ctx);
            byte[] token = Crypto.random(16);
            app.db.addInvite(token, app.prefs.name());
            Invite inv = Invite.create(id.pub, app.prefs.name(), NetInfo.DEFAULT_PORT,
                    NetInfo.localAddresses(ctx), token);
            return inv.encode();
        } catch (Throwable t) {
            throw new IllegalStateException(Lang.t("Pozvánku nelze vytvořit"), t);
        }
    }

    /** Druhá polovina výměny: náš QR s klíčem a tokenem pozvánky protějšku. */
    public String createResponseInvite(byte[] inviteToken) {
        if (inviteToken == null || inviteToken.length != 16) {
            throw new IllegalArgumentException(Lang.t("Neplatný token pozvánky"));
        }
        try {
            IdentityStore.Identity id = IdentityStore.get(ctx);
            Invite inv = Invite.create(id.pub, app.prefs.name(), NetInfo.DEFAULT_PORT,
                    NetInfo.localAddresses(ctx), null, inviteToken);
            return inv.encode();
        } catch (Throwable t) {
            throw new IllegalStateException(Lang.t("Odpověď na pozvánku nelze vytvořit"), t);
        }
    }

    public Invite addContactFromInvite(String text) throws Exception {
        Invite inv = Invite.parse(text);
        IdentityStore.Identity id = IdentityStore.get(ctx);
        if (inv.peerId.equals(id.id)) throw new IllegalArgumentException("self");
        if (inv.isResponse()) {
            // Druhá polovina výměny: protějšek naskenoval naši pozvánku a
            // poslal zpět svůj klíč. Teprve teď je výměna oboustranná.
            boolean known = app.db.hasInvite(inv.replyToken);
            LogStore.log(TAG, "contact response from " + NetInfo.shortId(inv.peerId)
                    + " knownToken=" + known);
            if (!known) {
                throw new IllegalArgumentException("invite-token");
            }
            Contact existing = app.db.getContact(inv.peerId);
            if (existing == null) {
                app.db.addContact(inv.peerId, inv.name, inv.pub, Protocol.CONTACT_ACCEPTED,
                        inv.addresses, null, null);
            } else {
                app.db.acceptContact(inv.peerId, inv.name, inv.addresses, null);
            }
            app.db.removePendingRequest(inv.peerId);
            app.db.removeInvite(inv.replyToken);
            Connection c = connections.get(inv.peerId);
            if (c != null && c.handshaken) {
                sendContactAccept(c);
                acceptedConnected(c);
            }
            connectNow(inv.peerId);
            Bus.toast(ctx.getString(R.string.contact_added));
            Bus.post(Bus.REFRESH, null);
            return inv;
        }
        Contact existing = app.db.getContact(inv.peerId);
        if (existing == null) {
            app.db.addContact(inv.peerId, inv.name, inv.pub, Protocol.CONTACT_PENDING,
                    inv.addresses, null, inv.token);
        } else if (existing.status == Protocol.CONTACT_PENDING && inv.token != null) {
            // Uložit token, aby šlo kdykoli znovu zobrazit odpověď na pozvánku.
            app.db.updateContactToken(inv.peerId, inv.token);
        }
        LogStore.log(TAG, "contact invite scanned from " + NetInfo.shortId(inv.peerId)
                + ", waiting for response QR");
        connectNow(inv.peerId);
        Bus.post(Bus.REFRESH, null);
        return inv;
    }

    public void acceptRequest(String peerId) {
        PendingRequest r = app.db.getPendingRequest(peerId);
        Contact ct = app.db.getContact(peerId);
        if (r != null) {
            if (!Crypto.peerId(r.pub).equals(peerId)) {
                app.db.removePendingRequest(peerId);
                return;
            }
            if (ct == null) {
                app.db.addContact(peerId, r.name, r.pub, Protocol.CONTACT_ACCEPTED,
                        com.otutom.notes.data.Db.split(r.addresses), null);
            } else {
                app.db.acceptContact(peerId, r.name, com.otutom.notes.data.Db.split(r.addresses), null);
            }
            app.db.removePendingRequest(peerId);
        } else if (ct != null) {
            app.db.setContactStatus(peerId, Protocol.CONTACT_ACCEPTED);
        }
        Connection c = connections.get(peerId);
        if (c != null) {
            sendContactAccept(c);
            acceptedConnected(c);
        }
        Bus.toast(ctx.getString(R.string.contact_added));
        Bus.post(Bus.REFRESH, null);
    }

    public void declineRequest(String peerId) {
        app.db.removePendingRequest(peerId);
        Contact ct = app.db.getContact(peerId);
        if (ct != null && ct.status == Protocol.CONTACT_PENDING) {
            app.db.deleteContact(peerId);
        }
        Connection c = connections.get(peerId);
        if (c != null) {
            byte[] p = dropType(new Wire.BufOut(0).u8(1).finish());
            c.send(Protocol.CONTACT_DECLINE, p);
        }
        Bus.post(Bus.REFRESH, null);
    }

    public void deleteContact(String peerId) {
        // Odebrané zařízení ztratí přístup do společných skupin a sešitů;
        // znovu ho lze kdykoli pozvat.
        String selfId = IdentityStore.get(ctx).id;
        int kicked = 0;
        removeFromSets(peerId);
        for (Group g : app.db.getGroups()) {
            Member me = app.db.getMember(g.id, selfId);
            Member target = app.db.getMember(g.id, peerId);
            if (me == null || me.status != Protocol.MEMBER_JOINED || target == null
                    || target.status == Protocol.MEMBER_LEFT) continue;
            kickFromGroup(g.id, peerId, false);
            kicked++;
        }
        byte[] removed = dropType(new Wire.BufOut(0).u8(1).finish());
        for (Connection x : allConnections(peerId)) x.send(Protocol.CONTACT_REMOVED_FRAME, removed);
        LogStore.log(TAG, "zařízení odebráno peer=" + NetInfo.shortId(peerId)
                + " | odebráno ze skupin/sešitů: " + kicked);
        Connection c = connections.get(peerId);
        if (c != null) c.close(null);
        app.db.deleteContact(peerId);
        Bus.post(Bus.REFRESH, null);
    }

    private void sendContactRequest(Connection c) {
        Contact ct = app.db.getContact(c.peerId);
        byte[] token = ct == null ? null : ct.token;
        List<String> addrs = NetInfo.localAddresses(ctx);
        Wire.BufOut b = new Wire.BufOut(0).u8(1).bytes(token)
                .str(app.prefs.name(), Protocol.MAX_NAME)
                .i32(NetInfo.DEFAULT_PORT)
                .u8(Math.min(addrs.size(), 12));
        for (int i = 0; i < Math.min(addrs.size(), 12); i++) b.str(addrs.get(i), 200);
        c.send(Protocol.CONTACT_REQUEST, dropType(b.finish()));
    }

    private void handleContactRequest(Connection c, byte[] payload) throws Exception {
        Wire.BufIn in = new Wire.BufIn(payload);
        int ver = in.u8();
        if (ver != 1) throw new IOException("contact request verze");
        byte[] token = in.bytes(16);
        String name = in.str(Protocol.MAX_NAME);
        int port = in.i32();
        int n = in.u8();
        List<String> addrs = new ArrayList<>();
        if (c.remoteHost != null && port > 0) addrs.add(NetInfo.formatHostPort(c.remoteHost, port));
        for (int i = 0; i < n && i < 16; i++) addrs.add(in.str(200));
        in.requireEnd();

        Contact ct = app.db.getContact(c.peerId);
        if (ct != null && ct.status == Protocol.CONTACT_ACCEPTED) {
            app.db.mergeContactEndpoints(c.peerId, addrs, c.btMac);
            sendContactAccept(c);
            acceptedConnected(c);
            LogStore.log(TAG, "contact request from known " + NetInfo.shortId(c.peerId));
            return;
        }
        // Pozvánkový token sám o sobě kontakt nepřijímá: skenování QR je jen
        // první polovina výměny. Druhá strana musí naskenovat náš QR (nebo
        // žádost přijmout), teprve pak je výměna klíčů oboustranná.
        // Vzájemná žádost: pokud jsme je už žádali, není co potvrzovat.
        if (ct != null && ct.status == Protocol.CONTACT_PENDING) {
            app.db.acceptContact(c.peerId, name, addrs, c.btMac);
            sendContactAccept(c);
            acceptedConnected(c);
            Bus.post(Bus.REFRESH, null);
            return;
        }
        if (app.db.getPendingRequest(c.peerId) == null) {
            app.db.addPendingRequest(c.peerId, name, c.peerPub,
                    String.join("\n", addrs));
            Notifier.request(ctx, c.peerId, name);
            Bus.post(Bus.REQUEST, c.peerId);
            Bus.post(Bus.REFRESH, null);
        }
    }

    private void sendContactAccept(Connection c) {
        Contact ct = app.db.getContact(c.peerId);
        if (ct == null) return;
        List<String> addrs = NetInfo.localAddresses(ctx);
        Wire.BufOut b = new Wire.BufOut(0).u8(1)
                .str(app.prefs.name(), Protocol.MAX_NAME)
                .i32(NetInfo.DEFAULT_PORT)
                .u8(Math.min(addrs.size(), 12));
        for (int i = 0; i < Math.min(addrs.size(), 12); i++) b.str(addrs.get(i), 200);
        c.send(Protocol.CONTACT_ACCEPT, dropType(b.finish()));
    }

    private void handleContactAccept(Connection c, byte[] payload) throws Exception {
        Wire.BufIn in = new Wire.BufIn(payload);
        int ver = in.u8();
        if (ver != 1) throw new IOException("contact accept verze");
        String name = in.str(Protocol.MAX_NAME);
        int port = in.i32();
        int n = in.u8();
        List<String> addrs = new ArrayList<>();
        if (c.remoteHost != null && port > 0) addrs.add(NetInfo.formatHostPort(c.remoteHost, port));
        for (int i = 0; i < n && i < 16; i++) addrs.add(in.str(200));
        in.requireEnd();
        Pairing pair = pairings.get(c.peerId);
        if (pair != null) Bus.post(Bus.PAIR, pair);
        Contact ct = app.db.getContact(c.peerId);
        if (ct == null) {
            // Potvrzení bez předchozí žádosti: cizí zařízení se nesmí samo
            // přidat mezi kontakty.
            Log.w(TAG, "CONTACT_ACCEPT bez čekajícího kontaktu");
            return;
        }
        if (!Crypto.same(ct.pub, c.peerPub)) {
            Log.w(TAG, "CONTACT_ACCEPT s jiným klíčem");
            return;
        }
        app.db.acceptContact(c.peerId, name, addrs, c.btMac);
        app.db.touchContact(c.peerId, name);
        LogStore.log(TAG, "contact accepted " + NetInfo.shortId(c.peerId));
        if (pair == null) Bus.toast(ctx.getString(R.string.contact_added));
        acceptedConnected(c);
        Bus.post(Bus.REFRESH, null);
    }

    private void handleContactDecline(Connection c, byte[] payload) {
        app.db.removePendingRequest(c.peerId);
        Contact ct = app.db.getContact(c.peerId);
        if (ct != null && ct.status == Protocol.CONTACT_PENDING) app.db.deleteContact(c.peerId);
        Bus.toast(ctx.getString(R.string.contact_declined));
        Bus.post(Bus.REFRESH, null);
    }

    private void handleProfile(Connection c, byte[] payload) throws Exception {
        Wire.BufIn in = new Wire.BufIn(payload);
        int ver = in.u8();
        if (ver != 1) throw new IOException("profile verze");
        String name = in.str(Protocol.MAX_NAME);
        in.requireEnd();
        if (name.isEmpty()) return;
        app.db.touchContact(c.peerId, name);
        Bus.post(Bus.REFRESH, null);
    }

    public void renameSelf(String name) {
        name = name == null ? "" : name.trim();
        if (name.isEmpty() || name.length() > Protocol.MAX_NAME) return;
        app.prefs.setName(name);
        Wire.BufOut b = new Wire.BufOut(0).u8(1).str(name, Protocol.MAX_NAME);
        byte[] p = dropType(b.finish());
        for (Connection c : connections.values()) c.send(Protocol.PROFILE, p);
        if (discovery != null) {
            discovery.update(name, NetInfo.DEFAULT_PORT);
            discovery.setExtraAddresses(app.prefs.customAddresses());
        }
        Bus.post(Bus.REFRESH, null);
    }

    private void acceptedConnected(Connection c) {
        try {
            for (Message m : app.db.getOutgoingMessages(c.peerId, 100)) {
                byte[] payload = textPayload(m);
                boolean any = false;
                for (Connection x : allConnections(c.peerId)) {
                    if (x.send(Protocol.TEXT, payload)) any = true;
                }
                if (any) {
                    app.db.updateMessageState(m.id, Protocol.STATE_SENT);
                    scheduleReceiptRetry(m.id);
                }
            }
        } catch (Throwable t) {
            Log.w(TAG, "fronta zpráv", t);
        }
        sendOwedHistory(c);
        flushQueuedGroupPosts(c);
        sendGroupInvitesFor(c);
        syncGroups(c);
        sendMembersFor(c);
        syncNotes(c);
        syncPlugins(c);
        sendAppInfo(c);
        requestMissingDirect(c);
        resendDeletes(c.peerId);
    }

    /**
     * Když se naváže další datová cesta (např. BLE při visícím LAN socketu),
     * znovu odešle zprávy, které ještě nemají potvrzení o doručení.
     */
    private void resendUndelivered(Connection conn) {
        String peerId = conn == null ? null : conn.peerId;
        if (peerId == null) return;
        try {
            for (Message m : app.db.getOutgoingMessages(peerId, 100)) {
                byte[] payload = textPayload(m);
                boolean any = false;
                for (Connection x : allConnections(peerId)) {
                    if (x.send(Protocol.TEXT, payload)) any = true;
                }
                if (any) {
                    app.db.updateMessageState(m.id, Protocol.STATE_SENT);
                    scheduleReceiptRetry(m.id);
                }
            }
            String selfId = IdentityStore.get(ctx).id;
            for (Group g : app.db.getGroups(0)) {
                Member member = app.db.getMember(g.id, peerId);
                if (member == null || member.status != Protocol.MEMBER_JOINED) continue;
                for (Message post : app.db.getQueuedGroupPosts(g.id, selfId, 50)) {
                    if (sendEverywhere(peerId, Protocol.GROUP_POST,
                            Codec.encodePostPayload(post))) {
                        app.db.updateMessageState(post.id, Protocol.STATE_SENT);
                        scheduleReceiptRetry(post.id);
                    }
                }
                // Odesláno, ale bez potvrzení – členovi, který byl tenkrát
                // offline, se příspěvek doručí až teď. Duplicity řeší ID.
                for (Message post : app.db.getAwaitingGroupPosts(g.id, selfId, 50)) {
                    if (app.db.hasPostReceipt(post.id, peerId)) continue;
                    sendEverywhere(peerId, Protocol.GROUP_POST,
                            Codec.encodePostPayload(post));
                }
            }
            // Přílohy, které ještě nejsou stažené, zkusit znovu přes novou cestu.
            requestMissingDirect(conn);
        } catch (Throwable t) {
            Log.w(TAG, "opakované doručení", t);
        }
    }

    /** Po připojení člena dodá příspěvky, které ještě neměly komu odejít. */
    private void flushQueuedGroupPosts(Connection c) {
        try {
            String selfId = IdentityStore.get(ctx).id;
            for (Group g : app.db.getGroups(0)) {
                Member member = app.db.getMember(g.id, c.peerId);
                if (member == null || member.status != Protocol.MEMBER_JOINED) continue;
                for (Message post : app.db.getQueuedGroupPosts(g.id, selfId, 200)) {
                    if (sendEverywhere(c.peerId, Protocol.GROUP_POST,
                            Codec.encodePostPayload(post))) {
                        app.db.updateMessageState(post.id, Protocol.STATE_SENT);
                        scheduleReceiptRetry(post.id);
                    } else {
                        break;
                    }
                }
            }
        } catch (Throwable t) {
            Log.w(TAG, "fronta skupin", t);
        }
    }

    /** Po připojení si vyžádá chybějící přílohy přímých zpráv. */
    private void requestMissingDirect(Connection c) {
        try {
            for (Message m : app.db.getMissingDirectAttachments(c.peerId, 20)) {
                requestAttachmentFrom(m, c.peerId);
            }
        } catch (Throwable t) {
            Log.w(TAG, "chybějící přílohy", t);
        }
    }

    // ------------------------------------------------------------------ přímé zprávy

    public Message sendText(String peerId, String text, String replyTo, PreparedAttachment att) {
        Contact ct = app.db.getContact(peerId);
        if (ct == null || !ct.accepted()) throw new IllegalStateException(Lang.t("Zařízení není přidané"));
        if (text != null && text.length() > Protocol.MAX_TEXT) {
            throw new IllegalArgumentException(ctx.getString(R.string.message_too_long));
        }
        String id = randomId();
        String attId = null, attName = null, attMime = null, attPath = null;
        long attSize = 0;
        if (att != null) {
            attId = randomId();
            try {
                AttachmentStore.moveIntoPlace(ctx, attId, att.file);
            } catch (Exception e) {
                throw new IllegalStateException(Lang.t("Přílohu nelze uložit"), e);
            }
            attName = att.name;
            attMime = att.mime;
            attSize = att.size;
            attPath = "local";
        }
        long now = System.currentTimeMillis();
        Message m = new Message(id, false, peerId, null, IdentityStore.get(ctx).id,
                app.prefs.name(), text == null ? "" : text, attId, attName, attSize,
                attMime, attPath, now, replyTo, null, Protocol.STATE_QUEUED, false);
        app.db.insertMessage(m);
        boolean sent = sendEverywhere(peerId, Protocol.TEXT, textPayload(m));
        if (sent) {
            app.db.updateMessageState(id, Protocol.STATE_SENT);
            m = app.db.getMessage(id);
        } else {
            connectNow(peerId);
        }
        scheduleReceiptRetry(id);
        Bus.post(Bus.REFRESH, null);
        return m;
    }

    /** Znovu zařadí zprávu z fronty a zkusí ji hned doručit. */
    public void retryMessage(String id) {
        Message m = app.db.getMessage(id);
        if (m == null || m.incoming) return;
        app.db.updateMessageState(id, Protocol.STATE_QUEUED);
        boolean sent = false;
        if (m.group) {
            String selfId = IdentityStore.get(ctx).id;
            try {
                byte[] payload = Codec.encodePostPayload(m);
                for (Member mem : app.db.getMembers(m.groupId)) {
                    if (mem.status != Protocol.MEMBER_JOINED || mem.peerId.equals(selfId)) continue;
                    if (app.db.hasPostReceipt(id, mem.peerId)) continue;
                    if (sendEverywhere(mem.peerId, Protocol.GROUP_POST, payload)) sent = true;
                }
            } catch (Exception e) {
                Log.w(TAG, "retry skupiny", e);
            }
        } else {
            byte[] payload = textPayload(m);
            boolean any = false;
            for (Connection c : allConnections(m.peerId)) {
                if (c.send(Protocol.TEXT, payload)) any = true;
            }
            sent = any;
            if (!sent) connectNow(m.peerId);
        }
        if (sent) app.db.updateMessageState(id, Protocol.STATE_SENT);
        scheduleReceiptRetry(id);
        Bus.post(Bus.REFRESH, null);
    }

    private byte[] textPayload(Message m) {
        Wire.BufOut b = new Wire.BufOut(0).u8(1)
                .str(m.id, 64)
                .lstr(m.text == null ? "" : m.text, Protocol.MAX_TEXT)
                .str(m.attachmentId == null ? "" : m.attachmentId, 64)
                .str(m.attachmentName == null ? "" : m.attachmentName, Protocol.MAX_FILE_NAME)
                .i64(m.attachmentSize)
                .str(m.attachmentMime == null ? "" : m.attachmentMime, 128)
                .i64(m.timestamp)
                .str(m.replyTo == null ? "" : m.replyTo, 128);
        return dropType(b.finish());
    }

    /**
     * Potvrzení o doručení. Nově nese i cestu, po které zpráva dorazila
     * (LAN nebo Bluetooth), aby odesílatel viděl, že BLE doručení prošlo.
     */
    private static byte[] receiptPayload(String id, String transport) {
        int flag = isBtTransport(transport) ? Protocol.FLAG_BT : Protocol.FLAG_LAN;
        return dropType(new Wire.BufOut(0).str(id, 64).u8(flag).finish());
    }

    /**
     * Všechna otevřená datová spojení s peerem: primární cesta a BLE.
     * Bez duplicit.
     */
    private List<Connection> allConnections(String peerId) {
        List<Connection> out = new ArrayList<>(2);
        Connection primary = peerId == null ? null : connections.get(peerId);
        if (primary != null && primary.handshaken && !primary.isClosed()) out.add(primary);
        Connection bleConn = peerId == null ? null : bleConnections.get(peerId);
        if (bleConn != null && bleConn != primary
                && bleConn.handshaken && !bleConn.isClosed()) {
            out.add(bleConn);
        }
        return out;
    }

    /** Náhradní primární cesta po výpadku: otevřené BLE. */
    private Connection fallbackConnection(String peerId, Connection except) {
        Connection bleC = bleConnections.get(peerId);
        if (bleC != null && bleC != except && bleC.handshaken && !bleC.isClosed()) {
            return bleC;
        }
        return null;
    }

    /**
     * Nejživější datové spojení pro přenosy, které musí jít jednou cestou
     * (přílohy). Zdravá LAN má přednost; když její socket mlčí příliš dlouho
     * (mrtvé spojení), použije se čerstvější BLE.
     */
    private Connection bestConnection(String peerId) {
        List<Connection> list = allConnections(peerId);
        if (list.isEmpty()) return null;
        long now = Connection.clock();
        long stale = app.prefs.eco() ? 150_000L : 90_000L;
        Connection primary = connections.get(peerId);
        if (primary != null && list.contains(primary)
                && now - primary.lastActivity < stale) {
            return primary;
        }
        Connection best = list.get(0);
        for (Connection c : list) {
            if (c.lastActivity > best.lastActivity) best = c;
        }
        return best;
    }

    /**
     * Odešle rámec okamžitě po všech dostupných cestách (LAN i BLE).
     * Doručení potvrdí ta cesta, která skutečně projde – zpráva
     * nezůstane viset na mrtvém socketu.
     */
    private boolean sendEverywhere(String peerId, int type, byte[] payload) {
        boolean any = false;
        for (Connection c : allConnections(peerId)) {
            if (c.send(type, payload)) any = true;
        }
        return any;
    }

    /**
     * Zpráva čeká na potvrzení. Když nedorazí (mrtvý LAN socket, zpožděný
     * BLE handshake), zkusí se znovu – nejdřív za 5 s, pak s rostoucím
     * odstupem. Duplicity na příjemci řeší ID zprávy.
     */
    private void scheduleReceiptRetry(String messageId) {
        if (!running || messageId == null) return;
        long due = System.currentTimeMillis() + 5_000L;
        receiptRetries.putIfAbsent(messageId, new long[]{due, 0});
        synchronized (receiptRetries) {
            receiptRetries.notifyAll();
        }
    }

    private void clearReceiptRetry(String messageId) {
        if (messageId != null) receiptRetries.remove(messageId);
    }

    private void receiptRetryLoop() {
        while (running) {
            try {
                // Spí do nejbližšího opakování, bez čekajících zpráv 15 s (průchod frontou).
                synchronized (receiptRetries) {
                    long wait = 15_000L, now = System.currentTimeMillis();
                    for (long[] r : receiptRetries.values()) wait = Math.min(wait, r[0] - now);
                    receiptRetries.wait(Math.max(1_500L, wait));
                }
            } catch (InterruptedException e) {
                return;
            }
            if (!running) return;
            try {
                retryPendingReceipts();
            } catch (Throwable t) {
                Log.w(TAG, "opakování potvrzení", t);
            }
            try {
                sweepQueue();
            } catch (Throwable t) {
                Log.w(TAG, "průchod frontou", t);
            }
        }
    }

    private long lastQueueSweep;
    private int queueSweepRound;
    private static final long DAY_MS = 24 * 3_600_000L;

    /**
     * Každých 15 s projde Frontu (čeká / selhalo) a zprávy, které právě
     * nemají běžící opakování, zkusí odeslat po otevřených spojeních.
     * Dřív zůstaly čekat až do dalšího navázání spojení nebo ručního
     * „Znovu odeslat“ (opakování po 16 pokusech skončí, spojení přitom trvá).
     * Jednou za minutu se pro adresáta i naplánuje připojení.
     */
    private void sweepQueue() {
        long now = System.currentTimeMillis();
        if (now - lastQueueSweep < 15_000L) return;
        lastQueueSweep = now;
        boolean connect = (queueSweepRound++ % 4) == 0;
        // Čerstvá zpráva nemá čekat na nejdelší rozestup: každých 10 min zkusit všechny adresy.
        boolean hurry = queueSweepRound % 40 == 1;
        List<Message> queued = app.db.getOutgoingQueueAll(200);
        if (queued.isEmpty()) return;
        String selfId = IdentityStore.get(ctx).id;
        int sentCount = 0;
        for (int i = queued.size() - 1; i >= 0; i--) {   // nejstarší první
            Message m = queued.get(i);
            if (receiptRetries.containsKey(m.id)) continue;
            boolean sent = false;
            if (m.group) {
                if (m.groupId == null) continue;
                byte[] payload;
                try {
                    payload = Codec.encodePostPayload(m);
                } catch (Exception e) {
                    continue;
                }
                for (Member mem : app.db.getMembers(m.groupId)) {
                    if (mem.status != Protocol.MEMBER_JOINED || mem.peerId.equals(selfId)) continue;
                    if (app.db.hasPostReceipt(m.id, mem.peerId)) continue;
                    if (sendEverywhere(mem.peerId, Protocol.GROUP_POST, payload)) sent = true;
                    else if (connect) ensureConnected(mem.peerId, hurry && now - m.timestamp < DAY_MS);
                }
            } else {
                Contact ct = app.db.getContact(m.peerId);
                if (ct == null || !ct.accepted()) continue;
                sent = sendEverywhere(m.peerId, Protocol.TEXT, textPayload(m));
                if (!sent && connect) ensureConnected(m.peerId, hurry && now - m.timestamp < DAY_MS);
            }
            if (sent) {
                Message cur = app.db.getMessage(m.id);
                if (cur != null && (cur.state == Protocol.STATE_QUEUED
                        || cur.state == Protocol.STATE_FAILED)) {
                    app.db.updateMessageState(m.id, Protocol.STATE_SENT);
                }
                scheduleReceiptRetry(m.id);
                sentCount++;
            }
        }
        if (sentCount > 0) {
            LogStore.log(TAG, "fronta: automaticky odesláno " + sentCount + " z " + queued.size());
            Bus.post(Bus.REFRESH, null);
        }
    }

    private void retryPendingReceipts() {
        if (receiptRetries.isEmpty()) return;
        long now = System.currentTimeMillis();
        for (Map.Entry<String, long[]> e : receiptRetries.entrySet()) {
            String id = e.getKey();
            long[] st = e.getValue();
            if (st == null || now < st[0]) continue;
            Message m = app.db.getMessage(id);
            if (m == null || m.incoming) {
                receiptRetries.remove(id, st);
                continue;
            }
            boolean done;
            boolean sent = false;
            if (m.group) {
                done = m.state == Protocol.STATE_DELIVERED;
                if (!done) {
                    String selfId = IdentityStore.get(ctx).id;
                    try {
                        byte[] payload = Codec.encodePostPayload(m);
                        for (Member mem : app.db.getMembers(m.groupId)) {
                            if (mem.status != Protocol.MEMBER_JOINED
                                    || mem.peerId.equals(selfId)) continue;
                            // Kdo už potvrdil, tomu se znovu neposílá (šetří BLE).
                            if (app.db.hasPostReceipt(id, mem.peerId)) continue;
                            if (sendEverywhere(mem.peerId, Protocol.GROUP_POST, payload)) {
                                sent = true;
                            }
                        }
                    } catch (Throwable t) {
                        Log.w(TAG, "opakování skupinového příspěvku", t);
                    }
                }
            } else {
                done = m.state == Protocol.STATE_DELIVERED
                        || m.state == Protocol.STATE_DELIVERED_BT;
                if (!done) {
                    // Doplní chybějící BLE, i když LAN socket vypadá živě.
                    ensureConnected(m.peerId);
                    sent = sendEverywhere(m.peerId, Protocol.TEXT,
                            textPayload(m));
                }
            }
            if (done) {
                receiptRetries.remove(id, st);
                continue;
            }
            if (sent) {
                // Stav se mezitím mohl změnit potvrzením – nikdy nedowngradovat.
                Message cur = app.db.getMessage(id);
                if (cur != null && (cur.state == Protocol.STATE_QUEUED
                        || cur.state == Protocol.STATE_FAILED)) {
                    app.db.updateMessageState(id, Protocol.STATE_SENT);
                    Bus.post(Bus.REFRESH, null);
                }
            }
            int attempt = (int) st[1] + 1;
            if (attempt >= 16) {
                LogStore.log(TAG, "zpráva stále bez potvrzení, přestávám opakovat id="
                        + NetInfo.shortId(id));
                receiptRetries.remove(id, st);
                continue;
            }
            long delay = Math.min(60_000L, 5_000L * (1L << Math.min(attempt - 1, 3)));
            st[0] = now + delay;
            st[1] = attempt;
        }
    }

    private void handleText(Connection c, byte[] payload) throws Exception {
        Contact ct = app.db.getContact(c.peerId);
        if (ct == null || !ct.accepted()) return;
        Wire.BufIn in = new Wire.BufIn(payload);
        int ver = in.u8();
        if (ver != 1) throw new IOException("text verze");
        String id = in.str(64);
        String text = in.lstr(Protocol.MAX_TEXT);
        String attId = in.str(64);
        String attName = in.str(Protocol.MAX_FILE_NAME);
        long attSize = in.i64();
        String attMime = in.str(128);
        long ts = in.i64();
        String reply = in.str(128);
        in.requireEnd();
        if (!id.matches("[0-9a-f]{32}")) throw new IOException("id");
        if (!attId.isEmpty() && !attId.matches("[0-9a-f]{32}")) throw new IOException("att id");
        if (attSize < 0 || attSize > Protocol.MAX_ATTACHMENT) throw new IOException("att size");
        if (app.db.isMessageDeleted(id)) return;
        Message m = new Message(id, false, c.peerId, null, c.peerId, ct.name, text,
                attId.isEmpty() ? null : attId, attName, attSize, attMime, null,
                ts, reply, null, Protocol.STATE_INCOMING, true);
        boolean added = app.db.insertMessage(m);
        app.db.touchContact(c.peerId, c.peerName);
        c.send(Protocol.RECEIPT, receiptPayload(id, c.transport));
        if (added) {
            deliverNotification(m);
            if (m.hasAttachment()) requestAttachment(m);
            Bus.post(Bus.MESSAGE, m.conversationKey());
            Bus.post(Bus.REFRESH, null);
        }
    }

    private void handleReceipt(Connection c, byte[] payload) throws Exception {
        Wire.BufIn in = new Wire.BufIn(payload);
        String id = in.str(64);
        // Starší verze posílaly potvrzení bez cesty; nová ji přidává na konec.
        int flag = in.remaining() > 0 ? in.u8() : Protocol.FLAG_LAN;
        in.requireEnd();
        Message m = app.db.getMessage(id);
        if (m == null) return;
        if (m.group) {
            // Potvrzení skupinového příspěvku od jednoho člena.
            if (m.incoming || c.peerId == null) return;
            Member member = app.db.getMember(m.groupId, c.peerId);
            if (member == null || member.status != Protocol.MEMBER_JOINED) return;
            app.db.addPostReceipt(id, c.peerId);
            String selfId = IdentityStore.get(ctx).id;
            // Počítají se jen potvrzení od současných členů – potvrzení od
            // odebraného nebo odešlého člena nesmí nahradit chybějící.
            int expected = 0;
            int got = 0;
            for (Member x : app.db.getMembers(m.groupId)) {
                if (x.status != Protocol.MEMBER_JOINED || x.peerId.equals(selfId)) continue;
                expected++;
                if (app.db.hasPostReceipt(id, x.peerId)) got++;
            }
            if (expected > 0 && got >= expected) {
                app.db.updateMessageState(id, Protocol.STATE_DELIVERED);
                clearReceiptRetry(id);
                LogStore.log(TAG, "skupinový příspěvek doručen všem id="
                        + NetInfo.shortId(id) + " (" + got + "/" + expected + ")");
            } else if (m.state == Protocol.STATE_DELIVERED) {
                // Členů mezitím přibylo – zůstává odesláno, čeká na potvrzení.
                app.db.updateMessageState(id, Protocol.STATE_SENT);
                LogStore.log(TAG, "skupinový příspěvek čeká na další potvrzení id="
                        + NetInfo.shortId(id) + " (" + got + "/" + expected + ")");
            }
            Bus.post(Bus.REFRESH, null);
            return;
        }
        if (m.incoming || !c.peerId.equals(m.peerId)) return;
        // První potvrzení vyhrává – druhá cesta už jen potvrzuje totéž.
        if (m.state == Protocol.STATE_DELIVERED || m.state == Protocol.STATE_DELIVERED_BT) {
            return;
        }
        boolean viaBt = (flag & Protocol.FLAG_BT) != 0;
        app.db.updateMessageState(id,
                viaBt ? Protocol.STATE_DELIVERED_BT : Protocol.STATE_DELIVERED);
        clearReceiptRetry(id);
        if (viaBt) {
            LogStore.log(TAG, "zpráva doručena přes " + c.transport
                    + " peer=" + NetInfo.shortId(c.peerId) + " id=" + NetInfo.shortId(id)
                    + " | důvod: potvrzení přišlo po Bluetooth, LAN už není potřeba");
        }
        Bus.post(Bus.REFRESH, null);
    }

    // ------------------------------------------------------------------ skupiny

    public Group createGroup(String name, List<String> contactIds) {
        name = name == null ? "" : name.trim();
        if (name.isEmpty()) throw new IllegalArgumentException(Lang.t("Název je prázdný"));
        if (name.length() > Protocol.MAX_GROUP_NAME) name = name.substring(0, Protocol.MAX_GROUP_NAME);
        IdentityStore.Identity id = IdentityStore.get(ctx);
        String gid = randomId();
        long now = System.currentTimeMillis();
        Group g = new Group(gid, name, Crypto.random(32), id.id, app.prefs.name(),
                now, null, 0, 0, 1, now);
        app.db.upsertGroup(g);
        app.db.upsertMember(new Member(gid, id.id, app.prefs.name(), id.pub,
                Protocol.MEMBER_JOINED, now));
        if (contactIds != null) {
            for (String pid : contactIds) {
                Contact ct = app.db.getContact(pid);
                if (ct == null || !ct.accepted()) continue;
                app.db.upsertMember(new Member(gid, pid, ct.name, ct.pub,
                        Protocol.MEMBER_INVITED, now));
                sendGroupInvite(gid, pid);
            }
        }
        Bus.toast(ctx.getString(R.string.group_created));
        Bus.post(Bus.REFRESH, null);
        return app.db.getGroup(gid);
    }

    /** Založí poznámkový sešit. Členství, pozvánky i odebírání jsou stejné jako u skupin. */
    public Group createNotebook(String name, List<String> contactIds) {
        name = name == null ? "" : name.trim();
        if (name.isEmpty()) throw new IllegalArgumentException(ctx.getString(R.string.notebook_name_empty));
        if (name.length() > Protocol.MAX_GROUP_NAME) name = name.substring(0, Protocol.MAX_GROUP_NAME);
        IdentityStore.Identity id = IdentityStore.get(ctx);
        String gid = randomId();
        long now = System.currentTimeMillis();
        Group g = new Group(gid, name, Crypto.random(32), id.id, app.prefs.name(),
                now, null, 0, 0, 1, now, 1);
        app.db.upsertGroup(g);
        app.db.upsertMember(new Member(gid, id.id, app.prefs.name(), id.pub,
                Protocol.MEMBER_JOINED, now));
        if (contactIds != null) {
            for (String pid : contactIds) {
                Contact ct = app.db.getContact(pid);
                if (ct == null || !ct.accepted()) continue;
                app.db.upsertMember(new Member(gid, pid, ct.name, ct.pub,
                        Protocol.MEMBER_INVITED, now));
                sendGroupInvite(gid, pid);
            }
        }
        Bus.post(Bus.REFRESH, null);
        return app.db.getGroup(gid);
    }

    /** Přejmenuje sešit a změnu rozešle členům. */
    public void renameNotebook(String notebookId, String name) {
        renameGroup(notebookId, name);
    }

    /** Přejmenuje skupinu nebo sešit a změnu rozešle členům (nový název nese seznam členů). */
    public void renameGroup(String notebookId, String name) {
        Group g = app.db.getGroup(notebookId);
        if (g == null) return;
        String n = name == null ? "" : name.trim();
        if (n.isEmpty()) throw new IllegalArgumentException(ctx.getString(R.string.notebook_name_empty));
        if (n.length() > Protocol.MAX_GROUP_NAME) n = n.substring(0, Protocol.MAX_GROUP_NAME);
        app.db.setGroupName(notebookId, n);
        app.db.setGroupMembersUpdated(notebookId,
                Math.max(System.currentTimeMillis(), g.membersUpdated + 1));
        broadcastMembers(notebookId);
        Bus.post(Bus.REFRESH, null);
    }

    /** Uloží přílohu vloženou do poznámky a vrátí její ID. */
    public String storeNoteAttachment(PreparedAttachment att) {
        if (att == null) throw new IllegalArgumentException(Lang.t("Příloha chybí"));
        String id = randomId();
        try {
            AttachmentStore.moveIntoPlace(ctx, id, att.file);
        } catch (Exception e) {
            throw new IllegalStateException(Lang.t("Přílohu nelze uložit"), e);
        }
        return id;
    }

    public void inviteToGroup(String groupId, String peerId) {
        inviteToGroup(groupId, peerId, true);
    }

    private void inviteToGroup(String groupId, String peerId, boolean toast) {
        Group g = app.db.getGroup(groupId);
        Contact ct = app.db.getContact(peerId);
        if (g == null || ct == null || !ct.accepted()) return;
        Member existing = app.db.getMember(groupId, peerId);
        if (existing != null && (existing.status == Protocol.MEMBER_JOINED
                || existing.status == Protocol.MEMBER_INVITED)) return;
        if (app.db.getActiveMembers(groupId).size() >= Protocol.MAX_GROUP_MEMBERS) return;
        long now = Math.max(System.currentTimeMillis(), g.membersUpdated + 1);
        app.db.upsertMember(new Member(groupId, peerId, ct.name, ct.pub,
                Protocol.MEMBER_INVITED, now));
        app.db.setGroupMembersUpdated(groupId, now);
        sendGroupInvite(groupId, peerId);
        broadcastMembers(groupId);
        if (toast) toastInvite(g, ct);
        Bus.post(Bus.REFRESH, null);
    }

    /** Pošle čekající pozvánku znovu; kdo ji odmítl nebo smazal, dostane ji do chatu jako novou. */
    public void resendInvite(String groupId, String peerId) {
        Group g = app.db.getGroup(groupId);
        Contact ct = app.db.getContact(peerId);
        Member m = app.db.getMember(groupId, peerId);
        if (g == null || ct == null || m == null || m.status != Protocol.MEMBER_INVITED) return;
        app.db.setGroupMembersUpdated(groupId, Math.max(System.currentTimeMillis(), g.membersUpdated + 1));
        sendGroupInvite(groupId, peerId);
        toastInvite(g, ct);
    }

    private void toastInvite(Group g, Contact ct) {
        boolean sent = anyConnection(ct.id) != null && (!g.pluginSpace() || supportsPlugins(ct.id));
        Bus.toast(sent ? ctx.getString(R.string.group_invite_sent)
                : ctx.getString(R.string.group_invite_waiting, ct.name));
    }

    private void sendGroupInvitesFor(Connection c) {
        for (Group g : app.db.getGroups()) {
            Member m = app.db.getMember(g.id, c.peerId);
            if (m != null && m.status == Protocol.MEMBER_INVITED) {
                sendGroupInvite(g.id, c.peerId);
            }
        }
    }

    private void sendGroupInvite(String groupId, String peerId) {
        Group g = app.db.getGroup(groupId);
        if (g == null) return;
        Member me = app.db.getMember(groupId, IdentityStore.get(ctx).id);
        if (me == null || me.status != Protocol.MEMBER_JOINED) return;
        List<Member> members = app.db.getMembers(groupId);
        if (members.size() > Protocol.MAX_GROUP_MEMBERS) return;
        // Starší verze by ukázala pozvánku do skupiny; odešle se, až se ohlásí nová verze.
        if (g.pluginSpace() && !supportsPlugins(peerId)) {
            LogStore.log(TAG, "pozvánka " + NetInfo.shortId(groupId) + " pro " + NetInfo.shortId(peerId)
                    + " čeká | důvod: druhé zařízení se neohlásilo verzí " + PLUGINS_SINCE + "+");
            return;
        }
        try {
            List<Member> all = new ArrayList<>(members);
            // Verze se samovolným opakováním nemění, jinak by se odmítnutá pozvánka vracela při každém spojení.
            long updated = g.membersUpdated > 0 ? g.membersUpdated : System.currentTimeMillis();
            Group signed = new Group(g.id, g.name, g.key, g.creatorId, g.creatorName,
                    g.created, g.lastMessage, g.lastMessageTime, g.unread,
                    all.size(), updated, g.kind);
            String intro = g.notebook()
                    ? ctx.getString(R.string.notebook_invite_message, g.name)
                    : g.pluginSpace() ? ctx.getString(R.string.plugin_invite_message, g.name)
                    : ctx.getString(R.string.group_invite_message, g.name);
            byte[] payload = Codec.encodeInvite(signed, all, intro,
                    IdentityStore.get(ctx).priv);
            app.db.setGroupMembersUpdated(groupId, updated);
            int sent = 0;
            for (Connection c : allConnections(peerId)) {
                if (c.send(Protocol.GROUP_INVITE, payload)) sent++;
            }
            LogStore.log(TAG, "pozvánka " + NetInfo.shortId(groupId) + " pro " + NetInfo.shortId(peerId)
                    + (sent > 0 ? " odeslána" : " čeká | důvod: zařízení není připojené"));
        } catch (Throwable t) {
            Log.w(TAG, "group invite", t);
        }
    }

    private void handleGroupInvite(Connection c, byte[] payload) throws Exception {
        Contact ct = app.db.getContact(c.peerId);
        if (ct == null || !ct.accepted()) return;
        Codec.InviteData data = Codec.decodeInvite(payload);
        if (!Codec.verifyInvite(data, Crypto.decodePublic(c.peerPub))) {
            Log.w(TAG, "Neplatný podpis pozvánky do skupiny");
            return;
        }
        boolean inviterIsMember = false;
        for (Member m : data.members) {
            if (m.peerId.equals(c.peerId) && m.status == Protocol.MEMBER_JOINED) {
                inviterIsMember = true;
                break;
            }
        }
        if (!inviterIsMember) return;
        String selfId = IdentityStore.get(ctx).id;
        Member self = null;
        for (Member m : data.members) if (m.peerId.equals(selfId)) self = m;
        if (self == null) return;

        Group existing = app.db.getGroup(data.group.id);
        if (existing == null) {
            if (acceptOwnPluginInvite(c, data, payload)) return;
            // Do nové skupiny/sešitu jen po potvrzení: pozvánka jako zpráva v chatu.
            offerGroupInvite(c.peerId, ct.name, data, payload);
            return;
        }
        applyGroupInvite(data, c);
    }

    public static final int INVITE_PENDING = 0;
    public static final int INVITE_ACCEPTED = 1;
    public static final int INVITE_DECLINED = 2;

    private void offerGroupInvite(String inviterId, String inviterName, Codec.InviteData data,
                                  byte[] payload) {
        com.otutom.notes.data.Db.GroupInvite old = app.db.getGroupInvite(data.group.id);
        // Odvolené nebo vyřízené pozvánky se opakovaně posílají při každém spojení;
        // znovu se nabídne jen novější pozvánka (např. po odebrání a novém pozvání).
        boolean shown = old != null && old.state == INVITE_PENDING && app.db.getMessage(old.msgId) != null;
        if (old != null && (shown || data.updated <= old.updated)) {
            if (old.state == INVITE_PENDING && data.updated > old.updated) {
                app.db.putGroupInvite(data.group.id, inviterId, old.msgId, data.group.name,
                        data.group.kind, payload, data.updated);
            }
            return;
        }
        String msgId = Crypto.hex(java.util.Arrays.copyOf(Crypto.sha256(Crypto.utf8(
                "group-invite:" + data.group.id + ":" + data.updated)), 16));
        app.db.putGroupInvite(data.group.id, inviterId, msgId, data.group.name,
                data.group.kind, payload, data.updated);
        String text = ctx.getString(data.group.notebook() ? R.string.invite_msg_notebook
                : data.group.pluginSpace() ? R.string.invite_msg_plugin
                : R.string.invite_msg_group, data.group.name);
        Message m = new Message(msgId, false, inviterId, null, inviterId, inviterName, text,
                null, null, 0, null, null, System.currentTimeMillis(), null, null,
                Protocol.STATE_INCOMING, true);
        if (app.db.insertMessage(m)) {
            deliverNotification(m);
            Bus.post(Bus.MESSAGE, m.conversationKey());
        }
        LogStore.log(TAG, "pozvánka do " + (data.group.notebook() ? "sešitu" : data.group.pluginSpace() ? "prostoru doplňku" : "skupiny")
                + " " + NetInfo.shortId(data.group.id) + " od " + NetInfo.shortId(inviterId)
                + " → čeká na potvrzení v chatu");
        Bus.post(Bus.REFRESH, null);
    }

    /** Přijmout / Odmítnout pozvánku ze zprávy v chatu. */
    public boolean answerGroupInvite(String groupId, boolean accept) {
        com.otutom.notes.data.Db.GroupInvite inv = app.db.getGroupInvite(groupId);
        if (inv == null || inv.state != INVITE_PENDING) return false;
        if (!accept) {
            app.db.setGroupInviteState(groupId, INVITE_DECLINED);
            Bus.post(Bus.REFRESH, null);
            return true;
        }
        try {
            Contact ct = app.db.getContact(inv.peerId);
            if (ct == null || !ct.accepted()) {
                LogStore.log(TAG, "přijetí pozvánky " + NetInfo.shortId(groupId) + ": kontakt není přijatý");
                return false;
            }
            Codec.InviteData data = Codec.decodeInvite(inv.payload);
            if (!Codec.verifyInvite(data, Crypto.decodePublic(ct.pub))) {
                LogStore.log(TAG, "přijetí pozvánky " + NetInfo.shortId(groupId) + ": podpis nesedí");
                return false;
            }
            LogStore.log(TAG, "pozvánka " + NetInfo.shortId(groupId) + " přijata");
            app.db.setGroupInviteState(groupId, INVITE_ACCEPTED);
            Connection c = anyConnection(inv.peerId);
            applyGroupInvite(data, c);
            if (c == null) Bus.toast(ctx.getString(R.string.invite_accept_waiting, ct.name));
            return true;
        } catch (Throwable t) {
            LogStore.warn(TAG, "přijetí pozvánky", t);
            return false;
        }
    }

    private void applyGroupInvite(Codec.InviteData data, Connection c) {
        String selfId = IdentityStore.get(ctx).id;
        Member self = null;
        for (Member m : data.members) if (m.peerId.equals(selfId)) self = m;
        if (self == null) return;
        Group existing = app.db.getGroup(data.group.id);
        boolean isNew = existing == null;
        if (!isNew && existing.key != null && !Crypto.same(existing.key, data.group.key)) return;
        if (!isNew && data.updated <= existing.membersUpdated) {
            // Starší seznam členů; jen případně potvrdit členství.
            sendGroupAccept(data.group.id, c);
            return;
        }
        app.db.upsertGroup(data.group);
        // Po dřívějším odebrání ukazoval prostor na místní kopii; nové sdílení se nesmí skrýt za ni.
        if (isNew && data.group.pluginSpace()) app.db.clearPluginMerged(data.group.id);
        List<Member> members = new ArrayList<>(data.members);
        Member selfJoined = new Member(data.group.id, selfId, app.prefs.name(),
                IdentityStore.get(ctx).pub, Protocol.MEMBER_JOINED,
                self.joined > 0 ? self.joined : System.currentTimeMillis());
        boolean replaced = false;
        for (int i = 0; i < members.size(); i++) {
            if (members.get(i).peerId.equals(selfId)) {
                members.set(i, selfJoined);
                replaced = true;
            }
        }
        if (!replaced) members.add(selfJoined);
        app.db.replaceMembers(data.group.id, members, data.updated);
        sendGroupAccept(data.group.id, c);
        if (isNew && c != null && data.group.pluginSpace()) {
            syncPluginSpace(c, data.group.id);
            sendPluginVersions(c, data.group.id);
        }
        if (isNew && data.group.pluginSpace()) schedulePluginMerge();
        if (isNew) {
            String joined = ctx.getString(data.group.pluginSpace() ? R.string.plugin_joined
                    : R.string.group_joined, data.group.name);
            Notifier.message(ctx, "g:" + data.group.id, true, data.group.name, joined);
            Bus.toast(joined);
        }
        Bus.post(Bus.REFRESH, null);
    }

    private void sendGroupAccept(String groupId, Connection c) {
        if (c == null) return; // potvrdí se při příštím spojení (pozvánka přijde znovu)
        try {
            Group g = app.db.getGroup(groupId);
            if (g == null) return;
            IdentityStore.Identity id = IdentityStore.get(ctx);
            Member me = app.db.getMember(groupId, id.id);
            if (me == null) return;
            byte[] payload = Codec.encodeAccept(g, me, id.priv);
            c.send(Protocol.GROUP_ACCEPT, payload);
        } catch (Throwable t) {
            Log.w(TAG, "group accept", t);
        }
    }

    private void handleGroupAccept(Connection c, byte[] payload) throws Exception {
        Codec.AcceptData d = Codec.decodeAccept(payload);
        if (!Codec.verifyAccept(d)) return;
        Group g = app.db.getGroup(d.groupId);
        if (g == null) return;
        Member m = app.db.getMember(d.groupId, d.member.peerId);
        if (m == null) return;
        if (!Crypto.same(m.pub, d.member.pub)) return;
        app.db.upsertMember(new Member(d.groupId, d.member.peerId,
                d.member.name != null && !d.member.name.isEmpty() ? d.member.name : m.name,
                m.pub, Protocol.MEMBER_JOINED, d.member.joined));
        long now = Math.max(System.currentTimeMillis(), g.membersUpdated + 1);
        app.db.setGroupMembersUpdated(d.groupId, now);
        broadcastMembers(d.groupId);
        if (g.notebook()) pushNotesTo(d.groupId, c.peerId);
        else if (g.pluginSpace()) {
            syncPluginSpace(c, d.groupId);
            sendPluginVersions(c, d.groupId);
            schedulePluginMerge();
        }
        else backfillHistory(d.groupId, c.peerId);
        Bus.toast(ctx.getString(R.string.group_member_joined,
                m.name == null ? c.peerName : m.name));
        Bus.post(Bus.REFRESH, null);
    }


    /**
     * Jednorázový úklid po starších verzích, kde odebrání zařízení nechalo
     * zařízení ve skupinách: ve skupině/sešitu, kde není žádné z mých zařízení,
     * nemá zbylý člen se mnou žádné spojení – odebere se.
     */
    private void cleanupOrphanMembers() {
        if (app.prefs.flag("orphan_members_cleaned_1")) return;
        String selfId = IdentityStore.get(ctx).id;
        int n = 0;
        for (Group g : app.db.getGroups()) {
            Member me = app.db.getMember(g.id, selfId);
            if (me == null || me.status != Protocol.MEMBER_JOINED) continue;
            List<Member> others = new ArrayList<>();
            boolean anyContact = false;
            for (Member m : app.db.getActiveMembers(g.id)) {
                if (m.peerId.equals(selfId)) continue;
                Contact ct = app.db.getContact(m.peerId);
                if (ct != null && ct.accepted()) anyContact = true;
                others.add(m);
            }
            if (anyContact || others.isEmpty()) continue;
            for (Member m : others) {
                kickFromGroup(g.id, m.peerId, false);
                n++;
            }
        }
        app.prefs.setFlag("orphan_members_cleaned_1");
        LogStore.log(TAG, "úklid členů bez spojení: odebráno " + n);
        if (n > 0) Bus.post(Bus.REFRESH, null);
    }


    /** Rámce, které posílá jen přidané zařízení (zprávy, synchronizace). */
    private static boolean needsContact(int type) {
        return type == Protocol.TEXT || type == Protocol.RECEIPT || type == Protocol.SYNC_REQUEST
                || type == Protocol.NOTE_SYNC_REQUEST || type == Protocol.APP_INFO
                || type == Protocol.PLUGIN_SYNC_REQUEST || type == Protocol.PLUGIN_VERSIONS
                || type == Protocol.PLUGIN_WANT || type == Protocol.TAG_STATE
                || type == Protocol.TAG_DATA || type == Protocol.MY_DEVICE || type == Protocol.DEVICE_SETS
                || type == Protocol.SET_ROSTER
                || type == Protocol.FILE_REQUEST;
    }

    private final Map<String, Long> removedNotices = new ConcurrentHashMap<>();

    /**
     * Ozvalo se zařízení, které tu není přidané (odebrali jsme ho, nebo mu
     * nedošlo odebrání) – řekneme mu, že spojení je potřeba znovu spárovat.
     */
    private void noticeIfRemoved(Connection c) {
        String pid = c.peerId;
        if (pid == null || app.db.getContact(pid) != null || pairings.containsKey(pid)) return;
        long now = System.currentTimeMillis();
        Long last = removedNotices.get(pid);
        if (last != null && now - last < 60_000) return;
        removedNotices.put(pid, now);
        LogStore.log(TAG, "zařízení není přidané, posílám CONTACT_REMOVED peer=" + NetInfo.shortId(pid));
        c.send(Protocol.CONTACT_REMOVED_FRAME, dropType(new Wire.BufOut(0).u8(1).finish()));
    }

    private void handleContactRemoved(Connection c) {
        Contact ct = app.db.getContact(c.peerId);
        if (ct == null || ct.removed()) return;
        if (pairings.containsKey(c.peerId)) return; // právě se znovu páruje
        if (ct.status == Protocol.CONTACT_PENDING) {
            app.db.deleteContact(c.peerId);
        } else {
            app.db.setContactStatus(c.peerId, Protocol.CONTACT_REMOVED);
        }
        LogStore.log(TAG, "druhé zařízení mě odebralo peer=" + NetInfo.shortId(c.peerId)
                + " → potřeba znovu spárovat");
        for (Connection x : allConnections(c.peerId)) x.close(null);
        Bus.toast(ctx.getString(R.string.device_removed_toast, ct.name));
        Bus.post(Bus.CONNECTION, null);
        Bus.post(Bus.REFRESH, null);
    }

    /** Pošle aktuální podepsaný seznam členů jednomu zařízení (i odebranému). */
    private void sendMembersTo(String groupId, String peerId) {
        try {
            Group g = app.db.getGroup(groupId);
            if (g == null) return;
            byte[] payload = Codec.encodeMembers(g, app.db.getMembers(groupId),
                    IdentityStore.get(ctx).priv);
            sendEverywhere(peerId, Protocol.GROUP_MEMBERS, payload);
        } catch (Throwable t) {
            Log.w(TAG, "members to", t);
        }
    }

    private final Map<String, Long> leftNotices = new ConcurrentHashMap<>();

    /**
     * Odebraný člen se ozval (synchronizace) – nejspíš mu nedošlo vykopnutí.
     * Pošleme mu seznam členů, ze kterého pozná, že už ve skupině není.
     */
    private void noticeLeftMember(String groupId, String peerId) {
        String key = groupId + ":" + peerId;
        long now = System.currentTimeMillis();
        Long last = leftNotices.get(key);
        if (last != null && now - last < 60_000) return;
        leftNotices.put(key, now);
        Member me = app.db.getMember(groupId, IdentityStore.get(ctx).id);
        if (me == null || me.status != Protocol.MEMBER_JOINED) return;
        sendMembersTo(groupId, peerId);
    }

    private static int statusRank(int status) {
        return status == Protocol.MEMBER_LEFT ? 3 : status == Protocol.MEMBER_JOINED ? 2 : 1;
    }

    /**
     * Sloučení dvou seznamů členů (po rozpojení mohly obě strany přidávat
     * i odebírat). U každého člena vyhrává novější změna; při shodě času
     * odebrání před členstvím a členství před pozvánkou.
     */
    static List<Member> mergeMembers(List<Member> a, List<Member> b) {
        Map<String, Member> out = new java.util.LinkedHashMap<>();
        for (Member m : a) out.put(m.peerId, m);
        for (Member m : b) {
            Member o = out.get(m.peerId);
            if (o == null || m.joined > o.joined
                    || (m.joined == o.joined && statusRank(m.status) > statusRank(o.status))) {
                Member keep = m;
                if (o != null && (m.pub == null || m.pub.length == 0) && o.pub != null) {
                    keep = new Member(m.groupId, m.peerId, m.name, o.pub, m.status, m.joined);
                }
                out.put(m.peerId, keep);
            }
        }
        return new ArrayList<>(out.values());
    }

    private static String membersKey(List<Member> list) {
        List<String> parts = new ArrayList<>();
        for (Member m : list) parts.add(m.peerId + "/" + m.status + "/" + m.joined);
        java.util.Collections.sort(parts);
        return String.join(",", parts);
    }

    private void handleGroupMembers(Connection c, byte[] payload) throws Exception {
        Codec.MembersData d = Codec.decodeMembers(payload);
        if (!Codec.verifyMembers(d, Crypto.decodePublic(c.peerPub))) return;
        Group g = app.db.getGroup(d.groupId);
        if (g == null) return;
        Member sender = null;
        for (Member m : d.members) if (m.peerId.equals(c.peerId)) sender = m;
        if (sender == null || sender.status != Protocol.MEMBER_JOINED) return;
        String selfId = IdentityStore.get(ctx).id;
        List<Member> mine = app.db.getMembers(d.groupId);
        boolean newer = d.updated > g.membersUpdated;
        // Sloučit oba seznamy – změny z doby rozpojení se nezahodí.
        List<Member> merged = mergeMembers(mine, d.members);
        Member self = null;
        Member senderNow = null;
        for (Member m : merged) {
            if (m.peerId.equals(selfId)) self = m;
            if (m.peerId.equals(c.peerId)) senderNow = m;
        }
        if (newer && (self == null || self.status == Protocol.MEMBER_LEFT)) {
            // Novější seznam, ve kterém nejsme, znamená, že nás někdo odebral.
            dropGroup(g, c.peerId);
            Bus.toast(ctx.getString(R.string.group_kicked_self, g.name));
            Bus.post(Bus.REFRESH, null);
            return;
        }
        if (newer && d.kind == g.kind && d.name != null && !d.name.trim().isEmpty()
                && !d.name.equals(g.name)) {
            app.db.setGroupName(d.groupId, d.name);
        }
        String mergedKey = membersKey(merged);
        boolean differsFromMine = !mergedKey.equals(membersKey(mine));
        boolean differsFromTheirs = !mergedKey.equals(membersKey(d.members));
        if (!differsFromMine && !differsFromTheirs) {
            if (newer) app.db.replaceMembers(d.groupId, merged, d.updated);
            return;
        }
        long updated = newer ? d.updated : g.membersUpdated;
        if (differsFromTheirs) updated = Math.max(updated, Math.max(d.updated, g.membersUpdated)) + 1;
        app.db.replaceMembers(d.groupId, merged, updated);
        if (differsFromTheirs) {
            LogStore.log(TAG, "seznam členů sloučen group=" + NetInfo.shortId(d.groupId)
                    + " od " + NetInfo.shortId(c.peerId));
            broadcastMembers(d.groupId);
            if (senderNow != null && senderNow.status == Protocol.MEMBER_LEFT) {
                sendMembersTo(d.groupId, c.peerId);
            }
        }
        Bus.post(Bus.REFRESH, null);
    }

    private void broadcastMembers(String groupId) {
        try {
            Group g = app.db.getGroup(groupId);
            if (g == null) return;
            List<Member> members = app.db.getMembers(groupId);
            byte[] payload = Codec.encodeMembers(g, members, IdentityStore.get(ctx).priv);
            for (Member m : members) {
                if (m.status != Protocol.MEMBER_JOINED) continue;
                if (m.peerId.equals(IdentityStore.get(ctx).id)) continue;
                sendEverywhere(m.peerId, Protocol.GROUP_MEMBERS, payload);
            }
        } catch (Throwable t) {
            Log.w(TAG, "broadcast members", t);
        }
    }

    public Message sendGroupPost(String groupId, String text, String replyTo, PreparedAttachment att) {
        Group g = app.db.getGroup(groupId);
        if (g == null) throw new IllegalStateException(Lang.t("Skupina neexistuje"));
        IdentityStore.Identity id = IdentityStore.get(ctx);
        Member me = app.db.getMember(groupId, id.id);
        if (me == null || me.status != Protocol.MEMBER_JOINED) {
            throw new IllegalStateException(Lang.t("Nejste členem skupiny"));
        }
        if (text != null && text.length() > Protocol.MAX_TEXT) {
            throw new IllegalArgumentException(ctx.getString(R.string.message_too_long));
        }
        String mid = randomId();
        String attId = null, attName = null, attMime = null, attPath = null;
        long attSize = 0;
        if (att != null) {
            attId = randomId();
            try {
                AttachmentStore.moveIntoPlace(ctx, attId, att.file);
            } catch (Exception e) {
                throw new IllegalStateException(Lang.t("Přílohu nelze uložit"), e);
            }
            attName = att.name;
            attMime = att.mime;
            attSize = att.size;
            attPath = "local";
        }
        long now = System.currentTimeMillis();
        Message unsigned = new Message(mid, true, null, groupId, id.id, app.prefs.name(),
                text == null ? "" : text, attId, attName, attSize, attMime, attPath,
                now, replyTo, null, Protocol.STATE_QUEUED, false);
        try {
            byte[] sig = Codec.signPost(unsigned, id.priv);
            Message signed = new Message(mid, true, null, groupId, id.id, app.prefs.name(),
                    text == null ? "" : text, attId, attName, attSize, attMime, attPath,
                    now, replyTo, sig, Protocol.STATE_QUEUED, false);
            byte[] payload = Codec.encodePostPayload(signed);
            app.db.insertMessage(signed);
            boolean any = false;
            for (Member m : app.db.getMembers(groupId)) {
                if (m.status != Protocol.MEMBER_JOINED || m.peerId.equals(id.id)) continue;
                if (sendEverywhere(m.peerId, Protocol.GROUP_POST, payload)) any = true;
            }
            if (any) app.db.updateMessageState(mid, Protocol.STATE_SENT);
            scheduleReceiptRetry(mid);
            Bus.post(Bus.REFRESH, null);
            return app.db.getMessage(mid);
        } catch (Exception e) {
            throw new IllegalStateException(Lang.t("Příspěvek nelze podepsat"), e);
        }
    }

    /** Výsledek importu: nové, už uložené a dřív smazané zprávy. */
    public static final class ImportResult {
        public int added, same, deleted;
    }

    /**
     * Uloží už ověřené zprávy ze souboru do skupiny pod vlastním jménem a s původním časem.
     * Ostatní členové je dostanou jako historii, tedy bez upozornění.
     */
    public ImportResult importMessages(String groupId, List<com.otutom.notes.core.MessageImport.Item> items) throws Exception {
        IdentityStore.Identity id = IdentityStore.get(ctx);
        Group g = app.db.getGroup(groupId);
        Member me = app.db.getMember(groupId, id.id);
        if (g == null || g.kind != 0 || me == null || me.status != Protocol.MEMBER_JOINED) {
            throw new IllegalStateException(Lang.t("Nejste členem skupiny"));
        }
        ImportResult r = new ImportResult();
        try {
            for (com.otutom.notes.core.MessageImport.Item x : items) {
                String mid = com.otutom.notes.core.MessageImport.id(groupId, x.key, false);
                if (app.db.isMessageDeleted(mid)) {
                    r.deleted++;
                    continue;
                }
                if (app.db.getMessage(mid) != null) {
                    r.same++;
                } else {
                    String attId = null, attName = null;
                    if (x.file != null) {
                        attId = com.otutom.notes.core.MessageImport.id(groupId, x.key, true);
                        attName = AttachmentStore.sanitizeName(x.fileName);
                        java.io.File tmp = java.io.File.createTempFile("import", null, ctx.getCacheDir());
                        try (java.io.FileOutputStream o = new java.io.FileOutputStream(tmp)) {
                            o.write(x.file);
                        }
                        AttachmentStore.moveIntoPlace(ctx, attId, tmp);
                    }
                    long size = x.file == null ? 0 : x.file.length;
                    String path = attId == null ? null : "local";
                    byte[] sig = Codec.signPost(new Message(mid, true, null, groupId, id.id, app.prefs.name(), x.text,
                            attId, attName, size, x.fileMime, path, x.time, null, null, Protocol.STATE_DELIVERED, false), id.priv);
                    app.db.insertMessage(new Message(mid, true, null, groupId, id.id, app.prefs.name(), x.text,
                            attId, attName, size, x.fileMime, path, x.time, null, sig, Protocol.STATE_DELIVERED, false), true);
                    r.added++;
                }
                // Štítky dostanou jen moje zařízení, ne členové skupiny: doplní se i ke zprávě, která už dorazila od jiného.
                app.db.addTagsToMessages(java.util.Collections.singletonList(mid), x.tags);
            }
        } finally {
            if (r.added > 0) {
                for (Member m : app.db.getMembers(groupId)) {
                    if (m.status != Protocol.MEMBER_JOINED || m.peerId.equals(id.id)) continue;
                    app.prefs.setHistoryDebt(groupId + ":" + m.peerId, true);
                    backfillHistory(groupId, m.peerId);
                }
            }
            LogStore.log(TAG, "import zpráv " + groupId + ": +" + r.added + " =" + r.same + " smazané " + r.deleted);
            Bus.post(Bus.REFRESH, null);
        }
        return r;
    }

    /** Po připojení dodá historii, která po importu zpráv ještě neodešla celá. */
    private void sendOwedHistory(Connection c) {
        for (String key : app.prefs.historyDebts()) {
            if (!key.endsWith(":" + c.peerId)) continue;
            String groupId = key.substring(0, key.length() - c.peerId.length() - 1);
            Member m = app.db.getMember(groupId, c.peerId);
            if (m != null && m.status == Protocol.MEMBER_JOINED) backfillHistory(groupId, c.peerId);
            else app.prefs.setHistoryDebt(key, false);
        }
    }

    private void handleGroupPost(Connection c, byte[] payload) throws Exception {
        Message m = Codec.decodePost(payload);
        Group g = app.db.getGroup(m.groupId);
        if (g == null) return;
        Member member = app.db.getMember(m.groupId, m.authorId);
        if (member == null || member.status != Protocol.MEMBER_JOINED) return;
        if (!Crypto.same(member.pub, c.peerPub)) {
            // Příspěvek může přijít přes jiného člena, ale autor musí být člen.
            Member author = app.db.getMember(m.groupId, m.authorId);
            if (author == null) return;
            member = author;
        }
        if (!Codec.verifyPost(m, Crypto.decodePublic(member.pub))) return;
        if (app.db.isMessageDeleted(m.id)) return;
        boolean historical = c.peerId != null
                && historyIncoming.contains(c.peerId + ":" + m.groupId);
        Message stored = new Message(m.id, true, null, m.groupId, m.authorId,
                member.name == null || member.name.isEmpty() ? m.authorName : member.name,
                m.text, m.attachmentId, m.attachmentName, m.attachmentSize, m.attachmentMime,
                null, m.timestamp, m.replyTo, m.signature, Protocol.STATE_INCOMING, true);
        boolean added = app.db.insertMessage(stored, historical);
        if (!historical) {
            // Potvrzení autorovi, aby viděl dvě fajvky až po doručení všem.
            c.send(Protocol.RECEIPT, receiptPayload(m.id, c.transport));
        }
        if (!added) return;
        if (historical) {
            // Historie se doplňuje potichu: žádná notifikace, žádné nepřečtené.
            // UI stačí obnovit nejvýš jednou za sekundu, konec dávky pošle REFRESH.
            long now = System.currentTimeMillis();
            Long last = historyUiRefresh.get(m.groupId);
            if (last == null || now - last >= 1000) {
                historyUiRefresh.put(m.groupId, now);
                Bus.post(Bus.REFRESH, null);
            }
            return;
        }
        deliverNotification(stored);
        if (stored.hasAttachment()) requestAttachment(stored);
        Bus.post(Bus.MESSAGE, stored.conversationKey());
        Bus.post(Bus.REFRESH, null);
    }

    private void handleHistoryBegin(Connection c, byte[] payload) throws Exception {
        Codec.HistoryData d = Codec.decodeHistoryMarker(payload);
        Member m = app.db.getMember(d.groupId, c.peerId);
        if (m == null || m.status != Protocol.MEMBER_JOINED) return;
        historyIncoming.add(c.peerId + ":" + d.groupId);
        LogStore.log(TAG, "history begin group=" + d.groupId + " from="
                + NetInfo.shortId(c.peerId) + " count=" + d.count);
    }

    private void handleHistoryEnd(Connection c, byte[] payload) throws Exception {
        Codec.HistoryData d = Codec.decodeHistoryMarker(payload);
        historyIncoming.remove(c.peerId + ":" + d.groupId);
        historyUiRefresh.remove(d.groupId);
        LogStore.log(TAG, "history end group=" + d.groupId + " from="
                + NetInfo.shortId(c.peerId));
        Bus.post(Bus.REFRESH, null);
    }

    public void leaveGroup(String groupId) {
        Group g = app.db.getGroup(groupId);
        if (g == null) return;
        IdentityStore.Identity id = IdentityStore.get(ctx);
        try {
            byte[] payload = Codec.encodeLeave(groupId, id.id, System.currentTimeMillis(), id.priv);
            for (Member m : app.db.getMembers(groupId)) {
                if (m.status != Protocol.MEMBER_JOINED || m.peerId.equals(id.id)) continue;
                sendEverywhere(m.peerId, Protocol.GROUP_LEAVE, payload);
            }
        } catch (Throwable ignored) {
        }
        exceptFromSets(groupId, id.id);
        app.db.deleteGroup(groupId);
        if (!g.pluginSpace()) Bus.toast(ctx.getString(R.string.group_left));
        Bus.post(Bus.REFRESH, null);
    }

    private void handleGroupLeave(Connection c, byte[] payload) throws Exception {
        Codec.LeaveData d = Codec.decodeLeave(payload);
        Member m = app.db.getMember(d.groupId, d.peerId);
        if (m == null) return;
        if (!Crypto.same(m.pub, c.peerPub)) return;
        if (!Codec.verifyLeave(d, Crypto.decodePublic(m.pub))) return;
        app.db.removeMember(d.groupId, d.peerId, d.timestamp);
        exceptFromSets(d.groupId, d.peerId);
        Bus.toast(ctx.getString(R.string.group_member_left, m.name));
        Bus.post(Bus.REFRESH, null);
    }

    /**
     * Odebere člena ze skupiny. Všechna zařízení jsou jednoho uživatele,
     * takže to smí kterýkoli člen; změna se pošle ostatním a ověří podpisem.
     */
    public void kickFromGroup(String groupId, String peerId) {
        kickFromGroup(groupId, peerId, true);
    }

    private void kickFromGroup(String groupId, String peerId, boolean toast) {
        IdentityStore.Identity id = IdentityStore.get(ctx);
        Group g = app.db.getGroup(groupId);
        Member me = app.db.getMember(groupId, id.id);
        Member target = app.db.getMember(groupId, peerId);
        if (g == null || me == null || me.status != Protocol.MEMBER_JOINED) return;
        if (target == null || peerId.equals(id.id)) return;
        long now = Math.max(System.currentTimeMillis(), g.membersUpdated + 1);
        try {
            byte[] payload = Codec.encodeKick(groupId, peerId, id.id, now, id.priv);
            for (Member m : app.db.getMembers(groupId)) {
                if (m.status != Protocol.MEMBER_JOINED || m.peerId.equals(id.id)) continue;
                sendEverywhere(m.peerId, Protocol.GROUP_KICK, payload);
            }
        } catch (Throwable t) {
            Log.w(TAG, "kick", t);
            return;
        }
        app.db.removeMember(groupId, peerId, now);
        app.db.setGroupMembersUpdated(groupId, now);
        exceptFromSets(groupId, peerId);
        broadcastMembers(groupId);
        // Vykopnutý se to dozví i z nového seznamu členů (kdyby rámec KICK nedošel).
        sendMembersTo(groupId, peerId);
        if (toast) Bus.toast(ctx.getString(R.string.group_member_kicked,
                target.name == null || target.name.isEmpty() ? NetInfo.shortId(peerId) : target.name));
        // Odebírá se i ze sloučených prostorů, jinak by se přes ně zařízení vrátilo.
        if (g.pluginSpace()) for (String s : app.db.pluginSpacesIn(groupId)) kickFromGroup(s, peerId, false);
        Bus.post(Bus.REFRESH, null);
    }

    private void handleGroupKick(Connection c, byte[] payload) throws Exception {
        Codec.KickData d = Codec.decodeKick(payload);
        Group g = app.db.getGroup(d.groupId);
        if (g == null) return;
        Member sender = app.db.getMember(d.groupId, c.peerId);
        if (sender == null || sender.status != Protocol.MEMBER_JOINED || sender.pub == null) return;
        if (!Crypto.same(sender.pub, c.peerPub)) return;
        if (!d.actorId.equals(c.peerId)) return;
        if (!Codec.verifyKick(d, Crypto.decodePublic(sender.pub))) return;
        Member target = app.db.getMember(d.groupId, d.targetId);
        String selfId = IdentityStore.get(ctx).id;
        if (d.targetId.equals(selfId)) {
            dropGroup(g, c.peerId);
            Bus.toast(ctx.getString(R.string.group_kicked_self, g.name));
            Bus.post(Bus.REFRESH, null);
            return;
        }
        if (target == null) return;
        app.db.removeMember(d.groupId, d.targetId, d.timestamp);
        exceptFromSets(d.groupId, d.targetId);
        Bus.toast(ctx.getString(R.string.group_member_kicked,
                target.name == null || target.name.isEmpty()
                        ? NetInfo.shortId(d.targetId) : target.name));
        Bus.post(Bus.REFRESH, null);
    }

    /** Smaže zprávu lokálně i na ostatních zařízeních. */
    public void deleteMessageEverywhere(Message m) {
        if (m == null) return;
        sendDelete(m, IdentityStore.get(ctx));
        deleteMessageLocal(m, false);
        Bus.post(Bus.REFRESH, null);
    }

    /**
     * Smaže více zpráv najednou (na pozadí, jedno obnovení UI na konci).
     * @param everywhere true = i u ostatních zařízení konverzace, false = jen tady
     */
    public void deleteMessages(List<Message> list, boolean everywhere) {
        if (list == null || list.isEmpty()) return;
        final List<Message> copy = new ArrayList<>(list);
        control.execute(() -> {
            IdentityStore.Identity id = IdentityStore.get(ctx);
            for (Message m : copy) {
                try {
                    if (everywhere) sendDelete(m, id);
                    deleteMessageLocal(m, !everywhere);
                } catch (Throwable t) {
                    Log.w(TAG, "hromadné mazání", t);
                }
            }
            Bus.post(Bus.REFRESH, null);
        });
    }

    /** Vyčistí celou konverzaci jen na tomto zařízení (ostatním zůstane). */
    public void clearConversation(boolean group, String convId) {
        control.execute(() -> {
            try {
                for (String a : app.db.clearConversation(group, convId)) {
                    try { AttachmentStore.fileFor(ctx, a).delete(); } catch (Throwable ignored) {}
                }
            } catch (Throwable t) {
                LogStore.warn(TAG, "vyčištění chatu selhalo", t);
            }
            Bus.post(Bus.REFRESH, null);
        });
    }

    /** Vyčistí přímý chat tady i na druhém zařízení: každá zpráva odejde jako smazání (dojde i později přes frontu). */
    public void clearConversationEverywhere(String peerId) {
        control.execute(() -> {
            try {
                IdentityStore.Identity id = IdentityStore.get(ctx);
                List<Message> all = app.db.getMessages(false, peerId, Integer.MAX_VALUE);
                for (Message m : all) sendDelete(m, id);
                for (String a : app.db.clearConversation(false, peerId)) {
                    try { AttachmentStore.fileFor(ctx, a).delete(); } catch (Throwable ignored) {}
                }
                LogStore.log(TAG, "chat s " + NetInfo.shortId(peerId) + " vyčištěn na obou zařízeních (" + all.size() + " zpráv)");
            } catch (Throwable t) {
                LogStore.warn(TAG, "vyčištění chatu na obou zařízeních selhalo", t);
            }
            Bus.post(Bus.REFRESH, null);
        });
    }

    private void sendDelete(Message m, IdentityStore.Identity id) {
        long now = System.currentTimeMillis();
        try {
            if (m.group) {
                if (m.groupId == null) return;
                byte[] payload = Codec.encodeDelete(true, m.groupId, m.id, id.id, now, id.priv);
                for (Member x : app.db.getMembers(m.groupId)) {
                    if (x.status != Protocol.MEMBER_JOINED || x.peerId.equals(id.id)) continue;
                    sendEverywhere(x.peerId, Protocol.MESSAGE_DELETE, payload);
                }
            } else {
                String peer = m.peerId != null ? m.peerId : m.authorId;
                if (peer == null) return;
                byte[] payload = Codec.encodeDelete(false, peer, m.id, id.id, now, id.priv);
                sendEverywhere(peer, Protocol.MESSAGE_DELETE, payload);
            }
        } catch (Throwable t) {
            Log.w(TAG, "delete sync", t);
        }
    }

    private void handleMessageDelete(Connection c, byte[] payload) throws Exception {
        Codec.DeleteData d = Codec.decodeDelete(payload);
        if (c.peerId == null || !d.actorId.equals(c.peerId)) return;
        byte[] pub;
        if (d.group) {
            Member member = app.db.getMember(d.convId, c.peerId);
            if (member == null || member.status != Protocol.MEMBER_JOINED || member.pub == null) return;
            pub = member.pub;
        } else {
            Contact ct = app.db.getContact(c.peerId);
            if (ct == null) return;
            pub = ct.pub;
        }
        if (!Codec.verifyDelete(d, Crypto.decodePublic(pub))) return;
        Message m = app.db.getMessage(d.messageId);
        if (m == null) {
            // Zpráva ještě nedošla (jiná cesta) – zapamatovat, ať se nevrátí.
            // U přímého chatu je konverzace z pohledu příjemce odesílatel.
            app.db.markMessageDeleted(d.messageId, d.group, d.group ? d.convId : c.peerId);
            return;
        }
        if (m.group != d.group) return;
        if (d.group) {
            if (m.groupId == null || !m.groupId.equals(d.convId)) return;
        } else if (m.peerId == null || !m.peerId.equals(c.peerId)) {
            // convId je z pohledu odesílatele (= my); zpráva musí patřit do
            // konverzace s ověřeným odesílatelem smazání.
            return;
        }
        deleteMessageLocal(m);
        Bus.post(Bus.REFRESH, null);
    }

    private void deleteMessageLocal(Message m) {
        deleteMessageLocal(m, false);
    }

    private void deleteMessageLocal(Message m, boolean onlyHere) {
        if (m == null) return;
        if (m.hasAttachment() && m.attachmentId != null) {
            try { AttachmentStore.fileFor(ctx, m.attachmentId).delete(); } catch (Throwable ignored) {}
        }
        app.db.deleteMessage(m.id, onlyHere);
    }

    /** Dorovná smazané zprávy při novém připojení (např. po offline smazání). */
    private void resendDeletes(String peerId) {
        if (peerId == null) return;
        IdentityStore.Identity id = IdentityStore.get(ctx);
        try {
            for (Db.DeletedRef d : app.db.getDeletedRefs(300)) {
                if (d.group) {
                    Member member = d.convId == null ? null : app.db.getMember(d.convId, peerId);
                    if (member == null || member.status != Protocol.MEMBER_JOINED) continue;
                } else if (!peerId.equals(d.convId)) {
                    continue;
                }
                byte[] payload = Codec.encodeDelete(d.group, d.convId, d.id,
                        id.id, System.currentTimeMillis(), id.priv);
                sendEverywhere(peerId, Protocol.MESSAGE_DELETE, payload);
            }
        } catch (Throwable t) {
            Log.w(TAG, "resend deletes", t);
        }
    }

    /** Zpětné nahrání celé historie novému členovi. */
    private void backfillHistory(String groupId, String peerId) {
        String key = groupId + ":" + peerId;
        if (!backfills.add(key)) return;
        pool.execute(() -> {
            try {
                Connection c = connections.get(peerId);
                if (c == null) return;
                List<Message> all = app.db.getAllGroupPosts(groupId, 5000);
                List<Message> posts = new ArrayList<>();
                for (Message m : all) if (m.signature != null) posts.add(m);
                if (posts.isEmpty()) return;
                c.send(Protocol.GROUP_HISTORY_BEGIN,
                        Codec.encodeHistoryMarker(groupId, posts.size()));
                int sent = 0;
                for (Message m : posts) {
                    if (c.isClosed()) break;
                    try {
                        if (c.send(Protocol.GROUP_POST, Codec.encodePostPayload(m))) sent++;
                    } catch (Throwable ignored) {
                    }
                    if ((sent % 40) == 0) {
                        try { Thread.sleep(40); } catch (InterruptedException e) { return; }
                    }
                }
                if (!c.isClosed()) {
                    c.send(Protocol.GROUP_HISTORY_END,
                            Codec.encodeHistoryMarker(groupId, sent));
                    if (sent == posts.size()) app.prefs.setHistoryDebt(key, false);
                }
                Log.i(TAG, "Backfill " + groupId + " -> " + peerId + ": " + sent + " příspěvků");
                LogStore.log(TAG, "backfill " + groupId + " -> " + NetInfo.shortId(peerId)
                        + ": " + sent + " posts");
                Bus.post(Bus.REFRESH, null);
            } finally {
                backfills.remove(key);
            }
        });
    }

    // ------------------------------------------------------------------ synchronizace

    /**
     * Pošle druhému zařízení náš seznam členů společných skupin. Dorovná
     * i odebrání člena, ke kterému došlo, když bylo zařízení offline.
     */
    private void sendMembersFor(Connection c) {
        try {
            String selfId = IdentityStore.get(ctx).id;
            for (Group g : app.db.getGroups()) {
                Member me = app.db.getMember(g.id, selfId);
                Member peer = app.db.getMember(g.id, c.peerId);
                if (me == null || peer == null) continue;
                if (me.status != Protocol.MEMBER_JOINED
                        || peer.status != Protocol.MEMBER_JOINED) continue;
                c.send(Protocol.GROUP_MEMBERS,
                        Codec.encodeMembers(g, app.db.getMembers(g.id), IdentityStore.get(ctx).priv));
            }
        } catch (Throwable t) {
            Log.w(TAG, "seznam členů", t);
        }
    }

    private void syncGroups(Connection c) {
        try {
            String selfId = IdentityStore.get(ctx).id;
            List<String> gids = new ArrayList<>();
            List<List<String>> known = new ArrayList<>();
            for (Group g : app.db.getGroups(0)) {
                Member me = app.db.getMember(g.id, selfId);
                Member peer = app.db.getMember(g.id, c.peerId);
                if (me == null || peer == null || me.status != Protocol.MEMBER_JOINED
                        || peer.status != Protocol.MEMBER_JOINED) continue;
                gids.add(g.id);
                known.add(app.db.getGroupMessageIds(g.id, Protocol.MAX_SYNC_IDS));
            }
            if (!gids.isEmpty()) {
                byte[] payload = Codec.encodeSyncRequest(gids, known);
                c.send(Protocol.SYNC_REQUEST, payload);
            }
        } catch (Throwable t) {
            Log.w(TAG, "sync request", t);
        }
    }

    private void handleSyncRequest(Connection c, byte[] payload) throws Exception {
        List<Codec.SyncData> list = Codec.decodeSyncRequest(payload);
        for (Codec.SyncData d : list) {
            Member peer = app.db.getMember(d.groupId, c.peerId);
            if (peer != null && peer.status == Protocol.MEMBER_LEFT) {
                noticeLeftMember(d.groupId, c.peerId);
                continue;
            }
            if (peer == null || peer.status != Protocol.MEMBER_JOINED) continue;
            String key = c.peerId + ":" + d.groupId;
            Long last = syncTimes.get(key);
            long now = System.currentTimeMillis();
            if (last != null && now - last < 15_000) continue;
            syncTimes.put(key, now);
            // Historie po importu jde celá a potichu, ne jako nové příspěvky.
            if (app.prefs.historyDebts().contains(d.groupId + ":" + c.peerId)) {
                backfillHistory(d.groupId, c.peerId);
                continue;
            }
            List<Message> posts;
            if (d.knownIds.isEmpty()) {
                posts = app.db.getAllGroupPosts(d.groupId, 2000);
            } else {
                posts = app.db.getGroupPostsMissingNewest(d.groupId, d.knownIds, 100,
                        d.knownIds.size() >= Protocol.MAX_SYNC_IDS);
            }
            // Prázdný seznam známých zpráv = nový člen; historie se doplní potichu.
            boolean fresh = d.knownIds.isEmpty() && !posts.isEmpty();
            if (fresh) {
                c.send(Protocol.GROUP_HISTORY_BEGIN,
                        Codec.encodeHistoryMarker(d.groupId, posts.size()));
            }
            int sent = 0;
            for (Message m : posts) {
                if (m.signature == null) continue;
                if (!c.send(Protocol.GROUP_POST, Codec.encodePostPayload(m))) break;
                sent++;
            }
            if (fresh && !c.isClosed()) {
                c.send(Protocol.GROUP_HISTORY_END,
                        Codec.encodeHistoryMarker(d.groupId, sent));
            }
        }
    }

    // ------------------------------------------------------------------ poznámky

    /** Uloží poznámku, podepíše ji a rozešle členům sešitu. */
    public Note saveNote(String noteId, String notebookId, String title, String content) {
        Group g = app.db.getGroup(notebookId);
        IdentityStore.Identity id = IdentityStore.get(ctx);
        if (g == null || !g.notebook()) throw new IllegalStateException(Lang.t("Sešit neexistuje"));
        Member me = app.db.getMember(notebookId, id.id);
        if (me == null || me.status != Protocol.MEMBER_JOINED) {
            throw new IllegalStateException(Lang.t("Nejste členem sešitu"));
        }
        Note old = noteId == null ? null : app.db.getNote(noteId);
        String nid = old != null ? old.id : randomId();
        long now = System.currentTimeMillis();
        long created = old != null && old.created > 0 ? old.created : now;
        long updated = Math.max(now, old != null ? old.updated + 1 : 0);
        String t = title == null ? "" : title.trim();
        if (t.length() > Protocol.MAX_NOTE_TITLE) t = t.substring(0, Protocol.MAX_NOTE_TITLE);
        String c = content == null ? "" : content;
        if (c.length() > Protocol.MAX_NOTE_CONTENT) {
            c = c.substring(0, Protocol.MAX_NOTE_CONTENT);
        }
        Note n = new Note(nid, notebookId, t, c, id.id, app.prefs.name(),
                created, updated, false);
        try {
            byte[] payload = Codec.encodeNote(n, id.priv);
            app.db.putNote(n, false);
            app.db.putNotePayload(n.id, payload);
            broadcastNote(n, payload);
            Bus.post(Bus.REFRESH, null);
            return app.db.getNote(nid);
        } catch (Throwable e) {
            throw new IllegalStateException(Lang.t("Poznámku nelze uložit"), e);
        }
    }

    /** Smaže poznámku na všech zařízeních (zůstává tichý tombstone). */
    public void deleteNote(Note note) {
        if (note == null) return;
        IdentityStore.Identity id = IdentityStore.get(ctx);
        long now = Math.max(System.currentTimeMillis(), note.updated + 1);
        Note tomb = new Note(note.id, note.notebookId, note.title, "", id.id,
                app.prefs.name(), note.created, now, true);
        try {
            byte[] payload = Codec.encodeNote(tomb, id.priv);
            app.db.putNote(tomb, false);
            app.db.putNotePayload(tomb.id, payload);
            broadcastNote(tomb, payload);
            Bus.post(Bus.REFRESH, null);
        } catch (Throwable t) {
            Log.w(TAG, "smazání poznámky", t);
        }
    }

    private void broadcastNote(Note n, byte[] payload) {
        String selfId = IdentityStore.get(ctx).id;
        boolean any = false;
        for (Member m : app.db.getMembers(n.notebookId)) {
            if (m.status != Protocol.MEMBER_JOINED || m.peerId.equals(selfId)) continue;
            if (sendEverywhere(m.peerId, Protocol.NOTE_DATA, payload)) any = true;
        }
        // Doručeno živě – tuto verzi už ostatní znají (nejde o souběžnou úpravu).
        if (any) app.db.setNoteBase(n.id, n.updated);
    }

    /** Po připojení si vyměníme jen novější verze poznámek ve společných sešitech. */
    private void syncNotes(Connection c) {
        try {
            String selfId = IdentityStore.get(ctx).id;
            List<Codec.NoteSync> list = new ArrayList<>();
            for (Group g : app.db.getGroups(1)) {
                Member me = app.db.getMember(g.id, selfId);
                Member peer = app.db.getMember(g.id, c.peerId);
                if (me == null || peer == null || me.status != Protocol.MEMBER_JOINED
                        || peer.status != Protocol.MEMBER_JOINED) continue;
                List<Note> notes = app.db.getAllNotes(g.id, Protocol.MAX_NOTE_SYNC_IDS);
                List<String> ids = new ArrayList<>();
                List<Long> updated = new ArrayList<>();
                for (Note n : notes) {
                    ids.add(n.id);
                    updated.add(n.updated);
                }
                list.add(new Codec.NoteSync(g.id, ids, updated));
            }
            if (!list.isEmpty()) {
                c.send(Protocol.NOTE_SYNC_REQUEST, Codec.encodeNoteSyncRequest(list));
            }
        } catch (Throwable t) {
            Log.w(TAG, "sync poznámek", t);
        }
    }

    private void handleNoteSyncRequest(Connection c, byte[] payload) throws Exception {
        List<Codec.NoteSync> list = Codec.decodeNoteSyncRequest(payload);
        String selfId = IdentityStore.get(ctx).id;
        for (Codec.NoteSync s : list) {
            Member peer = app.db.getMember(s.notebookId, c.peerId);
            Member me = app.db.getMember(s.notebookId, selfId);
            if (peer != null && peer.status == Protocol.MEMBER_LEFT) {
                noticeLeftMember(s.notebookId, c.peerId);
                continue;
            }
            if (peer == null || me == null || peer.status != Protocol.MEMBER_JOINED
                    || me.status != Protocol.MEMBER_JOINED) continue;
            Map<String, Long> known = new HashMap<>();
            for (int i = 0; i < s.ids.size(); i++) known.put(s.ids.get(i), s.updated.get(i));
            for (Note n : app.db.getAllNotes(s.notebookId, Protocol.MAX_NOTE_SYNC_IDS)) {
                Long have = known.get(n.id);
                if (have != null && n.updated <= have) continue;
                byte[] signed = notePayload(n);
                if (signed != null) c.send(Protocol.NOTE_DATA, signed);
            }
        }
    }

    /**
     * Přeposíláme původní podepsaný rámec, i když je poznámka od jiného
     * člena. Tím se historie poznámek dostane i k novému členovi, který
     * s autorem nikdy nebyl přímo spojený.
     */
    private byte[] notePayload(Note n) {
        try {
            byte[] stored = app.db.getNotePayload(n.id);
            if (stored != null) return stored;
            IdentityStore.Identity id = IdentityStore.get(ctx);
            if (id.id.equals(n.authorId)) {
                byte[] payload = Codec.encodeNote(n, id.priv);
                app.db.putNotePayload(n.id, payload);
                return payload;
            }
            return null;
        } catch (Throwable t) {
            return null;
        }
    }


    private static boolean differs(Note a, Note b) {
        return !a.title.equals(b.title) || !a.content.equals(b.content);
    }

    /**
     * Kopie verze, která by jinak při sloučení zmizela. ID je odvozené z
     * původní poznámky a verze, takže když kopii vytvoří obě strany, splyne.
     */
    private void saveConflictCopy(Note loser) {
        try {
            IdentityStore.Identity id = IdentityStore.get(ctx);
            String cid = Crypto.hex(java.util.Arrays.copyOf(Crypto.sha256(Crypto.utf8(
                    "conflict:" + loser.id + ":" + loser.updated + ":" + loser.authorId)), 16));
            if (app.db.getNote(cid) != null) return;
            String who = loser.authorName == null || loser.authorName.isEmpty()
                    ? NetInfo.shortId(loser.authorId) : loser.authorName;
            String title = (loser.title.isEmpty() ? "" : loser.title + " ")
                    + ctx.getString(R.string.note_conflict_suffix, who);
            if (title.length() > Protocol.MAX_NOTE_TITLE) {
                title = title.substring(0, Protocol.MAX_NOTE_TITLE);
            }
            // Pevný čas verze: obě strany vytvoří stejnou kopii.
            Note copy = new Note(cid, loser.notebookId, title, loser.content, id.id,
                    app.prefs.name(), loser.updated, loser.updated, false);
            byte[] payload = Codec.encodeNote(copy, id.priv);
            app.db.putNote(copy, false);
            app.db.putNotePayload(copy.id, payload);
            broadcastNote(copy, payload);
            LogStore.log(TAG, "poznámka: souběžná úprava, kopie " + NetInfo.shortId(cid)
                    + " z " + NetInfo.shortId(loser.id));
        } catch (Throwable t) {
            LogStore.warn(TAG, "kopie poznámky při konfliktu", t);
        }
    }

    private void handleNoteData(Connection c, byte[] payload) throws Exception {
        Codec.NoteData d = Codec.decodeNote(payload);
        Group g = app.db.getGroup(d.note.notebookId);
        if (g == null || !g.notebook()) return;
        Member sender = app.db.getMember(d.note.notebookId, c.peerId);
        Member author = app.db.getMember(d.note.notebookId, d.note.authorId);
        if (sender == null || sender.status != Protocol.MEMBER_JOINED) return;
        if (author == null || author.status != Protocol.MEMBER_JOINED || author.pub == null) return;
        if (!Codec.verifyNote(d, Crypto.decodePublic(author.pub))) {
            Log.w(TAG, "Neplatný podpis poznámky " + NetInfo.shortId(d.note.id));
            return;
        }
        Note old = app.db.getNote(d.note.id);
        if (old != null && !old.deleted && !d.note.deleted && differs(old, d.note)
                && old.updated > app.db.getNoteBase(old.id)) {
            // Obě strany upravily poznámku nezávisle (po dobu rozpojení):
            // starší verze se zachová jako kopie, ať se nic neztratí.
            Note loser = d.note.updated > old.updated ? old : d.note;
            saveConflictCopy(loser);
        }
        if (old != null && d.note.updated <= old.updated) {
            app.db.setNoteBase(old.id, old.updated);
            return;
        }
        app.db.putNote(d.note, true);
        app.db.setNoteBase(d.note.id, d.note.updated);
        app.db.putNotePayload(d.note.id, payload);
        Bus.post(Bus.REFRESH, null);
    }

    /** Doručí všechny poznámky sešitu novému členovi hned po přijetí pozvánky. */
    private void pushNotesTo(String notebookId, String peerId) {
        try {
            for (Note n : app.db.getAllNotes(notebookId, Protocol.MAX_NOTE_SYNC_IDS)) {
                byte[] signed = notePayload(n);
                if (signed != null) sendEverywhere(peerId, Protocol.NOTE_DATA, signed);
            }
        } catch (Throwable t) {
            Log.w(TAG, "push poznámek", t);
        }
    }

    // ---------------- společné štítky mých zařízení (0.9.33) ----------------

    /** První verze se společnými štítky. */
    private static final String TAGS_SINCE = "0.9.33";
    /** První verze se štítky záznamů doplňků; starší o nich nesmí vědět, jinak by se součty nikdy neshodly. */
    private static final String PLUGIN_TAGS_SINCE = "0.9.37";

    /** Štítky jdou jen zařízení, které jsme si jako své označili navzájem. */
    private boolean sharesTags(String peerId) {
        Contact ct = app.db.getContact(peerId);
        return ct != null && ct.accepted() && app.db.myDevice(peerId) == 1 && app.db.markedByPeer(peerId)
                && !App.versionOlder(app.db.getContactAppVersion(peerId), TAGS_SINCE);
    }

    private boolean sharesPluginTags(String peerId) {
        return !App.versionOlder(app.db.getContactAppVersion(peerId), PLUGIN_TAGS_SINCE);
    }

    /** Odpověď uživatele „je to moje zařízení“; druhé straně se řekne hned, nebo po spojení. */
    public void setMyDevice(String peerId, boolean mine) {
        Map<String, Long> before = mineSince();
        app.db.setMyDevice(peerId, mine);
        pool.execute(() -> {
            if (mine) keepDirect(before);
            else dropFromMine(peerId);
            for (Connection c : allConnections(peerId)) sendMyDevice(c);
            Connection c = anyConnection(peerId);
            if (c != null) {
                startTagSync(c);
                startSetSync(c);
            }
        });
        schedulePluginMerge();
        Bus.post(Bus.REFRESH, null);
    }

    private void sendMyDevice(Connection c) {
        if (App.versionOlder(app.db.getContactAppVersion(c.peerId), TAGS_SINCE)) return;
        c.send(Protocol.MY_DEVICE, dropType(new Wire.BufOut(0).u8(1).u8(app.db.myDevice(c.peerId) == 1 ? 1 : 0).finish()));
    }

    private void handleMyDevice(Connection c, byte[] payload) throws Exception {
        Wire.BufIn in = new Wire.BufIn(payload);
        if (in.u8() != 1) return;
        boolean on = in.u8() == 1;
        Contact ct = app.db.getContact(c.peerId);
        if (ct == null || !ct.accepted()) return;
        Map<String, Long> before = mineSince();
        app.db.setMarkedByPeer(c.peerId, on);
        if (on) keepDirect(before);
        else if (!sharesRoster(c.peerId)) dropFromMine(c.peerId);
        startTagSync(c);
        startSetSync(c);
        if (on) schedulePluginMerge();
    }

    /** Porovnání začíná vždy zařízení s menším ID, aby neběželo dvakrát. */
    private void startTagSync(Connection c) {
        if (IdentityStore.get(ctx).id.compareTo(c.peerId) >= 0 || !sharesTags(c.peerId)) return;
        c.send(Protocol.TAG_STATE, TagSync.encodeSums(new long[]{total(app.db.tagSums(sharesPluginTags(c.peerId)))}));
    }

    private static long total(long[] sums) {
        long t = 0;
        for (long s : sums) t ^= s;
        return t;
    }

    private void handleTagState(Connection c, byte[] payload) throws Exception {
        if (!sharesTags(c.peerId)) return;
        TagSync.State s = TagSync.decodeState(payload);
        boolean plugins = sharesPluginTags(c.peerId);
        if (s.what == TagSync.SUM) {
            long[] mine = app.db.tagSums(plugins);
            if (total(mine) != s.sums[0]) c.send(Protocol.TAG_STATE, TagSync.encodeSums(mine));
        } else if (s.what == TagSync.SUMS) {
            long[] mine = app.db.tagSums(plugins);
            for (int i = 0; i < mine.length; i++) {
                if (mine[i] != s.sums[i]) c.send(Protocol.TAG_STATE, TagSync.encodeKnown(i, app.db.tagKnown(i, plugins)));
            }
        } else if (s.what == TagSync.KNOWN) {
            Map<String, TagSync.Known> theirs = new HashMap<>();
            for (TagSync.Known k : s.known) theirs.put(k.pos, k);
            List<String> send = new ArrayList<>(), want = new ArrayList<>();
            for (TagSync.Known k : app.db.tagKnown(s.bucket, plugins)) {
                TagSync.Known t = theirs.remove(k.pos);
                if (t != null && t.hash == k.hash) continue;
                if (t == null || t.updated <= k.updated) send.add(k.pos);
                if (t != null && t.updated >= k.updated) want.add(k.pos);
            }
            want.addAll(theirs.keySet());
            sendTags(c, app.db.tagRows(send));
            if (!want.isEmpty()) c.send(Protocol.TAG_STATE, TagSync.encodeWant(want));
        } else {
            sendTags(c, app.db.tagRows(s.want));
        }
    }

    private boolean sendTags(Connection c, List<TagSync.Row> all) {
        List<TagSync.Row> rows = all;
        if (!sharesPluginTags(c.peerId)) {
            rows = new ArrayList<>();
            for (TagSync.Row r : all) if (r.kind != TagSync.PLUGIN) rows.add(r);
        }
        for (int i = 0; i < rows.size(); i += TagSync.DATA_ROWS) {
            if (!c.send(Protocol.TAG_DATA, TagSync.encodeRows(rows.subList(i, Math.min(rows.size(), i + TagSync.DATA_ROWS))))) return false;
        }
        return true;
    }

    private void handleTagData(Connection c, byte[] payload) throws Exception {
        if (!sharesTags(c.peerId)) return;
        List<TagSync.Row> rows = TagSync.decodeRows(payload), changed = app.db.applyTags(rows);
        if (changed.isEmpty()) return;
        java.util.Set<String> came = new java.util.HashSet<>();
        for (TagSync.Row r : rows) came.add(r.pos() + r.hash());
        // Co z přijatého teprve vyplynulo (přejmenování starších přiřazení), musí znát i odesílatel.
        List<TagSync.Row> derived = new ArrayList<>();
        for (TagSync.Row r : changed) if (!came.contains(r.pos() + r.hash())) derived.add(r);
        sendTags(c, derived);
        shareTags(changed, c.peerId);
        for (TagSync.Row r : changed) {
            if (r.kind != TagSync.PLUGIN || !app.db.pluginSpaceMerged(r.id.substring(0, 32))) continue;
            schedulePluginMerge();
            break;
        }
        Bus.post(Bus.REFRESH, null);
    }

    /** Změny pošle ostatním mým připojeným zařízením; nepřipojená je dostanou při spojení. */
    private void shareTags(List<TagSync.Row> rows, String except) {
        for (Contact ct : app.db.getContacts()) {
            if (ct.id.equals(except) || !sharesTags(ct.id)) continue;
            Connection c = anyConnection(ct.id);
            if (c != null) sendTags(c, rows);
        }
    }

    // ---------------- sady zařízení (0.9.45), popis windows/spec/09-sady-zarizeni.md ----------------

    /** První verze se sadami zařízení. */
    private static final String SETS_SINCE = "0.9.45";
    /** Od této verze zná i přímý přístup vedle sady (DeviceSets.DIRECT). */
    private static final String DIRECT_SINCE = "0.9.54";

    /** Sada pro obrazovku. */
    public static final class SetInfo {
        public final String id, name;
        /** ID → název zařízení (může tu být i zařízení, které zná jen jiné moje). */
        public final Map<String, String> devices = new java.util.TreeMap<>();
        public final java.util.Set<String> shares;
        /** Zařízení, která na potvrzení teprve čekají, zatím z té sady nic nemají. */
        public final java.util.Set<String> waiting = new java.util.HashSet<>();
        /** Stav společného potvrzení; null = není co potvrzovat. */
        public RosterInfo roster;

        SetInfo(String id, String name, java.util.Set<String> shares) {
            this.id = id;
            this.name = name;
            this.shares = shares;
        }

        public boolean mine() { return id.equals(DeviceSets.MINE); }
    }

    private boolean sharesSets(String peerId) {
        return peerId != null && ownDevice(peerId) && !App.versionOlder(app.db.getContactAppVersion(peerId), SETS_SINCE);
    }

    private Map<String, Long> mineSince() {
        Map<String, Long> out = app.db.myDevicesSince();
        out.keySet().removeIf(id -> {
            Contact ct = app.db.getContact(id);
            return ct == null || !ct.accepted();
        });
        return out;
    }

    /** Řádky s prostory doplňků převedenými na ty, do kterých se sloučily. */
    private List<DeviceSets.Row> resolve(java.util.Collection<DeviceSets.Row> rows) {
        List<DeviceSets.Row> out = new ArrayList<>();
        for (DeviceSets.Row r : rows) {
            String id = r.id;
            if (r.kind == DeviceSets.SHARE) id = app.db.pluginSpace(id);
            else if (r.kind == DeviceSets.EXCEPT || r.kind == DeviceSets.DIRECT) id = app.db.pluginSpace(id.substring(0, id.indexOf('/'))) + id.substring(id.indexOf('/'));
            out.add(id.equals(r.id) ? r : new DeviceSets.Row(r.kind, r.set, id, r.name, r.updated, r.deleted));
        }
        return out;
    }

    /** Sdílené skupiny, kde jsem členem, a kdo v nich je nebo je pozvaný. */
    private Map<String, java.util.Set<String>> setMembers(List<DeviceSets.Row> rows) {
        String selfId = IdentityStore.get(ctx).id;
        Map<String, java.util.Set<String>> out = new HashMap<>();
        for (DeviceSets.Row r : rows) {
            if (r.kind != DeviceSets.SHARE || out.containsKey(r.id)) continue;
            Member me = app.db.getMember(r.id, selfId);
            if (me == null || me.status != Protocol.MEMBER_JOINED || app.db.getGroup(r.id) == null) continue;
            java.util.Set<String> in = new java.util.HashSet<>();
            for (Member m : app.db.getActiveMembers(r.id)) in.add(m.peerId);
            out.put(r.id, in);
        }
        return out;
    }

    /** Všechny sady, první je Moje zařízení. */
    public List<SetInfo> deviceSets() {
        List<DeviceSets.Row> rows = resolve(app.db.deviceSetRows());
        Map<String, Long> mine = mineSince();
        Map<String, String> names = new HashMap<>();
        for (DeviceSets.Row r : rows) if (r.kind == DeviceSets.DEVICE) names.putIfAbsent(r.id, r.name);
        List<SetInfo> out = new ArrayList<>();
        Map<String, RosterInfo> rosters = new HashMap<>();
        for (RosterInfo r : rosters()) if (r.own) rosters.put(r.set, r);
        java.util.Set<String> listed = new java.util.HashSet<>();
        for (DeviceSets.Row r : rows) {
            if (r.kind == DeviceSets.SET && !r.deleted && listed.add(r.set)) out.add(new SetInfo(r.set, r.name, liveShares(rows, r.set)));
        }
        for (RosterInfo r : rosters.values()) {
            if (!r.mine() && listed.add(r.set)) out.add(new SetInfo(r.set, r.name, liveShares(rows, r.set)));
        }
        java.text.Collator byName = java.text.Collator.getInstance(new java.util.Locale("cs"));
        out.sort((a, b) -> byName.compare(a.name, b.name));
        out.add(0, new SetInfo(DeviceSets.MINE, ctx.getString(R.string.set_mine), DeviceSets.shares(rows, DeviceSets.MINE)));
        for (SetInfo s : out) {
            for (String peer : DeviceSets.devices(rows, s.id, mine).keySet()) {
                Contact ct = app.db.getContact(peer);
                s.devices.put(peer, ct != null ? ct.name : names.getOrDefault(peer, ""));
            }
            s.roster = rosters.get(s.id);
            if (s.roster == null) continue;
            for (RosterMember m : s.roster.members) {
                if (s.mine() && m.id.equals(IdentityStore.get(ctx).id)) continue;
                if (s.devices.put(m.id, m.name) == null || m.added) s.waiting.add(m.id);
            }
        }
        return out;
    }

    /** Co sada sdílí, i když ještě nemá vlastní řádek (čeká na první potvrzení). */
    private static java.util.Set<String> liveShares(List<DeviceSets.Row> rows, String set) {
        java.util.Set<String> out = new java.util.TreeSet<>();
        for (DeviceSets.Row r : rows) if (r.kind == DeviceSets.SHARE && r.set.equals(set) && !r.deleted) out.add(r.id);
        return out;
    }

    /** Novější než cokoli dosud, aby poslední slovo mělo i zařízení s opožděnými hodinami. */
    private static long nextSetTime(List<DeviceSets.Row> raw) {
        long t = System.currentTimeMillis();
        for (DeviceSets.Row r : raw) t = Math.max(t, r.updated + 1);
        return t;
    }

    private static DeviceSets.Row deleted(DeviceSets.Row r, long at) { return new DeviceSets.Row(r.kind, r.set, r.id, r.name, at, true); }

    /** Řádky, které uvedou sadu do nového stavu; null = beze změny. */
    private List<DeviceSets.Row> setChanges(List<DeviceSets.Row> raw, String set, String name, java.util.Collection<String> devices,
                                            java.util.Collection<String> shares, boolean delete) {
        long at = nextSetTime(raw);
        List<DeviceSets.Row> out = new ArrayList<>();
        DeviceSets.Row old = null;
        java.util.Set<String> hasDevices = new java.util.HashSet<>(), hasShares = new java.util.HashSet<>();
        for (DeviceSets.Row r : raw) {
            if (!r.set.equals(set)) continue;
            if (r.kind == DeviceSets.SET) old = r;
            if (r.deleted || delete) continue;
            if (r.kind == DeviceSets.DEVICE && devices != null) {
                hasDevices.add(r.id);
                if (!devices.contains(r.id)) out.add(deleted(r, at));
            } else if (r.kind == DeviceSets.SHARE && shares != null) {
                String g = app.db.pluginSpace(r.id);
                hasShares.add(g);
                if (!shares.contains(g)) out.add(deleted(r, at));
            }
        }
        if (delete) {
            if (old != null) out.add(deleted(old, at));
            return out;
        }
        boolean named = !set.equals(DeviceSets.MINE);
        name = name == null ? "" : name.trim();
        if (name.length() > DeviceSets.MAX_NAME) name = name.substring(0, DeviceSets.MAX_NAME);
        if (named && !name.isEmpty() && (old == null || old.deleted || !old.name.equals(name))) {
            out.add(new DeviceSets.Row(DeviceSets.SET, set, "", name, at, false));
        }
        if (named && devices != null) {
            String selfId = IdentityStore.get(ctx).id;
            for (String d : devices) {
                if (hasDevices.contains(d)) continue;
                Contact ct = app.db.getContact(d);
                out.add(new DeviceSets.Row(DeviceSets.DEVICE, set, d, d.equals(selfId) ? app.prefs.name() : ct == null ? "" : ct.name, at, false));
            }
        }
        if (shares != null) {
            for (String g : shares) {
                if (hasShares.contains(g)) continue;
                Group group = app.db.getGroup(g);
                out.add(new DeviceSets.Row(DeviceSets.SHARE, set, g, group == null ? "" : group.name, at, false));
            }
        }
        return out;
    }

    private static List<DeviceSets.Row> merged(List<DeviceSets.Row> raw, List<DeviceSets.Row> changes) {
        Map<String, DeviceSets.Row> after = new HashMap<>();
        for (DeviceSets.Row r : raw) after.put(r.pos(), r);
        for (DeviceSets.Row r : changes) after.put(r.pos(), r);
        return new ArrayList<>(after.values());
    }

    /** Kdo měl dosud přístup jen přímo a teď ho kryje i sada, tomu se zapíše, aby mu po odebrání ze sady zůstal. */
    private List<DeviceSets.Row> directRows(List<DeviceSets.Row> raw, Map<String, Long> mineBefore, List<DeviceSets.Row> after, Map<String, Long> mineAfter) {
        List<DeviceSets.Row> rows = resolve(after), out = new ArrayList<>();
        java.util.Set<String> has = DeviceSets.marks(rows, DeviceSets.DIRECT);
        long at = nextSetTime(after);
        for (DeviceSets.Pair p : DeviceSets.directs(resolve(raw), mineBefore, rows, mineAfter, IdentityStore.get(ctx).id, setMembers(rows))) {
            if (!has.contains(p.toString())) out.add(new DeviceSets.Row(DeviceSets.DIRECT, "", p.toString(), "", at, false));
        }
        return out;
    }

    /** Zařízení právě začalo být moje: co mělo přímo, zapíše se vedle sady Moje zařízení. */
    private void keepDirect(Map<String, Long> mineBefore) {
        Map<String, Long> mine = mineSince();
        if (mine.keySet().equals(mineBefore.keySet())) return;
        List<DeviceSets.Row> raw = app.db.deviceSetRows();
        shareSetRows(app.db.putDeviceSetRows(directRows(raw, mineBefore, raw, mine)), null);
    }

    /** Skupiny, které má zařízení zapsané přímo (DIRECT) nebo se mu ze sady vypnuly či je samo opustilo (EXCEPT). */
    public java.util.Set<String> setMarks(String peerId, char kind) {
        java.util.Set<String> out = new java.util.HashSet<>();
        for (String id : DeviceSets.marks(resolve(app.db.deviceSetRows()), kind)) {
            int i = id.indexOf('/');
            if (id.substring(i + 1).equals(peerId)) out.add(id.substring(0, i));
        }
        return out;
    }

    /**
     * Přístupy jednoho zařízení: on = pozvat, i když se mu dřív ze sady vypnuly; off = odebrat a ze sady už nedávat.
     * Místní prostory v on musí být napřed sdílené. done se zavolá na pozadí, až je hotovo.
     */
    public void setAccess(String peerId, java.util.Collection<String> on, java.util.Collection<String> off, Runnable done) {
        pool.execute(() -> {
            try {
                for (String g : off) {
                    Member m = app.db.getMember(g, peerId);
                    if (m != null && (m.status == Protocol.MEMBER_JOINED || m.status == Protocol.MEMBER_INVITED)) kickFromGroup(g, peerId, false);
                    else exceptFromSets(g, peerId);
                }
                for (String g : on) {
                    clearMark(DeviceSets.EXCEPT, g, peerId);
                    inviteToGroup(g, peerId, false);
                }
            } finally {
                if (done != null) done.run();
            }
        });
    }

    private void clearMark(char kind, String groupId, String peerId) {
        List<DeviceSets.Row> raw = app.db.deviceSetRows(), out = new ArrayList<>();
        String key = app.db.pluginSpace(groupId) + "/" + peerId;
        long at = nextSetTime(raw);
        for (DeviceSets.Row r : raw) {
            if (r.kind != kind || r.deleted) continue;
            int i = r.id.indexOf('/');
            if ((app.db.pluginSpace(r.id.substring(0, i)) + r.id.substring(i)).equals(key)) out.add(deleted(r, at));
        }
        shareSetRows(app.db.putDeviceSetRows(out), null);
    }

    private List<DeviceSets.Pair> losses(List<DeviceSets.Row> raw, List<DeviceSets.Row> changes, String set, java.util.Collection<String> devices) {
        List<DeviceSets.Row> before = resolve(raw);
        Map<String, Long> mine = mineSince(), mineAfter = new HashMap<>(mine);
        if (set.equals(DeviceSets.MINE) && devices != null) mineAfter.keySet().retainAll(devices);
        return DeviceSets.losses(before, mine, resolve(merged(raw, changes)), mineAfter, IdentityStore.get(ctx).id, setMembers(before));
    }

    /** Kdo by změnou sady ztratil přístup (pro dotaz před uložením). */
    public List<DeviceSets.Pair> deviceSetLosses(String set, java.util.Collection<String> devices, java.util.Collection<String> shares, boolean delete) {
        List<DeviceSets.Row> raw = app.db.deviceSetRows();
        return losses(raw, setChanges(raw, set, null, devices, shares, delete), set, devices);
    }

    /**
     * Uloží sadu; null = beze změny. kick = kdo tím přístup ztratí, toho hned odebrat, jinak mu přístup zůstane.
     * Pozvánky nových odejdou samy (applyDeviceSets). Místní doplněk musí být napřed sdílený (sharePluginSpace).
     */
    public void saveDeviceSet(String set, String name, java.util.Collection<String> devices, java.util.Collection<String> shares,
                              boolean kick, boolean delete) {
        java.util.Set<String> shown = shown(set);
        RosterInfo now = rosterOf(set);
        String before = now == null ? "" : now.name, named = name == null ? "" : name.trim();
        List<DeviceSets.Row> raw = app.db.deviceSetRows();
        // Nová zařízení i sada samotná dostanou řádek až po potvrzení všemi (settleRoster).
        boolean fresh = !set.equals(DeviceSets.MINE) && !hasSetRow(set);
        java.util.Collection<String> kept = devices;
        if (!set.equals(DeviceSets.MINE) && devices != null) {
            kept = new java.util.HashSet<>();
            for (DeviceSets.Row r : raw) if (r.kind == DeviceSets.DEVICE && r.set.equals(set) && !r.deleted && devices.contains(r.id)) kept.add(r.id);
        }
        List<DeviceSets.Row> changes = setChanges(raw, set, fresh && !(devices == null ? shown : devices).isEmpty() ? null : name, kept, shares, delete);
        List<DeviceSets.Pair> losses = kick ? losses(raw, changes, set, devices) : new ArrayList<>();
        Map<String, Long> mine = mineSince();
        changes.addAll(directRows(raw, mine, merged(raw, changes), mine));
        List<DeviceSets.Row> changed = app.db.putDeviceSetRows(changes);
        saveRoster(set, named.isEmpty() ? before : named, devices, shown, shares != null || !named.isEmpty() && !named.equals(before), delete);
        if (set.equals(DeviceSets.MINE) && devices != null) {
            for (Contact c : app.db.getContacts()) {
                if (devices.contains(c.id) != (app.db.myDevice(c.id) == 1)) setMyDevice(c.id, devices.contains(c.id));
            }
        }
        // Volá se z obrazovky, síť patří na pozadí; napřed nový stav sady, potom odebrání.
        pool.execute(() -> {
            shareSetRows(changed, null);
            for (DeviceSets.Pair p : losses) kickFromGroup(p.group, p.peer, false);
            schedulePluginMerge();
        });
        Bus.post(Bus.REFRESH, null);
    }

    public static String newDeviceSetId() { return randomId(); }

    /** Podle sad pozve, kdo chybí, a přijme pozvánky do toho, co mi sdílí moje jiné zařízení. Jde opakovat. */
    private void applyDeviceSets() {
        proposeMissing();
        List<DeviceSets.Row> rows = resolve(app.db.deviceSetRows());
        if (rows.isEmpty()) return;
        Map<String, Long> mine = mineSince();
        Map<String, java.util.TreeSet<String>> confirmed = confirmedSets();
        for (DeviceSets.Pair p : DeviceSets.invites(rows, mine, IdentityStore.get(ctx).id, setMembers(rows), confirmed)) inviteToGroup(p.group, p.peer, false);
        java.util.Set<String> own = confirmed.get(DeviceSets.MINE);
        if (own == null) return;
        rows.removeIf(r -> r.kind == DeviceSets.SHARE && !confirmed.containsKey(r.set));
        for (String peer : mine.keySet()) {
            if (!own.contains(peer)) continue;
            for (com.otutom.notes.data.Db.GroupInvite i : app.db.getGroupInvitesFor(peer).values()) {
                if (i.state == INVITE_PENDING && setGivesMe(rows, i.groupId)) answerGroupInvite(i.groupId, true);
            }
        }
    }

    /** Sdílí tuto skupinu nějaká sada i tomuto zařízení? */
    private boolean setGivesMe(List<DeviceSets.Row> rows, String groupId) {
        String g = app.db.pluginSpace(groupId);
        return DeviceSets.shares(rows, DeviceSets.MINE).contains(g)
                || DeviceSets.covers(rows, java.util.Collections.emptyMap(), g, IdentityStore.get(ctx).id);
    }

    /** Zařízení odešlo nebo ho někdo odebral: sada ho nevrátí, dokud ji uživatel znovu nezmění. */
    private void exceptFromSets(String groupId, String peerId) {
        List<DeviceSets.Row> raw = app.db.deviceSetRows(), rows = resolve(raw);
        clearMark(DeviceSets.DIRECT, groupId, peerId);
        boolean covered = peerId.equals(IdentityStore.get(ctx).id) ? setGivesMe(rows, groupId)
                : DeviceSets.covers(rows, mineSince(), app.db.pluginSpace(groupId), peerId);
        if (!covered) return;
        shareSetRows(app.db.putDeviceSetRows(java.util.Collections.singletonList(
                new DeviceSets.Row(DeviceSets.EXCEPT, "", groupId + "/" + peerId, "", nextSetTime(raw), false))), null);
    }

    /** Odebraný kontakt zmizí i z pojmenovaných sad. */
    private void removeFromSets(String peerId) {
        List<DeviceSets.Row> raw = app.db.deviceSetRows(), out = new ArrayList<>();
        long at = nextSetTime(raw);
        for (DeviceSets.Row r : raw) if (r.kind == DeviceSets.DEVICE && r.id.equals(peerId) && !r.deleted) out.add(deleted(r, at));
        shareSetRows(app.db.putDeviceSetRows(out), null);
        List<String> changed = new ArrayList<>();
        synchronized (rosterLock) {
            for (String set : app.db.rosterSets()) {
                if (!ownSet(set, app.db.rosterItems(set))) continue;
                removeFromRoster(set, java.util.Collections.singleton(peerId));
                settleRoster(set);
                changed.add(set);
            }
        }
        if (!changed.isEmpty()) afterRoster(changed);
    }

    /** Obě strany pošlou součet; komu nesedí, pošle všechny své řádky. */
    private void startSetSync(Connection c) {
        if (sharesRoster(c.peerId)) c.send(Protocol.SET_ROSTER, SetRoster.encodeSum(SetRoster.sum(rosterFor(c.peerId))));
        if (sharesSets(c.peerId)) c.send(Protocol.DEVICE_SETS, DeviceSets.encodeSum(DeviceSets.sum(setRowsFor(c.peerId, app.db.deviceSetRows()))));
    }

    private List<DeviceSets.Row> setRowsFor(String peerId, List<DeviceSets.Row> rows) {
        return DeviceSets.known(rows, !App.versionOlder(app.db.getContactAppVersion(peerId), DIRECT_SINCE));
    }

    private void handleDeviceSets(Connection c, byte[] payload) throws Exception {
        if (!sharesSets(c.peerId)) return;
        DeviceSets.Frame f = DeviceSets.decode(payload);
        if (f.rows == null) {
            List<DeviceSets.Row> all = setRowsFor(c.peerId, app.db.deviceSetRows());
            if (DeviceSets.sum(all) != f.sum) sendSetRows(c, all);
            return;
        }
        List<DeviceSets.Row> changed = app.db.putDeviceSetRows(f.rows);
        if (changed.isEmpty()) return;
        shareSetRows(changed, c.peerId);
        if (!sharesRoster(c.peerId)) rosterFromOldRows(changed);
        schedulePluginMerge();
        Bus.post(Bus.REFRESH, null);
    }

    private static void sendSetRows(Connection c, List<DeviceSets.Row> rows) {
        for (int i = 0; i < rows.size(); i += DeviceSets.DATA_ROWS) {
            if (!c.send(Protocol.DEVICE_SETS, DeviceSets.encodeRows(rows.subList(i, Math.min(rows.size(), i + DeviceSets.DATA_ROWS))))) return;
        }
    }

    /** Změny pošle ostatním mým připojeným zařízením; nepřipojená je dostanou při spojení. */
    private void shareSetRows(List<DeviceSets.Row> rows, String except) {
        if (rows.isEmpty()) return;
        for (Contact ct : app.db.getContacts()) {
            if (ct.id.equals(except) || !sharesSets(ct.id)) continue;
            Connection c = anyConnection(ct.id);
            if (c != null) sendSetRows(c, setRowsFor(ct.id, rows));
        }
    }

    // ---------------- sestava sady potvrzená všemi (0.9.55), popis windows/spec/09-sady-zarizeni.md ----------------
    // Řádky device_sets jsou jen potvrzený stav; co se teprve navrhuje, je jen v záznamech SetRoster.

    /** První verze, která umí sestavu potvrdit. */
    public static final String ROSTER_SINCE = "0.9.55";
    private final Object rosterLock = new Object();

    /** Kde sada je: platí, čeká na ostatní, čeká na toto zařízení, někdo odmítl, můj návrh přebil jiný. */
    public enum SetStep { VALID, WAITING, NEEDS_ME, DECLINED, LOST }

    public enum MemberStep { CONFIRMED, WAITING, DECLINED, NEEDS_UPDATE }

    public static final class RosterMember {
        public final String id, name;
        public final MemberStep step;
        /** Nově ho přidává návrh. */
        public final boolean added;

        RosterMember(String id, String name, MemberStep step, boolean added) {
            this.id = id;
            this.name = name;
            this.step = step;
            this.added = added;
        }
    }

    /** Sestava sady pro obrazovku. own = smím ji měnit; cizí sadu jde jen potvrdit nebo opustit. */
    public static final class RosterInfo {
        public String set, name;
        public boolean own;
        /** Toto zařízení v ní už je, nebo s ní souhlasilo. */
        public boolean inside;
        public SetStep step;
        public final List<RosterMember> members = new ArrayList<>();
        public List<String> shares = new ArrayList<>();

        public boolean mine() { return set.equals(DeviceSets.MINE); }

        /** Patří na kartu nahoře: něco se čeká. Odmítnutý návrh cizí sady řeší jen ten, kdo ji spravuje. */
        public boolean open() { return step != SetStep.VALID && (own || step != SetStep.DECLINED); }

        /** Jména členů v daném stavu; added = jen noví. */
        public String names(MemberStep step, boolean added) {
            StringBuilder b = new StringBuilder();
            for (RosterMember m : members) if ((step == null || m.step == step) && (!added || m.added)) b.append(b.length() > 0 ? ", " : "").append(m.name);
            return b.toString();
        }
    }

    /** Mění se s každou změnou sad i jejich potvrzení; pro překreslení otevřené obrazovky. */
    public String setsRevision() {
        long sum = DeviceSets.sum(app.db.deviceSetRows());
        for (String set : app.db.rosterSets()) sum = sum * 31 + SetRoster.sum(app.db.rosterItems(set));
        return Long.toString(sum);
    }

    /** Čeká některá sada na krok na tomto zařízení? */
    public boolean setNeedsMe() {
        for (RosterInfo r : rosters()) if (r.step == SetStep.NEEDS_ME || r.step == SetStep.LOST || r.step == SetStep.DECLINED && r.own) return true;
        return false;
    }

    private boolean sharesRoster(String peerId) {
        Contact ct = peerId == null ? null : app.db.getContact(peerId);
        return ct != null && ct.accepted() && !App.versionOlder(app.db.getContactAppVersion(peerId), ROSTER_SINCE);
    }

    /** Zařízení, která smějí měnit moje sady: toto, označená navzájem a potvrzená v Moje zařízení. */
    private java.util.Set<String> trustedMine() {
        String self = IdentityStore.get(ctx).id;
        java.util.Set<String> out = new java.util.TreeSet<>(mineSince().keySet());
        out.add(self);
        SetRoster.State s = SetRoster.evaluate(app.db.rosterItems(DeviceSets.MINE));
        if (s.members.contains(self)) out.addAll(s.members);
        return out;
    }

    private boolean hasSetRow(String set) {
        for (DeviceSets.Row r : app.db.deviceSetRows()) if (r.kind == DeviceSets.SET && r.set.equals(set) && !r.deleted) return true;
        return false;
    }

    /** Moje sada (cizí je jen ta, kterou založil někdo jiný a jsem v ní členem). */
    private boolean ownSet(String set, List<SetRoster.Item> items) {
        return set.equals(DeviceSets.MINE) || hasSetRow(set) || ownDoc(items, trustedMine());
    }

    private boolean ownDoc(List<SetRoster.Item> items, java.util.Set<String> trusted) {
        String self = IdentityStore.get(ctx).id;
        for (SetRoster.Item i : items) if (i.type == SetRoster.DOC && (i.owns(self) || trusted.contains(i.signer))) return true;
        return false;
    }

    /** Potvrzení členové sad: sada → zařízení. Co tu není, nikoho nezve. */
    private Map<String, java.util.TreeSet<String>> confirmedSets() {
        Map<String, java.util.TreeSet<String>> out = new HashMap<>();
        for (String set : app.db.rosterSets()) {
            SetRoster.State s = SetRoster.evaluate(app.db.rosterItems(set));
            if (s.valid != null && (!set.equals(DeviceSets.MINE) || s.members.contains(IdentityStore.get(ctx).id))) out.put(set, s.members);
        }
        return out;
    }

    private SetRoster.Item signItem(SetRoster.Item i) {
        IdentityStore.Identity me = IdentityStore.get(ctx);
        i.signer = me.id;
        i.pub = me.pub;
        try {
            return SetRoster.signed(i, data -> Crypto.sign(me.priv, data));
        } catch (Exception e) {
            throw new IllegalStateException(e);
        }
    }

    private SetRoster.Item answerItem(SetRoster.Item doc, boolean yes) {
        SetRoster.Item i = new SetRoster.Item(yes ? SetRoster.YES : SetRoster.NO, doc.set, doc.rev);
        i.hash = doc.hash;
        return signItem(i);
    }

    private SetRoster.Item outItem(String set, String target, long rev) {
        SetRoster.Item i = new SetRoster.Item(SetRoster.OUT, set, rev);
        i.target = target;
        return signItem(i);
    }

    private static SetRoster.Item infoOf(List<SetRoster.Item> items) {
        for (SetRoster.Item i : items) if (i.type == SetRoster.INFO) return i;
        return null;
    }

    private SetRoster.Item infoItem(String set, String name) {
        SetRoster.Item last = infoOf(app.db.rosterItems(set));
        SetRoster.Item i = new SetRoster.Item(SetRoster.INFO, set, Math.max(System.currentTimeMillis(), last == null ? 0 : last.rev + 1));
        i.name = name;
        for (String g : liveShares(resolve(app.db.deviceSetRows()), set)) {
            Group group = app.db.getGroup(g);
            if (group != null && group.name != null && !group.name.isEmpty() && i.shares.size() < SetRoster.MAX_SHARES) i.shares.add(group.name);
        }
        java.util.Collections.sort(i.shares);
        return signItem(i);
    }

    /** Zapíše návrh sestavy; koho neznám klíč, toho navrhnout nejde. yes = uživatel ho tu právě uložil. */
    private boolean propose(String set, String name, java.util.Collection<String> ids, boolean yes, long at) {
        IdentityStore.Identity me = IdentityStore.get(ctx);
        List<SetRoster.Item> items = app.db.rosterItems(set);
        SetRoster.State s = SetRoster.evaluate(items);
        Map<String, SetRoster.Device> known = new HashMap<>();
        for (SetRoster.Item d : items) for (SetRoster.Device m : d.members) known.put(m.id, m);
        SetRoster.Item doc = new SetRoster.Item(SetRoster.DOC, set, s.top + 1);
        doc.base = s.valid == null ? 0 : s.valid.rev;
        doc.name = name;
        doc.at = at;
        for (String id : new java.util.TreeSet<>(ids)) {
            Contact ct = app.db.getContact(id);
            SetRoster.Device k = known.get(id);
            byte[] pub = id.equals(me.id) ? me.pub : ct != null && ct.pub != null ? ct.pub : k == null ? null : k.pub;
            if (pub == null) return false;
            doc.members.add(new SetRoster.Device(id, id.equals(me.id) ? app.prefs.name() : ct != null ? ct.name : k.name, pub, !s.members.contains(id)));
        }
        if (doc.members.isEmpty() || doc.members.size() > SetRoster.MAX_MEMBERS) return false;
        if (!set.equals(DeviceSets.MINE)) for (String id : trustedMine()) if (doc.owners.size() < SetRoster.MAX_MEMBERS) doc.owners.add(id);
        List<SetRoster.Item> add = new ArrayList<>();
        add.add(signItem(doc));
        if (yes && doc.has(me.id)) add.add(answerItem(doc, true));
        if (!set.equals(DeviceSets.MINE)) add.add(infoItem(set, name));
        LogStore.log(TAG, "sestava " + set.substring(0, 4) + ": návrh " + doc.rev + ", členů " + doc.members.size());
        return putItems(set, add);
    }

    /** Přidá záznamy a zahodí překonané; true = něco se změnilo. */
    private boolean putItems(String set, List<SetRoster.Item> add) {
        List<SetRoster.Item> old = app.db.rosterItems(set);
        Map<String, SetRoster.Item> all = new java.util.LinkedHashMap<>();
        for (SetRoster.Item i : old) all.put(i.pos(), i);
        for (SetRoster.Item i : add) {
            SetRoster.Item o = all.get(i.pos());
            if (o == null || SetRoster.beats(i, o)) all.put(i.pos(), i);
        }
        List<SetRoster.Item> now = SetRoster.prune(all.values());
        if (now.size() > SetRoster.MAX_ITEMS || SetRoster.sum(now) == SetRoster.sum(old) && now.size() == old.size()) return false;
        app.db.replaceRosterItems(set, now);
        return true;
    }

    // pro obrazovku

    private String rosterName(String set, List<SetRoster.Item> items, SetRoster.State s) {
        if (set.equals(DeviceSets.MINE)) return ctx.getString(R.string.set_mine);
        for (DeviceSets.Row r : app.db.deviceSetRows()) if (r.kind == DeviceSets.SET && r.set.equals(set) && !r.deleted) return r.name;
        SetRoster.Item info = infoOf(items), doc = s.pending != null ? s.pending : s.valid;
        return info != null ? info.name : doc != null ? doc.name : "";
    }

    /** Sestavy, kterých se toto zařízení týká; cizí i ty, které ještě neplatí. */
    public List<RosterInfo> rosters() {
        String self = IdentityStore.get(ctx).id;
        List<RosterInfo> out = new ArrayList<>();
        for (String set : app.db.rosterSets()) {
            List<SetRoster.Item> items = app.db.rosterItems(set);
            SetRoster.State s = SetRoster.evaluate(items);
            boolean own = ownSet(set, items);
            if (s.ended || s.valid == null && s.pending == null
                    || !(own && !set.equals(DeviceSets.MINE)) && !s.members.contains(self) && !s.proposed.contains(self)) continue;
            RosterInfo r = new RosterInfo();
            r.set = set;
            r.name = rosterName(set, items, s);
            r.own = own;
            r.inside = s.members.contains(self) || Boolean.TRUE.equals(s.answers.get(self));
            r.step = s.pending == null ? SetRoster.lost(items, s, self) != null ? SetStep.LOST : SetStep.VALID : s.declined() ? SetStep.DECLINED
                    : s.proposed.contains(self) && !s.answers.containsKey(self) ? SetStep.NEEDS_ME : SetStep.WAITING;
            SetRoster.Item info = infoOf(items), doc = s.pending != null ? s.pending : s.valid;
            if (info != null) r.shares = info.shares;
            for (String id : s.pending != null ? s.proposed : s.members) {
                Contact ct = app.db.getContact(id);
                String name = id.equals(self) ? app.prefs.name() : ct != null ? ct.name : "", version = ct == null ? null : app.db.getContactAppVersion(id);
                if (name.isEmpty()) for (SetRoster.Device m : doc.members) if (m.id.equals(id)) name = m.name;
                Boolean yes = s.answers.get(id);
                MemberStep step = s.pending == null || Boolean.TRUE.equals(yes) ? MemberStep.CONFIRMED : yes != null ? MemberStep.DECLINED
                        : !id.equals(self) && version != null && !version.isEmpty() && App.versionOlder(version, ROSTER_SINCE) ? MemberStep.NEEDS_UPDATE : MemberStep.WAITING;
                r.members.add(new RosterMember(id, name, step, s.pending != null && !s.members.contains(id)));
            }
            out.add(r);
        }
        return out;
    }

    private RosterInfo rosterOf(String set) {
        for (RosterInfo r : rosters()) if (r.set.equals(set)) return r;
        return null;
    }

    /** Zařízení sady i s těmi, která teprve čekají na potvrzení. */
    private java.util.Set<String> shown(String set) {
        SetRoster.State s = SetRoster.evaluate(app.db.rosterItems(set));
        java.util.Set<String> out = new java.util.TreeSet<>(s.members);
        out.addAll(s.proposed);
        if (set.equals(DeviceSets.MINE)) out.addAll(mineSince().keySet());
        else for (DeviceSets.Row r : app.db.deviceSetRows()) if (r.kind == DeviceSets.DEVICE && r.set.equals(set) && !r.deleted) out.add(r.id);
        return out;
    }

    /**
     * Uložená sada: odebraná zařízení hned pryč, nová se navrhnou všem. shown = co uživatel viděl před úpravou.
     * V Moje zařízení se nové navrhne, až si ho obě strany označí (proposeMissing).
     */
    private void saveRoster(String set, String name, java.util.Collection<String> devices, java.util.Set<String> shown, boolean info, boolean delete) {
        synchronized (rosterLock) {
            boolean known = hasDoc(app.db.rosterItems(set)), mine = set.equals(DeviceSets.MINE);
            if (delete) {
                if (known) putItems(set, java.util.Collections.singletonList(outItem(set, SetRoster.EVERYONE, SetRoster.evaluate(app.db.rosterItems(set)).top)));
            } else {
                boolean added = false;
                if (devices != null) {
                    List<String> gone = new ArrayList<>();
                    for (String id : shown) if (!devices.contains(id) && !(mine && id.equals(IdentityStore.get(ctx).id))) gone.add(id);
                    removeFromRoster(set, gone);
                    for (String id : devices) added |= !shown.contains(id);
                }
                if (!mine && devices != null && (added || !known && !devices.isEmpty())) propose(set, name, devices, true, nextSetTime(app.db.deviceSetRows()));
                else if (known && info && !mine) putItems(set, java.util.Collections.singletonList(infoItem(set, name)));
            }
            settleRoster(set);
        }
        afterRoster(java.util.Collections.singletonList(set));
    }

    private static boolean hasDoc(List<SetRoster.Item> items) {
        for (SetRoster.Item i : items) if (i.type == SetRoster.DOC) return true;
        return false;
    }

    /** Odpověď uživatele na čekající návrh. */
    public void answerSet(String set, boolean yes) {
        synchronized (rosterLock) {
            SetRoster.State s = SetRoster.evaluate(app.db.rosterItems(set));
            String self = IdentityStore.get(ctx).id;
            if (s.pending == null || !s.proposed.contains(self) || s.answers.containsKey(self)) return;
            putItems(set, java.util.Collections.singletonList(answerItem(s.pending, yes)));
            settleRoster(set);
        }
        afterRoster(java.util.Collections.singletonList(set));
    }

    /** Odmítnutý nebo přebitý návrh znovu všem. */
    public void proposeSetAgain(String set) {
        synchronized (rosterLock) {
            List<SetRoster.Item> items = app.db.rosterItems(set);
            SetRoster.State s = SetRoster.evaluate(items);
            java.util.Set<String> ids = new java.util.TreeSet<>(s.members), lost = SetRoster.lost(items, s, IdentityStore.get(ctx).id);
            ids.addAll(s.proposed);
            if (lost != null) ids.addAll(lost);
            if (!propose(set, rosterName(set, items, s), ids, true, nextSetTime(app.db.deviceSetRows()))) return;
            settleRoster(set);
        }
        afterRoster(java.util.Collections.singletonList(set));
    }

    /** Zahodí návrh: koho přidával, ten v sadě nebude. */
    public void dropProposal(String set) {
        synchronized (rosterLock) {
            List<SetRoster.Item> items = app.db.rosterItems(set), outs = new ArrayList<>();
            SetRoster.State s = SetRoster.evaluate(items);
            java.util.Set<String> lost = SetRoster.lost(items, s, IdentityStore.get(ctx).id), added = new java.util.TreeSet<>(s.proposed);
            added.removeAll(s.members);
            removeFromRoster(set, added);
            if (lost != null) for (String id : lost) outs.add(outItem(set, id, s.top));
            putItems(set, outs);
            settleRoster(set);
        }
        afterRoster(java.util.Collections.singletonList(set));
    }

    /** Toto zařízení ze sady odejde. Co už má sdílené, mu zůstane. */
    public void leaveSet(String set) {
        synchronized (rosterLock) {
            removeFromRoster(set, java.util.Collections.singleton(IdentityStore.get(ctx).id));
            settleRoster(set);
        }
        afterRoster(java.util.Collections.singletonList(set));
    }

    /** Zařízení už není moje: ze společné sestavy je hned venku. */
    private void dropFromMine(String peerId) {
        synchronized (rosterLock) {
            SetRoster.State s = SetRoster.evaluate(app.db.rosterItems(DeviceSets.MINE));
            if (!s.members.contains(peerId) && !s.proposed.contains(peerId)) return;
            removeFromRoster(DeviceSets.MINE, java.util.Collections.singleton(peerId));
            settleRoster(DeviceSets.MINE);
        }
        afterRoster(java.util.Collections.singletonList(DeviceSets.MINE));
    }

    /** Odebrání platí hned a žádné potvrzení nepotřebuje, ani toho odebraného. */
    private void removeFromRoster(String set, java.util.Collection<String> ids) {
        SetRoster.State s = SetRoster.evaluate(app.db.rosterItems(set));
        List<SetRoster.Item> outs = new ArrayList<>();
        java.util.Set<String> gone = new java.util.HashSet<>();
        for (String id : ids) if ((s.members.contains(id) || s.proposed.contains(id)) && gone.add(id)) outs.add(outItem(set, id, s.top));
        if (outs.isEmpty()) return;
        putItems(set, outs);
        if (set.equals(DeviceSets.MINE)) unmark(gone);
    }

    /** Kdo z Moje zařízení vypadl, přestane být označený i tady; vypadlo-li toto, zruší se všechna označení ze sestavy. */
    private void unmark(java.util.Set<String> ids) {
        if (ids.contains(IdentityStore.get(ctx).id)) {
            for (SetRoster.Item d : app.db.rosterItems(DeviceSets.MINE)) for (SetRoster.Device m : d.members) ids.add(m.id);
        }
        for (String id : ids) {
            if (app.db.getContact(id) == null || app.db.myDevice(id) != 1) continue;
            app.db.setMyDevice(id, false);
            pool.execute(() -> { for (Connection c : allConnections(id)) sendMyDevice(c); });
        }
    }

    // přijetí a důsledky

    private List<SetRoster.Item> rosterFor(String peerId) {
        List<SetRoster.Item> out = new ArrayList<>();
        for (String set : app.db.rosterSets()) out.addAll(rosterFor(set, peerId));
        return out;
    }

    /** Moje další zařízení zná pojmenované sady celé, i když v nich není; ostatní jen sestavy, kterých se týkají. */
    private List<SetRoster.Item> rosterFor(String set, String peerId) {
        List<SetRoster.Item> items = app.db.rosterItems(set);
        return !set.equals(DeviceSets.MINE) && ownDevice(peerId) && ownSet(set, items) ? items : SetRoster.forPeer(items, peerId);
    }

    private static void sendRoster(Connection c, List<SetRoster.Item> items) {
        if (!items.isEmpty()) c.send(Protocol.SET_ROSTER, SetRoster.encodeItems(items));
    }

    private void handleSetRoster(Connection c, byte[] payload) throws Exception {
        if (!sharesRoster(c.peerId)) return;
        SetRoster.Frame f = SetRoster.decode(payload);
        if (f.items == null) {
            if (SetRoster.sum(rosterFor(c.peerId)) != f.sum) for (String set : app.db.rosterSets()) sendRoster(c, rosterFor(set, c.peerId));
            return;
        }
        Map<String, List<SetRoster.Item>> bySet = new java.util.LinkedHashMap<>();
        for (SetRoster.Item i : f.items) if (SetRoster.verify(i)) bySet.computeIfAbsent(i.set, k -> new ArrayList<>()).add(i);
        List<String> changed = new ArrayList<>();
        for (Map.Entry<String, List<SetRoster.Item>> e : bySet.entrySet()) {
            synchronized (rosterLock) {
                if (!receiveRoster(e.getKey(), e.getValue(), c)) continue;
                settleRoster(e.getKey());
                changed.add(e.getKey());
            }
        }
        if (!changed.isEmpty()) afterRoster(changed);
    }

    /** Vezme jen to, co smí odesílatel nebo podepsaný tvrdit; true = něco nového. */
    private boolean receiveRoster(String set, List<SetRoster.Item> got, Connection c) {
        String self = IdentityStore.get(ctx).id, from = c.peerId;
        boolean mine = set.equals(DeviceSets.MINE);
        List<SetRoster.Item> old = app.db.rosterItems(set), docs = new ArrayList<>(), take = new ArrayList<>(), outs = new ArrayList<>();
        java.util.Set<String> trusted = trustedMine();
        for (SetRoster.Item i : old) if (i.type == SetRoster.DOC) docs.add(i);
        boolean foreign = !ownSet(set, old) && !ownDoc(got, trusted);
        got.sort((a, b) -> Long.compare(a.rev, b.rev));
        for (SetRoster.Item d : got) {
            if (d.type != SetRoster.DOC || !d.has(self) && !d.owns(self) && (foreign || mine)) continue;
            boolean known = false;
            for (SetRoster.Item o : docs) known |= o.hash.equals(d.hash);
            if (known) continue;
            // Sestavu cizí sady smí změnit jen její vlastník, nebo ji musel aspoň jeden potvrdit.
            boolean ok = foreign ? docs.isEmpty() || owner(docs, d.signer) : trusted.contains(d.signer) || trusted.contains(from);
            if (!ok && foreign) for (SetRoster.Item a : got) ok |= a.type == SetRoster.YES && a.hash.equals(d.hash) && owner(docs, a.signer);
            if (!ok) continue;
            docs.add(d);
            take.add(d);
        }
        for (SetRoster.Item i : got) {
            boolean owner = foreign ? owner(docs, i.signer) : trusted.contains(i.signer) || trusted.contains(from) && owner(docs, i.signer);
            boolean fits = false;
            for (SetRoster.Item d : docs) {
                if (i.type == SetRoster.YES || i.type == SetRoster.NO) fits |= d.hash.equals(i.hash) && d.has(i.signer);
                else if (i.type == SetRoster.OUT) fits |= (d.has(i.target) || i.target.equals(SetRoster.EVERYONE)) && (owner || i.signer.equals(i.target));
                else if (i.type == SetRoster.INFO) fits |= owner;
            }
            if (!fits) continue;
            take.add(i);
            if (i.type == SetRoster.OUT) outs.add(i);
        }
        java.util.Set<String> had = new java.util.HashSet<>(), fresh = new java.util.HashSet<>();
        for (SetRoster.Item o : old) if (o.type == SetRoster.OUT) had.add(o.target + "/" + o.rev);
        // Moje zařízení, které cizí členové ještě neznají: odebrání za něj potvrdí i tohle.
        if (!foreign && !mine) for (SetRoster.Item o : outs) {
            if (!o.signer.equals(o.target) && !owner(docs, o.signer) && owner(docs, self) && !had.contains(o.target + "/" + o.rev)) take.add(outItem(set, o.target, o.rev));
        }
        // Odebrané zařízení bylo dlouho mimo a drží starou sestavu: řekne se mu to.
        SetRoster.State s = SetRoster.evaluate(old);
        if (!foreign && s.valid != null) {
            boolean stale = false;
            for (SetRoster.Item i : got) stale |= i.type == SetRoster.DOC && i.rev < s.valid.rev && i.has(from);
            for (SetRoster.Item i : old) stale &= i.type != SetRoster.DOC || !i.has(from);
            if (stale) sendRoster(c, java.util.Collections.singletonList(outItem(set, from, s.valid.rev)));
        }
        if (take.isEmpty() || !putItems(set, take)) return false;
        if (mine) {
            SetRoster.State now = SetRoster.evaluate(app.db.rosterItems(set));
            for (SetRoster.Item o : outs) {
                if (!had.contains(o.target + "/" + o.rev) && !now.members.contains(o.target) && !now.proposed.contains(o.target)) fresh.add(o.target);
            }
            unmark(fresh);
        }
        return true;
    }

    private static boolean owner(List<SetRoster.Item> docs, String id) {
        for (SetRoster.Item d : docs) if (d.owns(id)) return true;
        return false;
    }

    /** Souhlas bez dotazu, kde není o čem rozhodovat, a řádky sad podle potvrzené sestavy. */
    private void settleRoster(String set) {
        String self = IdentityStore.get(ctx).id;
        boolean mine = set.equals(DeviceSets.MINE);
        List<SetRoster.Item> items = app.db.rosterItems(set);
        SetRoster.State s = SetRoster.evaluate(items);
        List<String> marked = new ArrayList<>();
        if (mine) for (Contact ct : app.db.getContacts()) if (ct.accepted() && app.db.myDevice(ct.id) == 1) marked.add(ct.id);
        if (SetRoster.autoYes(items, s, self, marked) && putItems(set, java.util.Collections.singletonList(answerItem(s.pending, true)))) {
            items = app.db.rosterItems(set);
            s = SetRoster.evaluate(items);
        }
        if (mine) {
            if (!s.members.contains(self)) return;
            Map<String, Long> before = mineSince();
            for (String id : s.members) {
                Contact ct = id.equals(self) ? null : app.db.getContact(id);
                if (ct == null || !ct.accepted() || app.db.myDevice(id) == 1) continue;
                app.db.setMyDevice(id, true);
                pool.execute(() -> { for (Connection c : allConnections(id)) sendMyDevice(c); });
            }
            keepDirectLater(before);
            return;
        }
        if (!ownSet(set, items)) return;
        List<DeviceSets.Row> raw = app.db.deviceSetRows(), rows = new ArrayList<>(), devices = new ArrayList<>();
        DeviceSets.Row live = null;
        for (DeviceSets.Row r : raw) {
            if (!r.set.equals(set) || r.deleted) continue;
            if (r.kind == DeviceSets.SET) live = r;
            else if (r.kind == DeviceSets.DEVICE) devices.add(r);
        }
        long at = nextSetTime(raw);
        if (s.ended) {
            if (live != null) rows.add(deleted(live, at));
        } else {
            java.util.Set<String> has = new java.util.HashSet<>(), outs = new java.util.HashSet<>();
            for (DeviceSets.Row r : devices) has.add(r.id);
            for (SetRoster.Item i : items) if (i.type == SetRoster.OUT) outs.add(i.target);
            if (s.valid != null) {
                if (live == null) rows.add(new DeviceSets.Row(DeviceSets.SET, set, "", rosterName(set, items, s), newer(raw, DeviceSets.SET, set, "", s.valid.at), false));
                for (SetRoster.Device m : s.valid.members) {
                    if (!s.members.contains(m.id) || has.contains(m.id)) continue;
                    Contact ct = app.db.getContact(m.id);
                    rows.add(new DeviceSets.Row(DeviceSets.DEVICE, set, m.id, m.id.equals(self) ? app.prefs.name() : ct != null ? ct.name : m.name,
                            newer(raw, DeviceSets.DEVICE, set, m.id, s.valid.at), false));
                }
            }
            for (DeviceSets.Row r : devices) if (outs.contains(r.id) && !s.members.contains(r.id) && !s.proposed.contains(r.id)) rows.add(deleted(r, at));
        }
        if (rows.isEmpty()) return;
        Map<String, Long> mineNow = mineSince();
        rows.addAll(directRows(raw, mineNow, merged(raw, rows), mineNow));
        List<DeviceSets.Row> changed = app.db.putDeviceSetRows(rows);
        pool.execute(() -> shareSetRows(changed, null));
    }

    private void keepDirectLater(Map<String, Long> before) { pool.execute(() -> keepDirect(before)); }

    /** Čas z návrhu, aby ho všechna moje zařízení zapsala stejně; dřívější smazání řádku musí přebít. */
    private static long newer(List<DeviceSets.Row> raw, char kind, String set, String id, long at) {
        for (DeviceSets.Row r : raw) if (r.kind == kind && r.set.equals(set) && r.id.equals(id)) at = Math.max(at, r.updated + 1);
        return at;
    }

    /** Pošle změněné sady všem připojeným, kterých se týkají, a upozorní na krok, který čeká tady. Volá se i z obrazovky, síť jde na pozadí. */
    private void afterRoster(List<String> sets) {
        pool.execute(() -> {
            for (Contact ct : app.db.getContacts()) {
                Connection c = sharesRoster(ct.id) ? anyConnection(ct.id) : null;
                if (c != null) for (String set : sets) sendRoster(c, rosterFor(set, ct.id));
            }
            for (RosterInfo r : rosters()) if (sets.contains(r.set)) notifyRoster(r);
            schedulePluginMerge();
        });
        Bus.post(Bus.REFRESH, null);
    }

    /** Jedno upozornění na jeden návrh: tady je potřeba potvrdit, nebo můj návrh někdo odmítl. */
    private void notifyRoster(RosterInfo r) {
        SetRoster.Item doc = SetRoster.evaluate(app.db.rosterItems(r.set)).pending;
        boolean declined = r.step == SetStep.DECLINED;
        if (doc == null || r.step != SetStep.NEEDS_ME && !(declined && doc.signer.equals(IdentityStore.get(ctx).id))) return;
        if (!app.db.noteOnce("roster:" + r.set, doc.hash + (declined ? ":no" : ""))) return;
        StringBuilder who = new StringBuilder();
        for (RosterMember m : r.members) {
            if (declined ? m.step == MemberStep.DECLINED : m.added && !m.id.equals(IdentityStore.get(ctx).id)) who.append(who.length() > 0 ? ", " : "").append(m.name);
        }
        Notifier.setStep(ctx, r.set, Lang.t("Sada {0}", r.name), declined ? Lang.t("Odmítl: {0}", who.toString())
                : who.length() > 0 ? Lang.t("Přibude: {0}. Potvrďte to v sekci Zařízení.", who.toString()) : Lang.t("Potvrďte to v sekci Zařízení."));
    }

    /** Návrhy, které vznikají samy: starší sady bez sestavy a spojení mých zařízení. */
    private void proposeMissing() {
        List<String> changed = new ArrayList<>();
        synchronized (rosterLock) {
            List<DeviceSets.Row> raw = app.db.deviceSetRows();
            for (DeviceSets.Row set : raw) {
                if (set.kind != DeviceSets.SET || set.deleted || hasDoc(app.db.rosterItems(set.set))) continue;
                List<String> ids = new ArrayList<>();
                for (DeviceSets.Row r : raw) if (r.kind == DeviceSets.DEVICE && r.set.equals(set.set) && !r.deleted) ids.add(r.id);
                if (ids.isEmpty() || !propose(set.set, set.name, ids, false, set.updated)) continue;
                settleRoster(set.set);
                changed.add(set.set);
            }
            List<SetRoster.Item> items = app.db.rosterItems(DeviceSets.MINE);
            java.util.TreeSet<String> want = SetRoster.union(items, SetRoster.evaluate(items), IdentityStore.get(ctx).id, mineSince().keySet());
            if (want != null && propose(DeviceSets.MINE, "", want, false, System.currentTimeMillis())) {
                settleRoster(DeviceSets.MINE);
                changed.add(DeviceSets.MINE);
            }
        }
        if (!changed.isEmpty()) afterRoster(changed);
    }

    /** Změna sady ze starší verze, která sestavu neumí: odebrání se podepíše, přidání navrhne. */
    private void rosterFromOldRows(List<DeviceSets.Row> changed) {
        List<String> sets = new ArrayList<>();
        synchronized (rosterLock) {
            for (DeviceSets.Row one : changed) {
                if (one.kind != DeviceSets.SET && one.kind != DeviceSets.DEVICE || sets.contains(one.set)) continue;
                List<SetRoster.Item> items = app.db.rosterItems(one.set);
                if (!hasDoc(items)) continue;
                SetRoster.State s = SetRoster.evaluate(items);
                boolean end = false;
                java.util.Set<String> gone = new java.util.HashSet<>(), add = new java.util.HashSet<>();
                for (DeviceSets.Row r : changed) {
                    if (!r.set.equals(one.set)) continue;
                    if (r.kind == DeviceSets.SET) end |= r.deleted;
                    else if (r.kind == DeviceSets.DEVICE && r.deleted) gone.add(r.id);
                    else if (r.kind == DeviceSets.DEVICE && !s.members.contains(r.id) && !s.proposed.contains(r.id)) add.add(r.id);
                }
                if (end) putItems(one.set, java.util.Collections.singletonList(outItem(one.set, SetRoster.EVERYONE, s.top)));
                else {
                    removeFromRoster(one.set, gone);
                    s = SetRoster.evaluate(app.db.rosterItems(one.set));
                    if (!add.isEmpty()) {
                        add.addAll(s.members);
                        add.addAll(s.proposed);
                        propose(one.set, rosterName(one.set, items, s), add, false, System.currentTimeMillis());
                    }
                }
                settleRoster(one.set);
                sets.add(one.set);
            }
        }
        if (!sets.isEmpty()) afterRoster(sets);
    }

    // ---------------- doplňky ----------------

    private static final long PLUGIN_MAX_AHEAD = 24L * 3600 * 1000;
    private final Object pluginLock = new Object();
    /** První verze, která umí data doplňků. */
    private static final String PLUGINS_SINCE = "0.9.10";

    /** Umí druhé zařízení doplňky? Dokud se neohlásí jeho verze, odpověď je ne. */
    public boolean supportsPlugins(String peerId) {
        return !App.versionOlder(app.db.getContactAppVersion(peerId), PLUGINS_SINCE);
    }

    /**
     * Začne sdílet prostor doplňku. Dosud místní záznamy zůstanou platné (id prostoru
     * se nemění) a členové je dostanou po přijetí pozvánky.
     */
    public Group sharePluginSpace(String spaceId, String name, List<String> contactIds) {
        if (spaceId != null) spaceId = app.db.pluginSpace(spaceId);
        name = name == null ? "" : name.trim();
        if (name.isEmpty() || spaceId == null || !spaceId.matches("[0-9a-f]{32}")) {
            throw new IllegalArgumentException(Lang.t("Neplatný prostor doplňku"));
        }
        if (app.db.getGroup(spaceId) != null) throw new IllegalStateException(Lang.t("Prostor už se sdílí"));
        if (name.length() > Protocol.MAX_GROUP_NAME) name = name.substring(0, Protocol.MAX_GROUP_NAME);
        IdentityStore.Identity id = IdentityStore.get(ctx);
        long now = System.currentTimeMillis();
        app.db.upsertGroup(new Group(spaceId, name, Crypto.random(32), id.id, app.prefs.name(),
                now, null, 0, 0, 1, now, 2));
        app.db.upsertMember(new Member(spaceId, id.id, app.prefs.name(), id.pub,
                Protocol.MEMBER_JOINED, now));
        if (contactIds != null) {
            for (String pid : contactIds) {
                Contact ct = app.db.getContact(pid);
                if (ct == null || !ct.accepted()) continue;
                app.db.upsertMember(new Member(spaceId, pid, ct.name, ct.pub,
                        Protocol.MEMBER_INVITED, now));
                sendGroupInvite(spaceId, pid);
            }
        }
        Bus.post(Bus.REFRESH, null);
        return app.db.getGroup(spaceId);
    }

    /**
     * Uloží (nebo smaže) záznam doplňku a rozešle ho členům prostoru.
     * Prostor bez skupiny je jen místní a nikam se neposílá.
     */
    public PluginRecord savePluginRecord(String spaceId, String pluginId, String collection,
                                         String key, String json, boolean deleted) {
        PluginRecord r = storePluginRecord(spaceId, pluginId, collection, key, json, deleted, false);
        Bus.post(Bus.REFRESH, null);
        return r;
    }

    /**
     * Uloží už ověřené záznamy ze souboru, stejný klíč přepíše. Shodné záznamy vynechá,
     * aby je opakované načtení znovu neposílalo. Vrací počet změněných.
     */
    public int importPluginRecords(String spaceId, String pluginId, List<com.otutom.notes.plugin.PluginImport.Row> rows) {
        int changed = 0;
        try {
            for (com.otutom.notes.plugin.PluginImport.Row x : rows) {
                if (storePluginRecord(spaceId, pluginId, x.collection, x.key, x.json, false, true) != null) changed++;
            }
        } finally {
            if (changed > 0) Bus.post(Bus.REFRESH, null);
        }
        return changed;
    }

    /** null = skipSame a uložený záznam je stejný. */
    private PluginRecord storePluginRecord(String spaceId, String pluginId, String collection,
                                           String key, String json, boolean deleted, boolean skipSame) {
        spaceId = app.db.pluginSpace(spaceId); // obrazovka otevřená před sloučením zná ještě starý prostor
        IdentityStore.Identity id = IdentityStore.get(ctx);
        Group g = app.db.getGroup(spaceId);
        if (g != null) {
            Member me = app.db.getMember(spaceId, id.id);
            if (!g.pluginSpace() || me == null || me.status != Protocol.MEMBER_JOINED) {
                throw new IllegalStateException(Lang.t("Nejste členem prostoru doplňku"));
            }
        }
        PluginRecord r;
        byte[] payload;
        try {
            synchronized (pluginLock) {
                com.otutom.notes.data.Db.PluginRow old =
                        app.db.getPluginRecord(spaceId, pluginId, collection + "/" + key);
                if (skipSame && old != null && !old.record.deleted && old.record.json.equals(json)) return null;
                long updated = Math.max(System.currentTimeMillis(),
                        old == null ? 0 : old.record.updated + 1);
                payload = PluginCodec.encode(new PluginRecord(spaceId, pluginId, collection, key,
                        json, updated, deleted, id.id, app.prefs.name()), id.priv);
                // Ukládá se přesně to, co uvidí ostatní (zkrácené jméno, UTF-8).
                PluginCodec.Data d = PluginCodec.decode(payload);
                r = d.record;
                app.db.putPluginRecord(r, PluginCodec.digest(r), d.signature);
            }
        } catch (Exception e) {
            throw new IllegalStateException(Lang.t("Záznam doplňku nelze uložit"), e);
        }
        if (g != null) {
            for (Member m : app.db.getMembers(spaceId)) {
                if (m.status != Protocol.MEMBER_JOINED || m.peerId.equals(id.id)) continue;
                sendEverywhere(m.peerId, Protocol.PLUGIN_DATA, payload);
            }
        }
        return r;
    }

    /**
     * Sdílený prostor s daty doplňku, když doplněk ukazuje jiný a ten s nikým nesdílí (nebo je prázdný).
     * Přijetím pozvánky data dorazí, ale doplněk by dál ukazoval svůj dosavadní prostor. null = nic.
     */
    public Group otherPluginSpace(String spaceId, String pluginId) {
        spaceId = app.db.pluginSpace(spaceId);
        String selfId = IdentityStore.get(ctx).id;
        if (app.db.hasPluginData(spaceId, pluginId) && app.db.getGroup(spaceId) != null) {
            for (Member m : app.db.getMembers(spaceId)) {
                if (!m.peerId.equals(selfId) && m.status == Protocol.MEMBER_JOINED) return null;
            }
        }
        for (Group g : app.db.getGroups(2)) {
            if (g.id.equals(spaceId) || app.db.pluginSpaceMerged(g.id)) continue;
            Member me = app.db.getMember(g.id, selfId);
            if (me != null && me.status == Protocol.MEMBER_JOINED && app.db.hasPluginData(g.id, pluginId)) return g;
        }
        return null;
    }

    /** Má už zařízení s tímto nějakou sadu dat doplňku? Pak se mu místní data nenabízejí jako druhá sada. */
    public boolean pluginSharedWith(String pluginId, String peerId) {
        for (Group g : app.db.getGroups(2)) {
            if (pluginPeerAllowed(g.id, peerId) && !app.db.pluginSpaceMerged(g.id) && app.db.getPluginIds(g.id).contains(pluginId)) return true;
        }
        return false;
    }

    /** Smaže data doplňku v tomto zařízení; ze sdíleného prostoru zároveň odejde, ostatním data zůstanou. */
    public void deletePluginSpace(String spaceId) {
        spaceId = app.db.pluginSpace(spaceId);
        // I sloučené prostory: jinak by se smazaná data vrátila ze zálohy.
        List<String> all = app.db.pluginSpacesIn(spaceId);
        all.add(spaceId);
        forget(all);
    }

    private boolean pluginPeerAllowed(String spaceId, String peerId) {
        Group g = app.db.getGroup(spaceId);
        if (g == null || !g.pluginSpace()) return false;
        Member me = app.db.getMember(spaceId, IdentityStore.get(ctx).id);
        Member peer = app.db.getMember(spaceId, peerId);
        return me != null && peer != null && me.status == Protocol.MEMBER_JOINED
                && peer.status == Protocol.MEMBER_JOINED;
    }

    private void syncPlugins(Connection c) {
        for (Group g : app.db.getGroups(2)) {
            if (!pluginPeerAllowed(g.id, c.peerId)) continue;
            syncPluginSpace(c, g.id);
            sendPluginVersions(c, g.id);
        }
        schedulePluginMerge();
    }

    // ---------------- stejná verze doplňku na obou stranách ----------------

    private static final int MAX_PLUGIN_VERSIONS = 50;

    /** Týká se doplněk prostoru? Cizí doplňky se protistraně neprozrazují. */
    private boolean pluginInSpace(com.otutom.notes.plugin.PluginStore.Installed p, String spaceId) {
        return p.spaceId.equals(spaceId) || app.db.getPluginIds(spaceId).contains(p.pkg.id);
    }

    private void sendPluginVersions(Connection c, String spaceId) {
        try {
            List<com.otutom.notes.plugin.PluginStore.Installed> here = new ArrayList<>();
            for (com.otutom.notes.plugin.PluginStore.Installed p : app.plugins.list()) {
                if (here.size() < MAX_PLUGIN_VERSIONS && pluginInSpace(p, spaceId)) here.add(p);
            }
            if (here.isEmpty()) return;
            Wire.BufOut b = new Wire.BufOut(0).u8(1).str(spaceId, 64).u16(here.size());
            for (com.otutom.notes.plugin.PluginStore.Installed p : here) {
                b.str(p.pkg.id, Protocol.MAX_PLUGIN_ID).str(p.pkg.version, 32);
            }
            c.send(Protocol.PLUGIN_VERSIONS, dropType(b.finish()));
        } catch (Throwable t) {
            LogStore.warn(TAG, "verze doplňků", t);
        }
    }

    /** Po instalaci nebo aktualizaci doplňku: ať si o novější verzi řeknou i ostatní. */
    public void announcePlugins() {
        schedulePluginMerge();
        pool.execute(() -> {
            for (Group g : app.db.getGroups(2)) {
                for (Member m : app.db.getMembers(g.id)) {
                    if (!pluginPeerAllowed(g.id, m.peerId)) continue;
                    Connection c = anyConnection(m.peerId);
                    if (c != null) sendPluginVersions(c, g.id);
                }
            }
        });
    }

    private void handlePluginVersions(Connection c, byte[] payload) throws Exception {
        Wire.BufIn in = new Wire.BufIn(payload);
        if (in.u8() != 1) return;
        String spaceId = in.str(64);
        int n = in.u16();
        if (n > MAX_PLUGIN_VERSIONS || !pluginPeerAllowed(spaceId, c.peerId)) return;
        for (int i = 0; i < n; i++) {
            String id = in.str(Protocol.MAX_PLUGIN_ID), version = in.str(32);
            com.otutom.notes.plugin.PluginStore.Installed mine = app.plugins.get(id);
            if (mine != null && com.otutom.notes.plugin.PluginPackage.compareVersions(mine.pkg.version, version) >= 0) continue;
            c.send(Protocol.PLUGIN_WANT, dropType(new Wire.BufOut(0).u8(1).str(spaceId, 64)
                    .str(id, Protocol.MAX_PLUGIN_ID).str(mine == null ? "" : mine.pkg.version, 32).finish()));
        }
    }

    private void handlePluginWant(Connection c, byte[] payload) throws Exception {
        Wire.BufIn in = new Wire.BufIn(payload);
        if (in.u8() != 1) return;
        String spaceId = in.str(64), id = in.str(Protocol.MAX_PLUGIN_ID), theirs = in.str(32);
        in.requireEnd();
        if (!pluginPeerAllowed(spaceId, c.peerId)) return;
        com.otutom.notes.plugin.PluginStore.Installed p = app.plugins.get(id);
        if (p == null || !pluginInSpace(p, spaceId)) return;
        if (!theirs.isEmpty() && com.otutom.notes.plugin.PluginPackage.compareVersions(theirs, p.pkg.version) >= 0) return;
        String peerId = c.peerId;
        // Jednou pro každou verzi: kdo doplněk nechce, nedostává ho při každém spojení znovu.
        synchronized (pluginLock) {
            String key = "plugin_sent:" + peerId + ":" + id + ":" + p.pkg.version;
            if (app.prefs.flag(key)) return;
            app.prefs.setFlag(key);
        }
        LogStore.log(TAG, "doplněk " + id + ": " + NetInfo.shortId(peerId) + " má "
                + (theirs.isEmpty() ? "nic" : theirs) + ", posílám " + p.pkg.version);
        pool.execute(() -> {
            try {
                File tmp = File.createTempFile("notesotutom-plugin-", ".tmp", ctx.getCacheDir());
                try (FileOutputStream out = new FileOutputStream(tmp)) {
                    out.write(app.plugins.packageBytes(id));
                }
                sendText(peerId, ctx.getString(R.string.plugin_sent_message, p.pkg.name, p.pkg.version), null,
                        new PreparedAttachment(tmp, p.pkg.name.replaceAll("[\\\\/:*?\"<>|]", "_") + " " + p.pkg.version
                                + com.otutom.notes.plugin.PluginPackage.EXTENSION, "application/octet-stream", tmp.length()));
            } catch (Throwable t) {
                LogStore.warn(TAG, "odeslání doplňku", t);
            }
        });
    }

    /** Pošle přehled známých verzí; protistrana doplní novější a o chybějící si řekne. */
    private void syncPluginSpace(Connection c, String spaceId) {
        try {
            for (String plugin : app.db.getPluginIds(spaceId)) {
                String after = "";
                while (true) {
                    List<com.otutom.notes.data.Db.PluginRow> page = app.db.getPluginPage(
                            spaceId, plugin, after, Protocol.MAX_PLUGIN_SYNC);
                    boolean last = page.size() < Protocol.MAX_PLUGIN_SYNC;
                    String until = last ? "" : page.get(page.size() - 1).record.position();
                    if (!sendPluginSync(c, spaceId, plugin, after, until, page) || last) break;
                    after = until;
                }
            }
        } catch (Throwable t) {
            LogStore.warn(TAG, "sync doplňků", t);
        }
    }

    private boolean sendPluginSync(Connection c, String spaceId, String plugin, String after, String until,
                                   List<com.otutom.notes.data.Db.PluginRow> rows) throws Exception {
        List<PluginCodec.Known> known = new ArrayList<>();
        for (com.otutom.notes.data.Db.PluginRow r : rows) {
            known.add(new PluginCodec.Known(r.record.position(), r.record.updated, r.digest));
        }
        return c.send(Protocol.PLUGIN_SYNC_REQUEST, PluginCodec.encodeSync(
                new PluginCodec.Sync(spaceId, plugin, after, until, known)));
    }

    private void handlePluginSync(Connection c, byte[] payload) throws Exception {
        PluginCodec.Sync s = PluginCodec.decodeSync(payload);
        Member peer = app.db.getMember(s.spaceId, c.peerId);
        if (peer != null && peer.status == Protocol.MEMBER_LEFT) {
            noticeLeftMember(s.spaceId, c.peerId);
            return;
        }
        if (!pluginPeerAllowed(s.spaceId, c.peerId)) return;
        Map<String, PluginCodec.Known> missing = new HashMap<>();
        for (PluginCodec.Known k : s.known) missing.put(k.position, k);
        List<PluginCodec.Known> mine = new ArrayList<>();
        boolean want = false;
        boolean whole = true;
        String after = s.after;
        read:
        while (true) {
            List<com.otutom.notes.data.Db.PluginRow> page = app.db.getPluginPage(
                    s.spaceId, s.pluginId, after, Protocol.MAX_PLUGIN_SYNC);
            for (com.otutom.notes.data.Db.PluginRow r : page) {
                String pos = r.record.position();
                if (!s.covers(pos)) break read;
                if (mine.size() < Protocol.MAX_PLUGIN_SYNC) {
                    mine.add(new PluginCodec.Known(pos, r.record.updated, r.digest));
                } else {
                    whole = false;
                }
                PluginCodec.Known k = missing.remove(pos);
                int cmp = k == null ? 1
                        : PluginCodec.compare(r.record.updated, r.digest, k.updated, k.digest);
                if (cmp > 0 && !c.send(Protocol.PLUGIN_DATA,
                        PluginCodec.encodePayload(r.record, r.signature))) return;
                if (cmp < 0) want = true;
            }
            if (page.size() < Protocol.MAX_PLUGIN_SYNC) break;
            after = page.get(page.size() - 1).record.position();
        }
        // Protistrana má něco novějšího: pošleme jí svůj stav téhož úseku.
        // Ta už novější data od nás nečeká (odešla výše), takže výměna skončí.
        if (want || !missing.isEmpty()) {
            String until = whole ? s.until : mine.get(mine.size() - 1).position;
            c.send(Protocol.PLUGIN_SYNC_REQUEST, PluginCodec.encodeSync(
                    new PluginCodec.Sync(s.spaceId, s.pluginId, s.after, until, mine)));
            if (!whole) syncPluginSpace(c, s.spaceId);
        }
    }

    private void handlePluginData(Connection c, byte[] payload) throws Exception {
        PluginCodec.Data d = PluginCodec.decode(payload);
        PluginRecord r = d.record;
        if (!pluginPeerAllowed(r.spaceId, c.peerId)) return;
        // Záznamy člena, který odešel, platí dál – předává je některý ze zbylých členů.
        Member author = app.db.getMember(r.spaceId, r.authorId);
        if (author == null || author.pub == null || author.status == Protocol.MEMBER_INVITED) return;
        if (!PluginCodec.verify(d, Crypto.decodePublic(author.pub))) {
            LogStore.log(TAG, "neplatný podpis záznamu doplňku od " + NetInfo.shortId(c.peerId));
            return;
        }
        // Čas daleko v budoucnosti by navždy přebil všechny další úpravy.
        if (r.updated > System.currentTimeMillis() + PLUGIN_MAX_AHEAD) {
            LogStore.log(TAG, "záznam doplňku s časem v budoucnosti od " + NetInfo.shortId(c.peerId));
            return;
        }
        boolean changed;
        synchronized (pluginLock) {
            changed = app.db.putPluginRecord(r, PluginCodec.digest(r), d.signature);
            if (changed && r.pluginId.equals(com.otutom.notes.tasks.Task.PLUGIN)) com.otutom.notes.service.TaskReminders.changed(ctx);
        }
        if (!changed) return;
        if (!settledSpaces.contains(r.spaceId)) schedulePluginMerge();
        Bus.post(Bus.REFRESH, null);
    }

    // ---------------- slučování prostorů: jeden společný prostor doplňku mezi mými zařízeními (0.9.43) i se stejnými členy (0.9.45) ----------------

    /** První verze, která prostory slučuje. Dokud ji nemají všechna zařízení prostoru, nic se nemění. */
    private static final String PLUGIN_MERGE_SINCE = "0.9.43";
    /** První verze, která slučuje i prostory s ostatními, když v nich jsou titíž členové. */
    private static final String PLUGIN_MERGE_ANY_SINCE = "0.9.45";
    private static final long PLUGIN_MERGE_DELAY_MS = 1500;
    /** Příznak: do sdíleného prostoru se převedla i zdejší data, po odebrání tu proto zůstane kopie. */
    private static final String OWN_DATA_IN = "plugin_own_in:";
    private final Object mergeLock = new Object();
    private final java.util.concurrent.atomic.AtomicBoolean mergePlanned = new java.util.concurrent.atomic.AtomicBoolean();
    /** Prostory, u kterých nová data slučování nevyžadují (společné a cizí). */
    private volatile java.util.Set<String> settledSpaces = new java.util.HashSet<>();

    /** Moje zařízení: označili jsme se navzájem. */
    private boolean ownDevice(String peerId) {
        Contact ct = app.db.getContact(peerId);
        return ct != null && ct.accepted() && app.db.myDevice(peerId) == 1 && app.db.markedByPeer(peerId);
    }

    /** Naplánuje kontrolu prostorů; víc podnětů za sebou proběhne jednou. */
    private void schedulePluginMerge() {
        if (!mergePlanned.compareAndSet(false, true)) return;
        handler.postDelayed(() -> {
            mergePlanned.set(false);
            if (!running) return;
            pool.execute(() -> {
                try {
                    applyDeviceSets();
                } catch (Throwable t) {
                    LogStore.warn(TAG, "sady zařízení", t);
                }
                try {
                    mergePluginSpaces();
                } catch (Throwable t) {
                    LogStore.warn(TAG, "slučování doplňků", t);
                }
            });
        }, PLUGIN_MERGE_DELAY_MS);
    }

    private static final class SharedSpace {
        final Group group;
        final List<String> plugins;
        final List<Member> others = new ArrayList<>();

        SharedSpace(Group group, List<String> plugins) {
            this.group = group;
            this.plugins = plugins;
        }
    }

    /** Každý doplněk převede do jednoho prostoru mezi mými zařízeními a do jednoho s každou stejnou skupinou členů. Jde opakovat. */
    private void mergePluginSpaces() throws Exception {
        java.util.Set<String> changed = new java.util.LinkedHashSet<>();
        List<TagSync.Row> tags = new ArrayList<>();
        synchronized (mergeLock) {
            String selfId = IdentityStore.get(ctx).id;
            Map<String, com.otutom.notes.plugin.PluginStore.Installed> installed = new HashMap<>();
            for (com.otutom.notes.plugin.PluginStore.Installed p : app.plugins.list()) {
                if (p.pkg.permissions.contains("data")) installed.put(p.pkg.id, p);
            }
            java.util.TreeSet<String> plugins = new java.util.TreeSet<>(installed.keySet());
            List<SharedSpace> spaces = new ArrayList<>();
            for (Group g : app.db.getGroups(2)) {
                Member me = app.db.getMember(g.id, selfId);
                if (me == null || me.status != Protocol.MEMBER_JOINED) continue;
                SharedSpace s = new SharedSpace(g, app.db.getPluginIds(g.id));
                for (Member m : app.db.getActiveMembers(g.id)) if (!m.peerId.equals(selfId)) s.others.add(m);
                spaces.add(s);
                plugins.addAll(s.plugins);
            }
            // Úkoly ne: každý projekt je samostatný prostor schválně.
            plugins.remove(com.otutom.notes.tasks.Task.PLUGIN);
            for (String plugin : plugins) {
                com.otutom.notes.plugin.PluginStore.Installed p = installed.get(plugin);
                String current = p == null ? null : app.db.pluginSpace(p.spaceId);
                List<PluginSpaces.Space> infos = new ArrayList<>();
                for (SharedSpace s : spaces) {
                    // Přijatý prostor, kam data teprve dorazí, se pozná podle názvu doplňku.
                    if (!s.group.id.equals(current) && !s.plugins.contains(plugin)
                            && !(s.plugins.isEmpty() && p != null && p.pkg.name.equals(s.group.name))) continue;
                    List<PluginSpaces.Peer> peers = new ArrayList<>();
                    for (Member m : s.others) {
                        String version = app.db.getContactAppVersion(m.peerId);
                        peers.add(new PluginSpaces.Peer(m.peerId, m.status == Protocol.MEMBER_JOINED, ownDevice(m.peerId),
                                !App.versionOlder(version, PLUGIN_MERGE_SINCE), !App.versionOlder(version, PLUGIN_MERGE_ANY_SINCE)));
                    }
                    infos.add(new PluginSpaces.Space(s.group.id, peers));
                }
                for (PluginSpaces.Merge x : PluginSpaces.plan(current, infos)) {
                    for (String source : x.sources) {
                        if (movePluginData(source, x.target, plugin, tags) > 0) changed.add(x.target);
                        // Moje zařízení, které zná jen slučovaný prostor, patří do společného také. Kdo z něj odešel nebo byl odebrán, se nezve.
                        for (SharedSpace s : spaces) {
                            if (!s.group.id.equals(source)) continue;
                            for (Member m : s.others) if (app.db.getMember(x.target, m.peerId) == null) inviteToGroup(x.target, m.peerId, false);
                        }
                    }
                }
                if (p != null && app.db.pluginSpaceMerged(p.spaceId)) app.plugins.setSpace(plugin, app.db.pluginSpace(p.spaceId));
            }
            java.util.Set<String> settled = new java.util.HashSet<>();
            for (SharedSpace s : spaces) if (!s.plugins.isEmpty() && !app.db.pluginSpaceMerged(s.group.id)) settled.add(s.group.id);
            settledSpaces = settled;
        }
        sendMerged(changed, tags);
    }

    /** Až mimo zámek: odesílání může čekat na protistranu, která právě slučuje také. */
    private void sendMerged(java.util.Collection<String> spaces, List<TagSync.Row> tags) {
        for (String space : spaces) {
            for (Member m : app.db.getMembers(space)) {
                Connection c = pluginPeerAllowed(space, m.peerId) ? anyConnection(m.peerId) : null;
                if (c != null) syncPluginSpace(c, space);
            }
        }
        if (!tags.isEmpty()) shareTags(tags, null);
        if (!spaces.isEmpty() || !tags.isEmpty()) Bus.post(Bus.REFRESH, null);
    }

    /**
     * Přidá data doplňku ze source do target: u stejného klíče platí novější, přepsaný záznam se odloží do zálohy.
     * Source zůstane celý, jen se přestane ukazovat. Čas a autor se zachovají, podepisuje toto zařízení. Vrací počet převedených.
     */
    private int movePluginData(String source, String target, String plugin, List<TagSync.Row> tags) throws Exception {
        IdentityStore.Identity id = IdentityStore.get(ctx);
        int moved = 0;
        synchronized (pluginLock) {
            for (com.otutom.notes.data.Db.PluginRow row : app.db.newerPluginRows(source, target, plugin)) {
                PluginRecord r = row.record;
                com.otutom.notes.data.Db.PluginRow old = app.db.getPluginRecord(target, plugin, r.position());
                if (old != null && !old.record.deleted && !old.record.json.equals(r.json)) app.db.backupPluginRecord(old.record);
                PluginCodec.Data d = PluginCodec.decode(PluginCodec.encode(new PluginRecord(target, plugin, r.collection, r.key,
                        r.json, r.updated, r.deleted, id.id, r.authorName), id.priv));
                if (app.db.putPluginRecord(d.record, PluginCodec.digest(d.record), d.signature)) moved++;
            }
            List<TagSync.Row> rows = new ArrayList<>();
            for (TagSync.Row t : app.db.pluginTagState(source, plugin)) {
                rows.add(new TagSync.Row(TagSync.PLUGIN, target + t.id.substring(32), t.tag, "", t.updated, t.deleted));
            }
            tags.addAll(app.db.applyTags(rows));
            app.db.setPluginMerged(source, target);
            if (app.db.getGroup(target) != null) app.prefs.setFlag(OWN_DATA_IN + target);
        }
        if (moved > 0) {
            LogStore.log(TAG, "doplněk " + plugin + ": " + NetInfo.shortId(source) + " → " + NetInfo.shortId(target) + ", převedeno " + moved);
        }
        return moved;
    }

    /** Uživatel souhlasil: dosavadní data doplňku se sloučí se sdíleným prostorem a doplněk ho začne používat. */
    public void joinPluginSpace(String pluginId, String spaceId) throws java.io.IOException {
        List<TagSync.Row> tags = new ArrayList<>();
        synchronized (mergeLock) {
            com.otutom.notes.plugin.PluginStore.Installed p = app.plugins.get(pluginId);
            if (p == null) throw new java.io.IOException(Lang.t("Doplněk není nainstalovaný"));
            String current = app.db.pluginSpace(p.spaceId);
            try {
                if (!current.equals(spaceId)) movePluginData(current, spaceId, pluginId, tags);
            } catch (Exception e) {
                throw new java.io.IOException(Lang.t("Data doplňku se nepodařilo sloučit"), e);
            }
            app.plugins.setSpace(pluginId, spaceId);
        }
        // Volá se i z obrazovky, síť patří na pozadí.
        pool.execute(() -> sendMerged(java.util.Collections.singletonList(spaceId), tags));
        schedulePluginMerge();
    }

    /**
     * Pozvánka od mého zařízení se přijme sama, když je do prostoru doplňku jen mezi mými zařízeními, nebo do čehokoli,
     * co tomuto zařízení dává sada. false = nabídnout v chatu
     * (je tam někdo cizí, nebo ji uživatel už odmítl či z prostoru odešel).
     */
    private boolean acceptOwnPluginInvite(Connection c, Codec.InviteData data, byte[] payload) {
        if (!ownDevice(c.peerId)) return false;
        if (!setGivesMe(resolve(app.db.deviceSetRows()), data.group.id)) {
            if (!data.group.pluginSpace()) return false;
            String selfId = IdentityStore.get(ctx).id;
            for (Member m : data.members) {
                if (!m.peerId.equals(selfId) && m.status != Protocol.MEMBER_LEFT && !ownDevice(m.peerId)) return false;
            }
        }
        com.otutom.notes.data.Db.GroupInvite old = app.db.getGroupInvite(data.group.id);
        if (old != null && (old.state == INVITE_DECLINED || old.state == INVITE_ACCEPTED && data.updated <= old.updated)) return false;
        app.db.putGroupInvite(data.group.id, c.peerId, old == null ? "" : old.msgId, data.group.name, data.group.kind, payload, data.updated);
        app.db.setGroupInviteState(data.group.id, INVITE_ACCEPTED);
        LogStore.log(TAG, "pozvánka " + NetInfo.shortId(data.group.id) + " od mého zařízení přijata");
        applyGroupInvite(data, c);
        return true;
    }

    /**
     * Někdo nás odebral. Data skupiny zmizí, ale když doplněk odebralo jiné moje zařízení nebo se do prostoru sloučila i zdejší data,
     * zůstane tu jejich samostatná kopie: jsou v nich i záznamy, které vznikly tady.
     */
    private void dropGroup(Group g, String byPeer) throws Exception {
        if (!g.pluginSpace()) {
            app.db.deleteGroup(g.id);
            return;
        }
        List<TagSync.Row> tags = new ArrayList<>();
        List<String> merged;
        synchronized (mergeLock) {
            merged = app.db.pluginSpacesIn(g.id);
            String copy = null;
            if (byPeer != null && (app.db.myDevice(byPeer) == 1 || app.prefs.flag(OWN_DATA_IN + g.id)) && !app.db.pluginSpaceMerged(g.id)) {
                for (String plugin : app.db.getPluginIds(g.id)) {
                    com.otutom.notes.plugin.PluginStore.Installed p = app.plugins.get(plugin);
                    if (p == null || !app.db.pluginSpace(p.spaceId).equals(g.id)) continue;
                    copy = randomId();
                    movePluginData(g.id, copy, plugin, tags);
                    app.plugins.setSpace(plugin, copy);
                }
            }
            app.db.deleteGroup(g.id);
            if (copy != null) app.db.setPluginMerged(g.id, copy); // otevřená obrazovka zná ještě starý prostor
        }
        forget(merged);
        if (!tags.isEmpty()) shareTags(tags, null);
    }

    /** Smaže prostory v tomto zařízení; ze sdílených zároveň odejde. */
    private void forget(List<String> spaces) {
        for (String s : spaces) {
            if (app.db.getGroup(s) != null) leaveGroup(s);
            else app.db.deleteGroup(s);
        }
    }

    /** Stáhne soubor vložený do poznámky od kteréhokoli člena sešitu. */
    public void requestNoteAttachment(String attachmentId, String notebookId) {
        if (attachmentId == null || AttachmentStore.exists(ctx, attachmentId)) return;
        Group g = app.db.getGroup(notebookId);
        if (g == null) return;
        String selfId = IdentityStore.get(ctx).id;
        long now = System.currentTimeMillis();
        // Přenos běží – další žádost by spustila souběžný proud.
        if (transferActive(noteTransfers.get(attachmentId))) return;
        // Žádá se jeden člen po druhém: kdyby poslali všichni najednou,
        // bloky by se v souboru smíchaly. Člen, který soubor nemá, se
        // na 10 minut přeskočí (handleNoteFileError).
        for (Member m : app.db.getMembers(notebookId)) {
            if (m.status != Protocol.MEMBER_JOINED || m.peerId.equals(selfId)) continue;
            Connection c = bestConnection(m.peerId);
            if (c == null) {
                ensureConnected(m.peerId);
                continue;
            }
            String key = attachmentId + ":" + m.peerId;
            Long last = noteFileRequests.get(key);
            if (last != null && now - last < 20_000) continue;
            noteFileRequests.put(key, now);
            Wire.BufOut b = new Wire.BufOut(0).u8(1).str(attachmentId, 64);
            if (c.send(Protocol.NOTE_FILE_REQUEST, dropType(b.finish()))) break;
        }
    }

    private void handleNoteFileRequest(Connection c, byte[] payload) throws Exception {
        Wire.BufIn in = new Wire.BufIn(payload);
        int ver = in.u8();
        if (ver != 1) throw new IOException("note file request");
        String attId = in.str(64);
        in.requireEnd();
        if (!attId.matches("[0-9a-f]{32}")) throw new IOException("att id");
        Contact ct = app.db.getContact(c.peerId);
        if (ct == null || !ct.accepted()) return;
        // Přílohu poznámky smí stáhnout jen člen společného sešitu, který
        // má poznámku s odkazem na tuto přílohu.
        if (!noteAttachmentSharedWith(c.peerId, attId)) {
            sendNoteFileError(c, attId, "denied");
            return;
        }
        File f = AttachmentStore.fileFor(ctx, attId);
        if (!f.isFile()) {
            sendNoteFileError(c, attId, "missing");
            return;
        }
        String streamKey = "n:" + attId + ":" + c.peerId;
        if (!outgoingStreams.add(streamKey)) return;
        pool.execute(() -> {
            try {
                streamNoteFile(c, attId, f);
            } finally {
                outgoingStreams.remove(streamKey);
            }
        });
    }

    private boolean noteAttachmentSharedWith(String peerId, String attId) {
        String token = "[[o|" + attId + "|";
        String selfId = IdentityStore.get(ctx).id;
        for (Group g : app.db.getGroups(1)) {
            Member me = app.db.getMember(g.id, selfId);
            Member peer = app.db.getMember(g.id, peerId);
            if (me == null || peer == null || me.status != Protocol.MEMBER_JOINED
                    || peer.status != Protocol.MEMBER_JOINED) continue;
            for (Note n : app.db.getAllNotes(g.id, Protocol.MAX_NOTE_SYNC_IDS)) {
                if (n.content != null && n.content.contains(token)) return true;
            }
        }
        return false;
    }

    private void streamNoteFile(Connection c, String attId, File f) {
        try (FileInputStream in = new FileInputStream(f)) {
            MessageDigest digest = MessageDigest.getInstance("SHA-256");
            byte[] buf = new byte[Protocol.FILE_CHUNK_SIZE];
            int seq = 0;
            int n;
            while ((n = in.read(buf)) > 0) {
                digest.update(buf, 0, n);
                byte[] chunk = new byte[n];
                System.arraycopy(buf, 0, chunk, 0, n);
                Wire.BufOut b = new Wire.BufOut(0).str(attId, 64).i32(seq++).bytes(chunk);
                if (!c.send(Protocol.NOTE_FILE_CHUNK, dropType(b.finish()))
                        || !c.awaitWritable(STREAM_WINDOW, 60_000)) return;
            }
            String hash = Crypto.hex(digest.digest());
            Wire.BufOut end = new Wire.BufOut(0).str(attId, 64).str(hash, 128);
            c.send(Protocol.NOTE_FILE_END, dropType(end.finish()));
        } catch (Throwable t) {
            sendNoteFileError(c, attId, "send failed");
        }
    }

    private void handleNoteFileChunk(Connection c, byte[] payload) throws Exception {
        Wire.BufIn in = new Wire.BufIn(payload);
        String attId = in.str(64);
        int seq = in.i32();
        byte[] chunk = in.bytes(Protocol.FILE_CHUNK_SIZE + 1024);
        in.requireEnd();
        Contact ct = app.db.getContact(c.peerId);
        if (ct == null || !ct.accepted()) return;
        if (!attId.matches("[0-9a-f]{32}")) throw new IOException("att id");
        // Jen soubor, o který jsme si u tohoto zařízení řekli.
        if (!noteFileRequests.containsKey(attId + ":" + c.peerId)) return;
        Transfer t = acceptChunk(noteTransfers, attId, c.peerId, seq, "vatra-note-");
        if (t == null) return;
        t.attachmentId = attId;
        t.size += chunk.length;
        if (t.size > Protocol.MAX_ATTACHMENT) {
            abortNoteTransfer(attId);
            sendNoteFileError(c, attId, "too large");
            return;
        }
        t.out.write(chunk);
        t.digest.update(chunk);
    }

    private void handleNoteFileEnd(Connection c, byte[] payload) throws Exception {
        Wire.BufIn in = new Wire.BufIn(payload);
        String attId = in.str(64);
        String hash = in.str(128);
        in.requireEnd();
        Transfer cur = noteTransfers.get(attId);
        if (cur != null && !c.peerId.equals(cur.peer)) return;
        Transfer t = noteTransfers.remove(attId);
        if (t == null) return;
        try {
            t.out.flush();
            t.out.close();
            String actual = Crypto.hex(t.digest.digest());
            if (!actual.equalsIgnoreCase(hash)) {
                t.temp.delete();
                return;
            }
            AttachmentStore.moveIntoPlace(ctx, attId, t.temp);
            Bus.post(Bus.TRANSFER, attId);
            Bus.post(Bus.REFRESH, null);
            Ui_toastFileSaved();
        } catch (Throwable e) {
            t.temp.delete();
        }
    }

    private void handleNoteFileError(Connection c, byte[] payload) throws Exception {
        Wire.BufIn in = new Wire.BufIn(payload);
        String attId = in.str(64);
        String reason = in.str(128);
        in.requireEnd();
        // Tenhle člen soubor nemá (nebo ho nesmí dát): příště zkusit jiného.
        if ("missing".equals(reason) || "denied".equals(reason)) {
            noteFileRequests.put(attId + ":" + c.peerId, System.currentTimeMillis() + 10 * 60_000L);
        }
        Transfer cur = noteTransfers.get(attId);
        if (cur != null && !c.peerId.equals(cur.peer)) return;
        abortNoteTransfer(attId);
    }

    private void abortNoteTransfer(String attId) {
        Transfer t = noteTransfers.remove(attId);
        if (t != null) {
            try { if (t.out != null) t.out.close(); } catch (Throwable ignored) {}
            if (t.temp != null) t.temp.delete();
        }
    }

    private void sendNoteFileError(Connection c, String attId, String reason) {
        Wire.BufOut b = new Wire.BufOut(0).str(attId == null ? "" : attId, 64)
                .str(reason, 128);
        c.send(Protocol.NOTE_FILE_ERROR, dropType(b.finish()));
    }

    private void Ui_toastFileSaved() {
        Bus.toast(ctx.getString(R.string.attachment_saved));
    }

    // ------------------------------------------------------------------ verze aplikace

    private void sendAppInfo(Connection c) {
        try {
            String v = App.versionName(ctx);
            int code = App.versionCode(ctx);
            Wire.BufOut b = new Wire.BufOut(0).u8(1).str(v, 32).i32(code);
            c.send(Protocol.APP_INFO, dropType(b.finish()));
        } catch (Throwable ignored) {
        }
    }

    private void handleAppInfo(Connection c, byte[] payload) throws Exception {
        Wire.BufIn in = new Wire.BufIn(payload);
        int ver = in.u8();
        if (ver != 1) return;
        String version = in.str(32);
        in.i32();
        in.requireEnd();
        if (version.isEmpty()) return;
        boolean knewPlugins = supportsPlugins(c.peerId);
        app.db.setContactAppVersion(c.peerId, version);
        if (!knewPlugins && supportsPlugins(c.peerId)) {
            for (Group g : app.db.getGroups(2)) {
                Member m = app.db.getMember(g.id, c.peerId);
                if (m != null && m.status == Protocol.MEMBER_INVITED) sendGroupInvite(g.id, c.peerId);
            }
        }
        sendMyDevice(c);
        schedulePluginMerge();
        newVersion(c.peerId, version);
        Bus.post(Bus.REFRESH, null);
    }

    /** Web s instalačními soubory pro všechny platformy. */
    public static final String WEB_URL = "https://notes.otutom.com/";

    /** Od téhle verze si Android na novější verzi upozorní sám, podle toho, odkud je nainstalovaný. */
    private static final String SELF_NOTICE_SINCE = "0.9.52";

    /** Porovná verze: novější u druhého ohlásí tady, starší Windows a starší Android dostanou jednou zprávu s odkazem na web. */
    private void newVersion(String peerId, String peerVersion) {
        String mine = App.versionName(ctx);
        Contact ct = app.db.getContact(peerId);
        if (ct == null || !ct.accepted()) return;
        if (App.versionOlder(mine, peerVersion)) {
            String v = baseVersion(peerVersion), known = app.newerVersion();
            if (known != null && !App.versionOlder(known, v)) return;
            app.prefs.raw().edit().putString("newer_version", v).apply();
            LogStore.log(TAG, "aktualizace: " + NetInfo.shortId(peerId) + " má novější " + v);
            Notifier.update(ctx, v);
            return;
        }
        if (!App.versionOlder(peerVersion, mine)) return;
        if (!peerVersion.toLowerCase(java.util.Locale.ROOT).contains("-win") && !App.versionOlder(peerVersion, SELF_NOTICE_SINCE)) return;
        String key = "update_note:" + peerId + ":" + mine;
        if (app.prefs.flag(key)) return;
        app.prefs.setFlag(key);
        LogStore.log(TAG, "aktualizace: " + NetInfo.shortId(peerId) + " má " + peerVersion + ", posílám odkaz na verzi " + baseVersion(mine));
        pool.execute(() -> {
            try {
                sendText(peerId, Lang.t("Je k dispozici nová verze Notes OtuTom {0} (Windows i Android): {1}", baseVersion(mine), WEB_URL), null, null);
            } catch (Throwable t) {
                LogStore.warn(TAG, "upozornění na novou verzi", t);
            }
        });
    }

    private static String baseVersion(String v) { return v.contains("-") ? v.substring(0, v.indexOf('-')) : v; }

    // ------------------------------------------------------------------ soubory

    /** Aktuální průběh přenosu přílohy pro jednu zprávu. */
    public static final class TransferProgress {
        public final String messageId;
        public final long done;
        public final long total;
        public final boolean incoming;
        public final String transport;
        public final long updatedAt;
        /** Zařízení na druhé straně přenosu (u odchozího příjemce). */
        public final String peerId;

        TransferProgress(String messageId, long done, long total, boolean incoming,
                         String transport, long updatedAt, String peerId) {
            this.peerId = peerId;
            this.messageId = messageId;
            this.done = done;
            this.total = total;
            this.incoming = incoming;
            this.transport = transport;
            this.updatedAt = updatedAt;
        }

        public int percent() {
            if (total <= 0) return 0;
            long p = done * 100L / total;
            return (int) Math.max(0, Math.min(100, p));
        }
    }

    /** Průběh přenosu přílohy, nebo null když se právě nic nepřenáší. */
    public TransferProgress transferProgress(String messageId) {
        return messageId == null ? null : transferProgress.get(messageId);
    }

    private void postTransferProgress(Message m, long done, long total,
                                      boolean incoming, String transport) {
        postTransferProgress(m, done, total, incoming, transport, null);
    }

    private void postTransferProgress(Message m, long done, long total,
                                      boolean incoming, String transport, String peerId) {
        if (m == null) return;
        long now = System.currentTimeMillis();
        TransferProgress p = new TransferProgress(m.id, done, total, incoming,
                transport, now, peerId);
        transferProgress.put(m.id, p);
        if (!incoming && peerId != null) outgoingProgress.put(m.id + ":" + peerId, p);
        Bus.post(Bus.TRANSFER, m.conversationKey());
    }

    /** Běžící odchozí přenosy příloh (pro Frontu), nejstarší zpráva první. */
    public java.util.List<TransferProgress> outgoingTransfers() {
        long now = System.currentTimeMillis();
        java.util.List<TransferProgress> out = new java.util.ArrayList<>();
        for (Map.Entry<String, TransferProgress> e : outgoingProgress.entrySet()) {
            // Proud bez zprávy o průběhu přes 2 min = spadlé spojení.
            if (now - e.getValue().updatedAt > 120_000) outgoingProgress.remove(e.getKey());
            else out.add(e.getValue());
        }
        return out;
    }

    private void clearOutgoingProgress(String messageId, String peerId) {
        if (outgoingProgress.remove(messageId + ":" + peerId) != null) {
            Bus.post(Bus.TRANSFER, null);
        }
    }

    private void clearTransferProgress(String messageId) {
        if (messageId == null) return;
        if (transferProgress.remove(messageId) != null) {
            Message m = app.db.getMessage(messageId);
            Bus.post(Bus.TRANSFER, m == null ? null : m.conversationKey());
        }
    }

    private static final class Transfer {
        File temp;
        FileOutputStream out;
        long size;
        long expected;
        String attachmentId;
        MessageDigest digest;
        long lastProgress;
        /** Odesílatel proudu – bloky od jiného zařízení se do souboru nemíchají. */
        String peer;
        int nextSeq;
        long lastChunk;
    }

    /** Přenos, který před chvílí dostal blok, ještě běží (BLE: 1 MB ~ minuta). */
    private static boolean transferActive(Transfer t) {
        return t != null && System.currentTimeMillis() - t.lastChunk < 30_000;
    }

    /**
     * Přijme blok do přenosu. Proud začíná blokem 0 (nový proud nahradí
     * starý), bloky musí jít po sobě a jen od jednoho odesílatele; jiné se
     * zahodí, aby dva souběžné proudy téhož souboru nevytvořily směs.
     */
    private Transfer acceptChunk(Map<String, Transfer> map, String key, String peer, int seq,
                                 String prefix) throws IOException, java.security.NoSuchAlgorithmException {
        Transfer t = map.get(key);
        if (t != null && !peer.equals(t.peer)) {
            if (transferActive(t)) return null;
            discard(map, key);
            t = null;
        }
        if (seq == 0) {
            if (t != null) discard(map, key);
            t = new Transfer();
            t.peer = peer;
            t.digest = MessageDigest.getInstance("SHA-256");
            t.temp = File.createTempFile(prefix, ".tmp", ctx.getCacheDir());
            t.out = new FileOutputStream(t.temp);
            map.put(key, t);
        } else if (t == null || seq != t.nextSeq) {
            return null;
        }
        t.nextSeq = seq + 1;
        t.lastChunk = System.currentTimeMillis();
        return t;
    }

    private static void discard(Map<String, Transfer> map, String key) {
        Transfer t = map.remove(key);
        if (t == null) return;
        try { if (t.out != null) t.out.close(); } catch (Throwable ignored) {}
        if (t.temp != null) t.temp.delete();
    }

    public void downloadAttachment(Message m) {
        if (m == null || !m.hasAttachment() || m.attachmentPath != null) return;
        String peer = m.authorId;
        if (!m.group && m.peerId != null) peer = m.peerId;
        if (bestConnection(peer) != null) {
            requestAttachmentFrom(m, peer);
            return;
        }
        if (m.group) {
            Member author = app.db.getMember(m.groupId, m.authorId);
            if (author != null) {
                connectNow(peer);
            }
            for (Member mem : app.db.getMembers(m.groupId)) {
                if (mem.status == Protocol.MEMBER_JOINED && !mem.peerId.equals(IdentityStore.get(ctx).id)
                        && bestConnection(mem.peerId) != null) {
                    requestAttachmentFrom(m, mem.peerId);
                    return;
                }
            }
            connectNow(peer);
        } else {
            connectNow(peer);
        }
        Bus.toast(ctx.getString(R.string.attachment_downloading));
    }

    private void requestAttachment(Message m) {
        String peer = m.group ? m.authorId : m.peerId;
        if (peer == null) return;
        if (bestConnection(peer) != null) {
            requestAttachmentFrom(m, peer);
        } else if (!m.group) {
            ensureConnected(peer);
        }
    }

    private void requestAttachmentFrom(Message m, String peer) {
        if (m == null || peer == null) return;
        Connection c = bestConnection(peer);
        if (c == null) return;
        // Přenos právě běží – nová žádost by spustila druhý souběžný proud.
        if (transferActive(transfers.get(m.id))) return;
        String key = m.id + ":" + peer;
        Long last = fileRequests.get(key);
        long now = System.currentTimeMillis();
        if (last != null && now - last < 20_000) return;
        fileRequests.put(key, now);
        Wire.BufOut b = new Wire.BufOut(0).u8(1).str(m.id, 64)
                .str(m.attachmentId == null ? "" : m.attachmentId, 64);
        if (c.send(Protocol.FILE_REQUEST, dropType(b.finish()))) {
            postTransferProgress(m, 0, Math.max(0, m.attachmentSize), true, c.transport);
            Bus.toast(ctx.getString(R.string.attachment_downloading));
        }
    }

    private void handleFileRequest(Connection c, byte[] payload) throws Exception {
        Wire.BufIn in = new Wire.BufIn(payload);
        int ver = in.u8();
        if (ver != 1) throw new IOException("file request verze");
        String mid = in.str(64);
        String attId = in.str(64);
        in.requireEnd();
        Message m = app.db.getMessage(mid);
        if (m == null || !m.hasAttachment()) {
            sendFileError(c, mid, "unknown message");
            return;
        }
        if (!m.attachmentId.equals(attId)) {
            sendFileError(c, mid, "bad attachment");
            return;
        }
        if (!mayAccess(m, c.peerId)) {
            sendFileError(c, mid, "forbidden");
            return;
        }
        File f = AttachmentStore.fileFor(ctx, m.attachmentId);
        if (!f.isFile()) {
            sendFileError(c, mid, "missing");
            return;
        }
        String streamKey = mid + ":" + c.peerId;
        if (!outgoingStreams.add(streamKey)) return; // stejný soubor už posíláme
        pool.execute(() -> {
            try {
                streamFile(c, m, f);
            } finally {
                outgoingStreams.remove(streamKey);
            }
        });
    }

    private boolean mayAccess(Message m, String peerId) {
        if (m.group) {
            Member mem = app.db.getMember(m.groupId, peerId);
            return mem != null && mem.status == Protocol.MEMBER_JOINED;
        }
        return peerId.equals(m.peerId) || peerId.equals(m.authorId);
    }

    private void streamFile(Connection c, Message m, File f) {
        long total = f.length();
        long done = 0;
        long lastPost = 0;
        postTransferProgress(m, 0, total, false, c.transport, c.peerId);
        try (FileInputStream in = new FileInputStream(f)) {
            MessageDigest digest = MessageDigest.getInstance("SHA-256");
            byte[] buf = new byte[Protocol.FILE_CHUNK_SIZE];
            int seq = 0;
            int n;
            while ((n = in.read(buf)) > 0) {
                digest.update(buf, 0, n);
                byte[] chunk = new byte[n];
                System.arraycopy(buf, 0, chunk, 0, n);
                Wire.BufOut b = new Wire.BufOut(0).str(m.id, 64).i32(seq++)
                        .bytes(chunk);
                if (!c.send(Protocol.FILE_CHUNK, dropType(b.finish()))
                        || !c.awaitWritable(STREAM_WINDOW, 60_000)) {
                    clearTransferProgress(m.id);
                    clearOutgoingProgress(m.id, c.peerId);
                    return;
                }
                done += n;
                long now = System.currentTimeMillis();
                if (now - lastPost >= 200 || done >= total) {
                    lastPost = now;
                    postTransferProgress(m, done, total, false, c.transport, c.peerId);
                }
            }
            String hash = Crypto.hex(digest.digest());
            Wire.BufOut end = new Wire.BufOut(0).str(m.id, 64).str(hash, 128);
            c.send(Protocol.FILE_END, dropType(end.finish()));
            clearTransferProgress(m.id);
            clearOutgoingProgress(m.id, c.peerId);
        } catch (Throwable t) {
            clearTransferProgress(m.id);
            clearOutgoingProgress(m.id, c.peerId);
            sendFileError(c, m.id, "send failed");
        }
    }

    private void handleFileChunk(Connection c, byte[] payload) throws Exception {
        Wire.BufIn in = new Wire.BufIn(payload);
        String mid = in.str(64);
        int seq = in.i32();
        byte[] chunk = in.bytes(Protocol.FILE_CHUNK_SIZE + 1024);
        in.requireEnd();
        Message m = app.db.getMessage(mid);
        if (m == null || !m.hasAttachment() || !mayAccess(m, c.peerId)) {
            sendFileError(c, mid, "forbidden");
            return;
        }
        Transfer t = acceptChunk(transfers, mid, c.peerId, seq, "vatra-in-");
        if (t == null) return;
        t.expected = m.attachmentSize;
        t.attachmentId = m.attachmentId;
        t.size += chunk.length;
        if (t.size > Protocol.MAX_ATTACHMENT || (t.expected > 0 && t.size > t.expected)) {
            abortTransfer(mid, c);
            sendFileError(c, mid, "too large");
            return;
        }
        t.out.write(chunk);
        t.digest.update(chunk);
        long now = System.currentTimeMillis();
        if (now - t.lastProgress >= 200 || (t.expected > 0 && t.size >= t.expected)) {
            t.lastProgress = now;
            postTransferProgress(m, t.size, t.expected > 0 ? t.expected : t.size,
                    true, c.transport);
        }
    }

    private void handleFileEnd(Connection c, byte[] payload) throws Exception {
        Wire.BufIn in = new Wire.BufIn(payload);
        String mid = in.str(64);
        String hash = in.str(128);
        in.requireEnd();
        Transfer cur = transfers.get(mid);
        if (cur != null && !c.peerId.equals(cur.peer)) return; // konec cizího proudu
        Transfer t = transfers.remove(mid);
        if (t == null) {
            clearTransferProgress(mid);
            return;
        }
        try {
            t.out.flush();
            t.out.close();
            Message m = app.db.getMessage(mid);
            if (m == null) {
                t.temp.delete();
                return;
            }
            String actual = Crypto.hex(t.digest.digest());
            if (!actual.equalsIgnoreCase(hash) || (t.expected > 0 && t.size != t.expected)) {
                t.temp.delete();
                clearTransferProgress(mid);
                sendFileError(c, mid, "hash mismatch");
                Bus.toast(ctx.getString(R.string.attachment_failed));
                return;
            }
            AttachmentStore.moveIntoPlace(ctx, m.attachmentId, t.temp);
            app.db.updateAttachmentPath(mid, "local");
            clearTransferProgress(mid);
            Bus.toast(ctx.getString(R.string.attachment_saved));
            Bus.post(Bus.REFRESH, null);
            Bus.post(Bus.MESSAGE, m.conversationKey());
        } catch (Throwable e) {
            t.temp.delete();
            clearTransferProgress(mid);
            Bus.toast(ctx.getString(R.string.attachment_failed));
        }
    }

    private void handleFileError(Connection c, byte[] payload) throws Exception {
        Wire.BufIn in = new Wire.BufIn(payload);
        String mid = in.str(64);
        in.str(128);
        Transfer cur = transfers.get(mid);
        // Chyba od jiného zařízení nesmí zrušit běžící přenos.
        if (cur != null && !c.peerId.equals(cur.peer)) return;
        discard(transfers, mid);
        clearTransferProgress(mid);
        Bus.toast(ctx.getString(R.string.attachment_failed));
    }

    private void abortTransfer(String mid, Connection c) {
        Transfer t = transfers.remove(mid);
        if (t != null) {
            try { if (t.out != null) t.out.close(); } catch (Throwable ignored) {}
            if (t.temp != null) t.temp.delete();
        }
        clearTransferProgress(mid);
    }

    private void sendFileError(Connection c, String mid, String reason) {
        Wire.BufOut b = new Wire.BufOut(0).str(mid == null ? "" : mid, 64).str(reason, 128);
        c.send(Protocol.FILE_ERROR, dropType(b.finish()));
    }

    // ------------------------------------------------------------------ pomocné

    private void deliverNotification(Message m) {
        String title;
        String body;
        if (m.group) {
            Group g = app.db.getGroup(m.groupId);
            title = g == null ? ctx.getString(R.string.nav_groups) : g.name;
            body = (m.authorName == null ? "" : m.authorName + ": ") + com.otutom.notes.data.Db.preview(m);
        } else {
            Contact ct = app.db.getContact(m.peerId);
            title = ct == null ? (m.authorName == null ? "" : m.authorName) : ct.name;
            body = com.otutom.notes.data.Db.preview(m);
        }
        Notifier.message(ctx, m.conversationKey(), m.group, title, body);
    }

    public static String randomId() {
        return Crypto.hex(Crypto.random(16));
    }

    private static byte[] dropType(byte[] withType) {
        if (withType == null || withType.length < 1) return new byte[0];
        byte[] out = new byte[withType.length - 1];
        System.arraycopy(withType, 1, out, 0, out.length);
        return out;
    }

    public void reconnectAll() {
        for (Contact c : app.db.getContacts()) connectNow(c.id);
    }
}
