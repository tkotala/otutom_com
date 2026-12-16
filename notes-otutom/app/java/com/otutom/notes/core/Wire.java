package com.otutom.notes.core;

import java.io.ByteArrayInputStream;
import java.io.ByteArrayOutputStream;
import java.io.DataInputStream;
import java.io.DataOutputStream;
import java.io.EOFException;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.nio.charset.StandardCharsets;
import java.util.Arrays;

/** Sítěový rámec a binární čtení/zápis. */
public final class Wire {
    public static final int MAX_FRAME = 1_300_000;
    public static final int MAX_HELLO = 1024;

    private Wire() {}

    public static final class Frame {
        public final int type;
        public final byte[] payload;
        public Frame(int type, byte[] payload) {
            this.type = type;
            this.payload = payload;
        }
    }

    public static Frame parse(byte[] raw) {
        if (raw == null || raw.length < 1) throw new IllegalArgumentException("empty frame");
        return new Frame(raw[0] & 0xFF, Arrays.copyOfRange(raw, 1, raw.length));
    }

    public static byte[] readRaw(InputStream in, int max) throws IOException {
        int len = readInt(in);
        if (len <= 0 || len > max) throw new IOException("bad frame length " + len);
        byte[] data = new byte[len];
        readFully(in, data);
        return data;
    }

    public static void writeRaw(OutputStream out, byte[] data) throws IOException {
        if (data == null || data.length == 0 || data.length > MAX_FRAME) throw new IOException("bad frame");
        writeInt(out, data.length);
        out.write(data);
        out.flush();
    }

    public static int readInt(InputStream in) throws IOException {
        int a = in.read();
        int b = in.read();
        int c = in.read();
        int d = in.read();
        if ((a | b | c | d) < 0) throw new EOFException();
        return (a << 24) | (b << 16) | (c << 8) | d;
    }

    public static void writeInt(OutputStream out, int v) throws IOException {
        out.write((v >>> 24) & 0xFF);
        out.write((v >>> 16) & 0xFF);
        out.write((v >>> 8) & 0xFF);
        out.write(v & 0xFF);
    }

    public static void readFully(InputStream in, byte[] buf) throws IOException {
        int off = 0;
        while (off < buf.length) {
            int n = in.read(buf, off, buf.length - off);
            if (n < 0) throw new EOFException();
            off += n;
        }
    }

    /** HELLO je první, nešifrovaný rámec. */
    public static final class Hello {
        public final byte[] pub;
        public final String name;
        public final int tcpPort;
        public final byte[] nonce;
        public final int flags;

        public Hello(byte[] pub, String name, int tcpPort, byte[] nonce, int flags) {
            this.pub = pub;
            this.name = name;
            this.tcpPort = tcpPort;
            this.nonce = nonce;
            this.flags = flags;
        }

        public byte[] encode() {
            try {
                BufOut b = new BufOut(Protocol.HELLO);
                b.u16(Protocol.VERSION);
                b.bytes(pub);
                b.str(name, 64);
                b.i32(tcpPort);
                b.bytes(nonce);
                b.i32(flags);
                return b.finish();
            } catch (Exception e) {
                throw new IllegalStateException(e);
            }
        }

        public static Hello decode(Frame f) throws Exception {
            if (f.type != Protocol.HELLO) throw new IOException("not hello");
            BufIn b = new BufIn(f.payload);
            int ver = b.u16();
            if (ver != Protocol.VERSION) throw new IOException("protocol version " + ver);
            byte[] pub = b.bytes(Crypto.PUB_LEN);
            Crypto.decodePublic(pub);
            String name = b.str(64);
            int port = b.i32();
            byte[] nonce = b.bytes(16);
            int flags = b.i32();
            if (b.remaining() != 0) throw new IOException("hello trailing");
            if (port < 0 || port > 65535) port = 0;
            return new Hello(pub, name, port, nonce, flags);
        }
    }

    public static final class BufOut {
        private final ByteArrayOutputStream bos;
        private final DataOutputStream out;

        public BufOut(int type) {
            bos = new ByteArrayOutputStream(128);
            out = new DataOutputStream(bos);
            try { out.writeByte(type); } catch (IOException e) { throw new IllegalStateException(e); }
        }

        public BufOut u8(int v) {
            try { out.writeByte(v); } catch (IOException e) { throw new IllegalStateException(e); }
            return this;
        }

        public BufOut u16(int v) {
            try { out.writeShort(v); } catch (IOException e) { throw new IllegalStateException(e); }
            return this;
        }

        public BufOut i32(int v) {
            try { out.writeInt(v); } catch (IOException e) { throw new IllegalStateException(e); }
            return this;
        }

        public BufOut i64(long v) {
            try { out.writeLong(v); } catch (IOException e) { throw new IllegalStateException(e); }
            return this;
        }

        public BufOut bytes(byte[] b) {
            try {
                if (b == null) b = new byte[0];
                out.writeInt(b.length);
                out.write(b);
            } catch (IOException e) { throw new IllegalStateException(e); }
            return this;
        }

