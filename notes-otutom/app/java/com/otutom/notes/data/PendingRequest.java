package com.otutom.notes.data;

public final class PendingRequest {
    public final String peerId;
    public final String name;
    public final byte[] pub;
    public final long created;
    public final String addresses;

    public PendingRequest(String peerId, String name, byte[] pub, long created, String addresses) {
        this.peerId = peerId;
        this.name = name;
        this.pub = pub;
        this.created = created;
        this.addresses = addresses;
    }
}
