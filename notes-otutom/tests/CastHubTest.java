package com.otutom.notes.cast;

import java.io.ByteArrayInputStream;
import java.io.File;
import java.io.IOException;
import java.io.InputStream;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.Socket;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.util.Arrays;
import java.util.List;
import java.util.Random;

import com.otutom.notes.core.Cast;
import com.otutom.notes.core.Crypto;
import com.otutom.notes.core.Spake2;

/** Uzly Vysílání na skutečných soketech (127.0.0.1). S parametrem --serve běží jako hostitel pro tests/cast-klient.js. */
public final class CastHubTest {
    private static final InetAddress LOCAL = InetAddress.getLoopbackAddress();

    private interface Check { boolean ok() throws Exception; }

    private static void check(boolean ok, String what) {
        if (!ok) throw new IllegalStateException(what);
    }

    private static void until(Check c, String what) throws Exception {
        long end = System.nanoTime() + 30_000_000_000L;
        while (!c.ok()) {
            if (System.nanoTime() > end) throw new IllegalStateException("Nedočkal jsem se: " + what);
            Thread.sleep(20);
        }
    }

    /**
     * Dočasná složka uzlu: v $TMPDIR (cast.sh ho míří do své složky, kterou maže), jinak v /tmp;
     * smaže se i s obsahem při každém konci JVM (i po výjimce nebo Ctrl+C), dřív zůstávaly stovky cast-* v /tmp.
     */
    private static File tempDir(String prefix) throws IOException {
        String base = System.getenv("TMPDIR");
        File dir = (base != null && new File(base).isDirectory()
                ? Files.createTempDirectory(new File(base).toPath(), prefix) : Files.createTempDirectory(prefix)).toFile();
        Runtime.getRuntime().addShutdownHook(new Thread(() -> deleteTree(dir)));
        return dir;
    }

    private static void deleteTree(File f) {
        File[] l = f.isDirectory() && !Files.isSymbolicLink(f.toPath()) ? f.listFiles() : null;
        if (l != null) for (File x : l) deleteTree(x);
        f.delete();
    }

    private static CastHub hub(String name) throws IOException {
        File dir = tempDir("cast-" + name);
        CastHub h = new CastHub(name, "test", dir, f -> Files.readAllBytes(new File("app/assets/cast", f).toPath()),
                new CastHub.Listener() {
                    @Override public void onCastChanged() { }
                    @Override public void onCastLog(String s) { System.err.println("[" + name + "] " + s); }
                });
        h.start(0, false);
        return h;
    }

    private static void meet(CastHub a, CastHub b) {
        a.onBeacon(b.id(), new InetSocketAddress(LOCAL, b.port()));
        b.onBeacon(a.id(), new InetSocketAddress(LOCAL, a.port()));
    }

    private static Cast.Item find(CastHub h, CastHub.Channel c, String title) {
        for (Cast.Item i : h.items(c)) if (i.title.equals(title)) return i;
        return null;
    }

    private static boolean has(CastHub h, CastHub.Channel c, String title, String text) {
        Cast.Item i = find(h, c, title);
        return i != null && i.text.equals(text);
    }

