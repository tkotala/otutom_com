namespace NotesOtuTom.Core.Data;

/// <summary>Čekající žádost o kontakt (data/PendingRequest.java).</summary>
public sealed class PendingRequest
{
    public string PeerId { get; }
    public string? Name { get; }
    public byte[]? Pub { get; }
    public long Created { get; }
    public string? Addresses { get; }

    public PendingRequest(string peerId, string? name, byte[]? pub, long created, string? addresses)
    {
        PeerId = peerId;
        Name = name;
        Pub = pub;
        Created = created;
        Addresses = addresses;
    }
}
