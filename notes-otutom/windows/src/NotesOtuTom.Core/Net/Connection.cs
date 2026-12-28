using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Channels;
using NotesOtuTom.Core;

namespace NotesOtuTom.Core.Net;

/// <summary>
/// Identita místního zařízení pro Connection (obdoba IdentityStore.Identity).
/// Drží peer ID, 65bajtový veřejný klíč a soukromý EC klíč P-256.
/// </summary>
public sealed class ConnectionIdentity : IDisposable
{
    public string Id { get; }
    public byte[] Pub { get; }
    public ECDsa Priv { get; }
    public string Fingerprint => Crypto.Fingerprint(Pub);

    public ConnectionIdentity(ECDsa key)
    {
        ArgumentNullException.ThrowIfNull(key);
        Pub = Crypto.EncodePublic(key);
        Id = Crypto.PeerId(Pub);
        Priv = key;
    }

    public ConnectionIdentity(string id, byte[] pub, ECDsa priv)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(pub);
        ArgumentNullException.ThrowIfNull(priv);
        Id = id;
        Pub = pub;
        Priv = priv;
    }

    /// <summary>Vygeneruje novou náhodnou identitu P-256.</summary>
    public static ConnectionIdentity Generate() => new(Crypto.GenerateKeyPair());

    public void Dispose()
    {
        try { Priv.Dispose(); } catch { }
    }
}

/// <summary>
/// Jedno TCP nebo Bluetooth spojení s E2E šifrováním (net/Connection.java).
/// Po handshaku přenáší rámce type(1) | nonce(12) | AES-256-GCM(text+tag).
/// PING/PONG a keepalive řeší sama (v Javě je řeší Engine.keepaliveLoop a onFrame).
/// </summary>
public sealed class Connection : IDisposable
{
    /// <summary>Timeout handshake pro ne-socketová spojení (BLE), ms.</summary>
    public const int HandshakeTimeoutMs = 25_000;
    /// <summary>Socketový timeout čtení HELLO při handshaku, ms.</summary>
    public const int SocketHandshakeTimeoutMs = 20_000;
    /// <summary>Socketový timeout čtení rámce po handshaku, ms.</summary>
    public const int SocketReadTimeoutMs = 135_000;
    /// <summary>Interval PINGu v normálním režimu, ms.</summary>
    public const int KeepaliveIntervalMs = 30_000;
    /// <summary>Interval PINGu v eco režimu, ms.</summary>
    public const int EcoKeepaliveIntervalMs = 60_000;
    /// <summary>Limit ticha v normálním režimu, ms.</summary>
    public const int SilentLimitMs = 100_000;
    /// <summary>Limit ticha v eco režimu, ms.</summary>
    public const int EcoSilentLimitMs = 240_000;

    private readonly ITransportLink _link;
    private readonly ConnectionIdentity _identity;
    private readonly Channel<byte[]> _sendChannel;
    private readonly CancellationTokenSource _closeCts = new();

    private volatile byte[]? _outKey;
    private volatile byte[]? _inKey;
    private volatile bool _handshaken;
    private volatile bool _accepted;
    private volatile string? _peerId;
    private volatile string? _peerName;
    private volatile byte[]? _peerPub;
    private int _peerPort;
    private long _lastActivity;
    private int _started;
    private int _closed;
    private Task? _readTask;
    private Task? _keepaliveTask;

    /// <summary>Událost po úspěšném handshake (obdoba Host.onHandshake).</summary>
    public event Action<Connection, Hello>? OnHandshake;
    /// <summary>Událost po dešifrování aplikačního rámce (PING/PONG obsluhuje Connection).</summary>
    public event Action<Connection, int, byte[]>? OnFrame;
    /// <summary>Událost po zavření spojení; důvod může být null při běžném Close(null).</summary>
    public event Action<Connection, Exception?>? OnClosed;

    public bool AutoKeepalive { get; set; } = true;
    public bool EcoMode { get; set; }

