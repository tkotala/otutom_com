package com.otutom.notes.cast;

import com.otutom.notes.core.Lang;
import java.io.BufferedInputStream;
import java.io.Closeable;
import java.io.File;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.io.RandomAccessFile;
import java.net.DatagramPacket;
import java.net.Inet4Address;
import java.net.Inet6Address;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.InterfaceAddress;
import java.net.MulticastSocket;
import java.net.NetworkInterface;
import java.net.ServerSocket;
import java.net.Socket;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.util.ArrayDeque;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collections;
import java.util.Comparator;
import java.util.HashMap;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;

import com.otutom.notes.core.Cast;
import com.otutom.notes.core.Crypto;
import com.otutom.notes.core.Spake2;

/**
 * Uzel Vysílání: HTTP stránka, WebSocket /ws, hledání uzlů a obsah kanálů.
 * Popis: windows/spec/04-vysilani.md. Bez Android API (testuje se na JVM, tests/CastHubTest).
 * Obsah je jen v paměti a v pracovní složce; stop() i start() složku smažou.
 */
public final class CastHub {
    public static final int FALLBACK_PORT = 7655;
    public static final long MAX_FILE = 512L << 20;
    /** Místo, které musí na disku zbýt po stažení souboru. */
    static final long DISK_RESERVE = 100L << 20;
    static final int MAX_TEXT_BYTES = 16 << 20;
    static final int MAX_QUEUE_BYTES = 24 << 20;
    static final int WINDOW = 8;
    /** BLE je pomalé: menší soubory, méně dotazů naráz a delší trpělivost. */
    public static final long MAX_FILE_BLE = 2L << 20;
    static final int WINDOW_BLE = 2;
    static final int IDLE_LAN = 45_000;
    static final int IDLE_BLE = 90_000;
    static final int MAX_SOCKETS = 64;
    static final int MAX_SOCKETS_PER_IP = 16;
    static final int MAX_PEERS = 64;
    /** Důvody zavření WebSocketu (spec). */
    static final int CLOSE_BUSY = 4001;
    static final int CLOSE_ENDED = 4002;

    public interface Listener {
        /** Něco se změnilo (položky, uzly, stahování). Volá se z pracovních vláken. */
        void onCastChanged();
        void onCastLog(String text);
    }

    /** Přenos přes BLE. Nová spojení předává do bleStream(), zařízení v okolí do bleNearby(). */
    public interface Radio {
        /** Zapne hledání a reklamu s prvními čtyřmi bajty nodeId; opakované volání nic nemění. */
        void start(String nodeHex);
        void stop();
        void connect(String mac);
    }

    public interface Assets {
        byte[] load(String name) throws IOException;
    }

    private final Object lock = new Object();
    private final byte[] nodeId = Crypto.random(Cast.NODE_LEN);
    private final String nodeHex = Crypto.hex(nodeId);
    private final String platform;
    private final File dir;
    private final Assets assets;
    private final Listener listener;
    private volatile String name;

    private final List<Channel> channels = new ArrayList<>();
    private final Map<Closeable, Long> pending = new HashMap<>();
    private final Map<Closeable, String> sockets = new HashMap<>();
    private final LinkedHashMap<String, Seen> seen = new LinkedHashMap<>();
    private final LinkedHashMap<String, Near> near = new LinkedHashMap<>();
    final Attempts attempts = new Attempts();
    private final Object radioLock = new Object();
    private volatile Radio radio;
    /** Jen pro testy: false = uzel se po síti k nikomu nepřipojuje. */
    volatile boolean dialing = true;
    private volatile boolean running;
    private ServerSocket server;
    private MulticastSocket udp;
    private int port;
    private int nextChannel = 1;

    public CastHub(String name, String platform, File dir, Assets assets, Listener listener) {
        this.name = name;
        this.platform = platform;
        this.dir = dir;
        this.assets = assets;
        this.listener = listener;
    }

    // ---------------------------------------------------------------- veřejné rozhraní

    public void start() throws IOException { start(Cast.PORT, true); }

    /** Nastaví se jednou před start(). */
    public void setRadio(Radio r) { radio = r; }

    /** Zapne BLE, když vysílání běží; volat i po udělení oprávnění nebo zapnutí Bluetooth. */
    public void startRadio() {
        synchronized (radioLock) {
            if (running && radio != null) radio.start(nodeHex);
        }
    }

    void start(int wantedPort, boolean discovery) throws IOException {
        synchronized (lock) {
            if (running) return;
            wipe();
            ServerSocket s = new ServerSocket();
            s.setReuseAddress(true);
            try {
                s.bind(new InetSocketAddress(wantedPort), 32);
            } catch (IOException e) {
                if (wantedPort != Cast.PORT) throw e;
                s.close();
                s = new ServerSocket();
                s.setReuseAddress(true);
                s.bind(new InetSocketAddress(FALLBACK_PORT), 32);
            }
            server = s;
            port = s.getLocalPort();
            running = true;
            thread("cast-accept", () -> acceptLoop(server));
            thread("cast-tick", this::tickLoop);
            if (discovery) {
                try {
                    MulticastSocket u = new MulticastSocket(null);
                    u.setReuseAddress(true);
                    u.bind(new InetSocketAddress(Cast.PORT));
                    u.setTimeToLive(1);
                    u.setBroadcast(true);
                    udp = u;
                    thread("cast-udp", () -> receiveLoop(u));
                } catch (IOException e) {
                    log("hledání v síti nejde spustit: " + e.getMessage());
                }
            }
        }
        startRadio();
        log("běží na portu " + port);
    }

    /** Ukončí vše a obsah smaže. */
    public void stop() {
        List<Closeable> open;
        synchronized (lock) {
            if (!running) return;
            running = false;
            for (Channel c : channels) close(c);
            channels.clear();
            seen.clear();
            near.clear();
            open = new ArrayList<>(sockets.keySet());
            try { server.close(); } catch (IOException ignored) { }
            if (udp != null) udp.close();
            udp = null;
            wipe();
            lock.notifyAll();
        }
        // Spojení dostanou sekundu na odeslání důvodu konce.
        thread("cast-end", () -> {
            pause(1000);
            for (Closeable s : open) closeQuietly(s);
            synchronized (radioLock) {
                // Mezitím mohlo vysílání začít znovu.
                if (!running && radio != null) radio.stop();
            }
        });
        listener.onCastChanged();
    }

    public boolean isRunning() { return running; }
    public int port() { return port; }
    public void setName(String n) { name = n; }

