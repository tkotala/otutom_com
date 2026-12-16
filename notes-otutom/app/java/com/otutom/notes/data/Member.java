package com.otutom.notes.data;

public final class Member {
    public final String groupId;
    public final String peerId;
    public final String name;
    public final byte[] pub;
    public final int status;
    public final long joined;

    public Member(String groupId, String peerId, String name, byte[] pub, int status, long joined) {
        this.groupId = groupId;
        this.peerId = peerId;
        this.name = name;
        this.pub = pub;
        this.status = status;
        this.joined = joined;
    }
}
