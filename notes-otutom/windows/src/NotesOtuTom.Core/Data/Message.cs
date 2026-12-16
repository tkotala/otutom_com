namespace NotesOtuTom.Core.Data;

/// <summary>Zpráva / skupinový příspěvek (data/Message.java).</summary>
public sealed class Message
{
    public string Id { get; }
    public bool Group { get; }
    public string? PeerId { get; }
    public string? GroupId { get; }
    public string? AuthorId { get; }
    public string? AuthorName { get; }
    public string? Text { get; }
    public string? AttachmentId { get; }
    public string? AttachmentName { get; }
    public long AttachmentSize { get; }
    public string? AttachmentMime { get; }
    public string? AttachmentPath { get; }
    public long Timestamp { get; }
    public string? ReplyTo { get; }
    public byte[]? Signature { get; }
    public int State { get; }
    public bool Incoming { get; }

    public Message(string id, bool group, string? peerId, string? groupId, string? authorId,
        string? authorName, string? text, string? attachmentId, string? attachmentName,
        long attachmentSize, string? attachmentMime, string? attachmentPath,
        long timestamp, string? replyTo, byte[]? signature, int state, bool incoming)
    {
        Id = id;
        Group = group;
        PeerId = peerId;
        GroupId = groupId;
        AuthorId = authorId;
        AuthorName = authorName;
        Text = text;
        AttachmentId = attachmentId;
        AttachmentName = attachmentName;
        AttachmentSize = attachmentSize;
        AttachmentMime = attachmentMime;
        AttachmentPath = attachmentPath;
        Timestamp = timestamp;
        ReplyTo = replyTo;
        Signature = signature;
        State = state;
        Incoming = incoming;
    }

    public bool HasAttachment() => !string.IsNullOrEmpty(AttachmentId);

    public bool IsImage() =>
        AttachmentMime is not null && AttachmentMime.StartsWith("image/", StringComparison.Ordinal);

    public string ConversationKey() =>
        Group ? "g:" + (GroupId ?? "null") : "c:" + (PeerId ?? "null");
}
