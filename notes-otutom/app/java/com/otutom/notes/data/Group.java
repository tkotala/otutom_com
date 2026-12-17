package com.otutom.notes.data;

public final class Group {
    public final String id;
    public final String name;
    public final byte[] key;
    public final String creatorId;
    public final String creatorName;
    public final long created;
    public final String lastMessage;
    public final long lastMessageTime;
    public final int unread;
    public final int memberCount;
    public final long membersUpdated;
    /** 0 = chatová skupina, 1 = poznámkový sešit, 2 = prostor doplňku. */
    public final int kind;

    public Group(String id, String name, byte[] key, String creatorId, String creatorName,
                 long created, String lastMessage, long lastMessageTime, int unread,
                 int memberCount, long membersUpdated) {
        this(id, name, key, creatorId, creatorName, created, lastMessage,
                lastMessageTime, unread, memberCount, membersUpdated, 0);
    }

    public Group(String id, String name, byte[] key, String creatorId, String creatorName,
                 long created, String lastMessage, long lastMessageTime, int unread,
                 int memberCount, long membersUpdated, int kind) {
        this.id = id;
        this.name = name;
        this.key = key;
        this.creatorId = creatorId;
        this.creatorName = creatorName;
        this.created = created;
        this.lastMessage = lastMessage;
        this.lastMessageTime = lastMessageTime;
        this.unread = unread;
        this.memberCount = memberCount;
        this.membersUpdated = membersUpdated;
        this.kind = kind;
    }

    public boolean notebook() { return kind == 1; }

    public boolean pluginSpace() { return kind == 2; }
}