    public Connection(
        ITransportLink link,
        ConnectionIdentity identity,
        Action<Connection, Hello>? onHandshake = null,
        Action<Connection, int, byte[]>? onFrame = null,
        Action<Connection, Exception?>? onClosed = null)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(identity);
        _link = link;
        _identity = identity;
        if (onHandshake is not null) OnHandshake += onHandshake;
        if (onFrame is not null) OnFrame += onFrame;
        if (onClosed is not null) OnClosed += onClosed;
        _lastActivity = Clock();
        ConnectedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        _sendChannel = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false
        });
        _ = Task.Run(WriteLoopAsync);
    }

    public bool Initiator => _link.Initiator;
    public string Transport => _link.Transport;
    public string? RemoteHost => _link.RemoteHost;
    public string? BtMac => _link.BtMac;
    public Stream Input => _link.Input;
    public Stream Output => _link.Output;

    public string? PeerId => _peerId;
    public string? PeerName => _peerName;
    public byte[]? PeerPub => _peerPub;
    public int PeerPort => Volatile.Read(ref _peerPort);
    public bool Accepted { get => _accepted; set => _accepted = value; }
    public bool Handshaken => _handshaken;
    public bool IsClosed => Volatile.Read(ref _closed) != 0;
    public long LastActivity => Volatile.Read(ref _lastActivity);
    public long ConnectedAt { get; }

    /// <summary>Monotónní čas běhu (obdoba SystemClock.uptimeMillis), ms.</summary>
    public static long Clock() => Environment.TickCount64;

    /// <summary>
    /// Spustí handshake s hotovým HELLO. Obě strany posílají HELLO hned,
    /// pak čtou HELLO protější strany a odvodí klíče relace.
    /// </summary>
    public async Task StartWithHelloAsync(Hello hello, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(hello);
        if (Interlocked.Exchange(ref _started, 1) != 0)
            throw new InvalidOperationException("already started");
        if (!_link.IsSocket)
            _ = HandshakeTimeoutAsync();
        // Volajícímu necháme možnost připojit obsluhy ještě před během handshake.
        await Task.Yield();
        try
        {
            using CancellationTokenSource linkedCts =
                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _closeCts.Token);
            CancellationToken ct = linkedCts.Token;
            int readTimeout = _link.IsSocket ? SocketHandshakeTimeoutMs : 0;
            if (_link.IsSocket)
                _link.SetReadTimeout(SocketHandshakeTimeoutMs);

            await WriteRawAsync(_link.Output, hello.Encode(), ct).ConfigureAwait(false);
            byte[] raw = await ReadRawAsync(_link.Input, Wire.MaxHello, readTimeout, ct)
                .ConfigureAwait(false);
            Frame frame = Wire.Parse(raw);
            if (frame.Type != Protocol.Hello)
                throw new IOException("expected hello");
            Hello peer = Hello.Decode(frame);

            _peerPub = peer.Pub;
            string peerId = Crypto.PeerId(peer.Pub);
            _peerId = peerId;
            _peerName = peer.Name;
            Volatile.Write(ref _peerPort, peer.TcpPort);
            string selfId = _identity.Id;
            if (string.Equals(peerId, selfId, StringComparison.Ordinal))
                throw new IOException("self connection");

            byte[] shared = Crypto.SharedSecret(_identity.Priv, peer.Pub);
            byte[] initN = Initiator ? hello.Nonce : peer.Nonce;
            byte[] respN = Initiator ? peer.Nonce : hello.Nonce;
            byte[][] keys = Session.DeriveSession(
                shared, selfId, peerId, Initiator, initN, respN);
            _outKey = keys[0];
            _inKey = keys[1];
            if (_link.IsSocket)
                _link.SetReadTimeout(SocketReadTimeoutMs);

            _handshaken = true;
            OnHandshake?.Invoke(this, peer);
            if (IsClosed)
                return;
            _readTask = Task.Run(ReadLoopAsync);
            if (AutoKeepalive)
                _keepaliveTask = Task.Run(KeepaliveLoopAsync);
        }
        catch (Exception t)
        {
            Close(t);
        }
    }

    private async Task HandshakeTimeoutAsync()
    {
        try
        {
            await Task.Delay(HandshakeTimeoutMs, _closeCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (!_handshaken && !IsClosed)
        {
            Close(new IOException(
                "handshake timeout " + (HandshakeTimeoutMs / 1000) + " s (" + Transport + ")"));
        }
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (!IsClosed)
            {
                int timeout = _link.IsSocket ? SocketReadTimeoutMs : 0;
                byte[] raw = await ReadRawAsync(
                    _link.Input, Wire.MaxFrame, timeout, _closeCts.Token).ConfigureAwait(false);
                if (raw.Length < 1 + Crypto.NonceLen + Crypto.TagLen)
                    throw new IOException("short frame");
                byte[]? inKey = _inKey;
                if (inKey is null)
                    throw new IOException("missing session key");
                Frame frame = Session.DecryptFrame(inKey, raw);
                Volatile.Write(ref _lastActivity, Clock());

                // PING/PONG obstarává Connection sama (v Javě Engine.onFrame).
                if (frame.Type == Protocol.Ping)
                {
                    Send(Protocol.Pong, frame.Payload);
                    continue;
                }
                if (frame.Type == Protocol.Pong)
                    continue;

                OnFrame?.Invoke(this, frame.Type, frame.Payload);
            }
        }
        catch (OperationCanceledException) when (IsClosed)
        {
        }
        catch (Exception t)
        {
            Close(t);
        }
    }

    private async Task KeepaliveLoopAsync()
    {
        try
        {
            while (!IsClosed && _handshaken)
            {
                int interval = EcoMode ? EcoKeepaliveIntervalMs : KeepaliveIntervalMs;
                await Task.Delay(interval, _closeCts.Token).ConfigureAwait(false);
                if (IsClosed || !_handshaken)
                    return;
                long silentLimit = EcoMode ? EcoSilentLimitMs : SilentLimitMs;
                long now = Clock();
                if (now - LastActivity > silentLimit)
                {
                    Close(new IOException(Lang.T("peer dlouho neodpovídá")));
                    return;
                }
                try { Ping(); } catch { }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception t)
        {
            Close(t);
        }
    }

    /// <summary>
    /// Zašifruje a zařadí rámec k odeslání (vrací true po zařazení do fronty,
    /// stejně jako Java Connection.send). Pořadí zaručuje jeden writer task.
    /// </summary>
    /// <summary>Bajty čekající ve frontě zápisu – brzda pro dlouhé proudy souborů.</summary>
    private long _queuedBytes;

    /// <summary>
    /// Počká, až fronta zápisu klesne pod maxQueued bajtů (jen z pracovního vlákna).
    /// Soubor se tak nečte do paměti celý najednou a průběh odpovídá tomu, co opravdu
    /// odešlo. False = spojení zavřené nebo bez pohybu déle než stallMs.
    /// </summary>
    public bool AwaitWritable(long maxQueued, long stallMs)
    {
        long last = Interlocked.Read(ref _queuedBytes);
        long since = Environment.TickCount64;
        while (!IsClosed && Interlocked.Read(ref _queuedBytes) > maxQueued)
        {
            Thread.Sleep(5);
            long q = Interlocked.Read(ref _queuedBytes);
            long now = Environment.TickCount64;
            if (q != last)
            {
                last = q;
                since = now;
            }
            else if (now - since > stallMs)
            {
                return false;
            }
        }
        return !IsClosed;
    }

    public bool Send(int type, byte[]? payload = null)
    {
        byte[] data = payload ?? Array.Empty<byte>();
        byte[]? raw = TryEncryptFrame(type, data);
        if (raw is null)
            return false;
        try
        {
            Interlocked.Add(ref _queuedBytes, raw.Length);
            if (_sendChannel.Writer.TryWrite(raw))
                return true;
            Interlocked.Add(ref _queuedBytes, -raw.Length);
            return false;
        }
        catch (Exception t)
        {
            Close(t);
            return false;
        }
    }

    /// <summary>Asynchronní varianta Send – počká, až bude rámec zařazen do fronty.</summary>
    public async Task<bool> SendAsync(int type, byte[]? payload = null,
        CancellationToken cancellationToken = default)
    {
        byte[] data = payload ?? Array.Empty<byte>();
        byte[]? raw = TryEncryptFrame(type, data);
        if (raw is null)
            return false;
        try
        {
            Interlocked.Add(ref _queuedBytes, raw.Length);
            try
            {
                await _sendChannel.Writer.WriteAsync(raw, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                Interlocked.Add(ref _queuedBytes, -raw.Length);
                throw;
            }
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception t)
        {
            Close(t);
            return false;
        }
    }

    private byte[]? TryEncryptFrame(int type, byte[] payload)
    {
        if (IsClosed || !_handshaken)
            return null;
        byte[]? key = _outKey;
        if (key is null)
            return null;
        try
        {
            return Session.EncryptFrame(key, type, payload);
        }
        catch (Exception t)
        {
            Close(t);
            return null;
        }
    }

    /// <summary>Pošle PING s 8bajtovým i64 BE aktuálním časem v ms (Connection.java).</summary>
    public void Ping()
    {
        if (IsClosed || !_handshaken)
            return;
        byte[] raw = new BufOut(Protocol.Ping)
            .I64(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
            .Finish();
        Send(Protocol.Ping, raw[1..]);
    }

    /// <summary>
    /// Idempotentně zavře spojení, přeruší writer/reader a vyvolá OnClosed.
    /// První důvod zavření vyhrává; close(null) je povoleno (jako v Javě).
    /// </summary>
    public void Close(Exception? reason = null)
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
            return;
        try { _closeCts.Cancel(); } catch { }
        try { _sendChannel.Writer.TryComplete(); } catch { }
        try { _link.Close(); } catch { }
        try { OnClosed?.Invoke(this, reason); } catch { }
    }

    public void Dispose() => Close(null);

    private async Task WriteLoopAsync()
    {
        try
        {
            while (await _sendChannel.Reader.WaitToReadAsync(_closeCts.Token).ConfigureAwait(false))
            {
                while (_sendChannel.Reader.TryRead(out byte[] raw))
                {
                    try
                    {
                        await WriteRawAsync(_link.Output, raw, _closeCts.Token).ConfigureAwait(false);
                    }
                    finally
                    {
                        Interlocked.Add(ref _queuedBytes, -raw.Length);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ChannelClosedException)
        {
        }
        catch (Exception t)
        {
            if (!IsClosed)
                Close(t);
        }
    }

    private static async Task<byte[]> ReadRawAsync(
        Stream input, int max, int timeoutMs, CancellationToken cancellationToken)
    {
        if (timeoutMs <= 0)
            return await ReadRawCoreAsync(input, max, cancellationToken).ConfigureAwait(false);

        using CancellationTokenSource timeoutCts =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeoutMs);
        try
        {
            return await ReadRawCoreAsync(input, max, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (
            !cancellationToken.IsCancellationRequested && timeoutCts.IsCancellationRequested)
        {
            throw new IOException("socket read timeout");
        }
    }

    private static async Task<byte[]> ReadRawCoreAsync(
        Stream input, int max, CancellationToken ct)
    {
        byte[] header = new byte[4];
        await ReadExactAsync(input, header, ct).ConfigureAwait(false);
        int len = (header[0] << 24) | (header[1] << 16) | (header[2] << 8) | header[3];
        if (len <= 0 || len > max)
            throw new IOException("bad frame length " + len);
        byte[] data = new byte[len];
        await ReadExactAsync(input, data, ct).ConfigureAwait(false);
        return data;
    }

    private static async Task ReadExactAsync(
        Stream input, byte[] buffer, CancellationToken ct)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int n = await input.ReadAsync(
                buffer.AsMemory(offset, buffer.Length - offset), ct).ConfigureAwait(false);
            if (n <= 0)
                throw new EndOfStreamException();
            offset += n;
        }
    }

    private static async Task WriteRawAsync(
        Stream output, byte[] data, CancellationToken ct)
    {
        if (data is null || data.Length == 0 || data.Length > Wire.MaxFrame)
            throw new IOException("bad frame");
        byte[] header = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header, data.Length);
        await output.WriteAsync(header.AsMemory(), ct).ConfigureAwait(false);
        await output.WriteAsync(data.AsMemory(), ct).ConfigureAwait(false);
        await output.FlushAsync(ct).ConfigureAwait(false);
    }
}
