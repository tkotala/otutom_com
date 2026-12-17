package com.otutom.notes.net;

import java.io.Closeable;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.Socket;
import java.net.SocketTimeoutException;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.ScheduledExecutorService;
import java.util.concurrent.TimeUnit;

import android.os.SystemClock;

import com.otutom.notes.core.Crypto;
import com.otutom.notes.core.Protocol;
import com.otutom.notes.core.Wire;

/** Jedno TCP nebo Bluetooth spojení s E2E šifrováním. */
public final class Connection {
    /**
     * BLE stream nemá časový limit čtení jako socket: když protistrana
     * na HELLO neodpoví (stará relace, ztracený blok), spojení by viselo,
     * dokud ho neukončí watchdog. Po tomto čase se ukončí samo.
     */
    private static final long HANDSHAKE_TIMEOUT_MS = 25_000;
    private static final ScheduledExecutorService TIMERS =
            Executors.newSingleThreadScheduledExecutor(r -> {
                Thread t = new Thread(r, "vatra-conn-timer");
                t.setDaemon(true);
                return t;
            });

    /** Čas pro měření ticha: běží jen při probuzeném CPU (spánek telefonu se nepočítá). */
    public static long clock() {
        return SystemClock.uptimeMillis();
    }

    public interface Host {
        void onHandshake(Connection c, Wire.Hello hello) throws Exception;
        void onFrame(Connection c, int type, byte[] payload);
        void onClosed(Connection c, Throwable error);
    }

    public final boolean initiator;
    public final String transport;
    public final String remoteHost;
    public final String btMac;
    private final Closeable closeable;
    private final InputStream in;
    private final OutputStream out;
    private final Host host;
    private final com.otutom.notes.IdentityStore.Identity identity;
    private final Object writeLock = new Object();
    /**
     * Zápisy do socketu nikdy nesmí blokovat volající vlákno. UI (hlavní
     * vlákno) by jinak dostalo NetworkOnMainThreadException a Android by
     * spojení ukončil. Jedno vlákno na spojení zachová pořadí rámců.
     */
    private final ExecutorService writer = Executors.newSingleThreadExecutor(r -> {
        Thread t = new Thread(r, "vatra-write");
        t.setDaemon(true);
        return t;
    });

    /** Bajty čekající ve frontě zápisu – brzda pro dlouhé proudy souborů. */
    private final java.util.concurrent.atomic.AtomicLong queuedBytes =
            new java.util.concurrent.atomic.AtomicLong();

    public volatile String peerId;
    public volatile String peerName;
    public volatile byte[] peerPub;
    public volatile int peerPort;
    public volatile boolean accepted;
    public volatile boolean handshaken;
    /** Poslední přijatý rámec, v čase {@link #clock()}. */
    public volatile long lastActivity = clock();
    public volatile long connectedAt = System.currentTimeMillis();

    private byte[] outKey;
    private byte[] inKey;
    private volatile boolean closed;
    private Thread reader;

    public Connection(Closeable closeable, InputStream in, OutputStream out,
                      String transport, String remoteHost, String btMac,
                      boolean initiator, com.otutom.notes.IdentityStore.Identity identity,
                      Host host) {
        this.closeable = closeable;
        this.in = in;
        this.out = out;
        this.transport = transport;
        this.remoteHost = remoteHost;
        this.btMac = btMac;
        this.initiator = initiator;
        this.identity = identity;
        this.host = host;
    }

    public void start(ExecutorService executor) {
        // Spouští se přes startWithHello.
    }

    /** Spustí handshake s hotovým HELLO (identita + port). */
    public void startWithHello(ExecutorService executor, Wire.Hello hello) {
        if (!(closeable instanceof Socket)) {
            TIMERS.schedule(() -> {
                if (!handshaken && !closed) {
                    close(new IOException("handshake timeout "
                            + (HANDSHAKE_TIMEOUT_MS / 1000) + " s (" + transport + ")"));
                }
            }, HANDSHAKE_TIMEOUT_MS, TimeUnit.MILLISECONDS);
        }
        Runnable handshake = () -> {
            try {
                if (closeable instanceof Socket) {
                    try { ((Socket) closeable).setSoTimeout(20_000); } catch (Throwable ignored) {}
                }
                Wire.writeRaw(out, hello.encode());
                byte[] raw = Wire.readRaw(in, Wire.MAX_HELLO);
                Wire.Frame f = Wire.parse(raw);
                if (f.type != Protocol.HELLO) throw new IOException("expected hello");
                Wire.Hello peer = Wire.Hello.decode(f);
                peerPub = peer.pub;
                peerId = Crypto.peerId(peer.pub);
                peerName = peer.name;
                peerPort = peer.tcpPort;
                String selfId = identity.id;
                if (peerId.equals(selfId)) throw new IOException("self connection");
                byte[] shared = Crypto.sharedSecret(
                        identity.priv,
                        Crypto.decodePublic(peer.pub));
                byte[] initN = initiator ? hello.nonce : peer.nonce;
                byte[] respN = initiator ? peer.nonce : hello.nonce;
                byte[][] keys = Wire.deriveSession(shared, selfId, peerId, initiator, initN, respN);
                outKey = keys[0];
                inKey = keys[1];
                if (closeable instanceof Socket) {
                    try { ((Socket) closeable).setSoTimeout(135_000); } catch (Throwable ignored) {}
                }
                handshaken = true;
                host.onHandshake(this, peer);
                if (closed) return;
                reader = new Thread(this::readLoop, "vatra-conn-" + (peerId == null ? "?" : peerId.substring(0, 6)));
                reader.setDaemon(true);
                reader.start();
            } catch (Throwable t) {
                close(t);
            }
        };
        try {
            executor.execute(handshake);
        } catch (java.util.concurrent.RejectedExecutionException e) {
            close(new IOException("příliš mnoho rozpracovaných spojení", e));
        }
    }

