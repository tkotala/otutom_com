package com.otutom.notes.net;

import java.util.ArrayList;
import java.util.Collections;
import java.util.LinkedHashSet;
import java.util.List;

/** Zařízení nalezené na LAN nebo přes Bluetooth, ještě ne nutně kontakt. */
public final class SeenPeer {
    public final String id;
    public final String name;
    public final byte[] pub;
    public final String host;
    public final int port;
    public final String btMac;
    public final String transport;
    public final long lastSeen;
    /** Vlastní adresy, které zařízení inzeruje (Tailscale, další rozhraní). */
    public final List<String> addresses;

    public SeenPeer(String id, String name, byte[] pub, String host, int port,
                    String btMac, String transport, long lastSeen) {
        this(id, name, pub, host, port, btMac, transport, lastSeen, null);
    }

    public SeenPeer(String id, String name, byte[] pub, String host, int port,
                    String btMac, String transport, long lastSeen, List<String> addresses) {
        this.id = id;
        this.name = name;
        this.pub = pub;
        this.host = host;
        this.port = port;
        this.btMac = btMac;
        this.transport = transport;
        this.lastSeen = lastSeen;
        this.addresses = addresses == null
                ? Collections.emptyList()
                : Collections.unmodifiableList(new ArrayList<>(addresses));
    }

    /** Stejné zařízení, jen znovu zahlédnuté (např. BLE reklama). */
    public SeenPeer touched(long now) {
        return new SeenPeer(id, name, pub, host, port, btMac, transport,
                Math.max(lastSeen, now), addresses);
    }

    public SeenPeer merge(SeenPeer other) {
        if (other == null) return this;
        LinkedHashSet<String> merged = new LinkedHashSet<>(addresses);
        merged.addAll(other.addresses);
        return new SeenPeer(
                id != null ? id : other.id,
                other.name != null && !other.name.isEmpty() ? other.name : name,
                other.pub != null ? other.pub : pub,
                other.host != null ? other.host : host,
                other.port > 0 ? other.port : port,
                other.btMac != null ? other.btMac : btMac,
                other.transport != null ? other.transport : transport,
                Math.max(lastSeen, other.lastSeen),
                new ArrayList<>(merged));
    }
}