    /** Založí kanál; počítá klíč z hesla, proto mimo UI vlákno. null = plno nebo stejné heslo už běží. */
    public Channel addChannel(String password) {
        String pw = Cast.normalizePassword(password);
        if (!Cast.passwordOk(pw)) throw new IllegalArgumentException(Lang.t("krátké heslo"));
        Spake2.Secret secret = new Spake2.Secret(Cast.passwordToW(pw));
        Channel c;
        synchronized (lock) {
            if (!running || channels.size() >= Cast.MAX_CHANNELS) return null;
            for (Channel o : channels) if (o.password.equals(pw)) return null;
            c = new Channel(nextChannel++, pw, secret);
            channels.add(c);
            lock.notifyAll();
        }
        listener.onCastChanged();
        return c;
    }

    public void removeChannel(Channel c) {
        synchronized (lock) {
            if (!channels.remove(c)) return;
            dropUnusedFiles(c);
            close(c);
        }
        listener.onCastChanged();
    }

    public List<Channel> channels() {
        synchronized (lock) { return new ArrayList<>(channels); }
    }

    /** Položky k zobrazení, nejnovější první. */
    public List<Cast.Item> items(Channel c) {
        List<Cast.Item> out = new ArrayList<>();
        synchronized (lock) {
            for (Cast.Item i : c.items.values()) if (!i.deleted) out.add(i);
        }
        Collections.sort(out, Comparator.comparingLong((Cast.Item i) -> i.time).reversed());
        return out;
    }

    /** Kdo je v kanálu připojený přímo k tomuto uzlu. */
    public List<String> people(Channel c) {
        List<String> out = new ArrayList<>();
        synchronized (lock) {
            for (Link l : c.links) {
                String who = l.info == null ? "" : l.info.name;
                String what = l.info == null ? "" : l.info.platform;
                out.add((who.isEmpty() ? what : what.isEmpty() ? who : who + " – " + what) + (l.ws.ble() ? " (Bluetooth)" : ""));
            }
        }
        return out;
    }

    /** Nový text nebo odkaz (id null), nebo úprava stávající položky. */
    public boolean putText(Channel c, byte[] id, String title, String text) {
        if (text.length() > Cast.MAX_TEXT) text = text.substring(0, Cast.MAX_TEXT);
        Cast.Item i = new Cast.Item();
        i.kind = isLink(text) ? Cast.KIND_LINK : Cast.KIND_TEXT;
        i.title = title;
        i.text = i.kind == Cast.KIND_LINK ? text.trim() : text;
        return put(c, id, i);
    }

    public boolean delete(Channel c, byte[] id) {
        Cast.Item i = new Cast.Item();
        i.deleted = true;
        synchronized (lock) {
            Cast.Item old = c.items.get(Crypto.hex(id));
            if (old == null || old.deleted) return false;
            i.kind = old.kind;
        }
        return put(c, id, i);
    }

    /** Zkopíruje soubor do kanálu. Trvá podle velikosti – mimo UI vlákno. */
    public boolean putFile(Channel c, String fileName, String mime, InputStream data) throws IOException {
        File tmp = File.createTempFile("cast-in", ".part", dir);
        try {
            MessageDigest md = sha256();
            long size = 0;
            try (OutputStream out = new FileOutputStream(tmp)) {
                byte[] buf = new byte[Cast.CHUNK];
                int n;
                while ((n = data.read(buf)) > 0) {
                    size += n;
                    if (size > MAX_FILE) throw new IOException(Lang.t("Soubor je větší než 512 MB"));
                    if ((size & 0xFFFFF) < n && dir.getUsableSpace() < DISK_RESERVE) throw new IOException(Lang.t("Málo místa"));
                    md.update(buf, 0, n);
                    out.write(buf, 0, n);
                }
            }
            Cast.Item i = new Cast.Item();
            i.kind = Cast.KIND_FILE;
            i.title = fileName;
            i.sha256 = md.digest();
            i.size = size;
            i.mime = mime == null ? "" : mime;
            synchronized (lock) {
                File f = fileOf(i.sha256);
                if (!channels.contains(c) || (!f.isFile() && !tmp.renameTo(f))) return false;
                return put(c, null, i);
            }
        } finally {
            tmp.delete();
        }
    }

    /** Stažený soubor položky, nebo null, dokud tu celý není. */
    public File file(Cast.Item i) {
        if (i.kind != Cast.KIND_FILE || i.sha256 == null) return null;
        File f = fileOf(i.sha256);
        return f.isFile() ? f : null;
    }

    /** Průběh stahování 0–100, nebo -1, když se soubor nestahuje. */
    public int progress(Channel c, Cast.Item i) {
        synchronized (lock) {
            Download d = c.download;
            if (d == null || !Arrays.equals(d.sha, i.sha256)) return -1;
            return d.size == 0 ? 100 : (int) (d.received * 100 / d.size);
        }
    }

    /** Soubor je na Bluetooth moc velký a po síti teď nikdo připojený není. */
    public boolean needsNetwork(Channel c, Cast.Item i) {
        if (i.size <= MAX_FILE_BLE) return false;
        synchronized (lock) {
            for (Link l : c.links) if (!l.ws.ble()) return false;
            return !c.links.isEmpty();
        }
    }

    public static boolean isLink(String s) {
        String t = s.trim();
        return t.matches("(?i)https?://\\S+");
    }

    /** Adresy stránky pro prohlížeč, místní síť první. */
    public List<String> urls() {
        List<String> lan = new ArrayList<>();
        List<String> rest = new ArrayList<>();
        for (InetAddress a : ownAddresses()) {
            if (!(a instanceof Inet4Address)) continue;
            (a.isSiteLocalAddress() ? lan : rest).add("http://" + hostPort(a, port));
        }
        lan.addAll(rest);
        return lan;
    }

    // ---------------------------------------------------------------- stav

    public static final class Channel {
        public final int number;
        public final String password;
        final Spake2.Secret secret;
        final LinkedHashMap<String, Cast.Item> items = new LinkedHashMap<>();
        final List<Link> links = new ArrayList<>();
        final Map<String, Seen> gossip = new HashMap<>();
        final Map<String, Retry> retries = new HashMap<>();
        final ArrayDeque<Long> failures = new ArrayDeque<>();
        long maxVersion;
        long textBytes;
        Download download;

        Channel(int number, String password, Spake2.Secret secret) {
            this.number = number;
            this.password = password;
            this.secret = secret;
        }
    }

