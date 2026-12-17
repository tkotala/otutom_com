package com.otutom.notes.core;

import java.io.IOException;
import java.math.BigInteger;
import java.text.Normalizer;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.List;

/**
 * Protokol Vysílání (Android) a Lite (Windows): navázání kanálu heslem,
 * šifrování spojení a zprávy. Popis: windows/spec/04-vysilani.md.
 * Bez Android API; C# protějšek je Cast.cs, shodu hlídá cast-vectors.json.
 */
public final class Cast {
    public static final int VERSION = 1;
    public static final int PORT = 6847;
    public static final String MULTICAST = "239.255.68.47";
    public static final int NODE_LEN = 16;
    public static final int MIN_PASSWORD = 6;
    public static final int MAX_CHANNELS = 4;
    public static final int MAX_FRAME = 1 << 20;
    public static final int CHUNK = 64 * 1024;
    public static final int MAX_TEXT = 200_000;
    public static final int MAX_NAME = 64;
    public static final int MAX_TITLE = 200;
    public static final int MAX_LIST = 10_000;
    /** Nejvyšší číslo verze i velikost souboru: 2^53-1, ať je přesně unese i JavaScript. */
    public static final long MAX_NUM = (1L << 53) - 1;
    static final int PBKDF2_ROUNDS = 100_000;

    public static final int ROLE_NODE = 0;
    public static final int ROLE_BROWSER = 1;

    public static final int HELLO = 0x01;
    public static final int OFFER = 0x02;
    public static final int CONFIRM = 0x03;
    public static final int INFO = 0x10;
    public static final int PEERS = 0x11;
    public static final int SUMMARY = 0x12;
    public static final int ITEM = 0x13;
    public static final int GET_FILE = 0x14;
    public static final int CHUNK_DATA = 0x15;
    public static final int FILE_ERROR = 0x16;
    public static final int PING = 0x17;
    public static final int PONG = 0x18;
    public static final int BYE = 0x19;

    public static final int KIND_TEXT = 1;
    public static final int KIND_LINK = 2;
    public static final int KIND_FILE = 3;

    private static final String LABEL = "otn-cast/1";
    private static final byte[] MAGIC = {'O', 'T', 'N', '1'};

    private Cast() {}

    // ---------------------------------------------------------------- heslo

    /** Ořízne mezery, tabulátory a konce řádků na krajích a sjednotí Unicode na NFC. */
    public static String normalizePassword(String s) {
        int a = 0;
        int b = s.length();
        while (a < b && blank(s.charAt(a))) a++;
        while (b > a && blank(s.charAt(b - 1))) b--;
        return Normalizer.normalize(s.substring(a, b), Normalizer.Form.NFC);
    }

    private static boolean blank(char c) { return c == ' ' || c == '\t' || c == '\r' || c == '\n'; }

    public static boolean passwordOk(String s) {
        String n = normalizePassword(s);
        return n.codePointCount(0, n.length()) >= MIN_PASSWORD;
    }

    /** Tajemství kanálu z hesla. Trvá stovky ms – volat jednou a mimo UI vlákno. */
    public static byte[] passwordToW(String password) {
        byte[] dk = pbkdf2(Crypto.utf8(normalizePassword(password)), Crypto.utf8(LABEL + "/kanal"), PBKDF2_ROUNDS, 40);
        byte[] v = new BigInteger(1, dk).mod(Spake2.N).toByteArray();
        byte[] w = new byte[32];
        int n = Math.min(v.length, 32);
        System.arraycopy(v, v.length - n, w, 32 - n, n);
        return w;
    }

    private static byte[] pbkdf2(byte[] password, byte[] salt, int rounds, int len) {
        try {
            javax.crypto.Mac mac = javax.crypto.Mac.getInstance("HmacSHA256");
            mac.init(new javax.crypto.spec.SecretKeySpec(password, "HmacSHA256"));
            byte[] out = new byte[len];
            for (int block = 1, off = 0; off < len; block++, off += 32) {
                mac.update(salt);
                byte[] u = mac.doFinal(new byte[]{(byte) (block >>> 24), (byte) (block >>> 16),
                        (byte) (block >>> 8), (byte) block});
                byte[] t = u.clone();
                for (int i = 1; i < rounds; i++) {
                    u = mac.doFinal(u);
                    for (int j = 0; j < 32; j++) t[j] ^= u[j];
                }
                System.arraycopy(t, 0, out, off, Math.min(32, len - off));
            }
            return out;
        } catch (java.security.GeneralSecurityException e) {
            throw new IllegalStateException(e);
        }
    }

