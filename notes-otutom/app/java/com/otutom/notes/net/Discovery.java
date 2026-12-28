package com.otutom.notes.net;

import android.content.Context;
import android.net.wifi.WifiManager;
import android.util.Log;

import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.net.InetAddress;
import java.net.MulticastSocket;
import java.net.SocketTimeoutException;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;

import com.otutom.notes.core.Crypto;
import com.otutom.notes.core.Wire;

/** LAN discovery: UDP broadcast + multicast 239.255.42.99:47822. */
public final class Discovery {
    private static final String TAG = "VatraDiscovery";
    private static final byte[] MAGIC = new byte[]{'V', 'A', 'T', 'R'};
    private static final String GROUP = "239.255.42.99";

    public interface Callback {
        void onPeer(SeenPeer peer);
    }

    private final Context ctx;
    private final String selfId;
    private final Callback callback;
    private volatile String name;
    private volatile int tcpPort;
    private volatile List<String> extraAddresses = Collections.emptyList();
    private volatile boolean running;
    private MulticastSocket socket;
    private Thread receiver;
    private Thread announcer;
    private WifiManager.MulticastLock multicastLock;
    private volatile int intervalSeconds = 45;

    public Discovery(Context ctx, String selfId, String name, int tcpPort, Callback callback) {
        this.ctx = ctx.getApplicationContext();
        this.selfId = selfId;
        this.name = name;
        this.tcpPort = tcpPort;
        this.callback = callback;
    }

    public void setInterval(int seconds) {
        intervalSeconds = Math.max(15, seconds);
    }

    public void update(String name, int port) {
        this.name = name;
        this.tcpPort = port;
    }

    /** Vlastní adresy, které se mají inzerovat v LAN discovery paketu. */
    public void setExtraAddresses(List<String> addresses) {
        if (addresses == null || addresses.isEmpty()) {
            extraAddresses = Collections.emptyList();
            return;
        }
        List<String> copy = new ArrayList<>();
        for (String a : addresses) {
            if (a == null) continue;
            String s = a.trim();
            if (!s.isEmpty() && s.length() <= 120 && !copy.contains(s)) copy.add(s);
            if (copy.size() >= 8) break;
        }
        extraAddresses = Collections.unmodifiableList(copy);
    }

    public synchronized boolean start() {
        if (running) return true;
        try {
            WifiManager wm = (WifiManager) ctx.getApplicationContext().getSystemService(Context.WIFI_SERVICE);
            if (wm != null) {
                multicastLock = wm.createMulticastLock("vatra-discovery");
                multicastLock.setReferenceCounted(false);
                multicastLock.acquire();
            }
        } catch (Throwable t) {
            Log.w(TAG, "multicast lock", t);
        }
        try {
            socket = new MulticastSocket(null);
            socket.setReuseAddress(true);
            socket.bind(new java.net.InetSocketAddress(NetInfo.DISCOVERY_PORT));
            socket.setTimeToLive(1);
            socket.setBroadcast(true);
            try {
                socket.joinGroup(InetAddress.getByName(GROUP));
            } catch (Throwable t) {
                Log.w(TAG, "joinGroup", t);
            }
            // Čekání ukončí stop() zavřením socketu; krátký limit by jen budil procesor.
            socket.setSoTimeout(0);
            running = true;
            receiver = new Thread(this::receiveLoop, "vatra-udp-rx");
            receiver.setDaemon(true);
            receiver.start();
            announcer = new Thread(this::announceLoop, "vatra-udp-tx");
            announcer.setDaemon(true);
            announcer.start();
            return true;
        } catch (Throwable t) {
            Log.w(TAG, "start", t);
            stop();
            return false;
        }
    }

    public synchronized void stop() {
        running = false;
        try { if (socket != null) socket.close(); } catch (Throwable ignored) {}
        socket = null;
        if (multicastLock != null) {
            try { if (multicastLock.isHeld()) multicastLock.release(); } catch (Throwable ignored) {}
            multicastLock = null;
        }
        if (receiver != null) receiver.interrupt();
        if (announcer != null) announcer.interrupt();
        receiver = null;
        announcer = null;
    }