    private static void nodes() throws Exception {
        CastHub a = hub("A"), b = hub("B"), d = hub("D");
        CastHub.Channel ca = a.addChannel("482913"), cb = b.addChannel(" 482913 "), cd = d.addChannel("482913");
        CastHub.Channel other = b.addChannel("jiný kanál");
        check(a.addChannel("482913") == null, "stejné heslo dvakrát");
        a.putText(ca, null, "před", "spojením");
        b.putText(cb, null, "odkaz", "https://example.com/x");
        b.putText(other, null, "tajné", "jiný kanál");
        meet(a, b);
        until(() -> has(b, cb, "před", "spojením") && has(a, ca, "odkaz", "https://example.com/x"), "dorovnání A-B");
        check(find(a, ca, "odkaz").kind == Cast.KIND_LINK, "druh odkaz");

        // D zná jen A; o uzlu B se dozví od něj a spojí se i přímo.
        meet(a, d);
        until(() -> has(d, cd, "odkaz", "https://example.com/x"), "dorovnání přes A");
        until(() -> d.people(cd).size() == 2 && b.people(cb).size() == 2, "D a B se našly přes A");

        d.putText(cd, find(d, cd, "před").id, "před", "změněno na D");
        until(() -> has(a, ca, "před", "změněno na D") && has(b, cb, "před", "změněno na D"), "úprava všude");
        a.delete(ca, find(a, ca, "odkaz").id);
        until(() -> find(b, cb, "odkaz") == null && find(d, cd, "odkaz") == null, "smazání všude");
        check(find(a, ca, "tajné") == null && find(d, cd, "tajné") == null, "obsah jiného kanálu unikl");

        byte[] data = new byte[5 * 1024 * 1024 + 123];
        new Random(1).nextBytes(data);
        check(a.putFile(ca, "velký.bin", "application/octet-stream", new ByteArrayInputStream(data)), "putFile");
        a.putFile(ca, "prázdný.txt", "text/plain", new ByteArrayInputStream(new byte[0]));
        for (CastHub h : Arrays.asList(b, d)) {
            CastHub.Channel c = h == b ? cb : cd;
            until(() -> find(h, c, "velký.bin") != null && h.file(find(h, c, "velký.bin")) != null
                    && find(h, c, "prázdný.txt") != null && h.file(find(h, c, "prázdný.txt")) != null, "soubory");
            check(Arrays.equals(Files.readAllBytes(h.file(find(h, c, "velký.bin")).toPath()), data), "obsah souboru");
        }
        File copy = b.file(find(b, cb, "velký.bin"));
        a.delete(ca, find(a, ca, "velký.bin").id);
        until(() -> !copy.exists(), "soubor smazané položky zmizí z disku");

        a.stop();
        until(() -> b.people(cb).size() == 1 && d.people(cd).size() == 1, "odchod A");
        check(has(b, cb, "před", "změněno na D"), "obsah zůstává bez A");
        b.stop();
        d.stop();
    }

    /** Soubor z jednoho kanálu se nesmí dát stáhnout přes jiný, ani když klient zná otisk. */
    private static void isolation() throws Exception {
        CastHub h = hub("H");
        CastHub.Channel secret = h.addChannel("první heslo");
        h.addChannel("druhé heslo");
        byte[] data = Crypto.utf8("tajný obsah");
        h.putFile(secret, "t", "", new ByteArrayInputStream(data));
        WebSocket ws = WebSocket.connect(LOCAL, h.port(), 3000);
        Cast.Session s = login(ws, "druhé heslo");
        check(s != null, "druhé heslo");
        ws.write(s.confirm());
        ws.write(s.seal(Cast.encodeGetFile(Crypto.sha256(data), 0)));
        while (true) {
            byte[] m = s.open(ws.read(Cast.MAX_FRAME));
            check(m[0] != Cast.CHUNK_DATA, "soubor unikl do jiného kanálu");
            if (m[0] == Cast.SUMMARY) check(Cast.decodeSummary(m).isEmpty(), "seznam unikl do jiného kanálu");
            if (m[0] == Cast.FILE_ERROR) break;
        }
        ws.abort();
        h.stop();
    }

    /** Náhrada BLE: „MAC“ je jméno uzlu, spojení dva proudy přes místní soket. */
    private static final class Air implements CastHub.Radio {
        static final java.util.Map<String, CastHub> HUBS = new java.util.concurrent.ConcurrentHashMap<>();
        final String mac;
        final CastHub hub;
        final java.util.concurrent.atomic.AtomicInteger calls = new java.util.concurrent.atomic.AtomicInteger();

        Air(String mac, CastHub hub) {
            this.mac = mac;
            this.hub = hub;
            HUBS.put(mac, hub);
            hub.setRadio(this);
        }

        @Override public void start(String nodeHex) { }
        @Override public void stop() { }
        @Override public void connect(String to) {
            calls.incrementAndGet();
            try (java.net.ServerSocket srv = new java.net.ServerSocket(0, 1, LOCAL)) {
                Socket a = new Socket(LOCAL, srv.getLocalPort());
                Socket b = srv.accept();
                HUBS.get(to).bleStream(b.getInputStream(), b.getOutputStream(), b, mac, false);
                hub.bleStream(a.getInputStream(), a.getOutputStream(), a, to, true);
            } catch (IOException e) {
                throw new java.io.UncheckedIOException(e);
            }
        }