    // ---------------------------------------------------------------- hledání v síti

    /** Oznámení po UDP. Schválně nenese nic odvozeného z hesla. */
    public static byte[] encodeBeacon(byte[] nodeId, int port) {
        return new Wire.BufOut('O').raw(new byte[]{'T', 'N', '1'}).u8(VERSION)
                .raw(node(nodeId)).u16(port).finish();
    }

    public static Beacon decodeBeacon(byte[] data, int len) {
        if (data == null || len != 23 || data.length < len) return null;
        for (int i = 0; i < 4; i++) if (data[i] != MAGIC[i]) return null;
        if (data[4] != VERSION) return null;
        int port = ((data[21] & 0xFF) << 8) | (data[22] & 0xFF);
        return port == 0 ? null : new Beacon(Arrays.copyOfRange(data, 5, 21), port);
    }

    public static final class Beacon {
        public final byte[] nodeId;
        public final int port;

        Beacon(byte[] nodeId, int port) {
            this.nodeId = nodeId;
            this.port = port;
        }
    }

    // ---------------------------------------------------------------- navázání spojení

    private static byte[] aad(int role) { return Wire.concat(Crypto.utf8(LABEL), new byte[]{(byte) role}); }

    /** Strana, která se připojuje (A). Zná jen jeden kanál. */
    public static final class Client {
        private final Spake2.Secret secret;
        private final byte[] x;
        private final byte[] id;
        private final int role;
        private final byte[] pA;

        public Client(Spake2.Secret secret, byte[] nodeId, int role) {
            this(secret, nodeId, role, Spake2.randomScalar());
        }

        Client(Spake2.Secret secret, byte[] nodeId, int role, byte[] x) {
            this.secret = secret;
            this.id = node(nodeId).clone();
            this.role = role;
            this.x = x;
            this.pA = Spake2.shareA(secret, x);
        }

        public byte[] hello() {
            return new Wire.BufOut(HELLO).u8(VERSION).raw(id).u8(role).raw(pA).finish();
        }

        /** Vrátí spojení s vyplněným confirm(), nebo null, když heslo nesedí s žádným kanálem. */
        public Session onOffer(byte[] msg) throws IOException {
            Wire.BufIn in = open(msg, OFFER);
            if (in.u8() != VERSION) throw new IOException("jiná verze protokolu");
            byte[] peer = in.fixed(NODE_LEN);
            if (Arrays.equals(peer, id)) throw new IOException("spojení sám se sebou");
            int count = in.u8();
            if (count < 1 || count > MAX_CHANNELS) throw new IOException("počet kanálů " + count);
            Session found = null;
            for (int i = 0; i < count; i++) {
                byte[] pB = in.fixed(Spake2.POINT_LEN);
                byte[] cB = in.fixed(Spake2.CONFIRM_LEN);
                if (found != null) continue;
                Spake2.Keys k;
                try {
                    k = Spake2.finishA(secret, x, id, peer, pA, pB, aad(role));
                } catch (IllegalArgumentException e) {
                    throw new IOException("neplatný bod", e);
                }
                if (Crypto.same(k.confirmB, cB)) {
                    found = new Session(k.ke, true, peer, role, i,
                            new Wire.BufOut(CONFIRM).u8(i).raw(k.confirmA).finish());
                }
            }
            in.requireEnd();
            return found;
        }
    }

    /** Strana, která spojení přijala (B). Nabídne všechny své kanály. */
    public static final class Server {
        private final byte[] id;
        private final byte[] peer;
        private final int role;
        private final Spake2.Keys[] keys;
        private final byte[] offer;