    /** Kde se dá uzel najít. */
    private static final class Seen {
        String name = "";
        final List<InetSocketAddress> addresses = new ArrayList<>();
        long first = now();
        long last = now();
    }

    /** Uzel slyšený přes BLE; klíčem je začátek nodeId, protože MAC se mění. */
    private static final class Near {
        String mac = "";
        long first = now();
        long last = now();
        long busyUntil;
        int turn;
        Channel channel;
        Retry retry;
    }

    private static final class Retry {
        int wrong;
        int offline;
        long next;
        boolean busy;
    }

    private static final class Download {
        byte[] sha;
        long size;
        Link link;
        File part;
        RandomAccessFile out;
        MessageDigest md;
        long asked;
        long received;
        long last = now();
    }

    private static final class FileRequest {
        final byte[] sha;
        final long offset;

        FileRequest(byte[] sha, long offset) {
            this.sha = sha;
            this.offset = offset;
        }
    }

    final class Link {
        final Pipe ws;
        final Cast.Session session;
        final Channel channel;
        /** null u BLE. */
        final InetAddress address;
        final boolean outgoing;
        final String peerHex;
        final ArrayDeque<Object> queue = new ArrayDeque<>();
        final Map<String, Long> noFile = new HashMap<>();
        Cast.Info info;
        long queued;
        int fileRequests;
        int closing;
        volatile long lastIn = now();

        Link(Pipe ws, Cast.Session session, Channel channel, boolean outgoing) {
            this.ws = ws;
            this.session = session;
            this.channel = channel;
            this.outgoing = outgoing;
            this.address = ws instanceof WebSocket ? ((WebSocket) ws).socket.getInetAddress() : null;
            this.peerHex = Crypto.hex(session.peerId);
        }

        int idle() { return ws.ble() ? IDLE_BLE : IDLE_LAN; }

        boolean browser() { return session.role == Cast.ROLE_BROWSER; }

        /** Zařadí zprávu; pomalý příjemce se odpojí, aby nezaplnil paměť. Pod lock. */
        void send(byte[] msg) {
            if (closing != 0) return;
            queued += msg.length;
            if (queued > MAX_QUEUE_BYTES) {
                ws.abort();
                return;
            }
            queue.add(msg);
            lock.notifyAll();
        }

        void end(int code) {
            closing = code;
            lock.notifyAll();
        }

        void writeLoop() {
            try {
                while (true) {
                    Object o;
                    int code = 0;
                    synchronized (lock) {
                        while (queue.isEmpty() && closing == 0 && channel.links.contains(this)) lock.wait();
                        if (closing != 0) code = closing;
                        else if (!channel.links.contains(this)) return;
                        o = code == 0 ? queue.poll() : null;
                    }
                    if (code != 0) {
                        ws.close(code);
                        return;
                    }
                    byte[] msg = o instanceof byte[] ? (byte[]) o : readChunk((FileRequest) o);
                    ws.write(session.seal(msg));
                    synchronized (lock) {
                        if (o instanceof byte[]) queued -= msg.length;
                        else fileRequests--;
                    }
                }
            } catch (Exception e) {
                ws.abort();
            }
        }
    }

    // ---------------------------------------------------------------- položky

    private boolean put(Channel c, byte[] id, Cast.Item i) {
        synchronized (lock) {
            if (!channels.contains(c)) return false;
            i.id = id == null ? Crypto.random(Cast.NODE_LEN) : id;
            i.version = Math.min(c.maxVersion + 1, Cast.MAX_NUM);
            i.writer = nodeId;
            i.time = System.currentTimeMillis();
            i.author = name;
            if (!apply(c, i, null)) return false;
        }
        listener.onCastChanged();
        return true;
    }

    /** Uloží položku, když je novější, a pošle ji ostatním. Pod lock. */
    private boolean apply(Channel c, Cast.Item i, Link from) {
        String key = Crypto.hex(i.id);
        Cast.Item old = c.items.get(key);
        if (old != null && !Cast.newer(i.version, i.writer, old.version, old.writer)) return false;
        long bytes = c.textBytes + weight(i) - (old == null ? 0 : weight(old));
        if ((old == null && c.items.size() >= Cast.MAX_LIST) || (bytes > MAX_TEXT_BYTES && !i.deleted)) {
            log("kanál je plný, položka se nepřijala");
            return false;
        }
        c.items.put(key, i);
        c.textBytes = bytes;
        c.maxVersion = Math.max(c.maxVersion, i.version);
        byte[] msg = Cast.encodeItem(i);
        for (Link l : c.links) if (l != from) l.send(msg);
        if (old != null && old.sha256 != null && !Arrays.equals(old.sha256, i.sha256)) dropIfUnused(old.sha256);
        lock.notifyAll();
        return true;
    }

    private static long weight(Cast.Item i) {
        return 128 + 2L * i.title.length() + 3L * i.text.length();
    }

    private boolean references(Channel c, byte[] sha) {
        for (Cast.Item i : c.items.values()) if (!i.deleted && Arrays.equals(i.sha256, sha)) return true;
        return false;
    }

    private void dropIfUnused(byte[] sha) {
        for (Channel c : channels) if (references(c, sha)) return;
        fileOf(sha).delete();
    }

    private void dropUnusedFiles(Channel gone) {
        for (Cast.Item i : gone.items.values()) if (i.sha256 != null) dropIfUnused(i.sha256);
    }

    private File fileOf(byte[] sha) { return new File(dir, Crypto.hex(sha)); }

    private void wipe() {
        File[] old = dir.listFiles();
        if (old != null) for (File f : old) f.delete();
        dir.mkdirs();
    }

    // ---------------------------------------------------------------- soubory

    private byte[] readChunk(FileRequest r) {
        File f = fileOf(r.sha);
        try (RandomAccessFile in = new RandomAccessFile(f, "r")) {
            long left = in.length() - r.offset;
            if (left < 0) return Cast.encodeFileError(r.sha);
            byte[] b = new byte[(int) Math.min(left, Cast.CHUNK)];
            in.seek(r.offset);
            in.readFully(b);
            return Cast.encodeChunk(new Cast.FilePart(r.sha, r.offset, b));
        } catch (IOException e) {
            return Cast.encodeFileError(r.sha);
        }
    }

