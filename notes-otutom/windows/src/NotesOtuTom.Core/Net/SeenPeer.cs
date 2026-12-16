namespace NotesOtuTom.Core.Net;

/// <summary>
/// Zařízení nalezené na LAN nebo přes Bluetooth, ještě ne nutně kontakt
/// (net/SeenPeer.java). Adresy jsou nemodifikovatelná kopie.
/// </summary>
public sealed class SeenPeer
{
    public string Id { get; }
    public string Name { get; }
    public byte[]? Pub { get; }
    public string? Host { get; }
    public int Port { get; }
    public string? BtMac { get; }
    public string? Transport { get; }
    public long LastSeen { get; }
    /// <summary>Vlastní adresy, které zařízení inzeruje (Tailscale, další rozhraní).</summary>
    public IReadOnlyList<string> Addresses { get; }

    public SeenPeer(
        string id,
        string name,
        byte[]? pub,
        string? host,
        int port,
        string? btMac,
        string? transport,
        long lastSeen)
        : this(id, name, pub, host, port, btMac, transport, lastSeen, null)
    {
    }

    public SeenPeer(
        string id,
        string name,
        byte[]? pub,
        string? host,
        int port,
        string? btMac,
        string? transport,
        long lastSeen,
        IEnumerable<string>? addresses)
    {
        Id = id;
        Name = name;
        Pub = pub;
        Host = host;
        Port = port;
        BtMac = btMac;
        Transport = transport;
        LastSeen = lastSeen;
        Addresses = addresses is null
            ? Array.Empty<string>()
            : Array.AsReadOnly(new List<string>(addresses).ToArray());
    }

    /// <summary>Stejné zařízení, jen znovu zahlédnuté (např. BLE reklama).</summary>
    public SeenPeer Touched(long now) =>
        new(Id, Name, Pub, Host, Port, BtMac, Transport, Math.Max(LastSeen, now), Addresses);

    /// <summary>Sloučení záznamu o stejném zařízení přesně podle SeenPeer.merge.</summary>
    public SeenPeer Merge(SeenPeer? other)
    {
        if (other is null)
            return this;

        // LinkedHashSet: nejdřív staré adresy, pak nové, bez duplicit a se zachováním pořadí.
        var merged = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string a in Addresses)
        {
            if (seen.Add(a))
                merged.Add(a);
        }
        foreach (string a in other.Addresses)
        {
            if (seen.Add(a))
                merged.Add(a);
        }

        return new SeenPeer(
            Id ?? other.Id,
            other.Name is not null && other.Name.Length != 0 ? other.Name : Name,
            other.Pub ?? Pub,
            other.Host ?? Host,
            other.Port > 0 ? other.Port : Port,
            other.BtMac ?? BtMac,
            other.Transport ?? Transport,
            Math.Max(LastSeen, other.LastSeen),
            merged);
    }
}
