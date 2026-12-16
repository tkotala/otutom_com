package com.otutom.notes.net;

/** TCP cíl (LAN, Tailscale, hostname). */
public final class HostPort {
    public final String host;
    public final int port;

    public HostPort(String host, int port) {
        this.host = host;
        this.port = port;
    }

    public String key() {
        return host + ":" + port;
    }

    @Override
    public String toString() {
        return key();
    }

    @Override
    public boolean equals(Object o) {
        if (!(o instanceof HostPort)) return false;
        HostPort h = (HostPort) o;
        return port == h.port && host.equalsIgnoreCase(h.host);
    }

    @Override
    public int hashCode() {
        return host.toLowerCase().hashCode() * 31 + port;
    }
}
