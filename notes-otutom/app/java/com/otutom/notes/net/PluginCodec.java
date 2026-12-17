package com.otutom.notes.net;

import java.io.IOException;
import java.security.interfaces.ECPrivateKey;
import java.security.interfaces.ECPublicKey;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.List;

import com.otutom.notes.core.Crypto;
import com.otutom.notes.core.Protocol;
import com.otutom.notes.core.Wire;
import com.otutom.notes.data.PluginRecord;

/** Kódování dat doplňků: podepsané záznamy a žádosti o synchronizaci. */
public final class PluginCodec {
    private static final String D_PLUGIN = "vatra/plugin/1";
    public static final int DIGEST_LEN = 8;

    private PluginCodec() {}

    public static final class Data {
        public final PluginRecord record;
        public final byte[] signature;

        Data(PluginRecord record, byte[] signature) {
            this.record = record;
            this.signature = signature;
        }
    }

    public static byte[] encode(PluginRecord r, ECPrivateKey priv) throws Exception {
        return encodePayload(r, Crypto.sign(priv, canonical(r)));
    }

    public static byte[] encodePayload(PluginRecord r, byte[] signature) throws IOException {
        check(r);
        return dropType(fields(new Wire.BufOut(0).u8(1), r).bytes(signature).finish());
    }

    public static Data decode(byte[] payload) throws Exception {
        Wire.BufIn in = new Wire.BufIn(payload);
        if (in.u8() != 1) throw new IOException("plugin version");
        String space = in.str(64);
        String plugin = in.str(Protocol.MAX_PLUGIN_ID);
        String collection = in.str(Protocol.MAX_PLUGIN_COLLECTION);
        String key = in.str(Protocol.MAX_PLUGIN_KEY);
        String json = in.lstr(Protocol.MAX_PLUGIN_JSON);
        long updated = in.i64();
        int deleted = in.u8();
        if (deleted > 1 || (deleted == 1 && !json.isEmpty())) throw new IOException("plugin deleted");
        String authorId = in.str(64);
        String authorName = in.str(Protocol.MAX_NAME);
        byte[] sig = in.bytes(200);
        in.requireEnd();
        PluginRecord r = new PluginRecord(space, plugin, collection, key, json, updated,
                deleted == 1, authorId, authorName);
        check(r);
        return new Data(r, sig);
    }

    public static boolean verify(Data d, ECPublicKey authorPub) {
        try {
            return Crypto.verify(authorPub, canonical(d.record), d.signature);
        } catch (Throwable t) {
            return false;
        }
    }

    static byte[] canonical(PluginRecord r) throws IOException {
        check(r);
        return fields(new Wire.BufOut(0).str(D_PLUGIN, 64).u8(1), r).finish();
    }

    /** Otisk obsahu: rozhoduje při shodném čase a pozná rozdílné verze. */
    public static byte[] digest(PluginRecord r) throws IOException {
        return Arrays.copyOf(Crypto.sha256(canonical(r)), DIGEST_LEN);
    }

    /** Pořadí verzí: čas, pak otisk (bez znaménka). Na všech zařízeních vyjde stejně. */
    public static int compare(long updatedA, byte[] digestA, long updatedB, byte[] digestB) {
        if (updatedA != updatedB) return updatedA < updatedB ? -1 : 1;
        for (int i = 0; i < DIGEST_LEN; i++) {
            int d = (digestA[i] & 0xff) - (digestB[i] & 0xff);
            if (d != 0) return d < 0 ? -1 : 1;
        }
        return 0;
    }

    private static Wire.BufOut fields(Wire.BufOut b, PluginRecord r) {
        return b.str(r.spaceId, 64).str(r.pluginId, Protocol.MAX_PLUGIN_ID)
                .str(r.collection, Protocol.MAX_PLUGIN_COLLECTION)
                .str(r.key, Protocol.MAX_PLUGIN_KEY)
                .lstr(r.json, Protocol.MAX_PLUGIN_JSON)
                .i64(r.updated).u8(r.deleted ? 1 : 0)
                .str(r.authorId, 64).str(r.authorName, Protocol.MAX_NAME);
    }

