namespace NotesOtuTom.Core.Data;

/// <summary>Skupina / poznámkový sešit (data/Group.java).</summary>
public sealed class Group
{
    public string Id { get; }
    public string Name { get; }
    public byte[]? Key { get; }
    public string? CreatorId { get; }
    public string? CreatorName { get; }
    public long Created { get; }
    public string? LastMessage { get; }
    public long LastMessageTime { get; }
    public int Unread { get; }
    public int MemberCount { get; }
    public long MembersUpdated { get; }
    /// <summary>0 = chatová skupina, 1 = poznámkový sešit.</summary>
    public int Kind { get; }

    public Group(string id, string name, byte[]? key, string? creatorId, string? creatorName,
        long created, string? lastMessage, long lastMessageTime, int unread,
        int memberCount, long membersUpdated)
        : this(id, name, key, creatorId, creatorName, created, lastMessage,
            lastMessageTime, unread, memberCount, membersUpdated, 0)
    {
    }

    public Group(string id, string name, byte[]? key, string? creatorId, string? creatorName,
        long created, string? lastMessage, long lastMessageTime, int unread,
        int memberCount, long membersUpdated, int kind)
    {
        Id = id;
        Name = name;
        Key = key;
        CreatorId = creatorId;
        CreatorName = creatorName;
        Created = created;
        LastMessage = lastMessage;
        LastMessageTime = lastMessageTime;
        Unread = unread;
        MemberCount = memberCount;
        MembersUpdated = membersUpdated;
        Kind = kind;
    }

    public bool Notebook() => Kind == 1;

    /// <summary>Prostor sdílení dat doplňku.</summary>
    public bool PluginSpace() => Kind == 2;

    public bool IsNotebook => Kind == 1;
}
