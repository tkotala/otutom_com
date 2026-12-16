using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using NotesOtuTom.Core;

namespace NotesOtuTom.Core.Net;

/// <summary>
/// Síťové informace zařízení (net/NetInfo.java). Bez Android specifických částí
/// (ConnectivityManager, prefs) – vlastní adresy lze předat jako parametr.
/// </summary>
public static class NetInfo
{
    public const int DEFAULT_PORT = 47821;
    public const int DISCOVERY_PORT = 47822;

    public const int DefaultPort = DEFAULT_PORT;
    public const int DiscoveryPort = DISCOVERY_PORT;

    /// <summary>
    /// IP adresy síťových rozhraní (bez vlastních adres z nastavení).
    /// Přeskočí rozhraní, která nejsou up/loopback, a Android mobilní názvy
    /// rmnet*, ccmni*, pdp*. Přeskočí loopback, any, multicast a IPv6 link-local.
    /// </summary>
    public static List<string> InterfaceAddresses()
    {
        var output = new List<string>();
        try
        {
            NetworkInterface[] interfaces = NetworkInterface.GetAllNetworkInterfaces();
            foreach (NetworkInterface ni in interfaces)
            {
                if (ni.OperationalStatus != OperationalStatus.Up)
                    continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;
                string n = ni.Name ?? "";
                if (n.StartsWith("rmnet", StringComparison.Ordinal)
                    || n.StartsWith("ccmni", StringComparison.Ordinal)
                    || n.StartsWith("pdp", StringComparison.Ordinal))
                    continue;

                IPInterfaceProperties properties;
                try
                {
                    properties = ni.GetIPProperties();
                }
                catch
                {
                    continue;
                }

                foreach (UnicastIPAddressInformation info in properties.UnicastAddresses)
                {
                    IPAddress a = info.Address;
                    if (IPAddress.IsLoopback(a))
                        continue;
                    if (a.Equals(IPAddress.Any) || a.Equals(IPAddress.IPv6Any))
                        continue;
                    if (IsMulticast(a))
                        continue;
                    if (a.AddressFamily == AddressFamily.InterNetworkV6 && a.IsIPv6LinkLocal)
                        continue;

                    string host = a.ToString();
                    int pct = host.IndexOf('%');
                    if (pct >= 0)
                        host = host.Substring(0, pct);
                    if (host.Length == 0)
                        continue;
                    if (!output.Contains(host))
                        output.Add(host);
                }
            }
        }
        catch
        {
            // Stejně jako Java: chyba výčtu rozhraní se spolkne.
        }
        return output;
    }

    /// <summary>
    /// Adresy k ohlášení: volitelné vlastní adresy z nastavení (vložené od konce
    /// na začátek, stejně jako Java) + adresy rozhraní, bez duplicit.
    /// </summary>
    public static List<string> LocalAddresses(IEnumerable<string?>? customAddresses = null)
    {
        List<string> output = InterfaceAddresses();
        if (customAddresses is not null)
        {
            List<string?> custom = customAddresses.ToList();
            for (int i = custom.Count - 1; i >= 0; i--)
            {
                HostPort? hp = ParseHostPort(custom[i], DEFAULT_PORT);
                if (hp is null || hp.Host.Length == 0)
                    continue;
                // Vlastní adresy z nastavení mají přednost – kontakty je zkoušejí první.
                string h = hp.Port == DEFAULT_PORT
                    ? hp.Host
                    : FormatHostPort(hp.Host, hp.Port);
                if (!output.Contains(h))
                    output.Insert(0, h);
            }
        }
        return output;
    }