    /** Nic se tiše nezkracuje: oříznutý JSON nebo klíč by poškodil data. */
    private static void check(PluginRecord r) throws IOException {
        if (!hex32(r.spaceId) || !hex32(r.authorId)) throw new IOException("plugin ids");
        checkPlugin(r.pluginId);
        if (!validCollection(r.collection)) throw new IOException("plugin collection");
        if (!validKey(r.key)) throw new IOException("plugin key");
        if (r.json.length() > Protocol.MAX_PLUGIN_JSON) throw new IOException("plugin json size");
        if (r.updated <= 0) throw new IOException("plugin time");
    }

    private static void checkPlugin(String id) throws IOException {
        if (!validPlugin(id)) throw new IOException("plugin id");
    }

    private static boolean hex32(String s) { return s != null && s.matches("[0-9a-f]{32}"); }

    public static boolean validPlugin(String s) {
        return s != null && s.matches("[a-z0-9][a-z0-9.-]{0,63}");
    }

    public static boolean validCollection(String s) {
        return s != null && s.matches("[a-z0-9_]{1,32}");
    }

    public static boolean validKey(String s) {
        return s != null && s.matches("[A-Za-z0-9_.:-]{1,100}");
    }

    // ---------------- synchronizace ----------------

    public static final class Known {
        public final String position;
        public final long updated;
        public final byte[] digest;

        public Known(String position, long updated, byte[] digest) {
            this.position = position;
            this.updated = updated;
            this.digest = digest;
        }
    }

    /**
     * Známé verze v úseku (after, until]. Prázdné after = od začátku, prázdné until = do konce.
     * Protistrana pošle jen své novější nebo chybějící záznamy z téhož úseku.
     */
    public static final class Sync {
        public final String spaceId;
        public final String pluginId;
        public final String after;
        public final String until;
        public final List<Known> known;

        public Sync(String spaceId, String pluginId, String after, String until, List<Known> known) {
            this.spaceId = spaceId;
            this.pluginId = pluginId;
            this.after = after;
            this.until = until;
            this.known = known;
        }

        public boolean covers(String position) {
            return position.compareTo(after) > 0 && (until.isEmpty() || position.compareTo(until) <= 0);
        }
    }

    public static byte[] encodeSync(Sync s) throws IOException {
        checkSync(s);
        Wire.BufOut b = new Wire.BufOut(0).u8(1).str(s.spaceId, 64)
                .str(s.pluginId, Protocol.MAX_PLUGIN_ID)
                .str(s.after, 255).str(s.until, 255).u16(s.known.size());
        for (Known k : s.known) b.str(k.position, 255).i64(k.updated).raw(k.digest);
        return dropType(b.finish());
    }

    public static Sync decodeSync(byte[] payload) throws Exception {
        Wire.BufIn in = new Wire.BufIn(payload);
        if (in.u8() != 1) throw new IOException("plugin sync version");
        String space = in.str(64);
        String plugin = in.str(Protocol.MAX_PLUGIN_ID);
        String after = in.str(255);
        String until = in.str(255);
        int n = in.u16();
        if (n > Protocol.MAX_PLUGIN_SYNC) throw new IOException("too many plugin records");
        List<Known> known = new ArrayList<>();
        for (int i = 0; i < n; i++) known.add(new Known(in.str(255), in.i64(), in.fixed(DIGEST_LEN)));
        in.requireEnd();
        Sync s = new Sync(space, plugin, after, until, known);
        checkSync(s);
        return s;
    }

    private static void checkSync(Sync s) throws IOException {
        if (!hex32(s.spaceId)) throw new IOException("plugin space");
        checkPlugin(s.pluginId);
        if (s.known.size() > Protocol.MAX_PLUGIN_SYNC) throw new IOException("too many plugin records");
        if (!s.after.isEmpty() && !validPosition(s.after)) throw new IOException("plugin range");
        if (!s.until.isEmpty() && (!validPosition(s.until) || s.until.compareTo(s.after) <= 0)) {
            throw new IOException("plugin range");
        }
        String last = s.after;
        for (Known k : s.known) {
            // Vzestupně a bez opakování, vždy uvnitř úseku.
            if (!validPosition(k.position) || !s.covers(k.position) || k.position.compareTo(last) <= 0
                    || k.digest.length != DIGEST_LEN) throw new IOException("plugin position");
            last = k.position;
        }
    }

    private static boolean validPosition(String p) {
        int i = p.indexOf('/');
        return i > 0 && validCollection(p.substring(0, i)) && validKey(p.substring(i + 1));
    }

    private static byte[] dropType(byte[] raw) { return Arrays.copyOfRange(raw, 1, raw.length); }
}