    private void announceLoop() {
        while (running) {
            try {
                announceNow();
            } catch (Throwable t) {
                Log.w(TAG, "announce", t);
            }
            try {
                Thread.sleep(intervalSeconds * 1000L);
            } catch (InterruptedException e) {
                return;
            }
        }
    }

    public void announceNow() {
        if (!running) return;
        try {
            byte[] packet = encode();
            DatagramPacket p = new DatagramPacket(packet, packet.length,
                    InetAddress.getByName("255.255.255.255"), NetInfo.DISCOVERY_PORT);
            socket.send(p);
            try {
                DatagramPacket m = new DatagramPacket(packet, packet.length,
                        InetAddress.getByName(GROUP), NetInfo.DISCOVERY_PORT);
                socket.send(m);
            } catch (Throwable ignored) {
            }
        } catch (Throwable t) {
            Log.w(TAG, "send", t);
        }
    }

    private byte[] encode() {
        Wire.BufOut b = new Wire.BufOut(0);
        b.raw(MAGIC).u8(1);
        b.raw(Crypto.unhex(selfId));
        b.str(name, 64);
        b.i32(tcpPort);
        b.i64(System.currentTimeMillis());
        // Všechny adresy zařízení (vč. Tailscale), IPv4 napřed – druhé
        // zařízení je pak může nabídnout k uložení.
        List<String> addresses = NetInfo.advertisedAddresses(ctx, extraAddresses);
        b.u8(Math.min(addresses.size(), 8));
        for (int i = 0; i < addresses.size() && i < 8; i++) {
            String a = addresses.get(i);
            if (a.length() > 120) a = a.substring(0, 120);
            b.str(a, 120);
        }
        byte[] raw = b.finish();
        byte[] out = new byte[raw.length - 1];
        System.arraycopy(raw, 1, out, 0, out.length);
        return out;
    }

    private void receiveLoop() {
        byte[] buf = new byte[2048];
        while (running) {
            try {
                DatagramPacket p = new DatagramPacket(buf, buf.length);
                socket.receive(p);
                SeenPeer peer = decode(p.getData(), p.getLength(), p.getAddress().getHostAddress());
                if (peer != null && !peer.id.equals(selfId)) callback.onPeer(peer);
            } catch (SocketTimeoutException ignored) {
            } catch (Throwable t) {
                if (!running) return;
                try { Thread.sleep(500); } catch (InterruptedException e) { return; }
            }
        }
    }

    private SeenPeer decode(byte[] data, int len, String host) {
        try {
            byte[] raw = new byte[len];
            System.arraycopy(data, 0, raw, 0, len);
            Wire.BufIn in = new Wire.BufIn(raw);
            byte[] magic = in.fixed(4);
            if (magic[0] != 'V' || magic[1] != 'A' || magic[2] != 'T' || magic[3] != 'R') return null;
            int ver = in.u8();
            if (ver != 1) return null;
            String id = Crypto.hex(in.fixed(16));
            if (!id.matches("[0-9a-f]{32}")) return null;
            String name = in.str(64);
            int port = in.i32();
            if (port < 1 || port > 65535) return null;
            in.i64();
            // Volitelné vlastní adresy (novější verze). Starší pakety je nemají.
            List<String> addresses = new ArrayList<>();
            try {
                if (in.remaining() > 0) {
                    int n = in.u8();
                    for (int i = 0; i < n && i < 8; i++) {
                        String a = in.str(120);
                        if (!a.isEmpty() && !addresses.contains(a)) addresses.add(a);
                    }
                }
            } catch (Throwable ignored) {
            }
            return new SeenPeer(id, name, null, host, port, null, "LAN",
                    System.currentTimeMillis(), addresses);
        } catch (Throwable t) {
            return null;
        }
    }
}
