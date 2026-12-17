package com.otutom.notes.core;

import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Paths;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.List;

/**
 * Ověří Spake2.java proti RFC 9382 a vytvoří cast-vectors.json (protokol Vysílání/Lite).
 * Spouští gen.sh; v balíčku core je kvůli konstruktorům s pevnými náhodnými čísly.
 */
public final class GenCastVectors {
    private static final StringBuilder J = new StringBuilder("{\n");

    public static void main(String[] a) throws Exception {
        rfc(a[0]);
        passwords();
        Spake2.Secret right = new Spake2.Secret(Cast.passwordToW("482913"));
        Spake2.Secret other = new Spake2.Secret(Cast.passwordToW("jiný kanál"));
        handshake(right, other);
        messages();
        negative(right, other);
        J.setLength(J.length() - 2);
        J.append("\n}\n");
        Files.write(Paths.get(a[1]), J.toString().getBytes(StandardCharsets.UTF_8));
        System.out.println("cast-vectors: OK");
    }

    private static void rfc(String file) throws Exception {
        int n = 0;
        for (String line : Files.readAllLines(Paths.get(file))) {
            if (line.startsWith("#") || line.isEmpty()) continue;
            String[] f = line.split(" ");
            byte[] idA = Crypto.utf8(f[0].equals("-") ? "" : f[0]);
            byte[] idB = Crypto.utf8(f[1].equals("-") ? "" : f[1]);
            byte[][] v = new byte[8][];
            for (int i = 0; i < 8; i++) v[i] = Crypto.unhex(f[i + 2]);
            Spake2.Secret s = new Spake2.Secret(v[0]);
            eq(Spake2.shareA(s, v[1]), v[3], "pA");
            eq(Spake2.shareB(s, v[2]), v[4], "pB");
            for (Spake2.Keys k : new Spake2.Keys[]{
                    Spake2.finishA(s, v[1], idA, idB, v[3], v[4], new byte[0]),
                    Spake2.finishB(s, v[2], idA, idB, v[3], v[4], new byte[0])}) {
                eq(k.ke, v[5], "Ke");
                eq(k.confirmA, v[6], "confA");
                eq(k.confirmB, v[7], "confB");
            }
            n++;
        }
        check(n == 4, "čekám 4 vektory RFC, je jich " + n);
        System.out.println("RFC 9382: " + n + " vektory OK");
    }

    private static void passwords() {
        // NFC/NFD, mezery na krajích, emoji, dlouhé heslo
        String[] in = {"482913", "  482913\r\n", "jiný kanál", "jiny\u0301 kana\u0301l", "klíč 🔑 domů",
                "dlouhé heslo s více než šedesáti čtyřmi bajty, aby HMAC klíč nejdřív zhašoval", "\u00a0nbsp\u00a0"};
        List<String> out = new ArrayList<>();
        for (String s : in) out.add("{\"password\":" + ascii(s) + ",\"w\":\"" + Crypto.hex(Cast.passwordToW(s)) + "\"}");
        check(Arrays.equals(Cast.passwordToW(in[0]), Cast.passwordToW(in[1])), "ořez");
        check(Arrays.equals(Cast.passwordToW(in[2]), Cast.passwordToW(in[3])), "NFC");
        check(Cast.passwordOk("123456") && !Cast.passwordOk("12345 ") && !Cast.passwordOk("🔑🔑🔑"), "délka hesla");
        J.append("\"passwords\":[\n").append(String.join(",\n", out)).append("],\n");
    }