        void hears(Air o) { hub.bleNearby(o.mac, (int) Long.parseLong(o.hub.id().substring(0, 8), 16)); }
    }

    private static boolean overBle(CastHub h, CastHub.Channel c) {
        List<String> p = h.people(c);
        return p.size() == 1 && p.get(0).endsWith("(Bluetooth)");
    }

    private static void ble() throws Exception {
        CastHub a = hub("BA"), b = hub("BB");
        a.dialing = b.dialing = false;
        Air ra = new Air("AA:01", a), rb = new Air("AA:02", b);
        CastHub.Channel ca = a.addChannel("jen tady u mě"), cb = b.addChannel("jiné heslo");
        ra.hears(ra);
        check(ra.calls.get() == 0, "vlastní reklama");
        a.putText(ca, null, "cizí", "tajné");
        Check near = () -> { ra.hears(rb); rb.hears(ra); return ra.calls.get() + rb.calls.get() > 0; };
        until(near, "pokus s jiným heslem");
        until(() -> ca.failures.size() + cb.failures.size() == 1, "započtený neúspěch");
        // Po neúspěchu 30 s ticho: další reklama nesmí heslo zkoušet znovu.
        near.ok();
        check(ra.calls.get() + rb.calls.get() == 1, "opakovaný pokus bez čekání");
        check(b.items(cb).isEmpty() && a.people(ca).isEmpty(), "spojení s jiným heslem");

        CastHub.Channel sa = a.addChannel("společné heslo"), sb = b.addChannel("společné heslo");
        a.putText(sa, null, "t", "přes vzduch");
        byte[] small = new byte[300_000], big = new byte[(int) CastHub.MAX_FILE_BLE + 1];
        new Random(5).nextBytes(small);
        a.putFile(sa, "malý", "", new ByteArrayInputStream(small));
        a.putFile(sa, "velký", "", new ByteArrayInputStream(big));
        until(() -> { near.ok(); return has(b, sb, "t", "přes vzduch"); }, "dorovnání přes BLE");
        check(overBle(a, sa) && overBle(b, sb), "spojení je přes BLE");
        until(() -> find(b, sb, "malý") != null && b.file(find(b, sb, "malý")) != null, "malý soubor přes BLE");
        check(Arrays.equals(Files.readAllBytes(b.file(find(b, sb, "malý")).toPath()), small), "obsah malého souboru");
        // Pozdější text dorazil, takže dotaz na velký soubor by už běžel.
        a.putText(sa, null, "potom", "x");
        until(() -> has(b, sb, "potom", "x"), "další text");
        check(b.file(find(b, sb, "velký")) == null && b.progress(sb, find(b, sb, "velký")) < 0 && b.needsNetwork(sb, find(b, sb, "velký")), "velký soubor jen po síti");
        int before = ra.calls.get() + rb.calls.get();
        near.ok();
        check(ra.calls.get() + rb.calls.get() == before, "připojenému uzlu se nevolá");

        // Síťové adresy si uzly řekly přes BLE: jakmile síť jde, převezme spojení a dotáhne i velký soubor.
        a.dialing = b.dialing = true;
        until(() -> b.file(find(b, sb, "velký")) != null, "velký soubor po síti");
        until(() -> a.people(sa).size() == 1 && !overBle(a, sa) && b.people(sb).size() == 1 && !overBle(b, sb), "síť má přednost");
        a.stop();
        b.stop();
    }

