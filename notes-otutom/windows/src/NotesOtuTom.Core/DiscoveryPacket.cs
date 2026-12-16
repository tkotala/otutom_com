namespace NotesOtuTom.Core;

/// <summary>
/// LAN discovery UDP paket (net/Discovery.java). Paket začíná přímo magií VATR,
/// nemá úvodní typový bajt. Bajtově kompatibilní s Android aplikací.
/// </summary>
public sealed class DiscoveryPacket
{
    public static readonly byte[] MAGIC = new byte[] { (byte)'V', (byte)'A', (byte)'T', (byte)'R' };
    public static readonly byte[] Magic = MAGIC;

    public const string GROUP = "239.255.42.99";
    public const string MulticastGroup = GROUP;
    public const int DISCOVERY_PORT = 47822;
    public const int DiscoveryPort = DISCOVERY_PORT;

    private const int VERSION = 1;

    public string PeerId { get; set; } = "";
    public string Name { get; set; } = "";
    public int Port { get; set; }
    public long Timestamp { get; set; }
    public List<string> Addresses { get; set; } = new();
    /// <summary>IP zdroje UDP paketu (vyplní jen Decode, do paketu se neukládá).</summary>
    public string? Host { get; set; }

    public DiscoveryPacket()
    {
    }

    public DiscoveryPacket(string peerId, string? name, int port, long timestamp,
        IEnumerable<string>? addresses, string? host = null)
    {
        PeerId = peerId;
        Name = name ?? "";
        Port = port;
        Timestamp = timestamp;
        Addresses = addresses is null
            ? new List<string>()
            : new List<string>(addresses);
        Host = host;
    }

    public byte[] Encode()
    {
        return Encode(PeerId, Name, Port, Timestamp, Addresses);
    }

    public byte[] ToBytes() => Encode();

    public static byte[] Encode(string peerId, string? name, int port,
        IEnumerable<string?>? addresses)
    {
        return Encode(peerId, name, port, CodecUtil.NowMillis(), addresses);
    }

    public static byte[] Encode(string peerId, string? name, int port, long timestamp,
        IEnumerable<string?>? addresses)
    {
        var list = addresses is null ? new List<string?>() : new List<string?>(addresses);
        int n = Math.Min(list.Count, 8);
        BufOut b = new BufOut(0);
        b.Raw(MAGIC)
            .U8(VERSION)
            .Raw(Crypto.Unhex(peerId))
            .Str(name ?? "", 64)
            .I32(port)
            .I64(timestamp)
            .U8(n);
        // Všechny adresy zařízení (vč. Tailscale), IPv4 napřed – pořadí dodává volající.
        for (int i = 0; i < n; i++)
        {
            string? a = list[i];
            if (a is not null && a.Length > 120)
                a = a.Substring(0, 120);
            b.Str(a ?? "", 120);
        }
        return CodecUtil.DropType(b.Finish());
    }

    /// <summary>Dekóduje paket z celého pole; při chybě vrací null.</summary>
    public static DiscoveryPacket? Decode(byte[]? data, string? host = null)
    {
        if (data is null)
            return null;
        return Decode(data, data.Length, host);
    }

    /// <summary>Dekóduje prvních <paramref name="length"/> bajtů; při chybě vrací null.</summary>
    public static DiscoveryPacket? Decode(byte[]? data, int length, string? host = null)
    {
        if (data is null || length < 0 || length > data.Length)
            return null;
        try
        {
            byte[] raw = new byte[length];
            Buffer.BlockCopy(data, 0, raw, 0, length);
            var input = new BufIn(raw);
            byte[] magic = input.Fixed(4);
            if (magic[0] != MAGIC[0] || magic[1] != MAGIC[1]
                || magic[2] != MAGIC[2] || magic[3] != MAGIC[3])
                return null;
            int ver = input.U8();
            if (ver != VERSION)
                return null;
            string id = Crypto.Hex(input.Fixed(16));
            if (!CodecUtil.IsHex32(id))
                return null;
            string name = input.Str(64);
            int port = input.I32();
            if (port < 1 || port > 65535)
                return null;
            long timestamp = input.I64();
            // Volitelné vlastní adresy (novější verze). Starší pakety je nemají.
            var addresses = new List<string>();
            try
            {
                if (input.Remaining() > 0)
                {
                    int n = input.U8();
                    for (int i = 0; i < n && i < 8; i++)
                    {
                        string a = input.Str(120);
                        if (a.Length != 0 && !addresses.Contains(a))
                            addresses.Add(a);
                    }
                }
            }
            catch
            {
                // Poškozený blok adres se ignoruje, již načtené adresy zůstávají.
            }
            return new DiscoveryPacket(id, name, port, timestamp, addresses, host);
        }
        catch
        {
            return null;
        }
    }
}