    /** Vybere další chybějící soubor (nejmenší první) a začne ho stahovat. Pod lock. */
    private void nextDownload(Channel c) {
        Download d = c.download;
        if (d != null) {
            if (now() - d.last < (d.link.ws.ble() ? IDLE_BLE : 20_000) && references(c, d.sha)) return;
            failDownload(c, Lang.t("soubor se přestal stahovat"));
        }
        if (c.links.isEmpty()) return;
        Cast.Item best = null;
        Link from = null;
        for (Cast.Item i : c.items.values()) {
            if (i.deleted || i.kind != Cast.KIND_FILE || i.size > MAX_FILE) continue;
            if (best != null && i.size >= best.size || fileOf(i.sha256).isFile()) continue;
            Link l = source(c, i);
            if (l == null) continue;
            best = i;
            from = l;
        }
        if (best == null || dir.getUsableSpace() < best.size + DISK_RESERVE) return;
        d = new Download();
        d.sha = best.sha256;
        d.size = best.size;
        d.link = from;
        d.md = sha256();
        try {
            d.part = File.createTempFile("cast-dl", ".part", dir);
            d.out = new RandomAccessFile(d.part, "rw");
        } catch (IOException e) {
            log("stahování: " + e.getMessage());
            return;
        }
        c.download = d;
        ask(d);
    }

    private Link source(Channel c, Cast.Item i) {
        String key = Crypto.hex(i.sha256);
        for (Link l : c.links) {
            if (l.ws.ble() && i.size > MAX_FILE_BLE) continue;
            Long until = l.noFile.get(key);
            if (until == null || until < now()) return l;
        }
        return null;
    }

    private void ask(Download d) {
        // Prázdný soubor se také vyžádá jedním dotazem, odpověď má nula bajtů.
        long window = (long) (d.link.ws.ble() ? WINDOW_BLE : WINDOW) * Cast.CHUNK;
        while (d.asked < d.size + (d.size == 0 ? 1 : 0) && d.asked - d.received < window) {
            d.link.send(Cast.encodeGetFile(d.sha, d.asked));
            d.asked += Cast.CHUNK;
        }
    }

    private boolean onChunk(Channel c, Link l, Cast.FilePart p) {
        Download d = c.download;
        if (d == null || d.link != l || !Arrays.equals(d.sha, p.sha256)) return false;
        // Opožděná odpověď na dotaz z předchozího, zrušeného stahování.
        if (p.offset != d.received) return false;
        if (p.data.length != Math.min(Cast.CHUNK, d.size - d.received)) {
            failDownload(c, Lang.t("soubor má jinou velikost"));
            return true;
        }
        try {
            d.out.write(p.data);
            d.md.update(p.data);
            d.received += p.data.length;
            d.last = now();
            if (d.received < d.size) {
                ask(d);
                return false;
            }
            d.out.close();
            if (!Arrays.equals(d.md.digest(), d.sha)) {
                failDownload(c, Lang.t("soubor nemá správný otisk"));
            } else {
                c.download = null;
                if (!d.part.renameTo(fileOf(d.sha))) d.part.delete();
                nextDownload(c);
            }
        } catch (IOException e) {
            failDownload(c, e.getMessage());
        }
        return true;
    }

    private void failDownload(Channel c, String why) {
        Download d = c.download;
        if (d == null) return;
        c.download = null;
        d.link.noFile.put(Crypto.hex(d.sha), now() + 5_000);
        try { d.out.close(); } catch (IOException ignored) { }
        d.part.delete();
        log(why);
    }

    // ---------------------------------------------------------------- spojení

    private void acceptLoop(ServerSocket srv) {
        while (running) {
            Socket s;
            try {
                s = srv.accept();
            } catch (IOException e) {
                if (!running) return;
                pause(200);
                continue;
            }
            InetAddress from = s.getInetAddress();
            if (!local(from) || !admit(s, from.getHostAddress(), 15_000)) {
                closeQuietly(s);
                continue;
            }
            thread("cast-in", () -> {
                try {
                    s.setTcpNoDelay(true);
                    s.setSoTimeout(10_000);
                    serve(s);
                } catch (Exception ignored) {
                    // Přerušené nebo cizí spojení; nic z něj nezůstává.
                } finally {
                    release(s);
                    closeQuietly(s);
                }
            });
        }
    }

    private boolean admit(Closeable s, String ip, int handshakeMs) {
        synchronized (lock) {
            if (!running || sockets.size() >= MAX_SOCKETS) return false;
            int same = 0;
            for (String o : sockets.values()) if (o.equals(ip)) same++;
            if (same >= MAX_SOCKETS_PER_IP) return false;
            sockets.put(s, ip);
            pending.put(s, now() + handshakeMs);
            return true;
        }
    }

    private void release(Closeable s) {
        synchronized (lock) {
            sockets.remove(s);
            pending.remove(s);
        }
    }

    private void serve(Socket s) throws Exception {
        InputStream in = new BufferedInputStream(s.getInputStream(), 32 * 1024);
        Map<String, String> h = WebSocket.readHead(in);
        String[] line = h.get("").split(" ");
        String host = h.get("host");
        OutputStream out = s.getOutputStream();
        if (line.length != 3 || !line[2].startsWith("HTTP/1.") || !ipHost(host)) {
            reply(out, "400 Bad Request", "text/plain; charset=utf-8", Lang.t("Otevřete stránku přes IP adresu."), host);
            return;
        }
        if (!"GET".equals(line[0])) {
            reply(out, "405 Method Not Allowed", "text/plain; charset=utf-8", "", host);
            return;
        }
        String path = line[1].split("\\?", 2)[0];
        if (path.equals("/ws")) {
            String origin = h.get("origin");
            String key = h.get("sec-websocket-key");
            if (key == null || !"websocket".equalsIgnoreCase(h.get("upgrade"))
                    || (origin != null && !origin.equalsIgnoreCase("http://" + host))) {
                reply(out, "403 Forbidden", "text/plain; charset=utf-8", "", host);
                return;
            }
            out.write(("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n"
                    + "Sec-WebSocket-Accept: " + WebSocket.acceptKey(key) + "\r\n\r\n")
                    .getBytes(StandardCharsets.ISO_8859_1));
            out.flush();
            accepted(new WebSocket(s, in, false));
            return;
        }
        String file = path.equals("/") ? "index.html" : path.substring(1);
        String type = file.equals("index.html") ? "text/html" : file.equals("style.css") ? "text/css"
                : file.equals("crypto.js") || file.equals("app.js") ? "text/javascript" : null;
        if (type == null) reply(out, "404 Not Found", "text/plain; charset=utf-8", "", host);
        else reply(out, "200 OK", type + "; charset=utf-8", assets.load(file), host);
    }

