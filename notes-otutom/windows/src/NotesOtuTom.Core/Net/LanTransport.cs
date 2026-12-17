using System.IO;
using System.Net;
using System.Net.Sockets;
using NotesOtuTom.Core;

namespace NotesOtuTom.Core.Net;

/// <summary>
/// TCP vrstva LAN/Tailscale spojení: server na portu 47821 (všechna rozhraní,
/// IPv4+IPv6) a odchozí connectování s timeoutem 20 s. Vytváří Connection,
/// kde iniciátorem je strana, která TCP spojení otevřela (connect = true,
/// accept = false). V Javě tuto roli plní Engine.acceptLoop/connectHost.
/// </summary>
public sealed class LanTransport : IDisposable, IAsyncDisposable
{
    /// <summary>Timeout odchozího TCP connectu, ms.</summary>
    public const int ConnectTimeoutMs = 20_000;

    private readonly object _gate = new();
    private readonly ConnectionIdentity _identity;
    private readonly int _listenPort;
    private volatile string _localName;
    private int _localPort;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;
    private int _disposed;

    /// <summary>Událost pro každé přijaté TCP spojení; handshake začne po návratu obsluhy.</summary>
    public event Action<Connection>? IncomingConnection;

    public LanTransport(
        ConnectionIdentity identity,
        string localName = "",
        int listenPort = NetInfo.DEFAULT_PORT,
        Action<Connection>? onIncoming = null)
    {
        ArgumentNullException.ThrowIfNull(identity);
        if (listenPort < 0 || listenPort > 65535)
            throw new ArgumentOutOfRangeException(nameof(listenPort));
        _identity = identity;
        _localName = localName ?? "";
        _listenPort = listenPort;
        _localPort = listenPort;
        if (onIncoming is not null)
            IncomingConnection += onIncoming;
    }

    public ConnectionIdentity Identity => _identity;
    public string LocalName
    {
        get => _localName;
        set => _localName = value ?? "";
    }
    public int LocalPort => Volatile.Read(ref _localPort);
    public bool IsRunning => _listener is not null;

    /// <summary>Otevře TCP server na všech rozhraních (IPv6 dual-mode, případně IPv4 fallback).</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (Volatile.Read(ref _disposed) != 0)
                throw new ObjectDisposedException(nameof(LanTransport));
            if (_listener is not null)
                return;

            TcpListener? listener = null;
            try
            {
                listener = new TcpListener(IPAddress.IPv6Any, _listenPort);
                listener.Server.DualMode = true;
                listener.Start();
            }
            catch
            {
                try { listener?.Stop(); } catch { }
                listener = new TcpListener(IPAddress.Any, _listenPort);
                listener.Start();
            }

