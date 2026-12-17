namespace NotesOtuTom.Core.Data;

/// <summary>Pozvánka do skupiny/sešitu čekající na Přijmout / Odmítnout (Db.GroupInvite).</summary>
public sealed class GroupInvite
{
    /// <summary>Stavy pozvánky (Engine.INVITE_PENDING / ACCEPTED / DECLINED).</summary>
    public const int InvitePending = 0;
    public const int InviteAccepted = 1;
    public const int InviteDeclined = 2;

    public const int INVITE_PENDING = InvitePending;
    public const int INVITE_ACCEPTED = InviteAccepted;
    public const int INVITE_DECLINED = InviteDeclined;

    public string GroupId { get; }
    public string PeerId { get; }
    public string MsgId { get; }
    public string? Name { get; }
    public int Kind { get; }
    public int State { get; }
    public byte[]? Payload { get; }
    public long Updated { get; }

    public GroupInvite(string groupId, string peerId, string msgId, string? name,
        int kind, byte[]? payload, long updated, int state)
    {
        GroupId = groupId;
        PeerId = peerId;
        MsgId = msgId;
        Name = name;
        Kind = kind;
        Payload = payload;
        Updated = updated;
        State = state;
    }

    public bool Notebook() => Kind == 1;

    public bool PluginSpace() => Kind == 2;
}