    private static void reply(OutputStream out, String status, String type, Object body, String host) throws IOException {
        byte[] b = body instanceof byte[] ? (byte[]) body : Crypto.utf8((String) body);
        String ws = ipHost(host) ? " ws://" + host : "";
        out.write(("HTTP/1.1 " + status + "\r\nContent-Type: " + type + "\r\nContent-Length: " + b.length
                + "\r\nConnection: close\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\n"
                + "X-Frame-Options: DENY\r\nReferrer-Policy: no-referrer\r\n"
                + "Content-Security-Policy: default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self' blob: data:; "
                + "connect-src 'self'" + ws + "; base-uri 'none'; form-action 'none'; frame-ancestors 'none'\r\n\r\n")
                .getBytes(StandardCharsets.ISO_8859_1));
        out.write(b);
        out.flush();
    }

    /** Host smí být jen IP adresa s nepovinným portem (proti DNS rebindingu). */
    static boolean ipHost(String h) {
        return h != null && (h.matches("\\d{1,3}(\\.\\d{1,3}){3}(:\\d{1,5})?")
                || h.matches("\\[[0-9a-fA-F:.]{2,45}\\](:\\d{1,5})?"));
    }

    private void accepted(Pipe ws) throws Exception {
        byte[] hello = ws.read(1024);
        if (hello == null) return;
        String ip = ws.address();
        // Pokus se započte předem a vrátí až po správném potvrzení, takže souběžná spojení limit neobejdou.
        Long ticket = attempts.begin(ip, now());
        List<Channel> offered = channels();
        if (ticket == null || offered.isEmpty()) {
            if (ticket != null) attempts.success(ip, ticket);
            ws.close(ticket == null ? CLOSE_BUSY : CLOSE_ENDED);
            return;
        }
        List<Spake2.Secret> secrets = new ArrayList<>();
        for (Channel c : offered) secrets.add(c.secret);
        Cast.Server hs = new Cast.Server(secrets, nodeId, hello);
        ws.write(hs.offer());
        byte[] confirm = ws.read(1024);
        Cast.Session session = confirm == null ? null : hs.onConfirm(confirm);
        if (session == null) {
            log("nesprávné heslo z " + ip);
            return;
        }
        attempts.success(ip, ticket);
        run(new Link(ws, session, offered.get(session.channel), false));
    }

    /** Obsluhuje ověřené spojení až do konce. */
    private void run(Link l) throws Exception {
        Channel c = l.channel;
        synchronized (lock) {
            if (!running || !channels.contains(c)) {
                l.ws.abort();
                return;
            }
            pending.remove(l.ws.key());
            if (!l.browser()) {
                Link twin = null;
                for (Link o : c.links) if (o.peerHex.equals(l.peerHex)) twin = o;
                if (twin != null) {
                    // Oba uzly se připojily naráz: zůstane spojení, které začal menší nodeId.
                    // Síť má přednost před BLE bez ohledu na to, kdo začal.
                    boolean better = twin.ws.ble() == l.ws.ble() ? fromSmaller(twin) && !fromSmaller(l) : l.ws.ble();
                    boolean keepOld = better && now() - twin.lastIn < (twin.ws.ble() ? 45_000 : 20_000);
                    if (keepOld) {
                        l.ws.abort();
                        return;
                    }
                    drop(twin);
                }
            }
            c.links.add(l);
            l.send(Cast.encodeInfo(new Cast.Info(name, platform, port)));
            l.send(Cast.encodePeers(peers(c, l)));
            l.send(Cast.encodeSummary(marks(c)));
        }
        if (l.ws instanceof WebSocket) ((WebSocket) l.ws).socket.setSoTimeout(60_000);
        thread("cast-out", l::writeLoop);
        listener.onCastChanged();
        try {
            byte[] frame;
            while ((frame = l.ws.read(Cast.MAX_FRAME)) != null) {
                byte[] msg = l.session.open(frame);
                l.lastIn = now();
                if (msg.length > 0 && !handle(l, msg)) break;
            }
        } finally {
            synchronized (lock) { drop(l); }
            listener.onCastChanged();
        }
    }

    private boolean fromSmaller(Link l) {
        return l.outgoing == (nodeHex.compareTo(l.peerHex) < 0);
    }

    private void drop(Link l) {
        l.channel.links.remove(l);
        Download d = l.channel.download;
        if (d != null && d.link == l) failDownload(l.channel, Lang.t("soubor: spojení se přerušilo"));
        l.ws.abort();
        lock.notifyAll();
    }

    /** Konec kanálu: protějšky dostanou důvod zavření. Pod lock. */
    private void close(Channel c) {
        failDownload(c, Lang.t("kanál skončil"));
        for (Link l : c.links) l.end(CLOSE_ENDED);
        c.items.clear();
    }

    private static List<Cast.Mark> marks(Channel c) {
        List<Cast.Mark> out = new ArrayList<>();
        for (Cast.Item i : c.items.values()) out.add(new Cast.Mark(i.id, i.version, i.writer));
        return out;
    }