        public Server(List<Spake2.Secret> channels, byte[] nodeId, byte[] hello) throws IOException {
            this(channels, nodeId, hello, null);
        }

        Server(List<Spake2.Secret> channels, byte[] nodeId, byte[] hello, List<byte[]> fixedY) throws IOException {
            if (channels.isEmpty() || channels.size() > MAX_CHANNELS) throw new IOException("počet kanálů");
            id = node(nodeId).clone();
            Wire.BufIn in = open(hello, HELLO);
            if (in.u8() != VERSION) throw new IOException("jiná verze protokolu");
            peer = in.fixed(NODE_LEN);
            role = in.u8();
            byte[] pA = in.fixed(Spake2.POINT_LEN);
            in.requireEnd();
            if (role != ROLE_NODE && role != ROLE_BROWSER) throw new IOException("neznámá role");
            if (Arrays.equals(peer, id)) throw new IOException("spojení sám se sebou");
            keys = new Spake2.Keys[channels.size()];
            Wire.BufOut out = new Wire.BufOut(OFFER).u8(VERSION).raw(id).u8(keys.length);
            for (int i = 0; i < keys.length; i++) {
                byte[] y = fixedY == null ? Spake2.randomScalar() : fixedY.get(i);
                byte[] pB = Spake2.shareB(channels.get(i), y);
                try {
                    keys[i] = Spake2.finishB(channels.get(i), y, peer, id, pA, pB, aad(role));
                } catch (IllegalArgumentException e) {
                    throw new IOException("neplatný bod", e);
                }
                out.raw(pB).raw(keys[i].confirmB);
            }
            offer = out.finish();
        }

        public byte[] offer() { return offer; }

        /** Vrátí spojení (channel = pořadí kanálu), nebo null, když potvrzení nesedí. */
        public Session onConfirm(byte[] msg) throws IOException {
            Wire.BufIn in = open(msg, CONFIRM);
            int i = in.u8();
            byte[] cA = in.fixed(Spake2.CONFIRM_LEN);
            in.requireEnd();
            if (i >= keys.length || !Crypto.same(keys[i].confirmA, cA)) return null;
            return new Session(keys[i].ke, false, peer, role, i, null);
        }
    }

    /** Šifrované spojení: AES-256-GCM, vlastní klíč a počítadlo pro každý směr. */
    public static final class Session {
        public final byte[] peerId;
        public final int role;
        public final int channel;
        private final byte[] confirm;
        private final byte[] sendKey;
        private final byte[] recvKey;
        private final Object sendLock = new Object();
        private final Object recvLock = new Object();
        private long sent;
        private long received;

        Session(byte[] ke, boolean client, byte[] peerId, int role, int channel, byte[] confirm) {
            this.peerId = peerId;
            this.role = role;
            this.channel = channel;
            this.confirm = confirm;
            byte[] ab = Crypto.hkdf(ke, null, Crypto.utf8(LABEL + " A>B"));
            byte[] ba = Crypto.hkdf(ke, null, Crypto.utf8(LABEL + " B>A"));
            sendKey = client ? ab : ba;
            recvKey = client ? ba : ab;
        }

        /** Potvrzení, které klient pošle jako poslední nešifrovanou zprávu. */
        public byte[] confirm() { return confirm; }

        /** Pořadí zašifrování musí být pořadím odeslání (volat pod zámkem odesílání). */
        public byte[] seal(byte[] plain) throws Exception {
            if (plain.length + 16 > MAX_FRAME) throw new IOException("zpráva je moc velká");
            synchronized (sendLock) {
                return Crypto.aesGcmEncrypt(sendKey, nonce(sent++), null, plain);
            }
        }

        /** Vyhodí výjimku u poškozené, zopakované nebo přehozené zprávy; spojení se pak zavře. */
        public byte[] open(byte[] frame) throws Exception {
            if (frame.length < 17 || frame.length > MAX_FRAME) throw new IOException("délka rámce");
            synchronized (recvLock) {
                byte[] plain = Crypto.aesGcmDecrypt(recvKey, nonce(received), null, frame);
                received++;
                return plain;
            }
        }

