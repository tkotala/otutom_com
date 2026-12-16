namespace NotesOtuTom.Core.Data;

/// <summary>Člen skupiny (data/Member.java).</summary>
public sealed class Member
{
    public string GroupId { get; }
    public string PeerId { get; }
    public string? Name { get; }
    public byte[]? Pub { get; }
    public int Status { get; }
    public long Joined { get; }

    public Member(string groupId, string peerId, string? name, byte[]? pub, int status, long joined)
    {
        GroupId = groupId;
        PeerId = peerId;
        Name = name;
        Pub = pub;
        Status = status;
        Joined = joined;
    }
}