    /** Poškozené délky nesmí nic alokovat ani projít. */
    private static void framing() throws Exception {
        java.io.ByteArrayOutputStream out = new java.io.ByteArrayOutputStream();
        StreamPipe w = new StreamPipe(null, out, () -> { }, "x");
        w.write(new byte[]{1, 2, 3});
        w.close(0);
        StreamPipe r = new StreamPipe(new ByteArrayInputStream(out.toByteArray()), null, () -> { }, "x");
        check(Arrays.equals(r.read(3), new byte[]{1, 2, 3}) && r.read(3) == null, "délka a konec");
        for (byte[] bad : new byte[][]{{0x7F, -1, -1, -1}, {-1, -1, -1, -1}, {0, 0, 0, 4, 1, 2, 3, 4}, {0, 0, 0, 2, 1}, {0}}) {
            try {
                new StreamPipe(new ByteArrayInputStream(bad), null, () -> { }, "x").read(3);
                throw new IllegalStateException("přijatá délka " + Arrays.toString(bad));
            } catch (IOException expected) { /* správně */ }
        }
    }

    private static Cast.Session login(WebSocket ws, String password) throws Exception {
        Cast.Client c = new Cast.Client(new Spake2.Secret(Cast.passwordToW(password)), Crypto.random(16), Cast.ROLE_BROWSER);
        ws.write(c.hello());
        byte[] offer = ws.read(1024);
        return offer == null ? null : c.onOffer(offer);
    }

    private static void limits() throws Exception {
        CastHub.Attempts t = new CastHub.Attempts();
        for (int i = 0; i < 5; i++) check(t.begin("x", i) != null, "prvních pět");
        check(t.begin("x", 10) == null && t.begin("y", 10) != null, "šestý z jedné adresy");
        check(t.begin("x", 60_100) != null, "po minutě znovu");
        for (int i = 0; i < 23; i++) check(t.begin("z" + i, 60_200) != null, "celkem " + i);
        check(t.begin("nový", 60_300) == null, "celkový limit");
        check(t.begin("nový", 700_000) != null, "po deseti minutách");
        CastHub.Attempts g = new CastHub.Attempts();
        for (int i = 0; i < 100; i++) g.success("x", g.begin("x", i));
        check(g.begin("x", 200) != null, "úspěch se nepočítá");

        CastHub h = hub("L");
        h.addChannel("správné heslo");
        for (int i = 0; i < 5; i++) {
            WebSocket ws = WebSocket.connect(LOCAL, h.port(), 3000);
            check(login(ws, "špatné heslo") == null, "špatné heslo");
            ws.abort();
        }
        WebSocket ws = WebSocket.connect(LOCAL, h.port(), 3000);
        check(login(ws, "správné heslo") == null, "po pěti pokusech se nesmí nabídnout nic");
        h.stop();
    }

    private static String http(CastHub h, String head) throws IOException {
        try (Socket s = new Socket(LOCAL, h.port())) {
            s.setSoTimeout(5000);
            s.getOutputStream().write((head + "\r\n\r\n").getBytes(StandardCharsets.ISO_8859_1));
            InputStream in = s.getInputStream();
            java.io.ByteArrayOutputStream b = new java.io.ByteArrayOutputStream();
            byte[] buf = new byte[4096];
            for (int n; (n = in.read(buf)) > 0; ) b.write(buf, 0, n);
            return new String(b.toByteArray(), StandardCharsets.UTF_8);
        }
    }

    private static void web() throws Exception {
        CastHub h = hub("W");
        h.addChannel("heslo stránky");
        String ip = "127.0.0.1:" + h.port();
        check(http(h, "GET / HTTP/1.1\r\nHost: " + ip).startsWith("HTTP/1.1 200"), "stránka");
        for (String f : List.of("app.js", "crypto.js", "style.css")) {
            check(http(h, "GET /" + f + " HTTP/1.1\r\nHost: " + ip).startsWith("HTTP/1.1 200"), f);
        }
        check(http(h, "GET / HTTP/1.1\r\nHost: zly.example:6847").startsWith("HTTP/1.1 400"), "cizí jméno");
        check(http(h, "GET /../core/Cast.java HTTP/1.1\r\nHost: " + ip).startsWith("HTTP/1.1 404"), "cesta ven");
        check(http(h, "POST / HTTP/1.1\r\nHost: " + ip).startsWith("HTTP/1.1 405"), "POST");
        String up = "\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Key: AAAAAAAAAAAAAAAAAAAAAA==";
        check(http(h, "GET /ws HTTP/1.1\r\nHost: " + ip + "\r\nOrigin: http://zly.example" + up).startsWith("HTTP/1.1 403"), "cizí Origin");
        check(http(h, "GET /ws HTTP/1.1\r\nHost: " + ip + "\r\nOrigin: http://zly.example\r\nOrigin: http://" + ip + up).isEmpty(), "dvojí Origin");
        check(CastHub.parseAddress("192.168.1.5:6847") != null && CastHub.parseAddress("[fd00::1]:6847") != null, "adresa");
        for (String bad : List.of("8.8.8.8:80", "localhost:80", "239.255.68.47:6847", "192.168.1.5", "192.168.1.5:0", "x")) {
            check(CastHub.parseAddress(bad) == null, "přijatá adresa " + bad);
        }
        byte[] p = {10, 1, 2, 3};
        check(CastHub.samePrefix(p, new byte[]{10, 1, 2, 9}, 24) && !CastHub.samePrefix(p, new byte[]{10, 1, 3, 3}, 24), "podsíť");
        h.stop();
    }