    private boolean handle(Link l, byte[] msg) throws IOException {
        Channel c = l.channel;
        boolean changed = false;
        switch (msg[0] & 0xFF) {
            case Cast.INFO:
                Cast.Info info = Cast.decodeInfo(msg);
                synchronized (lock) {
                    l.info = info;
                    if (!l.browser() && info.port > 0) {
                        Seen s = l.address == null ? null : gossip(c, l.peerHex);
                        if (s != null) remember(s, new InetSocketAddress(l.address, info.port));
                        for (Link o : c.links) if (o != l) o.send(Cast.encodePeers(peers(c, o)));
                    }
                }
                changed = true;
                break;
            case Cast.PEERS:
                List<Cast.Peer> peers = Cast.decodePeers(msg);
                // Prohlížeč žádné uzly neohlašuje a nemá kam posílat naše spojení.
                if (!l.browser()) synchronized (lock) { learn(c, peers); }
                break;
            case Cast.SUMMARY:
                List<Cast.Mark> marks = Cast.decodeSummary(msg);
                synchronized (lock) {
                    Map<String, Cast.Mark> theirs = new HashMap<>();
                    for (Cast.Mark m : marks) theirs.put(Crypto.hex(m.id), m);
                    for (Map.Entry<String, Cast.Item> e : c.items.entrySet()) {
                        Cast.Mark m = theirs.get(e.getKey());
                        Cast.Item i = e.getValue();
                        if (m == null || Cast.newer(i.version, i.writer, m.version, m.writer)) {
                            l.send(Cast.encodeItem(i));
                        }
                    }
                }
                break;
            case Cast.ITEM:
                Cast.Item item = Cast.decodeItem(msg);
                synchronized (lock) { changed = channels.contains(c) && apply(c, item, l); }
                break;
            case Cast.GET_FILE:
                Cast.FilePart want = Cast.decodeGetFile(msg);
                synchronized (lock) {
                    // Jen soubory tohoto kanálu: otisk z jiného kanálu se nesmí dát vytáhnout.
                    if (!references(c, want.sha256)) {
                        l.send(Cast.encodeFileError(want.sha256));
                    } else {
                        if (++l.fileRequests > 4 * WINDOW) return false;
                        l.queue.add(new FileRequest(want.sha256, want.offset));
                        lock.notifyAll();
                    }
                }
                break;
            case Cast.CHUNK_DATA:
                Cast.FilePart part = Cast.decodeChunk(msg);
                synchronized (lock) { changed = onChunk(c, l, part); }
                break;
            case Cast.FILE_ERROR:
                byte[] sha = Cast.decodeFileError(msg);
                synchronized (lock) {
                    Download d = c.download;
                    if (d != null && d.link == l && Arrays.equals(d.sha, sha)) {
                        failDownload(c, Lang.t("soubor zatím protějšek nemá"));
                        nextDownload(c);
                    }
                }
                break;
            case Cast.PING:
                synchronized (lock) { l.send(Cast.encodeEmpty(Cast.PONG)); }
                break;
            case Cast.BYE:
                return false;
            default:
                break;
        }
        if (changed) listener.onCastChanged();
        return true;
    }

    // ---------------------------------------------------------------- uzly v síti

    private Seen gossip(Channel c, String hex) {
        if (hex.equals(nodeHex)) return null;
        Seen s = c.gossip.get(hex);
        if (s == null) {
            if (c.gossip.size() >= MAX_PEERS) return null;
            c.gossip.put(hex, s = new Seen());
        }
        return s;
    }

    private static void remember(Seen s, InetSocketAddress a) {
        s.addresses.remove(a);
        s.addresses.add(0, a);
        while (s.addresses.size() > 8) s.addresses.remove(8);
        s.last = now();
    }

    private void learn(Channel c, List<Cast.Peer> peers) {
        for (Cast.Peer p : peers) {
            if (p.ageSeconds > 300) continue;
            Seen s = gossip(c, Crypto.hex(p.nodeId));
            if (s == null) continue;
            s.name = p.name;
            for (String a : p.addresses) {
                InetSocketAddress at = parseAddress(a);
                if (at == null || s.addresses.contains(at) || s.addresses.size() >= 8) continue;
                s.addresses.add(at);
            }
            s.last = Math.max(s.last, now() - p.ageSeconds * 1000L);
        }
    }

    private List<Cast.Peer> peers(Channel c, Link to) {
        List<Cast.Peer> out = new ArrayList<>();
        Cast.Peer me = new Cast.Peer();
        me.nodeId = nodeId;
        me.name = name;
        for (InetAddress a : ownAddresses()) if (me.addresses.size() < 8) me.addresses.add(hostPort(a, port));
        out.add(me);
        for (Link l : c.links) {
            if (l == to || l.browser() || l.info == null) continue;
            Cast.Peer p = new Cast.Peer();
            p.nodeId = l.session.peerId;
            p.name = l.info.name;
            Seen s = c.gossip.get(l.peerHex);
            if (s != null) for (InetSocketAddress a : s.addresses) {
                p.addresses.add(hostPort(a.getAddress(), a.getPort()));
            }
            out.add(p);
        }
        return out;
    }

    /** Jen číselná adresa „ip:port“; nikdy se nepřekládá jméno. */
    static InetSocketAddress parseAddress(String s) {
        int colon = s.lastIndexOf(':');
        if (colon < 1 || !ipHost(s)) return null;
        try {
            int p = Integer.parseInt(s.substring(colon + 1));
            InetAddress a = InetAddress.getByName(s.substring(0, colon));
            return p < 1 || p > 65535 || a.isMulticastAddress() || a.isAnyLocalAddress() || !local(a)
                    ? null : new InetSocketAddress(a, p);
        } catch (Exception e) {
            return null;
        }
    }

    private void receiveLoop(MulticastSocket u) {
        byte[] buf = new byte[256];
        while (running) {
            try {
                DatagramPacket p = new DatagramPacket(buf, buf.length);
                u.receive(p);
                Cast.Beacon b = Cast.decodeBeacon(p.getData(), p.getLength());
                if (b != null && !Arrays.equals(b.nodeId, nodeId) && local(p.getAddress())) {
                    onBeacon(Crypto.hex(b.nodeId), new InetSocketAddress(p.getAddress(), b.port));
                }
            } catch (IOException e) {
                if (!running || u.isClosed()) return;
                pause(500);
            }
        }
    }

    String id() { return nodeHex; }

    void onBeacon(String hex, InetSocketAddress at) {
        synchronized (lock) {
            Seen s = seen.remove(hex);
            if (s == null) s = new Seen();
            seen.put(hex, s);
            remember(s, at);
            if (seen.size() > MAX_PEERS) seen.remove(seen.keySet().iterator().next());
        }
    }

    private void announce(MulticastSocket u, boolean join) {
        byte[] b = Cast.encodeBeacon(nodeId, port);
        Set<InetAddress> targets = new HashSet<>();
        try {
            InetAddress group = InetAddress.getByName(Cast.MULTICAST);
            targets.add(InetAddress.getByName("255.255.255.255"));
            // Adresa 255.255.255.255 jde jen výchozí cestou (v hotspotu ven mobilními daty), proto i každá síť zvlášť.
            for (NetworkInterface n : interfaces()) {
                for (InterfaceAddress a : n.getInterfaceAddresses()) {
                    if (a.getBroadcast() != null) targets.add(a.getBroadcast());
                }
                if (join) try { u.joinGroup(new InetSocketAddress(group, 0), n); } catch (IOException ignored) { }
                try {
                    u.setNetworkInterface(n);
                    u.send(new DatagramPacket(b, b.length, group, Cast.PORT));
                } catch (IOException ignored) { }
            }
        } catch (IOException ignored) { }
        for (InetAddress t : targets) {
            try { u.send(new DatagramPacket(b, b.length, t, Cast.PORT)); } catch (IOException ignored) { }
        }
    }

