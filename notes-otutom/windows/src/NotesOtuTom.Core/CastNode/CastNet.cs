using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace NotesOtuTom.Core;

/// <summary>Adresy místní sítě pro Vysílání.</summary>
internal static class CastNet
{
    private static readonly Regex Host = new(@"\A(\d{1,3}(\.\d{1,3}){3}|\[[0-9a-fA-F:.]{2,45}\])(:\d{1,5})?\z",
        RegexOptions.CultureInvariant);

    /// <summary>Host smí být jen IP adresa s nepovinným portem (proti DNS rebindingu).</summary>
    public static bool IpHost(string? h) => h != null && Host.IsMatch(h);

    /// <summary>IPv4 schované v IPv6 (::ffff:a.b.c.d) převede na obyčejnou IPv4.</summary>
    public static IPAddress Plain(IPAddress a) => a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a;

    public static string HostPort(IPAddress a, int port)
    {
        string h = Plain(a).ToString();
        int zone = h.IndexOf('%');
        if (zone >= 0) h = h[..zone];
        return (h.Contains(':') ? "[" + h + "]" : h) + ":" + port;
    }

    /// <summary>Jen číselná místní adresa „ip:port“; nikdy se nepřekládá jméno.</summary>
    public static IPEndPoint? Parse(string s)
    {
        int colon = s.LastIndexOf(':');
        if (colon < 1 || s.EndsWith(']') || !IpHost(s) || !int.TryParse(s.AsSpan(colon + 1), out int port)) return null;
        if (port is < 1 or > 65535 || !IPAddress.TryParse(s[..colon].Trim('[', ']'), out IPAddress? a)) return null;
        a = Plain(a);
        bool usable = !a.Equals(IPAddress.Any) && !a.Equals(IPAddress.IPv6Any) && !a.IsIPv6Multicast && Local(a);
        return usable ? new IPEndPoint(a, port) : null;
    }

    private static bool SiteLocal(byte[] b) =>
        b.Length == 4 && (b[0] == 10 || (b[0] == 172 && (b[1] & 0xF0) == 16) || (b[0] == 192 && b[1] == 168));

    /// <summary>Jen místní síť, VPN a vlastní podsítě; ne internet.</summary>
    public static bool Local(IPAddress a)
    {
        a = Plain(a);
        byte[] b = a.GetAddressBytes();
        if (IPAddress.IsLoopback(a) || a.IsIPv6LinkLocal || SiteLocal(b)) return true;
        if (b.Length == 4 && ((b[0] == 169 && b[1] == 254) || (b[0] == 100 && (b[1] & 0xC0) == 64))) return true;
        if (b.Length == 16 && (b[0] & 0xFE) == 0xFC) return true;
        return Own().Any(o => SamePrefix(b, o.Address.GetAddressBytes(), o.Prefix));
    }

    public static bool SamePrefix(byte[] a, byte[] b, int bits)
    {
        if (a.Length != b.Length || bits < (a.Length == 4 ? 8 : 48) || bits > a.Length * 8) return false;
        for (int i = 0; i < bits; i++)
            if (((a[i / 8] ^ b[i / 8]) >> (7 - i % 8) & 1) != 0) return false;
        return true;
    }

    public sealed record OwnAddress(IPAddress Address, int Prefix, bool Gateway)
    {
        public IPAddress? Broadcast
        {
            get
            {
                byte[] b = Address.GetAddressBytes();
                if (b.Length != 4 || Prefix is < 1 or > 30) return null;
                for (int i = Prefix; i < 32; i++) b[i / 8] |= (byte)(0x80 >> (i % 8));
                return new IPAddress(b);
            }
        }
    }

    /// <summary>Vlastní adresy; síť s bránou první (virtuální adaptéry Hyper-V a WSL bránu nemají).</summary>
    public static List<OwnAddress> Own()
    {
        var all = new List<OwnAddress>();
        try
        {
            foreach (NetworkInterface n in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.OperationalStatus is not (OperationalStatus.Up or OperationalStatus.Unknown)
                    || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                IPInterfaceProperties p = n.GetIPProperties();
                bool gateway = p.GatewayAddresses.Any(g => !g.Address.Equals(IPAddress.Any) && !g.Address.Equals(IPAddress.IPv6Any));
                foreach (UnicastIPAddressInformation u in p.UnicastAddresses)
                    if (!u.Address.IsIPv6LinkLocal) all.Add(new OwnAddress(u.Address, u.PrefixLength, gateway));
            }
        }
        catch (NetworkInformationException)
        {
            // Síť se právě mění; zkusí se to při dalším kole.
        }
        return all.OrderBy(o => o.Address.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
            .ThenBy(o => SiteLocal(o.Address.GetAddressBytes()) ? 0 : 1).ThenBy(o => o.Gateway ? 0 : 1).ToList();
    }
}