    private static void handshake(Spake2.Secret right, Spake2.Secret other) throws Exception {
        byte[] idA = fill(0x11, 16);
        byte[] idB = fill(0xA0, 16);
        byte[] x = Crypto.sha256(Crypto.utf8("x"));
        byte[] y0 = Crypto.sha256(Crypto.utf8("y0"));
        byte[] y1 = Crypto.sha256(Crypto.utf8("y1"));
        List<String> out = new ArrayList<>();
        for (int role = 0; role <= 1; role++) {
            Cast.Client c = new Cast.Client(right, idA, role, x);
            Cast.Server s = new Cast.Server(Arrays.asList(other, right), idB, c.hello(), Arrays.asList(y0, y1));
            Cast.Session cs = c.onOffer(s.offer());
            check(cs != null && cs.channel == 1, "klient nenašel kanál");
            Cast.Session ss = s.onConfirm(cs.confirm());
            check(ss != null && ss.channel == 1 && Arrays.equals(ss.peerId, idA) && Arrays.equals(cs.peerId, idB), "server");
            List<String> ab = new ArrayList<>();
            List<String> ba = new ArrayList<>();
            for (int i = 0; i < 3; i++) {
                byte[] plain = Crypto.utf8("zpráva " + i);
                byte[] f = cs.seal(plain);
                byte[] g = ss.seal(plain);
                eq(ss.open(f), plain, "A>B");
                eq(cs.open(g), plain, "B>A");
                ab.add(q(f));
                ba.add(q(g));
            }
            out.add("{\"role\":" + role + ",\"idA\":" + q(idA) + ",\"idB\":" + q(idB) + ",\"x\":" + q(x)
                    + ",\"y\":[" + q(y0) + "," + q(y1) + "],\"passwords\":[" + ascii("jiný kanál") + ",\"482913\"]"
                    + ",\"hello\":" + q(c.hello()) + ",\"offer\":" + q(s.offer()) + ",\"confirm\":" + q(cs.confirm())
                    + ",\"framesAB\":" + ab + ",\"framesBA\":" + ba + "}");
        }
        J.append("\"handshakes\":[\n").append(String.join(",\n", out)).append("],\n");
    }

    private static void messages() throws Exception {
        List<String> m = new ArrayList<>();
        byte[] beacon = Cast.encodeBeacon(fill(1, 16), Cast.PORT);
        Cast.Beacon b = Cast.decodeBeacon(beacon, beacon.length);
        check(b != null && b.port == Cast.PORT && Arrays.equals(b.nodeId, fill(1, 16)), "beacon");
        msg(m, "beacon", beacon);

        byte[] info = Cast.encodeInfo(new Cast.Info("Tomášův mobil 📱", "Android 16", 6847));
        Cast.Info i = Cast.decodeInfo(info);
        eq(Cast.encodeInfo(i), info, "info");
        msg(m, "info", info);

        Cast.Peer p = new Cast.Peer();
        p.nodeId = fill(0x20, 16);
        p.name = "PC kancelář";
        p.addresses.add("192.168.1.20:6847");
        p.addresses.add("[fe80::1]:6847");
        p.ageSeconds = 42;
        Cast.Peer p2 = new Cast.Peer();
        p2.nodeId = fill(0x40, 16);
        p2.ble = "AA:BB:CC:DD:EE:FF";
        byte[] peers = Cast.encodePeers(Arrays.asList(p, p2));
        eq(Cast.encodePeers(Cast.decodePeers(peers)), peers, "peers");
        msg(m, "peers", peers);
        msg(m, "peers", Cast.encodePeers(new ArrayList<>()));

        byte[] sum = Cast.encodeSummary(Arrays.asList(new Cast.Mark(fill(3, 16), 7, fill(0xF0, 16)),
                new Cast.Mark(fill(4, 16), Cast.MAX_NUM, fill(5, 16))));
        eq(Cast.encodeSummary(Cast.decodeSummary(sum)), sum, "summary");
        msg(m, "summary", sum);

        for (int kind = 1; kind <= 3; kind++) {
            for (int del = 0; del <= 1; del++) {
                Cast.Item it = new Cast.Item();
                it.id = fill(kind * 16, 16);
                it.kind = kind;
                it.deleted = del == 1;
                it.version = 5 + kind;
                it.writer = fill(0xC0, 16);
                it.time = 1_797_500_000_123L;
                it.author = "Jiří";
                if (del == 0) {
                    it.title = kind == 3 ? "Nabídka č. 5.pdf" : "Název";
                    it.text = kind == 2 ? "https://example.com/?q=žluť" : "Příliš žluťoučký kůň\n🐎 druhý řádek";
                }
                if (kind == 3) {
                    it.sha256 = Crypto.sha256(Crypto.utf8("obsah"));
                    it.size = 5_000_000_000L;
                    it.mime = "application/pdf";
                }
                byte[] e = Cast.encodeItem(it);
                eq(Cast.encodeItem(Cast.decodeItem(e)), e, "item");
                msg(m, "item", e);
            }
        }
        byte[] sha = Crypto.sha256(Crypto.utf8("obsah"));
        byte[] get = Cast.encodeGetFile(sha, 131072);
        check(Cast.decodeGetFile(get).offset == 131072, "getFile");
        msg(m, "getFile", get);
        byte[] chunk = Cast.encodeChunk(new Cast.FilePart(sha, 65536, Crypto.utf8("část souboru")));
        eq(Cast.encodeChunk(Cast.decodeChunk(chunk)), chunk, "chunk");
        msg(m, "chunk", chunk);
        byte[] err = Cast.encodeFileError(sha);
        eq(Cast.decodeFileError(err), sha, "fileError");
        msg(m, "fileError", err);
        J.append("\"messages\":[\n").append(String.join(",\n", m)).append("],\n");
        check(Cast.newer(2, fill(0, 16), 1, fill(9, 16)) && !Cast.newer(1, fill(9, 16), 1, fill(9, 16))
                && Cast.newer(1, fill(0x80, 16), 1, fill(0x7F, 16)), "novější verze");
    }