    /// <summary>
    /// Adresy k ohlášení a předání při párování: extra + lokální, IPv4 napřed,
    /// ostatní (čistě IPv6) za nimi. Java krácen na max 8 až při kódování
    /// discovery paketu; zde je limit 8 součástí API podle zadání.
    /// </summary>
    public static List<string> AdvertisedAddresses(
        IEnumerable<string?>? extra = null,
        IEnumerable<string?>? customAddresses = null,
        int maxCount = 8)
    {
        var all = new List<string>();
        if (extra is not null)
        {
            foreach (string? a in extra)
            {
                if (a is null)
                    continue;
                if (!all.Contains(a))
                    all.Add(a);
            }
        }
        foreach (string a in LocalAddresses(customAddresses))
        {
            if (!all.Contains(a))
                all.Add(a);
        }

        var v4 = new List<string>();
        var other = new List<string>();
        foreach (string a in all)
        {
            if (a.Contains(':') && !a.Contains('.'))
                other.Add(a);
            else
                v4.Add(a);
        }
        v4.AddRange(other);
        if (maxCount > 0 && v4.Count > maxCount)
            return v4.GetRange(0, maxCount);
        return v4;
    }

    /// <summary>Tailscale / CGNAT 100.64.0.0/10.</summary>
    public static bool IsTailscaleIp(string? h)
    {
        if (!TryParseFirstTwoOctets(h, out int a, out int b))
            return false;
        return a == 100 && b >= 64 && b <= 127;
    }

    /// <summary>Privátní IPv4 (10/8, 172.16/12, 192.168/16, 127/8) – přesně jako Java.</summary>
    public static bool IsPrivateIpv4(string? h)
    {
        if (!TryParseFirstTwoOctets(h, out int a, out int b))
            return false;
        return a == 10
            || (a == 172 && b >= 16 && b <= 31)
            || (a == 192 && b == 168)
            || a == 127;
    }

    public static bool HasTailscale(IEnumerable<string?>? customAddresses = null)
    {
        foreach (string h in LocalAddresses(customAddresses))
        {
            if (IsTailscaleIp(h))
                return true;
        }
        return false;
    }

