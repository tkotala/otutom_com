package com.otutom.notes.cast;

import java.io.BufferedInputStream;
import java.io.ByteArrayOutputStream;
import java.io.EOFException;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.Socket;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.util.Base64;
import java.util.HashMap;
import java.util.Locale;
import java.util.Map;

import com.otutom.notes.core.Crypto;
import com.otutom.notes.core.Wire;

/** Nejmenší potřebný WebSocket (RFC 6455): jen binární zprávy, bez rozšíření. Bez Android API. */
final class WebSocket implements Pipe {
    private static final String GUID = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
    private static final int MAX_HEAD = 8192;

    final Socket socket;
    private final InputStream in;
    private final OutputStream out;
    private final boolean client;
    private final Object writeLock = new Object();
    private boolean closeSent;

    WebSocket(Socket socket, InputStream in, boolean client) throws IOException {
        this.socket = socket;
        this.in = in;
        this.out = socket.getOutputStream();
        this.client = client;
    }

    /** Hlavička HTTP: první řádek pod klíčem "" a názvy malými písmeny. */
    static Map<String, String> readHead(InputStream in) throws IOException {
        ByteArrayOutputStream b = new ByteArrayOutputStream(512);
        int tail = 0;
        while (tail != 0x0D0A0D0A) {
            int c = in.read();
            if (c < 0) throw new EOFException();
            if (b.size() >= MAX_HEAD) throw new IOException("dlouhá hlavička");
            b.write(c);
            tail = (tail << 8) | c;
        }
        String[] lines = new String(b.toByteArray(), StandardCharsets.ISO_8859_1).split("\r\n");
        Map<String, String> h = new HashMap<>();
        h.put("", lines[0]);
        for (int i = 1; i < lines.length; i++) {
            int colon = lines[i].indexOf(':');
            if (colon <= 0) throw new IOException("hlavička");
            String k = lines[i].substring(0, colon).toLowerCase(Locale.ROOT);
            // Dvojí Host nebo Origin by obešel kontrolu – odmítnout.
            if (h.put(k, lines[i].substring(colon + 1).trim()) != null
                    && (k.equals("host") || k.equals("origin"))) throw new IOException("dvojí " + k);
        }
        return h;
    }

    static String acceptKey(String key) {
        try {
            return Base64.getEncoder().encodeToString(MessageDigest.getInstance("SHA-1")
                    .digest((key + GUID).getBytes(StandardCharsets.ISO_8859_1)));
        } catch (java.security.GeneralSecurityException e) {
            throw new IllegalStateException(e);
        }
    }

    /** Připojí se k /ws jiného uzlu. */
    static WebSocket connect(InetAddress host, int port, int timeoutMs) throws IOException {
        Socket s = new Socket();
        try {
            s.connect(new InetSocketAddress(host, port), timeoutMs);
            s.setTcpNoDelay(true);
            s.setSoTimeout(timeoutMs * 2);
            String key = Base64.getEncoder().encodeToString(Crypto.random(16));
            s.getOutputStream().write(("GET /ws HTTP/1.1\r\nHost: " + CastHub.hostPort(host, port)
                    + "\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Version: 13\r\n"
                    + "Sec-WebSocket-Key: " + key + "\r\n\r\n").getBytes(StandardCharsets.ISO_8859_1));
            InputStream in = new BufferedInputStream(s.getInputStream(), 32 * 1024);
            Map<String, String> h = readHead(in);
            if (!h.get("").startsWith("HTTP/1.1 101") || !acceptKey(key).equals(h.get("sec-websocket-accept"))) {
                throw new IOException("není WebSocket");
            }
            return new WebSocket(s, in, true);
        } catch (IOException | RuntimeException e) {
            s.close();
            throw e;
        }
    }

    /** Další binární zpráva, nebo null po řádném zavření. */
    @Override public byte[] read(int max) throws IOException {
        ByteArrayOutputStream parts = null;
        while (true) {
            int b0 = u8();
            int b1 = u8();
            boolean fin = (b0 & 0x80) != 0;
            int op = b0 & 0x0F;
            boolean masked = (b1 & 0x80) != 0;
            long len = b1 & 0x7F;
            if ((b0 & 0x70) != 0 || masked == client) throw new IOException("rámec WebSocketu");
            if (op >= 8 && (!fin || len > 125)) throw new IOException("řídicí rámec");
            if (len == 126) len = (u8() << 8) | u8();
            else if (len == 127) {
                len = 0;
                for (int i = 0; i < 8; i++) {
                    if (len >>> 48 != 0) throw new IOException("délka rámce");
                    len = (len << 8) | u8();
                }
            }
            if (len + (parts == null ? 0 : parts.size()) > max && op < 8) throw new IOException("zpráva je moc velká");
            byte[] mask = new byte[4];
            if (masked) Wire.readFully(in, mask);
            byte[] data = new byte[(int) len];
            Wire.readFully(in, data);
            if (masked) for (int i = 0; i < data.length; i++) data[i] ^= mask[i & 3];
            if (op == 8) return null;
            if (op == 9) {
                frame(10, data);
                continue;
            }
            if (op == 10) continue;
            if (op == 2 ? parts != null : op != 0 || parts == null) throw new IOException("druh rámce " + op);
            if (fin && parts == null) return data;
            if (parts == null) parts = new ByteArrayOutputStream(data.length * 2);
            parts.write(data, 0, data.length);
            if (fin) return parts.toByteArray();
        }
    }

    private int u8() throws IOException {
        int c = in.read();
        if (c < 0) throw new EOFException();
        return c;
    }

    @Override public void write(byte[] msg) throws IOException { frame(2, msg); }

    private void frame(int op, byte[] data) throws IOException {
        int n = data.length;
        int ext = n < 126 ? 0 : n < 65536 ? 2 : 8;
        int head = 2 + ext + (client ? 4 : 0);
        byte[] f = new byte[head + n];
        f[0] = (byte) (0x80 | op);
        f[1] = (byte) ((client ? 0x80 : 0) | (ext == 0 ? n : ext == 2 ? 126 : 127));
        for (int i = 0; i < ext; i++) f[2 + i] = (byte) ((long) n >>> (8 * (ext - 1 - i)));
        System.arraycopy(data, 0, f, head, n);
        if (client) {
            byte[] mask = Crypto.random(4);
            System.arraycopy(mask, 0, f, head - 4, 4);
            for (int i = 0; i < n; i++) f[head + i] ^= mask[i & 3];
        }
        synchronized (writeLock) {
            if (closeSent) throw new IOException("zavřeno");
            if (op == 8) closeSent = true;
            out.write(f);
            out.flush();
        }
    }

    /** Pošle důvod zavření a spojení ukončí. Jen z vlákna, které smí čekat na síť. */
    @Override public void close(int code) {
        try { frame(8, new byte[]{(byte) (code >>> 8), (byte) code}); } catch (IOException ignored) { }
        abort();
    }

    /** Ukončí spojení hned; neblokuje. */
    @Override public void abort() {
        try { socket.close(); } catch (IOException ignored) { }
    }

    @Override public String address() { return socket.getInetAddress().getHostAddress(); }
    @Override public java.io.Closeable key() { return socket; }
    @Override public boolean ble() { return false; }
}
