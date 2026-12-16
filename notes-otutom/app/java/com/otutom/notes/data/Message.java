package com.otutom.notes.data;

public final class Message {
    public final String id;
    public final boolean group;
    public final String peerId;
    public final String groupId;
    public final String authorId;
    public final String authorName;
    public final String text;
    public final String attachmentId;
    public final String attachmentName;
    public final long attachmentSize;
    public final String attachmentMime;
    public final String attachmentPath;
    public final long timestamp;
    public final String replyTo;
    public final byte[] signature;
    public final int state;
    public final boolean incoming;

    public Message(String id, boolean group, String peerId, String groupId, String authorId,
                   String authorName, String text, String attachmentId, String attachmentName,
                   long attachmentSize, String attachmentMime, String attachmentPath,
                   long timestamp, String replyTo, byte[] signature, int state, boolean incoming) {
        this.id = id;
        this.group = group;
        this.peerId = peerId;
        this.groupId = groupId;
        this.authorId = authorId;
        this.authorName = authorName;
        this.text = text;
        this.attachmentId = attachmentId;
        this.attachmentName = attachmentName;
        this.attachmentSize = attachmentSize;
        this.attachmentMime = attachmentMime;
        this.attachmentPath = attachmentPath;
        this.timestamp = timestamp;
        this.replyTo = replyTo;
        this.signature = signature;
        this.state = state;
        this.incoming = incoming;
    }

    public boolean hasAttachment() {
        return attachmentId != null && !attachmentId.isEmpty();
    }

    public boolean isImage() {
        return attachmentMime != null && attachmentMime.startsWith("image/");
    }

    public String conversationKey() {
        return group ? "g:" + groupId : "c:" + peerId;
    }
}