        private static byte[] nonce(long n) {
            byte[] b = new byte[Crypto.NONCE_LEN];
            for (int i = 0; i < 8; i++) b[11 - i] = (byte) (n >>> (8 * i));
            return b;
        }
    }

    // ---------------------------------------------------------------- zprávy

    /** Položka kanálu. Novější je ta s vyšším version, při shodě s vyšším writer. */
    public static final class Item {
        public byte[] id;
        public int kind = KIND_TEXT;
        public boolean deleted;
        public long version;
        public byte[] writer;
        public long time;
        public String author = "";
        public String title = "";
        public String text = "";
        public byte[] sha256;
        public long size;
        public String mime = "";
    }

    /** Stručný stav položky pro dorovnání po připojení. */
    public static final class Mark {
        public final byte[] id;
        public final long version;
        public final byte[] writer;

        public Mark(byte[] id, long version, byte[] writer) {
            this.id = id;
            this.version = version;
            this.writer = writer;
        }
    }

    /** Uzel kanálu a kde se dá najít. ageSeconds místo času: hodiny uzlů se liší. */
    public static final class Peer {
        public byte[] nodeId;
        public String name = "";
        public List<String> addresses = new ArrayList<>();
        public String ble = "";
        public int ageSeconds;
    }

    public static final class Info {
        public final String name;
        public final String platform;
        public final int port;

        public Info(String name, String platform, int port) {
            this.name = name;
            this.platform = platform;
            this.port = port;
        }
    }

    public static final class FilePart {
        public final byte[] sha256;
        public final long offset;
        public final byte[] data;

        public FilePart(byte[] sha256, long offset, byte[] data) {
            this.sha256 = sha256;
            this.offset = offset;
            this.data = data;
        }
    }

    public static boolean newer(long versionA, byte[] writerA, long versionB, byte[] writerB) {
        if (versionA != versionB) return versionA > versionB;
        for (int i = 0; i < NODE_LEN; i++) {
            int d = (writerA[i] & 0xFF) - (writerB[i] & 0xFF);
            if (d != 0) return d > 0;
        }
        return false;
    }

    public static byte[] encodeInfo(Info v) {
        return new Wire.BufOut(INFO).str(v.name, MAX_NAME).str(v.platform, MAX_NAME).u16(v.port).finish();
    }

    public static Info decodeInfo(byte[] msg) throws IOException {
        Wire.BufIn in = open(msg, INFO);
        Info v = new Info(in.str(255), in.str(255), in.u16());
        in.requireEnd();
        return v;
    }

    public static byte[] encodePeers(List<Peer> peers) {
        Wire.BufOut out = new Wire.BufOut(PEERS).u16(peers.size());
        for (Peer p : peers) {
            out.raw(node(p.nodeId)).str(p.name, MAX_NAME).u8(p.addresses.size());
            for (String a : p.addresses) out.str(a, MAX_NAME);
            out.str(p.ble, MAX_NAME).i32(p.ageSeconds);
        }
        return out.finish();
    }

    public static List<Peer> decodePeers(byte[] msg) throws IOException {
        Wire.BufIn in = open(msg, PEERS);
        int n = in.u16();
        List<Peer> out = new ArrayList<>();
        for (int i = 0; i < n; i++) {
            Peer p = new Peer();
            p.nodeId = in.fixed(NODE_LEN);
            p.name = in.str(255);
            int a = in.u8();
            for (int j = 0; j < a; j++) p.addresses.add(in.str(255));
            p.ble = in.str(255);
            p.ageSeconds = in.i32();
            if (p.ageSeconds < 0) throw new IOException("stáří uzlu");
            out.add(p);
        }
        in.requireEnd();
        return out;
    }

    public static byte[] encodeSummary(List<Mark> marks) {
        if (marks.size() > MAX_LIST) throw new IllegalArgumentException("moc položek");
        Wire.BufOut out = new Wire.BufOut(SUMMARY).u16(marks.size());
        for (Mark m : marks) out.raw(node(m.id)).i64(m.version).raw(node(m.writer));
        return out.finish();
    }

