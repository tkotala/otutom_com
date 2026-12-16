package com.otutom.notes.net;

import android.content.Context;
import android.net.ConnectivityManager;
import android.net.Network;
import android.net.NetworkCapabilities;

import java.net.Inet4Address;
import java.net.Inet6Address;
import java.net.InetAddress;
import java.net.NetworkInterface;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;
import java.util.Locale;

import com.otutom.notes.App;
import com.otutom.notes.core.Crypto;

public final class NetInfo {
    public static final int DEFAULT_PORT = 47821;
    public static final int DISCOVERY_PORT = 47822;

    private NetInfo() {}

    /** IP adresy síťových rozhraní tohoto zařízení (bez vlastních adres z nastavení). */
    public static List<String> interfaceAddresses() {
        List<String> out = new ArrayList<>();
        try {
            List<NetworkInterface> ifs = Collections.list(NetworkInterface.getNetworkInterfaces());
            for (NetworkInterface ni : ifs) {
                if (!ni.isUp() || ni.isLoopback()) continue;
                String n = ni.getName() == null ? "" : ni.getName();
                if (n.startsWith("rmnet") || n.startsWith("ccmni") || n.startsWith("pdp")) continue;
                for (InetAddress a : Collections.list(ni.getInetAddresses())) {
                    if (a.isLoopbackAddress() || a.isAnyLocalAddress() || a.isMulticastAddress()) continue;
                    if (a instanceof Inet6Address && a.isLinkLocalAddress()) continue;
                    String host = a.getHostAddress();
                    if (host == null) continue;
                    int pct = host.indexOf('%');
                    if (pct >= 0) host = host.substring(0, pct);
                    if (host.isEmpty()) continue;
                    if (!out.contains(host)) out.add(host);
                }
            }
        } catch (Throwable ignored) {
        }
        return out;
    }

    /** Adresy k ohlášení a předání při párování: vlastní + rozhraní, IPv4 napřed. */
    public static List<String> advertisedAddresses(Context ctx, List<String> extra) {
        List<String> all = new ArrayList<>();
        if (extra != null) for (String a : extra) if (!all.contains(a)) all.add(a);
        for (String a : localAddresses(ctx)) if (!all.contains(a)) all.add(a);
        List<String> v4 = new ArrayList<>();
        List<String> other = new ArrayList<>();
        for (String a : all) (a.contains(":") && !a.contains(".") ? other : v4).add(a);
        v4.addAll(other);
        return v4;
    }

    public static List<String> localAddresses(Context ctx) {
        List<String> out = interfaceAddresses();
        // Vlastní adresy z nastavení mají přednost – kontakty je zkoušejí první.
        App app = App.get(ctx);
        if (app != null) {
            List<String> custom = app.prefs.customAddresses();
            for (int i = custom.size() - 1; i >= 0; i--) {
                HostPort hp = parseHostPort(custom.get(i), DEFAULT_PORT);
                if (hp == null || hp.host == null || hp.host.isEmpty()) continue;
                String h = hp.port == DEFAULT_PORT ? hp.host
                        : formatHostPort(hp.host, hp.port);
                if (!out.contains(h)) out.add(0, h);
            }
        }
        return out;
    }

    public static boolean isPrivateIpv4(String h) {
        if (h == null) return false;
        String[] p = h.split("\\.");
        if (p.length != 4) return false;
        try {
            int a = Integer.parseInt(p[0]);
            int b = Integer.parseInt(p[1]);
            return a == 10 || (a == 172 && b >= 16 && b <= 31) || (a == 192 && b == 168) || a == 127;
        } catch (Exception e) {
            return false;
        }
    }

    /** 100.64.0.0/10 (Tailscale / CGNAT). */
    public static boolean isTailscaleIp(String h) {
        if (h == null) return false;
        String[] p = h.split("\\.");
        if (p.length != 4) return false;
        try {
            int a = Integer.parseInt(p[0]);
            int b = Integer.parseInt(p[1]);
            return a == 100 && b >= 64 && b <= 127;
        } catch (Exception e) {
            return false;
        }
    }

    public static boolean hasTailscale(Context ctx) {
        for (String h : localAddresses(ctx)) if (isTailscaleIp(h)) return true;
        return false;
    }

    public static boolean networkAvailable(Context ctx) {
        try {
            ConnectivityManager cm = (ConnectivityManager) ctx.getSystemService(Context.CONNECTIVITY_SERVICE);
            if (cm == null) return false;
            Network n = cm.getActiveNetwork();
            if (n == null) return false;
            NetworkCapabilities cap = cm.getNetworkCapabilities(n);
            if (cap == null) return false;
            return cap.hasTransport(NetworkCapabilities.TRANSPORT_WIFI)
                    || cap.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET)
                    || cap.hasTransport(NetworkCapabilities.TRANSPORT_VPN)
                    || cap.hasTransport(NetworkCapabilities.TRANSPORT_CELLULAR);
        } catch (Throwable t) {
            return false;
        }
    }

    public static HostPort parseHostPort(String raw, int defaultPort) {
        if (raw == null) return null;
        String s = raw.trim();
        if (s.isEmpty()) return null;
        if (s.startsWith("tcp://")) s = s.substring(6);
        if (s.startsWith("[")) {
            int end = s.indexOf(']');
            if (end < 0) return null;
            String host = s.substring(1, end);
            int p = defaultPort;
            if (s.length() > end + 1 && s.charAt(end + 1) == ':') {
                try { p = Integer.parseInt(s.substring(end + 2)); } catch (Exception e) { return null; }
            }
            if (host.isEmpty() || p < 1 || p > 65535) return null;
            return new HostPort(host, p);
        }
        int colons = s.length() - s.replace(":", "").length();
        if (colons == 1) {
            int idx = s.lastIndexOf(':');
            String host = s.substring(0, idx);
            try {
                int p = Integer.parseInt(s.substring(idx + 1));
                if (host.isEmpty() || p < 1 || p > 65535) return null;
                return new HostPort(host, p);
            } catch (NumberFormatException e) {
                return new HostPort(s, defaultPort);
            }
        }
        if (colons > 1) return new HostPort(s, defaultPort); // IPv6 bez portu
        return new HostPort(s, defaultPort);
    }

    public static String formatHostPort(String host, int port) {
        if (host == null) return "";
        if (host.contains(":") && !host.startsWith("[")) return "[" + host + "]:" + port;
        return host + ":" + port;
    }

    public static String shortId(String id) {
        if (id == null) return "";
        return id.length() <= 8 ? id : id.substring(0, 8);
    }

    public static String fingerprintShort(byte[] pub) {
        String f = Crypto.fingerprint(pub);
        return f.length() > 24 ? f.substring(0, 24) + "…" : f;
    }

    public static String deviceAddressForDisplay(String host) {
        if (host == null) return "";
        return host.replace("[", "").replace("]", "").toLowerCase(Locale.ROOT);
    }
}
