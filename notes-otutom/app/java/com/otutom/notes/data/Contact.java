package com.otutom.notes.data;

import java.util.List;

public final class Contact {
    public final String id;
    public final String name;
    public final byte[] pub;
    public final int status;
    public final List<String> addresses;
    public final String btAddress;
    public final byte[] token;
    public final long added;
    public final long lastSeen;
    public final String lastMessage;
    public final long lastMessageTime;
    public final int unread;
    /** Adresy zařízení zadané uživatelem (domácí IP, Tailscale); zkoušejí se první. */
    public final List<String> saved;

    public Contact(String id, String name, byte[] pub, int status, List<String> addresses,
                   String btAddress, byte[] token, long added, long lastSeen, String lastMessage,
                   long lastMessageTime, int unread) {
        this(id, name, pub, status, addresses, btAddress, token, added, lastSeen, lastMessage,
                lastMessageTime, unread, null);
    }

    public Contact(String id, String name, byte[] pub, int status, List<String> addresses,
                   String btAddress, byte[] token, long added, long lastSeen, String lastMessage,
                   long lastMessageTime, int unread, List<String> saved) {
        this.id = id;
        this.name = name;
        this.pub = pub;
        this.status = status;
        this.addresses = addresses;
        this.btAddress = btAddress;
        this.token = token;
        this.added = added;
        this.lastSeen = lastSeen;
        this.lastMessage = lastMessage;
        this.lastMessageTime = lastMessageTime;
        this.unread = unread;
        this.saved = saved == null ? java.util.Collections.emptyList() : saved;
    }

    /** Druhé zařízení mě odebralo – je potřeba znovu spárovat. */
    public boolean removed() {
        return status == 2;
    }

    public boolean accepted() {
        return status == 1;
    }

    public String firstAddress() {
        return addresses == null || addresses.isEmpty() ? null : addresses.get(0);
    }
}