    /** Co se musí odmítnout. */
    private static void negative(Spake2.Secret right, Spake2.Secret other) throws Exception {
        byte[] idA = fill(1, 16);
        byte[] idB = fill(2, 16);
        Cast.Client c = new Cast.Client(right, idA, 0);
        Cast.Server s = new Cast.Server(Arrays.asList(other), idB, c.hello());
        check(c.onOffer(s.offer()) == null, "špatné heslo prošlo u klienta");
        check(s.onConfirm(new Wire.BufOut(Cast.CONFIRM).u8(0).raw(new byte[32]).finish()) == null, "falešné potvrzení");
        check(s.onConfirm(new Wire.BufOut(Cast.CONFIRM).u8(9).raw(new byte[32]).finish()) == null, "index kanálu");
        byte[] bad = c.hello();
        bad[bad.length - 1] ^= 1;
        fails(() -> new Cast.Server(Arrays.asList(right), idB, bad), "bod mimo křivku");
        byte[] role = c.hello();
        role[18] = 1;
        Cast.Server changed = new Cast.Server(Arrays.asList(right), idB, role);
        check(c.onOffer(changed.offer()) == null, "podvržená role");
        fails(() -> new Cast.Server(Arrays.asList(right), idA, c.hello()), "sám se sebou");

        Cast.Server ok = new Cast.Server(Arrays.asList(right), idB, c.hello());
        Cast.Session cs = c.onOffer(ok.offer());
        Cast.Session ss = ok.onConfirm(cs.confirm());
        byte[] f0 = cs.seal(new byte[]{1});
        byte[] f1 = cs.seal(new byte[]{2});
        fails(() -> ss.open(f1), "přehozené pořadí");
        ss.open(f0);
        fails(() -> ss.open(f0), "zopakovaný rámec");
        fails(() -> cs.open(f1), "odražený rámec");
        byte[] huge = new Wire.BufOut(Cast.SUMMARY).u16(65535).finish();
        fails(() -> Cast.decodeSummary(huge), "moc položek");
        fails(() -> Cast.decodeInfo(new byte[0]), "prázdná zpráva");
    }

    private interface Run { void run() throws Exception; }

    private static void fails(Run r, String what) {
        try { r.run(); } catch (Exception e) { return; }
        throw new IllegalStateException("Mělo selhat: " + what);
    }

    private static void msg(List<String> m, String type, byte[] b) {
        m.add("{\"type\":\"" + type + "\",\"hex\":" + q(b) + "}");
    }

    private static byte[] fill(int from, int len) {
        byte[] b = new byte[len];
        for (int i = 0; i < len; i++) b[i] = (byte) (from + i);
        return b;
    }

    private static String q(byte[] b) { return "\"" + Crypto.hex(b) + "\""; }

    private static String ascii(String s) {
        StringBuilder sb = new StringBuilder("\"");
        for (char c : s.toCharArray()) {
            if (c < 32 || c > 126 || c == '"' || c == '\\') sb.append(String.format("\\u%04x", (int) c));
            else sb.append(c);
        }
        return sb.append('"').toString();
    }

    private static void eq(byte[] a, byte[] b, String what) { check(Arrays.equals(a, b), "Nesedí " + what); }

    private static void check(boolean ok, String what) { if (!ok) throw new IllegalStateException(what); }
}