    private void readLoop() {
        try {
            while (!closed) {
                byte[] raw = Wire.readRaw(in, Wire.MAX_FRAME);
                if (raw.length < 1 + Crypto.NONCE_LEN + 16) throw new IOException("short frame");
                int type = raw[0] & 0xFF;
                byte[] nonce = new byte[Crypto.NONCE_LEN];
                System.arraycopy(raw, 1, nonce, 0, nonce.length);
                byte[] ct = new byte[raw.length - 1 - nonce.length];
                System.arraycopy(raw, 1 + nonce.length, ct, 0, ct.length);
                byte[] payload;
                try {
                    payload = Crypto.aesGcmDecrypt(inKey, nonce, new byte[]{(byte) type}, ct);
                } catch (Exception e) {
                    throw new IOException("decrypt failed", e);
                }
                lastActivity = clock();
                host.onFrame(this, type, payload);
            }
        } catch (SocketTimeoutException e) {
            close(e);
        } catch (Throwable t) {
            close(t);
        }
    }

    public boolean send(int type, byte[] payload) {
        if (closed || !handshaken || outKey == null) return false;
        final byte[] raw;
        try {
            byte[] nonce = Crypto.random(Crypto.NONCE_LEN);
            byte[] ct = Crypto.aesGcmEncrypt(outKey, nonce, new byte[]{(byte) type}, payload);
            raw = new byte[1 + nonce.length + ct.length];
            raw[0] = (byte) type;
            System.arraycopy(nonce, 0, raw, 1, nonce.length);
            System.arraycopy(ct, 0, raw, 1 + nonce.length, ct.length);
        } catch (Throwable t) {
            close(t);
            return false;
        }
        try {
            queuedBytes.addAndGet(raw.length);
            writer.execute(() -> {
                try {
                    synchronized (writeLock) {
                        Wire.writeRaw(out, raw);
                    }
                } catch (Throwable t) {
                    close(t);
                } finally {
                    queuedBytes.addAndGet(-raw.length);
                }
            });
            return true;
        } catch (Throwable t) {
            close(t);
            return false;
        }
    }

    /**
     * Počká, až fronta zápisu klesne pod maxQueued bajtů (jen z pracovního
     * vlákna, nikdy z UI). Soubor se tak nečte do paměti celý najednou
     * a průběh odpovídá tomu, co opravdu odešlo. False = spojení zavřené
     * nebo bez pohybu déle než stallMs.
     */
    public boolean awaitWritable(long maxQueued, long stallMs) {
        long last = queuedBytes.get();
        long since = System.currentTimeMillis();
        while (!closed && queuedBytes.get() > maxQueued) {
            try {
                Thread.sleep(5);
            } catch (InterruptedException e) {
                Thread.currentThread().interrupt();
                return false;
            }
            long q = queuedBytes.get();
            long now = System.currentTimeMillis();
            if (q != last) {
                last = q;
                since = now;
            } else if (now - since > stallMs) {
                return false;
            }
        }
        return !closed;
    }

    public void ping() {
        if (closed || !handshaken) return;
        Wire.BufOut b = new Wire.BufOut(Protocol.PING).i64(System.currentTimeMillis());
        send(Protocol.PING, java.util.Arrays.copyOfRange(b.finish(), 1, b.size()));
    }

    public void close(Throwable reason) {
        if (closed) return;
        closed = true;
        try {
            if (closeable != null) closeable.close();
        } catch (Throwable ignored) {
        }
        try {
            writer.shutdownNow();
        } catch (Throwable ignored) {
        }
        try {
            if (reader != null && reader != Thread.currentThread()) reader.interrupt();
        } catch (Throwable ignored) {
        }
        try {
            host.onClosed(this, reason);
        } catch (Throwable ignored) {
        }
    }

    public boolean isClosed() {
        return closed;
    }

    public InputStream input() { return in; }
    public OutputStream output() { return out; }
}