        public BufOut raw(byte[] b) {
            try { out.write(b); } catch (IOException e) { throw new IllegalStateException(e); }
            return this;
        }

        public BufOut str(String s, int max) {
            // Příjemce (BufIn.str) kontroluje délku v BAJTECH, ne ve znacích:
            // čeština s diakritikou nebo emoji by limit překročila a celý
            // rámec by se odmítl. Zkracuje se proto na bajty a vždy na
            // hranici znaku (dřív se UTF-8 mohlo rozříznout uprostřed).
            byte[] b = fitUtf8(s == null ? "" : s, max, Math.min(max, 255))
                    .getBytes(StandardCharsets.UTF_8);
            try {
                out.writeByte(b.length);
                out.write(b);
            } catch (IOException e) { throw new IllegalStateException(e); }
            return this;
        }

        public BufOut lstr(String s, int max) {
            if (s == null) s = "";
            if (s.length() > max) s = s.substring(0, max);
            byte[] b = s.getBytes(StandardCharsets.UTF_8);
            try {
                out.writeInt(b.length);
                out.write(b);
            } catch (IOException e) { throw new IllegalStateException(e); }
            return this;
        }

        /** Zkrátí řetězec na nejvýš maxChars znaků a maxBytes bajtů UTF-8, bez půlených znaků. */
        static String fitUtf8(String s, int maxChars, int maxBytes) {
            int end = Math.min(s.length(), maxChars);
            if (end > 0 && end < s.length() && Character.isHighSurrogate(s.charAt(end - 1))) end--;
            int bytes = 0;
            for (int i = 0; i < end; ) {
                int cp = s.codePointAt(i);
                int n = cp < 0x80 ? 1 : cp < 0x800 ? 2 : cp < 0x10000 ? 3 : 4;
                if (bytes + n > maxBytes) return s.substring(0, i);
                bytes += n;
                i += Character.charCount(cp);
            }
            return s.substring(0, end);
        }

        public byte[] finish() {
            try { out.flush(); } catch (IOException e) { throw new IllegalStateException(e); }
            return bos.toByteArray();
        }

        public int size() { return bos.size(); }
    }

    public static final class BufIn {
        private final DataInputStream in;
        private final int size;

        public BufIn(byte[] data) {
            in = new DataInputStream(new ByteArrayInputStream(data));
            size = data == null ? 0 : data.length;
        }

        public int u8() throws IOException { return in.readUnsignedByte(); }
        public int u16() throws IOException { return in.readUnsignedShort(); }
        public int i32() throws IOException { return in.readInt(); }
        public long i64() throws IOException { return in.readLong(); }

        public byte[] bytes(int max) throws IOException {
            int len = in.readInt();
            if (len < 0 || len > max) throw new IOException("bad byte length " + len);
            byte[] b = new byte[len];
            in.readFully(b);
            return b;
        }

        public byte[] fixed(int len) throws IOException {
            byte[] b = new byte[len];
            in.readFully(b);
            return b;
        }

        public String str(int max) throws IOException {
            int len = in.readUnsignedByte();
            if (len > max) throw new IOException("bad string length");
            byte[] b = new byte[len];
            in.readFully(b);
            return new String(b, StandardCharsets.UTF_8);
        }

        public String lstr(int max) throws IOException {
            int len = in.readInt();
            // max je ve znacích (odesílatel zkracuje na znaky); UTF-8 má
            // na znak až 3 bajty, takže dlouhá česká zpráva nebo poznámka
            // u limitu dřív skončila „bad long string length“.
            if (len < 0 || (long) len > (long) max * 3) {
                throw new IOException("bad long string length " + len);
            }
            byte[] b = new byte[len];
            in.readFully(b);
            return new String(b, StandardCharsets.UTF_8);
        }

        public int remaining() {
            try { return in.available(); } catch (IOException e) { return 0; }
        }

        public void requireEnd() throws IOException {
            if (remaining() != 0) throw new IOException("trailing bytes");
        }
    }

    /** Odvození relace: každý směr má jiný klíč a čerstvý salt z nonce. */
    public static byte[][] deriveSession(byte[] shared, String localId, String peerId,
                                         boolean initiator, byte[] initiatorNonce, byte[] responderNonce) {
        byte[] salt = Crypto.sha256(concat(initiatorNonce, responderNonce));
        String outInfo = "vatra/1/" + localId + "/" + peerId;
        String inInfo = "vatra/1/" + peerId + "/" + localId;
        byte[] out = Crypto.hkdf(shared, salt, Crypto.utf8(outInfo));
        byte[] in = Crypto.hkdf(shared, salt, Crypto.utf8(inInfo));
        return new byte[][]{out, in};
    }

    public static byte[] concat(byte[]... parts) {
        int len = 0;
        for (byte[] p : parts) if (p != null) len += p.length;
        byte[] out = new byte[len];
        int off = 0;
        for (byte[] p : parts) {
            if (p == null) continue;
            System.arraycopy(p, 0, out, off, p.length);
            off += p.length;
        }
        return out;
    }
}