    public static void main(String[] args) throws Exception {
        if (args.length > 0 && args[0].equals("--serve")) {
            CastHub h = hub("Telefon");
            CastHub.Channel c = h.addChannel(args[1]);
            h.putText(c, null, "", "Ahoj z telefonu 🐎");
            byte[] data = new byte[3 * 1024 * 1024 + 5];
            new Random(2).nextBytes(data);
            h.putFile(c, "telefon.bin", "", new ByteArrayInputStream(data));
            System.out.println("PORT " + h.port() + " " + h.id());
            // Řádek ze vstupu = text k vysílání; konec vstupu = konec hostitele.
            // „ble“ = BLE jako proud na místním portu (místo MAC), uzel bez sítě; „air <id> <port>“ = reklama protějšku.
            java.net.ServerSocket air = new java.net.ServerSocket(0, 4, LOCAL);
            h.setRadio(new CastHub.Radio() {
                @Override public void start(String nodeHex) { }
                @Override public void stop() { }
                @Override public void connect(String mac) {
                    try {
                        Socket s = new Socket(LOCAL, Integer.parseInt(mac));
                        h.bleStream(s.getInputStream(), s.getOutputStream(), s, mac, true);
                    } catch (IOException e) {
                        throw new java.io.UncheckedIOException(e);
                    }
                }
            });
            java.util.Scanner in = new java.util.Scanner(System.in, "UTF-8");
            while (in.hasNextLine()) {
                String s = in.nextLine();
                if (s.equals("?")) {
                    for (Cast.Item i : h.items(c)) {
                        File f = h.file(i);
                        System.out.println("ITEM " + i.author + "|" + i.title + "|" + i.text.replace("\n", "\\n") + "|"
                                + (f == null ? "-" : Crypto.hex(Crypto.sha256(Files.readAllBytes(f.toPath())))));
                    }
                    System.out.println("END");
                } else if (s.equals("stop")) h.stop();
                else if (s.equals("ble")) {
                    h.dialing = false;
                    Thread t = new Thread(() -> {
                        try {
                            while (true) {
                                Socket x = air.accept();
                                h.bleStream(x.getInputStream(), x.getOutputStream(), x, "protějšek", false);
                            }
                        } catch (IOException e) {
                            System.err.println("[Java] BLE: " + e);
                        }
                    });
                    t.setDaemon(true);
                    t.start();
                    System.out.println("AIR " + air.getLocalPort());
                } else if (s.startsWith("air ")) {
                    String[] p = s.split(" ");
                    h.bleNearby(p[2], (int) Long.parseLong(p[1].substring(0, 8), 16));
                } else if (s.startsWith("meet ")) {
                    String[] p = s.split(" ");
                    h.onBeacon(p[1], new InetSocketAddress(LOCAL, Integer.parseInt(p[2])));
                } else if (s.startsWith("del ")) {
                    for (Cast.Item i : h.items(c)) if (i.text.equals(s.substring(4))) h.delete(c, i.id);
                }
                else h.putText(c, null, "", s);
            }
            return;
        }
        nodes();
        isolation();
        limits();
        web();
        framing();
        ble();
        System.out.println("CastHubTest OK");
    }
}