    public static List<Mark> decodeSummary(byte[] msg) throws IOException {
        Wire.BufIn in = open(msg, SUMMARY);
        int n = in.u16();
        if (n > MAX_LIST) throw new IOException("moc položek");
        List<Mark> out = new ArrayList<>();
        for (int i = 0; i < n; i++) out.add(new Mark(in.fixed(NODE_LEN), num(in), in.fixed(NODE_LEN)));
        in.requireEnd();
        return out;
    }

    public static byte[] encodeItem(Item v) {
        Wire.BufOut out = new Wire.BufOut(ITEM).raw(node(v.id)).u8(v.kind).u8(v.deleted ? 1 : 0)
                .i64(v.version).raw(node(v.writer)).i64(v.time).str(v.author, MAX_NAME);
        if (v.deleted) return out.finish();
        out.str(v.title, MAX_TITLE).lstr(v.text, MAX_TEXT);
        if (v.kind == KIND_FILE) {
            if (v.sha256 == null || v.sha256.length != 32) throw new IllegalArgumentException("sha256");
            out.raw(v.sha256).i64(v.size).str(v.mime, MAX_NAME);
        }
        return out.finish();
    }

    public static Item decodeItem(byte[] msg) throws IOException {
        Wire.BufIn in = open(msg, ITEM);
        Item v = new Item();
        v.id = in.fixed(NODE_LEN);
        v.kind = in.u8();
        if (v.kind < KIND_TEXT || v.kind > KIND_FILE) throw new IOException("druh položky " + v.kind);
        int deleted = in.u8();
        if (deleted > 1) throw new IOException("příznak smazání");
        v.deleted = deleted == 1;
        v.version = num(in);
        v.writer = in.fixed(NODE_LEN);
        v.time = num(in);
        v.author = in.str(255);
        if (!v.deleted) {
            v.title = in.str(255);
            v.text = in.lstr(MAX_TEXT);
            if (v.kind == KIND_FILE) {
                v.sha256 = in.fixed(32);
                v.size = num(in);
                v.mime = in.str(255);
            }
        }
        in.requireEnd();
        return v;
    }

    public static byte[] encodeGetFile(byte[] sha256, long offset) {
        return new Wire.BufOut(GET_FILE).raw(sha256).i64(offset).finish();
    }

    public static FilePart decodeGetFile(byte[] msg) throws IOException {
        Wire.BufIn in = open(msg, GET_FILE);
        FilePart v = new FilePart(in.fixed(32), num(in), null);
        in.requireEnd();
        return v;
    }

    public static byte[] encodeChunk(FilePart v) {
        if (v.data.length > CHUNK) throw new IllegalArgumentException("blok");
        return new Wire.BufOut(CHUNK_DATA).raw(v.sha256).i64(v.offset).bytes(v.data).finish();
    }

    public static FilePart decodeChunk(byte[] msg) throws IOException {
        Wire.BufIn in = open(msg, CHUNK_DATA);
        FilePart v = new FilePart(in.fixed(32), num(in), in.bytes(CHUNK));
        in.requireEnd();
        return v;
    }

    public static byte[] encodeFileError(byte[] sha256) {
        return new Wire.BufOut(FILE_ERROR).raw(sha256).finish();
    }

    public static byte[] decodeFileError(byte[] msg) throws IOException {
        Wire.BufIn in = open(msg, FILE_ERROR);
        byte[] sha = in.fixed(32);
        in.requireEnd();
        return sha;
    }

    /** PING, PONG a BYE nemají obsah. */
    public static byte[] encodeEmpty(int type) { return new byte[]{(byte) type}; }

    private static long num(Wire.BufIn in) throws IOException {
        long v = in.i64();
        if (v < 0 || v > MAX_NUM) throw new IOException("číslo mimo rozsah");
        return v;
    }

    private static Wire.BufIn open(byte[] msg, int type) throws IOException {
        Wire.BufIn in = new Wire.BufIn(msg);
        int t = in.u8();
        if (t != type) throw new IOException("typ zprávy " + t);
        return in;
    }

    private static byte[] node(byte[] b) {
        if (b == null || b.length != NODE_LEN) throw new IllegalArgumentException("délka id");
        return b;
    }
}
