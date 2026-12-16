using System.Net;
using System.Net.Sockets;
using NotesOtuTom.Core;

namespace NotesOtuTom.Core.Net;

/// <summary>
/// LAN discovery: UDP broadcast 255.255.255.255:47822 + multicast
/// 239.255.42.99:47822 (net/Discovery.java). Paket se vysílá hned po startu
/// a pak každých intervalSeconds (výchozí 45, minimum 15).
/// </summary>
public sealed class Discovery : IDisposable
{
    public const int DEFAULT_INTERVAL_SECONDS = 45;
    public const int MIN_INTERVAL_SECONDS = 15;

    public const int DefaultIntervalSeconds = DEFAULT_INTERVAL_SECONDS;
    public const int MinIntervalSeconds = MIN_INTERVAL_SECONDS;

    /// <summary>Událost při objevení cizího zařízení (vlastní ID je odfiltrováno).</summary>
    public event Action<SeenPeer>? OnPeerSeen;

    private readonly object _gate = new();
    private readonly string _selfId;
    private volatile string _name;
    private volatile int _tcpPort;
    private volatile IReadOnlyList<string> _extraAddresses = Array.Empty<string>();
    private volatile int _intervalSeconds = DEFAULT_INTERVAL_SECONDS;
    private volatile bool _running;
    private volatile Socket? _socket;
    private CancellationTokenSource? _cts;
    private Task? _receiverTask;
    private Task? _announcerTask;

    public Discovery(string selfId, string name, int tcpPort, Action<SeenPeer>? onPeer = null)
    {
        _selfId = selfId ?? "";
        _name = name ?? "";
        _tcpPort = tcpPort;
        if (onPeer is not null)
            OnPeerSeen += onPeer;
    }

    public string SelfId => _selfId;
    public string Name => _name;
    public int TcpPort => _tcpPort;
    public int IntervalSeconds => _intervalSeconds;
    public bool IsRunning => _running;

    public void SetInterval(int seconds)
    {
        _intervalSeconds = Math.Max(MIN_INTERVAL_SECONDS, seconds);
    }

    public void Update(string name, int port)
    {
        _name = name ?? "";
        _tcpPort = port;
    }

    /// <summary>Vlastní adresy inzerované v discovery paketu (trim, max 8, bez duplicit).</summary>
    public void SetExtraAddresses(IEnumerable<string?>? addresses)
    {
        List<string?>? input = addresses?.ToList();
        if (input is null || input.Count == 0)
        {
            _extraAddresses = Array.Empty<string>();
            return;
        }
        var copy = new List<string>();
        foreach (string? a in input)
        {
            if (a is null)
                continue;
            string s = NetInfo.JavaTrim(a);
            if (s.Length != 0 && s.Length <= 120 && !copy.Contains(s))
                copy.Add(s);
            if (copy.Count >= 8)
                break;
        }
        _extraAddresses = Array.AsReadOnly(copy.ToArray());
    }

    public bool Start()
    {
        lock (_gate)
        {
            if (_running)
                return true;

            Socket? sock = null;
            try
            {
                sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                try { sock.ExclusiveAddressUse = false; } catch { }
                sock.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                sock.Bind(new IPEndPoint(IPAddress.Any, NetInfo.DISCOVERY_PORT));
                sock.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 1);
                sock.EnableBroadcast = true;
                try
                {
                    sock.SetSocketOption(
                        SocketOptionLevel.IP,
                        SocketOptionName.AddMembership,
                        new MulticastOption(IPAddress.Parse(DiscoveryPacket.GROUP)));
                }
                catch
                {
                    // Chyba joinGroup se jen spolkne (stejně jako Java).
                }
                sock.ReceiveTimeout = 2000;

                var cts = new CancellationTokenSource();
                _socket = sock;
                _cts = cts;
                _running = true;
                CancellationToken token = cts.Token;
                _receiverTask = Task.Factory.StartNew(
                    () => ReceiveLoop(sock, token),
                    CancellationToken.None,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default);
                _announcerTask = Task.Factory.StartNew(
                    () => AnnounceLoop(sock, token),
                    CancellationToken.None,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default);
                return true;
            }
            catch
            {
                try { sock?.Close(); } catch { }
                _running = false;
                _socket = null;
                _cts?.Cancel();
                _cts = null;
                _receiverTask = null;
                _announcerTask = null;
                return false;
            }
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            _running = false;
            try { _cts?.Cancel(); } catch { }
            try { _socket?.Close(); } catch { }
            _socket = null;
            _receiverTask = null;
            _announcerTask = null;
        }
    }

    public void Dispose() => Stop();

    /// <summary>Okamžitě odešle jedno oznámení (broadcast, pak multicast).</summary>
    public void AnnounceNow()
    {
        Socket? sock = _socket;
        if (!_running || sock is null)
            return;
        try
        {
            List<string> addresses = NetInfo.AdvertisedAddresses(_extraAddresses);
            long timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            byte[] packet = DiscoveryPacket.Encode(
                _selfId,
                _name,
                _tcpPort,
                timestamp,
                addresses);

            sock.SendTo(packet, new IPEndPoint(IPAddress.Broadcast, NetInfo.DISCOVERY_PORT));
            try
            {
                sock.SendTo(
                    packet,
                    new IPEndPoint(IPAddress.Parse(DiscoveryPacket.GROUP), NetInfo.DISCOVERY_PORT));
            }
            catch
            {
                // Multicast může selhat (např. bez vhodného rozhraní) – ignoruje se.
            }
        }
        catch
        {
            // Chyba vysílání se jen zaloguje v Javě; zde se spolkne.
        }
    }

    private void AnnounceLoop(Socket socket, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            if (!_running)
                return;
            try
            {
                AnnounceNow();
            }
            catch
            {
                // pokračuj podle Javy
            }
            try
            {
                int seconds = _intervalSeconds;
                if (token.WaitHandle.WaitOne(TimeSpan.FromSeconds(seconds)))
                    return;
            }
            catch
            {
                return;
            }
        }
    }

    private void ReceiveLoop(Socket socket, CancellationToken token)
    {
        var buffer = new byte[2048];
        while (!token.IsCancellationRequested)
        {
            if (!_running)
                return;
            try
            {
                EndPoint remote = new IPEndPoint(IPAddress.Any, 0);
                int length = socket.ReceiveFrom(buffer, ref remote);
                string host = remote is IPEndPoint ep
                    ? NetInfo.AddressString(ep.Address)
                    : (remote.ToString() ?? "");
                DiscoveryPacket? packet = DiscoveryPacket.Decode(buffer, length, host);
                if (packet is null)
                    continue;
                if (string.Equals(packet.PeerId, _selfId, StringComparison.Ordinal))
                    continue;

                long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                var peer = new SeenPeer(
                    packet.PeerId,
                    packet.Name,
                    null,
                    host,
                    packet.Port,
                    null,
                    "LAN",
                    now,
                    packet.Addresses);
                OnPeerSeen?.Invoke(peer);
            }
            catch (SocketException se)
            {
                if (se.SocketErrorCode == SocketError.TimedOut
                    || se.SocketErrorCode == SocketError.WouldBlock)
                {
                    // Timeout 2 s na Receive se ignoruje.
                    continue;
                }
                if (token.IsCancellationRequested || !_running)
                    return;
                try
                {
                    if (token.WaitHandle.WaitOne(500))
                        return;
                }
                catch
                {
                    return;
                }
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch
            {
                if (token.IsCancellationRequested || !_running)
                    return;
                try
                {
                    if (token.WaitHandle.WaitOne(500))
                        return;
                }
                catch
                {
                    return;
                }
            }
        }
    }
}