            _listener = listener;
            if (listener.LocalEndpoint is IPEndPoint ep)
                Volatile.Write(ref _localPort, ep.Port);
            var cts = new CancellationTokenSource();
            _cts = cts;
            _acceptTask = Task.Run(() => AcceptLoopAsync(listener, cts.Token));
        }
    }

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Start();
        return Task.CompletedTask;
    }

    public void Stop()
    {
        lock (_gate)
        {
            try { _cts?.Cancel(); } catch { }
            try { _listener?.Stop(); } catch { }
            _listener = null;
            _cts = null;
            _acceptTask = null;
        }
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _disposed, 1);
        Stop();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            Socket socket;
            try
            {
                socket = await listener.AcceptSocketAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                if (ct.IsCancellationRequested)
                    break;
                try { await Task.Delay(50, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
                continue;
            }
            catch
            {
                break;
            }

            try { socket.NoDelay = true; } catch { }
            string? remoteHost = null;
            try
            {
                if (socket.RemoteEndPoint is IPEndPoint ep)
                    remoteHost = NetInfo.AddressString(ep.Address);
            }
            catch { }
            string transport = NetInfo.IsTailscaleIp(remoteHost) ? "Tailscale" : "LAN";
            TcpTransportLink? link = null;
            Connection? connection = null;
            try
            {
                link = new TcpTransportLink(socket, false, transport, remoteHost);
                connection = new Connection(link, _identity);
                IncomingConnection?.Invoke(connection);
                // Handshake až po obsluze, aby se stihla přihlásit k událostem.
                _ = connection.StartWithHelloAsync(CreateHello());
            }
            catch (Exception t)
            {
                if (connection is not null)
                {
                    try { connection.Close(t); } catch { }
                }
                else
                {
                    try { link?.Close(); } catch { }
                    try { socket.Dispose(); } catch { }
                }
            }
        }
    }

    /// <summary>Vytvoří nové HELLO s čerstvým 16bajtovým nonce pro jedno spojení.</summary>
    public Hello CreateHello()
    {
        int port = LocalPort;
        if (port <= 0)
            port = _listenPort;
        return new Hello(
            _identity.Pub,
            _localName,
            port,
            Crypto.Random(16),
            Protocol.FlagLan);
    }

    /// <summary>
    /// Otevře odchozí TCP spojení (timeout 20 s) a vrátí Connection s již
    /// spuštěným handshake; iniciátor je true. K událostem se přihlásit v attach:
    /// po návratu už mohl handshake proběhnout a OnHandshake by se ztratilo.
    /// </summary>
    public async Task<Connection> ConnectAsync(
        string host,
        int port = NetInfo.DEFAULT_PORT,
        Action<Connection>? attach = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (host.Length == 0)
            throw new ArgumentException("empty host", nameof(host));
        if (port < 1 || port > 65535)
            throw new ArgumentOutOfRangeException(nameof(port));

        TcpClient? client = null;
        Socket socket;
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(ConnectTimeoutMs);
            client = new TcpClient();
            try
            {
                await client.ConnectAsync(host, port, timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException(
                    "TCP connect timeout " + (ConnectTimeoutMs / 1000) + " s ("
                    + host + ":" + port + ")");
            }
            client.NoDelay = true;
            socket = client.Client;
        }
        catch
        {
            try { client?.Dispose(); } catch { }
            throw;
        }

        string transport = NetInfo.IsTailscaleIp(host) ? "Tailscale" : "LAN";
        var link = new TcpTransportLink(socket, true, transport, host);
        var connection = new Connection(link, _identity);
        attach?.Invoke(connection);
        _ = connection.StartWithHelloAsync(CreateHello());
        return connection;
    }

}

/// <summary>
/// ITransportLink nad TCP socketem; Input i Output sdílí jeden NetworkStream.
/// IsSocket = true, takže Connection uplatní socketové timeouty 20 s / 135 s.
/// </summary>
public sealed class TcpTransportLink : ITransportLink, IDisposable
{
    private readonly Socket _socket;
    private readonly NetworkStream _stream;
    private int _closed;

    public TcpTransportLink(
        Socket socket,
        bool initiator,
        string transport,
        string? remoteHost = null)
    {
        ArgumentNullException.ThrowIfNull(socket);
        ArgumentNullException.ThrowIfNull(transport);
        try { socket.NoDelay = true; } catch { }
        _socket = socket;
        _stream = new NetworkStream(socket, ownsSocket: true);
        Initiator = initiator;
        Transport = transport;
        RemoteHost = remoteHost;
    }

    public Stream Input => _stream;
    public Stream Output => _stream;
    public string Transport { get; }
    public bool Initiator { get; }
    public bool IsSocket => true;
    public string? RemoteHost { get; }
    public string? BtMac => null;

    public void SetReadTimeout(int milliseconds)
    {
        try { _socket.ReceiveTimeout = milliseconds; } catch { }
    }

    public void Close()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
            return;
        try { _socket.Shutdown(SocketShutdown.Both); } catch { }
        try { _stream.Dispose(); } catch { }
        try { _socket.Dispose(); } catch { }
    }

    public void Dispose() => Close();
}