    /// <summary>Zjednodušená dostupnost sítě pro Windows (Java používá ConnectivityManager).</summary>
    public static bool NetworkAvailable()
    {
        try
        {
            return NetworkInterface.GetIsNetworkAvailable();
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Parsuje host:port, [IPv6]:port, tcp://host:port nebo holé IPv6.
    /// Přesně kopíruje chování Java NetInfo.parseHostPort včetně okrajových případů.
    /// </summary>
    public static HostPort? ParseHostPort(string? raw, int defaultPort = DEFAULT_PORT)
    {
        if (raw is null)
            return null;
        string s = JavaTrim(raw);
        if (s.Length == 0)
            return null;
        if (s.StartsWith("tcp://", StringComparison.Ordinal))
            s = s.Substring(6);

        if (s.StartsWith("[", StringComparison.Ordinal))
        {
            int end = s.IndexOf(']');
            if (end < 0)
                return null;
            string host = s.Substring(1, end - 1);
            int p = defaultPort;
            if (s.Length > end + 1 && s[end + 1] == ':')
            {
                if (!JavaParseInt(s.Substring(end + 2), out p))
                    return null;
            }
            if (host.Length == 0 || p < 1 || p > 65535)
                return null;
            return new HostPort(host, p);
        }

        int colons = 0;
        foreach (char c in s)
        {
            if (c == ':')
                colons++;
        }
        if (colons == 1)
        {
            int idx = s.LastIndexOf(':');
            string host = s.Substring(0, idx);
            if (!JavaParseInt(s.Substring(idx + 1), out int p))
            {
                // Java: NumberFormatException -> celé původní s jako host.
                return new HostPort(s, defaultPort);
            }
            if (host.Length == 0 || p < 1 || p > 65535)
                return null;
            return new HostPort(host, p);
        }
        if (colons > 1)
            return new HostPort(s, defaultPort); // IPv6 bez portu
        return new HostPort(s, defaultPort);
    }

    public static string FormatHostPort(string? host, int port)
    {
        if (host is null)
            return "";
        string p = port.ToString(CultureInfo.InvariantCulture);
        if (host.Contains(':') && !host.StartsWith("[", StringComparison.Ordinal))
            return "[" + host + "]:" + p;
        return host + ":" + p;
    }

    public static string ShortId(string? id)
    {
        if (id is null)
            return "";
        return id.Length <= 8 ? id : id.Substring(0, 8);
    }

    public static string FingerprintShort(byte[] pub)
    {
        ArgumentNullException.ThrowIfNull(pub);
        string f = Crypto.Fingerprint(pub);
        return f.Length > 24 ? f.Substring(0, 24) + "…" : f;
    }

    public static string DeviceAddressForDisplay(string? host)
    {
        if (host is null)
            return "";
        return host.Replace("[", "").Replace("]", "").ToLowerInvariant();
    }

    /// <summary>IP adresa bez IPv4-mapped prefixu a bez zóny (%eth0).</summary>
    internal static string AddressString(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        string s = address.ToString();
        int pct = s.IndexOf('%');
        if (pct >= 0)
            s = s.Substring(0, pct);
        return s;
    }

    /// <summary>Java String.trim(): odstraní znaky &lt;= U+0020 na začátku a konci.</summary>
    internal static string JavaTrim(string? s)
    {
        if (s is null)
            return "";
        int start = 0;
        int end = s.Length;
        while (start < end && s[start] <= ' ')
            start++;
        while (end > start && s[end - 1] <= ' ')
            end--;
        if (start == 0 && end == s.Length)
            return s;
        return s.Substring(start, end - start);
    }

    private static bool IsMulticast(IPAddress a)
    {
        if (a.AddressFamily == AddressFamily.InterNetworkV6)
            return a.IsIPv6Multicast;
        byte[] bytes = a.GetAddressBytes();
        return bytes.Length == 4 && bytes[0] >= 224 && bytes[0] <= 239;
    }

    private static bool TryParseFirstTwoOctets(string? h, out int a, out int b)
    {
        a = 0;
        b = 0;
        if (h is null)
            return false;
        string[] parts = JavaSplitDots(h);
        if (parts.Length != 4)
            return false;
        return JavaParseInt(parts[0], out a) && JavaParseInt(parts[1], out b);
    }

    /// <summary>Java String.split("\\.") bez limitu: zahodí prázdné položky na konci.</summary>
    private static string[] JavaSplitDots(string s)
    {
        string[] parts = s.Split('.');
        int len = parts.Length;
        while (len > 0 && parts[len - 1].Length == 0)
            len--;
        if (len == parts.Length)
            return parts;
        string[] result = new string[len];
        Array.Copy(parts, result, len);
        return result;
    }

    /// <summary>Java Integer.parseInt: volitelný znak +/- a ASCII číslice, žádné mezery.</summary>
    private static bool JavaParseInt(string s, out int value)
    {
        value = 0;
        if (s.Length == 0)
            return false;
        return int.TryParse(
            s,
            NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture,
            out value);
    }
}

/// <summary>TCP cíl (LAN, Tailscale, hostname) – net/HostPort.java.</summary>
public sealed class HostPort : IEquatable<HostPort>
{
    public string Host { get; }
    public int Port { get; }

    public HostPort(string host, int port)
    {
        Host = host;
        Port = port;
    }

    public string Key() => Host + ":" + Port.ToString(CultureInfo.InvariantCulture);

    public override string ToString() => Key();

    public bool Equals(HostPort? other)
    {
        if (other is null)
            return false;
        return Port == other.Port
            && string.Equals(Host, other.Host, StringComparison.OrdinalIgnoreCase);
    }

    public override bool Equals(object? obj) => Equals(obj as HostPort);

    public override int GetHashCode() =>
        HashCode.Combine(
            StringComparer.OrdinalIgnoreCase.GetHashCode(Host ?? ""),
            Port);
}