    private void tickLoop() {
        long n = 0;
        while (running) {
            MulticastSocket u;
            boolean quiet;
            synchronized (lock) {
                u = udp;
                quiet = channels.isEmpty();
                long t = now();
                for (Map.Entry<Closeable, Long> e : pending.entrySet()) if (e.getValue() < t) closeQuietly(e.getKey());
                seen.values().removeIf(s -> t - s.last > 60_000);
                near.values().removeIf(x -> t - x.last > 60_000 && x.busyUntil < t);
                for (Channel c : channels) {
                    c.gossip.entrySet().removeIf(e -> t - e.getValue().last > 300_000 && !linked(c, e.getKey()));
                    for (Link l : c.links) {
                        if (t - l.lastIn > l.idle()) l.ws.abort();
                        else if (n % 15 == 14) l.send(Cast.encodeEmpty(Cast.PING));
                    }
                    nextDownload(c);
                    if (dialing) dial(c, t);
                }
            }
            if (u != null && !quiet && n % 3 == 0) announce(u, n % 30 == 0);
            n++;
            pause(1000);
        }
    }

    private static boolean linked(Channel c, String hex) {
        for (Link l : c.links) if (l.peerHex.equals(hex)) return true;
        return false;
    }

    private static boolean linkedByNetwork(Channel c, String hex) {
        for (Link l : c.links) if (l.peerHex.equals(hex) && !l.ws.ble()) return true;
        return false;
    }

    private static Retry retry(Channel c, String key) {
        Retry r = c.retries.get(key);
        if (r == null) {
            if (c.retries.size() >= 4 * MAX_PEERS) c.retries.values().removeIf(x -> !x.busy);
            c.retries.put(key, r = new Retry());
        }
        return r;
    }

    private static int busy(Channel c, long t) {
        while (!c.failures.isEmpty() && t - c.failures.peek() > 3_600_000) c.failures.poll();
        int busy = 0;
        for (Retry r : c.retries.values()) if (r.busy) busy++;
        return busy;
    }

    /** Připojí se k uzlům, které jsou v síti vidět nebo je ohlásil jiný uzel. Pod lock. */
    private void dial(Channel c, long t) {
        Map<String, Seen> all = new LinkedHashMap<>(seen);
        all.putAll(c.gossip);
        int busy = busy(c, t);
        for (Map.Entry<String, Seen> e : all.entrySet()) {
            String hex = e.getKey();
            Seen s = e.getValue();
            if (busy >= 4 || c.failures.size() + busy >= 10) return;
            if (s.addresses.isEmpty() || linkedByNetwork(c, hex)) continue;
            // Začíná menší nodeId, druhý až po deseti sekundách.
            if (nodeHex.compareTo(hex) > 0 && t - s.first < 10_000) continue;
            Retry r = retry(c, hex);
            if (r.busy || t < r.next) continue;
            r.busy = true;
            busy++;
            List<InetSocketAddress> at = new ArrayList<>(s.addresses);
            thread("cast-dial", () -> call(c, r, at));
        }
    }

    private void call(Channel c, Retry r, List<InetSocketAddress> addresses) {
        Boolean right = null;
        for (InetSocketAddress a : addresses) {
            if (!running || right != null) break;
            WebSocket ws = null;
            try {
                ws = WebSocket.connect(a.getAddress(), a.getPort(), 3000);
                right = greet(c, r, ws);
            } catch (Exception ignored) {
                // Uzel na téhle adrese není dostupný; zkusí se další.
            } finally {
                if (ws != null) ws.abort();
            }
        }
        settle(c, r, right);
    }

    /** Představí se a ověří heslo: null = protějšek neodpověděl, false = jiné heslo, true = spojení proběhlo. */
    private Boolean greet(Channel c, Retry r, Pipe ws) throws Exception {
        Cast.Client hs = new Cast.Client(c.secret, nodeId, Cast.ROLE_NODE);
        ws.write(hs.hello());
        byte[] offer = ws.read(1024);
        if (offer == null) return null;
        Cast.Session session = hs.onOffer(offer);
        if (session == null) return false;
        ws.write(session.confirm());
        synchronized (lock) {
            // Navázané spojení už nezabírá místo mezi čtyřmi souběžnými pokusy.
            r.wrong = r.offline = 0;
            r.busy = false;
            r.next = now() + 2_000;
        }
        try {
            run(new Link(ws, session, c, true));
        } catch (Exception ignored) {
            // Přerušené spojení; heslo bylo správné.
        }
        return true;
    }

    private void settle(Channel c, Retry r, Boolean right) {
        synchronized (lock) {
            r.busy = false;
            if (right == null) {
                r.next = now() + Math.min(120_000L, 5_000L << Math.min(r.offline++, 5));
            } else if (right) {
                r.next = now() + 2_000;
            } else {
                c.failures.add(now());
                r.next = now() + Math.min(3_600_000L, 30_000L << Math.min(r.wrong++, 7));
            }
        }
    }

    // ---------------------------------------------------------------- BLE

    /** Reklama jiného uzlu (tag = první 4 bajty jeho nodeId). Chodí opakovaně, proto tu není vlastní časovač. */
    public void bleNearby(String mac, int tag) {
        Radio r = radio;
        String hex = String.format(Locale.ROOT, "%08x", tag);
        synchronized (lock) {
            if (!running || r == null || tag == 0 || nodeHex.startsWith(hex)) return;
            long t = now();
            Near n = near.get(hex);
            if (n == null) {
                if (near.size() >= MAX_PEERS) return;
                near.put(hex, n = new Near());
            }
            n.mac = mac;
            n.last = t;
            if (t < n.busyUntil || !reachOnlyByBle(hex, t)) return;
            // Začíná menší nodeId, druhý až po deseti sekundách.
            if (nodeHex.compareTo(hex) > 0 && t - n.first < 10_000) return;
            // Jedno spojení = jeden kanál, proto se při neúspěchu kanály střídají.
            Channel pick = null;
            for (int i = 0; i < channels.size() && pick == null; i++) {
                Channel c = channels.get(n.turn++ % channels.size());
                Retry x = retry(c, "ble:" + hex);
                if (x.busy || t < x.next || c.failures.size() + busy(c, t) >= 10) continue;
                pick = c;
                n.retry = x;
            }
            if (pick == null) return;
            n.channel = pick;
            n.busyUntil = t + 25_000;
        }
        r.connect(mac);
    }

    /** Uzel není připojený v žádném kanálu a ani se k němu právě nejde dostat po síti. Pod lock. */
    private boolean reachOnlyByBle(String hex, long t) {
        for (Channel c : channels) for (Link l : c.links) if (l.peerHex.startsWith(hex)) return false;
        for (Map.Entry<String, Seen> e : seen.entrySet()) {
            if (e.getKey().startsWith(hex) && t - e.getValue().first < 20_000) return false;
        }
        return true;
    }

    /** Navázané BLE spojení. Neblokuje. */
    public void bleStream(InputStream in, OutputStream out, Closeable end, String mac, boolean initiator) {
        StreamPipe p = new StreamPipe(in, out, end, "ble:" + mac);
        if (!admit(p.key(), p.address(), 30_000)) {
            p.abort();
            return;
        }
        thread("cast-ble", () -> {
            try {
                if (initiator) callBle(p, mac);
                else accepted(p);
            } catch (Exception ignored) {
                // Přerušené nebo cizí spojení; nic z něj nezůstává.
            } finally {
                release(p.key());
                p.abort();
            }
        });
    }

    private void callBle(StreamPipe p, String mac) {
        Near n = null;
        Channel c;
        Retry r;
        synchronized (lock) {
            for (Near x : near.values()) if (mac.equals(x.mac) && x.channel != null) n = x;
            if (n == null) return;
            c = n.channel;
            r = n.retry;
            n.channel = null;
            r.busy = true;
        }
        Boolean right = null;
        try {
            right = greet(c, r, p);
        } catch (Exception ignored) {
            // Spojení se přerušilo během ověřování.
        }
        synchronized (lock) {
            settle(c, r, right);
            n.busyUntil = 0;
        }
    }

    /** Omezení pokusů o heslo: 5 za minutu z jedné adresy a 30 za 10 minut celkem. */
    static final class Attempts {
        private final Map<String, ArrayDeque<Long>> perIp = new HashMap<>();
        private final ArrayDeque<Long> all = new ArrayDeque<>();

        /** Vrátí lístek pokusu, nebo null, když je limit vyčerpaný. */
        synchronized Long begin(String ip, long t) {
            while (!all.isEmpty() && t - all.peek() >= 600_000) all.poll();
            perIp.values().removeIf(q -> {
                while (!q.isEmpty() && t - q.peek() >= 60_000) q.poll();
                return q.isEmpty();
            });
            ArrayDeque<Long> q = perIp.get(ip);
            if (all.size() >= 30 || (q != null && q.size() >= 5)) return null;
            if (q == null) perIp.put(ip, q = new ArrayDeque<>());
            q.add(t);
            all.add(t);
            return t;
        }

        synchronized void success(String ip, Long ticket) {
            all.removeFirstOccurrence(ticket);
            ArrayDeque<Long> q = perIp.get(ip);
            if (q != null) q.removeFirstOccurrence(ticket);
        }
    }

    // ---------------------------------------------------------------- pomocné

    /** Jen místní síť, VPN a vlastní podsítě; telefon s veřejnou IPv6 nesmí být dostupný z internetu. */
    static boolean local(InetAddress a) {
        if (a.isLoopbackAddress() || a.isSiteLocalAddress() || a.isLinkLocalAddress()) return true;
        byte[] b = a.getAddress();
        if (b.length == 4 && (b[0] & 0xFF) == 100 && (b[1] & 0xC0) == 64) return true;
        if (b.length == 16 && (b[0] & 0xFE) == 0xFC) return true;
        for (NetworkInterface n : interfaces()) {
            for (InterfaceAddress own : n.getInterfaceAddresses()) {
                if (samePrefix(b, own.getAddress().getAddress(), own.getNetworkPrefixLength())) return true;
            }
        }
        return false;
    }

    static boolean samePrefix(byte[] a, byte[] b, int bits) {
        if (a.length != b.length || bits < (a.length == 4 ? 8 : 48)) return false;
        for (int i = 0; i < bits; i++) {
            if (((a[i / 8] ^ b[i / 8]) >> (7 - i % 8) & 1) != 0) return false;
        }
        return true;
    }

    private static List<NetworkInterface> interfaces() {
        List<NetworkInterface> out = new ArrayList<>();
        try {
            for (NetworkInterface n : Collections.list(NetworkInterface.getNetworkInterfaces())) {
                String s = n.getName();
                // Mobilní data nejsou místní síť.
                if (!n.isUp() || n.isLoopback() || s.startsWith("rmnet") || s.startsWith("ccmni")
                        || s.startsWith("pdp") || s.startsWith("v4-rmnet")) continue;
                out.add(n);
            }
        } catch (Exception ignored) { }
        return out;
    }

    private static List<InetAddress> ownAddresses() {
        List<InetAddress> v4 = new ArrayList<>();
        List<InetAddress> v6 = new ArrayList<>();
        for (NetworkInterface n : interfaces()) {
            for (InetAddress a : Collections.list(n.getInetAddresses())) {
                if (a instanceof Inet4Address) v4.add(a);
                else if (!a.isLinkLocalAddress()) v6.add(a);
            }
        }
        v4.addAll(v6);
        return v4;
    }

    static String hostPort(InetAddress a, int port) {
        String h = a.getHostAddress();
        int zone = h.indexOf('%');
        if (zone >= 0) h = h.substring(0, zone);
        return (a instanceof Inet6Address ? "[" + h + "]" : h) + ":" + port;
    }

    private static MessageDigest sha256() {
        try {
            return MessageDigest.getInstance("SHA-256");
        } catch (java.security.GeneralSecurityException e) {
            throw new IllegalStateException(e);
        }
    }

    /** Monotónní čas: změna hodin v telefonu nesmí zrušit omezení pokusů. */
    static long now() { return System.nanoTime() / 1_000_000; }

    private void pause(long ms) {
        try {
            Thread.sleep(ms);
        } catch (InterruptedException e) {
            Thread.currentThread().interrupt();
        }
    }

    private static void thread(String name, Runnable r) {
        Thread t = new Thread(r, name);
        t.setDaemon(true);
        t.start();
    }

    private static void closeQuietly(Closeable s) {
        try { s.close(); } catch (IOException ignored) { }
    }

    private void log(String s) { listener.onCastLog(s); }
}
