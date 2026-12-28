using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace NotesOtuTom.Core;

/// <summary>
/// Uzel Vysílání: HTTP stránka, WebSocket /ws, hledání uzlů a obsah kanálů. Popis: windows/spec/04-vysilani.md.
/// Protějšek Android cast/CastHub.java – změny dělat v obou, společné chování hlídá tests/cast.sh.
/// Obsah je jen v paměti a v pracovní složce; Stop() i Start() složku smažou.
/// </summary>
public sealed class CastHub
{
    public const int FallbackPort = 7655;
    public const long MaxFile = 512L << 20;
    /// <summary>BLE je pomalé: menší soubory, méně dotazů naráz a delší trpělivost.</summary>
    public const long MaxFileBle = 2L << 20;
    private const int WindowBle = 2, IdleLan = 45_000, IdleBle = 90_000;
    private const long DiskReserve = 100L << 20;
    private const int MaxTextBytes = 16 << 20, MaxQueueBytes = 24 << 20, Window = 8;
    private const int MaxSockets = 64, MaxSocketsPerIp = 16, MaxPeers = 64;
    internal const int CloseBusy = 4001, CloseEnded = 4002;

    private readonly object _lock = new();
    private readonly byte[] _nodeId = Crypto.Random(Cast.NodeLen);
    private readonly string _nodeHex;
    private readonly string _platform, _dir;
    private volatile string _name;
    private readonly List<Channel> _channels = new();
    private readonly Dictionary<IDisposable, (string Ip, long Deadline)> _sockets = new();
    private readonly Dictionary<string, Seen> _seen = new();
    private readonly Dictionary<string, Near> _near = new();
    private readonly Attempts _attempts = new();
    private readonly object _radioLock = new();
    private volatile ICastRadio? _radio;
    /// <summary>Jen pro testy: false = uzel se po síti k nikomu nepřipojuje.</summary>
    internal volatile bool Dialing = true;
    private volatile bool _running;
    private Socket? _server, _udp;
    private int _nextChannel = 1;

    /// <summary>Něco se změnilo (položky, uzly, stahování). Volá se z pracovních vláken.</summary>
    public event Action? Changed;
    public event Action<string>? Log;

    public CastHub(string name, string platform, string dir)
    {
        _name = name;
        _platform = platform;
        _dir = dir;
        _nodeHex = Crypto.Hex(_nodeId);
    }

    internal string Id => _nodeHex;
    public bool IsRunning => _running;
    public int Port { get; private set; }
    public string Name { get => _name; set => _name = value; }

    // ---------------------------------------------------------------- veřejné rozhraní

    public void Start() => Start(Cast.Port, true);

    /// <summary>Nastaví se jednou před Start().</summary>
    public void SetRadio(ICastRadio r) => _radio = r;

    private void StartRadio()
    {
        lock (_radioLock) if (_running) _radio?.Start(_nodeHex);
    }

    internal void Start(int port, bool discovery)
    {
        lock (_lock)
        {
            if (_running) return;
            Wipe();
            try { _server = Listen(port); }
            catch (SocketException) when (port == Cast.Port) { _server = Listen(FallbackPort); }
            Port = ((IPEndPoint)_server.LocalEndPoint!).Port;
            _running = true;
            Socket server = _server;
            Run("cast-accept", () => AcceptLoop(server));
            Run("cast-tick", TickLoop);
            if (discovery)
            {
                var u = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                try
                {
                    u.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                    u.EnableBroadcast = true;
                    u.Bind(new IPEndPoint(IPAddress.Any, Cast.Port));
                    u.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 1);
                    _udp = u;
                    Run("cast-udp", () => ReceiveLoop(u));
                }
                catch (SocketException e)
                {
                    u.Dispose();
                    Log?.Invoke("hledání v síti nejde spustit: " + e.Message);
                }
            }
        }
        StartRadio();
        Log?.Invoke("běží na portu " + Port);
    }

    private static Socket Listen(int port)
    {
        bool v6 = Socket.OSSupportsIPv6;
        var s = new Socket(v6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            if (v6) s.DualMode = true;
            s.Bind(new IPEndPoint(v6 ? IPAddress.IPv6Any : IPAddress.Any, port));
            s.Listen(32);
            return s;
        }
        catch
        {
            s.Dispose();
            throw;
        }
    }

    /// <summary>Ukončí vše a obsah smaže.</summary>
    public void Stop()
    {
        List<IDisposable> open;
        lock (_lock)
        {
            if (!_running) return;
            _running = false;
            foreach (Channel c in _channels) CloseChannel(c);
            _channels.Clear();
            _seen.Clear();
            _near.Clear();
            open = _sockets.Keys.ToList();
            _server?.Dispose();
            _udp?.Dispose();
            _udp = null;
            Wipe();
            Monitor.PulseAll(_lock);
        }
        // Spojení dostanou sekundu na odeslání důvodu konce.
        Run("cast-end", () =>
        {
            Thread.Sleep(1000);
            foreach (IDisposable s in open) s.Dispose();
            // Mezitím mohlo vysílání začít znovu.
            lock (_radioLock) if (!_running) _radio?.Stop();
        });
        Changed?.Invoke();
    }

    /// <summary>Založí kanál; počítá klíč z hesla, proto mimo UI vlákno. null = plno nebo stejné heslo už běží.</summary>
    public Channel? AddChannel(string password)
    {
        string pw = Cast.NormalizePassword(password);
        if (!Cast.PasswordOk(pw)) throw new ArgumentException(Lang.T("krátké heslo"));
        var secret = new Spake2.Secret(Cast.PasswordToW(pw));
        Channel c;
        lock (_lock)
        {
            if (!_running || _channels.Count >= Cast.MaxChannels || _channels.Any(o => o.Password == pw)) return null;
            c = new Channel(_nextChannel++, pw, secret);
            _channels.Add(c);
        }
        Changed?.Invoke();
        return c;
    }

    public void RemoveChannel(Channel c)
    {
        lock (_lock)
        {
            if (!_channels.Remove(c)) return;
            foreach (Cast.Item i in c.Items.Values) if (i.Sha256 != null) DropIfUnused(i.Sha256);
            CloseChannel(c);
        }
        Changed?.Invoke();
    }

    public List<Channel> Channels() { lock (_lock) return _channels.ToList(); }

    /// <summary>Položky k zobrazení, nejnovější první.</summary>
    public List<Cast.Item> Items(Channel c)
    {
        lock (_lock) return c.Items.Values.Where(i => !i.Deleted).OrderByDescending(i => i.Time).ToList();
    }

    /// <summary>Kdo je v kanálu připojený přímo k tomuto uzlu.</summary>
    public List<string> People(Channel c)
    {
        lock (_lock)
            return c.Links.Select(l => string.Join(" – ", new[] { l.Info?.Name, l.Info?.Platform }
                .Where(s => !string.IsNullOrEmpty(s))) + (l.Ws.Ble ? " (Bluetooth)" : "")).ToList();
    }

    /// <summary>Nový text nebo odkaz (id null), nebo úprava stávající položky.</summary>
    public bool PutText(Channel c, byte[]? id, string title, string text)
    {
        if (text.Length > Cast.MaxText) text = text[..Cast.MaxText];
        bool link = IsLink(text);
        return Put(c, id, new Cast.Item { Kind = link ? Cast.KindLink : Cast.KindText, Title = title, Text = link ? text.Trim() : text });
    }

    public bool Delete(Channel c, byte[] id)
    {
        int kind;
        lock (_lock)
        {
            if (!c.Items.TryGetValue(Crypto.Hex(id), out Cast.Item? old) || old.Deleted) return false;
            kind = old.Kind;
        }
        return Put(c, id, new Cast.Item { Kind = kind, Deleted = true });
    }

    /// <summary>Zkopíruje soubor do kanálu. Trvá podle velikosti – mimo UI vlákno.</summary>
    public bool PutFile(Channel c, string fileName, string mime, Stream data)
    {
        string tmp = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".part");
        try
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long size = 0;
            using (FileStream o = File.Create(tmp))
            {
                byte[] buf = new byte[Cast.Chunk];
                int n;
                while ((n = data.Read(buf)) > 0)
                {
                    size += n;
                    if (size > MaxFile) throw new IOException(Lang.T("Soubor je větší než 512 MB"));
                    if ((size & 0xFFFFF) < n && FreeSpace() < DiskReserve) throw new IOException(Lang.T("Málo místa na disku"));
                    sha.AppendData(buf, 0, n);
                    o.Write(buf, 0, n);
                }
            }
            var i = new Cast.Item { Kind = Cast.KindFile, Title = fileName, Sha256 = sha.GetHashAndReset(), Size = size, Mime = mime };
            lock (_lock)
            {
                if (!_channels.Contains(c)) return false;
                string f = PathOf(i.Sha256);
                if (!File.Exists(f)) File.Move(tmp, f);
                return Put(c, null, i);
            }
        }
        finally { File.Delete(tmp); }
    }

    /// <summary>Cesta ke staženému souboru položky, nebo null, dokud tu celý není.</summary>
    public string? FilePath(Cast.Item i)
    {
        if (i.Kind != Cast.KindFile || i.Sha256 == null) return null;
        string f = PathOf(i.Sha256);
        return File.Exists(f) ? f : null;
    }

    /// <summary>Průběh stahování 0–100, nebo -1, když se soubor nestahuje.</summary>
    public int Progress(Channel c, Cast.Item i)
    {
        lock (_lock)
        {
            Download? d = c.Download;
            if (d == null || i.Sha256 == null || !d.Sha.AsSpan().SequenceEqual(i.Sha256)) return -1;
            return d.Size == 0 ? 100 : (int)(d.Received * 100 / d.Size);
        }
    }

    /// <summary>Soubor je na Bluetooth moc velký a po síti teď nikdo připojený není.</summary>
    public bool NeedsNetwork(Channel c, Cast.Item i)
    {
        if (i.Size <= MaxFileBle) return false;
        lock (_lock) return c.Links.Count > 0 && c.Links.All(l => l.Ws.Ble);
    }

    public static bool IsLink(string s) => Regex.IsMatch(s.Trim(), @"\Ahttps?://\S+\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Adresy stránky pro prohlížeč, místní síť první.</summary>
    public List<string> Urls() => CastNet.Own().Where(o => o.Address.AddressFamily == AddressFamily.InterNetwork)
        .Select(o => "http://" + CastNet.HostPort(o.Address, Port)).Distinct().ToList();

    // ---------------------------------------------------------------- stav

    public sealed class Channel
    {
        public int Number { get; }
        public string Password { get; }
        internal readonly Spake2.Secret Secret;
        internal readonly Dictionary<string, Cast.Item> Items = new();
        internal readonly List<Link> Links = new();
        internal readonly Dictionary<string, Seen> Gossip = new();
        internal readonly Dictionary<string, Retry> Retries = new();
        internal readonly Queue<long> Failures = new();
        internal long MaxVersion, TextBytes;
        internal Download? Download;

        internal Channel(int number, string password, Spake2.Secret secret)
        {
            Number = number;
            Password = password;
            Secret = secret;
        }
    }

    /// <summary>Kde se dá uzel najít.</summary>
    internal sealed class Seen
    {
        public string Name = "";
        public readonly List<IPEndPoint> Addresses = new();
        public readonly long First = Now;
        public long Last = Now;

        public void Remember(IPEndPoint a)
        {
            Addresses.Remove(a);
            Addresses.Insert(0, a);
            if (Addresses.Count > 8) Addresses.RemoveAt(8);
            Last = Now;
        }
    }

    internal sealed class Retry
    {
        public int Wrong, Offline;
        public long Next;
        public bool Busy;
    }

    /// <summary>Uzel slyšený přes BLE; klíčem je začátek nodeId, protože MAC se mění.</summary>
    private sealed class Near
    {
        public string Mac = "";
        public readonly long First = Now;
        public long Last, BusyUntil;
        public int Turn;
        public Channel? Channel;
        public Retry? Retry;
    }

    internal sealed class Download
    {
        public required byte[] Sha;
        public required long Size;
        public required Link Link;
        public required string Part;
        public required FileStream Out;
        public readonly IncrementalHash Hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        public long Asked, Received, Last = Now;
    }

    private sealed record FileRequest(byte[] Sha, long Offset);

    internal sealed class Link
    {
        private readonly CastHub _hub;
        public readonly ICastPipe Ws;
        public readonly Cast.Session Session;
        public readonly Channel Channel;
        /// <summary>null u BLE.</summary>
        public readonly IPAddress? Address;
        public readonly bool Outgoing;
        public readonly string PeerHex;
        public readonly Queue<object> Queue = new();
        public readonly Dictionary<string, long> NoFile = new();
        public Cast.Info? Info;
        public int FileRequests;
        public int Closing;
        private long _queued, _lastIn = Now;

        public Link(CastHub hub, ICastPipe ws, Cast.Session session, Channel channel, bool outgoing)
        {
            _hub = hub;
            Ws = ws;
            Session = session;
            Channel = channel;
            Outgoing = outgoing;
            Address = (ws as CastSocket)?.Address;
            PeerHex = Crypto.Hex(session.PeerId);
        }

        public long LastIn { get => Interlocked.Read(ref _lastIn); set => Interlocked.Exchange(ref _lastIn, value); }
        public int Idle => Ws.Ble ? IdleBle : IdleLan;
        public bool Browser => Session.Role == Cast.RoleBrowser;

        /// <summary>Zařadí zprávu; pomalý příjemce se odpojí, aby nezaplnil paměť. Pod zámkem.</summary>
        public void Send(byte[] msg)
        {
            if (Closing != 0) return;
            _queued += msg.Length;
            if (_queued > MaxQueueBytes)
            {
                Ws.Abort();
                return;
            }
            Queue.Enqueue(msg);
            Monitor.PulseAll(_hub._lock);
        }

        public void WriteLoop()
        {
            try
            {
                while (true)
                {
                    object o;
                    int code;
                    lock (_hub._lock)
                    {
                        while (Queue.Count == 0 && Closing == 0 && Channel.Links.Contains(this)) Monitor.Wait(_hub._lock);
                        code = Closing;
                        if (code == 0 && !Channel.Links.Contains(this)) return;
                        o = code == 0 ? Queue.Dequeue() : this;
                    }
                    if (code != 0)
                    {
                        Ws.Close(code);
                        return;
                    }
                    byte[] msg = o as byte[] ?? _hub.ReadChunk((FileRequest)o);
                    Ws.Write(Session.Seal(msg));
                    lock (_hub._lock)
                    {
                        if (o is byte[]) _queued -= msg.Length;
                        else FileRequests--;
                    }
                }
            }
            catch (Exception e) when (Expected(e)) { Ws.Abort(); }
        }
    }

    /// <summary>Co může přijít ze sítě nebo z disku; jiné výjimky jsou chyba programu a mají být vidět.</summary>
    private static bool Expected(Exception e) => e is IOException or SocketException or ObjectDisposedException
        or OperationCanceledException or TimeoutException or CryptographicException or ArgumentException or InvalidDataException
        or UnauthorizedAccessException or FormatException or OverflowException;

    // ---------------------------------------------------------------- položky

    private bool Put(Channel c, byte[]? id, Cast.Item i)
    {
        lock (_lock)
        {
            if (!_channels.Contains(c)) return false;
            i.Id = id ?? Crypto.Random(Cast.NodeLen);
            i.Version = Math.Min(c.MaxVersion + 1, Cast.MaxNum);
            i.Writer = _nodeId;
            i.Time = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            i.Author = _name;
            if (!Apply(c, i, null)) return false;
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>Uloží položku, když je novější, a pošle ji ostatním. Pod zámkem.</summary>
    private bool Apply(Channel c, Cast.Item i, Link? from)
    {
        string key = Crypto.Hex(i.Id);
        c.Items.TryGetValue(key, out Cast.Item? old);
        if (old != null && !Cast.Newer(i.Version, i.Writer, old.Version, old.Writer)) return false;
        long bytes = c.TextBytes + Weight(i) - (old == null ? 0 : Weight(old));
        if ((old == null && c.Items.Count >= Cast.MaxList) || (bytes > MaxTextBytes && !i.Deleted))
        {
            Log?.Invoke("kanál je plný, položka se nepřijala");
            return false;
        }
        c.Items[key] = i;
        c.TextBytes = bytes;
        c.MaxVersion = Math.Max(c.MaxVersion, i.Version);
        byte[] msg = Cast.EncodeItem(i);
        foreach (Link l in c.Links) if (l != from) l.Send(msg);
        if (old?.Sha256 != null && (i.Sha256 == null || !old.Sha256.AsSpan().SequenceEqual(i.Sha256))) DropIfUnused(old.Sha256);
        return true;
    }

    private static long Weight(Cast.Item i) => 128 + 2L * i.Title.Length + 3L * i.Text.Length;

    private static bool References(Channel c, byte[] sha) =>
        c.Items.Values.Any(i => !i.Deleted && i.Sha256 != null && i.Sha256.AsSpan().SequenceEqual(sha));

    private void DropIfUnused(byte[] sha)
    {
        if (_channels.Any(c => References(c, sha))) return;
        // Windows nesmaže soubor, který se právě posílá nebo je otevřený; uklidí ho Stop nebo příští Start.
        try { File.Delete(PathOf(sha)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log?.Invoke("úklid souboru: " + e.Message); }
    }

    private string PathOf(byte[] sha) => Path.Combine(_dir, Crypto.Hex(sha));

    private void Wipe()
    {
        Directory.CreateDirectory(_dir);
        foreach (string f in Directory.GetFiles(_dir))
        {
            try { File.Delete(f); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log?.Invoke("úklid: " + e.Message); }
        }
    }

    private long FreeSpace()
    {
        try { return new DriveInfo(Path.GetFullPath(_dir)).AvailableFreeSpace; }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return long.MaxValue; }
    }

    // ---------------------------------------------------------------- soubory

    private byte[] ReadChunk(FileRequest r)
    {
        try
        {
            using var f = new FileStream(PathOf(r.Sha), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1);
            long left = f.Length - r.Offset;
            if (left < 0) return Cast.EncodeFileError(r.Sha);
            byte[] b = new byte[Math.Min(left, Cast.Chunk)];
            f.Position = r.Offset;
            f.ReadExactly(b);
            return Cast.EncodeChunk(new Cast.FilePart(r.Sha, r.Offset, b));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Cast.EncodeFileError(r.Sha); }
    }

    /// <summary>Vybere další chybějící soubor (nejmenší první) a začne ho stahovat. Pod zámkem.</summary>
    private void NextDownload(Channel c)
    {
        if (c.Download != null)
        {
            if (Now - c.Download.Last < (c.Download.Link.Ws.Ble ? IdleBle : 20_000) && References(c, c.Download.Sha)) return;
            FailDownload(c, Lang.T("soubor se přestal stahovat"));
        }
        if (c.Links.Count == 0) return;
        Cast.Item? best = null;
        Link? from = null;
        foreach (Cast.Item i in c.Items.Values)
        {
            if (i.Deleted || i.Sha256 == null || i.Size > MaxFile || (best != null && i.Size >= best.Size)
                || File.Exists(PathOf(i.Sha256))) continue;
            string key = Crypto.Hex(i.Sha256);
            Link? l = c.Links.Find(x => (!x.Ws.Ble || i.Size <= MaxFileBle) && (!x.NoFile.TryGetValue(key, out long until) || until < Now));
            if (l == null) continue;
            best = i;
            from = l;
        }
        if (best == null || FreeSpace() < best.Size + DiskReserve) return;
        string part = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".part");
        try
        {
            c.Download = new Download { Sha = best.Sha256!, Size = best.Size, Link = from!, Part = part, Out = File.Create(part) };
            Ask(c.Download);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log?.Invoke("stahování: " + e.Message); }
    }

    private static void Ask(Download d)
    {
        // Prázdný soubor se také vyžádá jedním dotazem, odpověď má nula bajtů.
        long window = (long)(d.Link.Ws.Ble ? WindowBle : Window) * Cast.Chunk;
        while (d.Asked < Math.Max(d.Size, 1) && d.Asked - d.Received < window)
        {
            d.Link.Send(Cast.EncodeGetFile(d.Sha, d.Asked));
            d.Asked += Cast.Chunk;
        }
    }

    private bool OnChunk(Channel c, Link l, Cast.FilePart p)
    {
        Download? d = c.Download;
        // Druhá podmínka: opožděná odpověď na dotaz z předchozího, zrušeného stahování.
        if (d == null || d.Link != l || !d.Sha.AsSpan().SequenceEqual(p.Sha256) || p.Offset != d.Received) return false;
        if (p.Data.Length != Math.Min(Cast.Chunk, d.Size - d.Received))
        {
            FailDownload(c, Lang.T("soubor má jinou velikost"));
            return true;
        }
        try
        {
            d.Out.Write(p.Data);
            d.Hash.AppendData(p.Data);
            d.Received += p.Data.Length;
            d.Last = Now;
            if (d.Received < d.Size)
            {
                Ask(d);
                return false;
            }
            d.Out.Dispose();
            if (!d.Hash.GetHashAndReset().AsSpan().SequenceEqual(d.Sha)) FailDownload(c, Lang.T("soubor nemá správný otisk"));
            else
            {
                c.Download = null;
                File.Move(d.Part, PathOf(d.Sha), true);
                NextDownload(c);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { FailDownload(c, e.Message); }
        return true;
    }

    private void FailDownload(Channel c, string why)
    {
        Download? d = c.Download;
        if (d == null) return;
        c.Download = null;
        d.Link.NoFile[Crypto.Hex(d.Sha)] = Now + 5_000;
        d.Out.Dispose();
        try { File.Delete(d.Part); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log?.Invoke("úklid: " + e.Message); }
        Log?.Invoke(why);
    }

    // ---------------------------------------------------------------- spojení

    private void AcceptLoop(Socket server)
    {
        while (_running)
        {
            Socket s;
            try { s = server.Accept(); }
            catch (Exception e) when (e is SocketException or ObjectDisposedException)
            {
                if (!_running) return;
                Thread.Sleep(200);
                continue;
            }
            Run("cast-in", () =>
            {
                try
                {
                    IPAddress from = CastNet.Plain(((IPEndPoint)s.RemoteEndPoint!).Address);
                    if (!CastNet.Local(from) || !Admit(s, from.ToString(), 15_000)) return;
                    s.NoDelay = true;
                    s.ReceiveTimeout = 10_000;
                    Serve(s);
                }
                catch (Exception e) when (Expected(e)) { /* přerušené nebo cizí spojení; nic z něj nezůstává */ }
                finally
                {
                    lock (_lock) _sockets.Remove(s);
                    s.Dispose();
                }
            });
        }
    }

    private bool Admit(IDisposable s, string ip, int handshakeMs)
    {
        lock (_lock)
        {
            if (!_running || _sockets.Count >= MaxSockets || _sockets.Values.Count(x => x.Ip == ip) >= MaxSocketsPerIp) return false;
            _sockets[s] = (ip, Now + handshakeMs);
            return true;
        }
    }

    private void Serve(Socket s)
    {
        var net = new NetworkStream(s, false);
        var input = new BufferedStream(net, 32 * 1024);
        Dictionary<string, string> h = CastSocket.ReadHead(input);
        string[] line = h[""].Split(' ');
        string? host = h.GetValueOrDefault("host");
        const string Plain = "text/plain; charset=utf-8";
        if (line.Length != 3 || !line[2].StartsWith("HTTP/1.", StringComparison.Ordinal) || !CastNet.IpHost(host))
        {
            Reply(s, net, "400 Bad Request", Plain, Crypto.Utf8(Lang.T("Otevřete stránku přes IP adresu.")), null);
            return;
        }
        if (line[0] != "GET")
        {
            Reply(s, net, "405 Method Not Allowed", Plain, Array.Empty<byte>(), host);
            return;
        }
        string path = line[1].Split('?', 2)[0];
        if (path == "/ws")
        {
            string? origin = h.GetValueOrDefault("origin"), key = h.GetValueOrDefault("sec-websocket-key");
            if (key == null || !"websocket".Equals(h.GetValueOrDefault("upgrade"), StringComparison.OrdinalIgnoreCase)
                || (origin != null && !origin.Equals("http://" + host, StringComparison.OrdinalIgnoreCase)))
            {
                Reply(s, net, "403 Forbidden", Plain, Array.Empty<byte>(), host);
                return;
            }
            net.Write(Encoding.Latin1.GetBytes("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\n"
                + $"Connection: Upgrade\r\nSec-WebSocket-Accept: {CastSocket.AcceptKey(key)}\r\n\r\n"));
            Accepted(new CastSocket(s, input, net, false));
            return;
        }
        (string? file, string type) = path switch
        {
            "/" or "/index.html" => ("index.html", "text/html"),
            "/style.css" => ("style.css", "text/css"),
            "/crypto.js" => ("crypto.js", "text/javascript"),
            "/app.js" => ("app.js", "text/javascript"),
            _ => ((string?)null, ""),
        };
        if (file == null) Reply(s, net, "404 Not Found", Plain, Array.Empty<byte>(), host);
        else Reply(s, net, "200 OK", type + "; charset=utf-8", Asset(file), host);
    }

    private static byte[] Asset(string name)
    {
        using Stream s = typeof(CastHub).Assembly.GetManifestResourceStream("cast/" + name)
            ?? throw new InvalidOperationException(Lang.T("chybí cast/{0}", name));
        byte[] b = new byte[s.Length];
        s.ReadExactly(b);
        return name.EndsWith(".css", StringComparison.Ordinal) ? b : Encoding.UTF8.GetBytes(Lang.Asset(name, Encoding.UTF8.GetString(b)));
    }

    private static void Reply(Socket s, NetworkStream net, string status, string type, byte[] body, string? host)
    {
        string ws = host == null ? "" : " ws://" + host;
        byte[] head = Encoding.Latin1.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: {type}\r\nContent-Length: {body.Length}\r\n"
            + "Connection: close\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nX-Frame-Options: DENY\r\n"
            + "Referrer-Policy: no-referrer\r\nContent-Security-Policy: default-src 'none'; script-src 'self'; style-src 'self'; "
            + $"img-src 'self' blob: data:; connect-src 'self'{ws}; base-uri 'none'; form-action 'none'; frame-ancestors 'none'\r\n\r\n");
        net.Write(head);
        net.Write(body);
        s.Shutdown(SocketShutdown.Send);
    }

    private void Accepted(ICastPipe ws)
    {
        byte[]? hello = ws.Read(1024);
        if (hello == null) return;
        string ip = ws.Source;
        // Pokus se započte předem a vrátí až po správném potvrzení, takže souběžná spojení limit neobejdou.
        long ticket = Now;
        bool allowed = _attempts.Begin(ip, ticket);
        List<Channel> offered = Channels();
        if (!allowed || offered.Count == 0)
        {
            if (allowed) _attempts.Success(ip, ticket);
            ws.Close(allowed ? CloseEnded : CloseBusy);
            return;
        }
        var hs = new Cast.Server(offered.Select(c => c.Secret).ToList(), _nodeId, hello);
        ws.Write(hs.OfferMessage);
        byte[]? confirm = ws.Read(1024);
        Cast.Session? session = confirm == null ? null : hs.OnConfirm(confirm);
        if (session == null)
        {
            Log?.Invoke("nesprávné heslo z " + ip);
            return;
        }
        _attempts.Success(ip, ticket);
        Serve(new Link(this, ws, session, offered[session.Channel], false));
    }

    /// <summary>Obsluhuje ověřené spojení až do konce.</summary>
    private void Serve(Link l)
    {
        Channel c = l.Channel;
        lock (_lock)
        {
            if (!_running || !_channels.Contains(c))
            {
                l.Ws.Abort();
                return;
            }
            if (_sockets.TryGetValue(l.Ws.Key, out var entry)) _sockets[l.Ws.Key] = (entry.Ip, long.MaxValue);
            Link? twin = l.Browser ? null : c.Links.Find(o => o.PeerHex == l.PeerHex);
            if (twin != null)
            {
                // Oba uzly se připojily naráz: zůstane spojení, které začal menší nodeId.
                // Síť má přednost před BLE bez ohledu na to, kdo začal.
                bool better = twin.Ws.Ble == l.Ws.Ble ? FromSmaller(twin) && !FromSmaller(l) : l.Ws.Ble;
                if (better && Now - twin.LastIn < (twin.Ws.Ble ? 45_000 : 20_000))
                {
                    l.Ws.Abort();
                    return;
                }
                Drop(twin);
            }
            c.Links.Add(l);
            l.Send(Cast.EncodeInfo(new Cast.Info(_name, _platform, Port)));
            l.Send(Cast.EncodePeers(Peers(c, l)));
            l.Send(Cast.EncodeSummary(c.Items.Values.Select(i => new Cast.Mark(i.Id, i.Version, i.Writer)).ToList()));
        }
        if (l.Ws is CastSocket cs) cs.Socket.ReceiveTimeout = 60_000;
        Run("cast-out", l.WriteLoop);
        Changed?.Invoke();
        try
        {
            while (l.Ws.Read(Cast.MaxFrame) is { } frame)
            {
                byte[] msg = l.Session.Open(frame);
                l.LastIn = Now;
                if (msg.Length > 0 && !Handle(l, msg)) break;
            }
        }
        finally
        {
            lock (_lock) Drop(l);
            Changed?.Invoke();
        }
    }

    private bool FromSmaller(Link l) => l.Outgoing == string.CompareOrdinal(_nodeHex, l.PeerHex) < 0;

    private void Drop(Link l)
    {
        l.Channel.Links.Remove(l);
        if (l.Channel.Download?.Link == l) FailDownload(l.Channel, Lang.T("soubor: spojení se přerušilo"));
        l.Ws.Abort();
        Monitor.PulseAll(_lock);
    }

    /// <summary>Konec kanálu: protějšky dostanou důvod zavření. Pod zámkem.</summary>
    private void CloseChannel(Channel c)
    {
        FailDownload(c, Lang.T("kanál skončil"));
        foreach (Link l in c.Links) l.Closing = CloseEnded;
        c.Items.Clear();
        Monitor.PulseAll(_lock);
    }

    private bool Handle(Link l, byte[] msg)
    {
        Channel c = l.Channel;
        bool changed = false;
        switch (msg[0])
        {
            case Cast.TypeInfo:
                Cast.Info info = Cast.DecodeInfo(msg);
                lock (_lock)
                {
                    l.Info = info;
                    if (!l.Browser && info.Port > 0)
                    {
                        if (l.Address != null) Gossip(c, l.PeerHex)?.Remember(new IPEndPoint(l.Address, info.Port));
                        foreach (Link o in c.Links) if (o != l) o.Send(Cast.EncodePeers(Peers(c, o)));
                    }
                }
                changed = true;
                break;
            case Cast.TypePeers:
                List<Cast.Peer> peers = Cast.DecodePeers(msg);
                // Prohlížeč žádné uzly neohlašuje a nemá kam posílat naše spojení.
                if (!l.Browser) lock (_lock) Learn(c, peers);
                break;
            case Cast.TypeSummary:
                var theirs = new Dictionary<string, Cast.Mark>();
                foreach (Cast.Mark m in Cast.DecodeSummary(msg)) theirs[Crypto.Hex(m.Id)] = m;
                lock (_lock)
                {
                    foreach ((string key, Cast.Item i) in c.Items)
                        if (!theirs.TryGetValue(key, out Cast.Mark? m) || Cast.Newer(i.Version, i.Writer, m.Version, m.Writer))
                            l.Send(Cast.EncodeItem(i));
                }
                break;
            case Cast.TypeItem:
                Cast.Item item = Cast.DecodeItem(msg);
                lock (_lock) changed = _channels.Contains(c) && Apply(c, item, l);
                break;
            case Cast.TypeGetFile:
                Cast.FilePart want = Cast.DecodeGetFile(msg);
                lock (_lock)
                {
                    // Jen soubory tohoto kanálu: otisk z jiného kanálu se nesmí dát vytáhnout.
                    if (!References(c, want.Sha256)) l.Send(Cast.EncodeFileError(want.Sha256));
                    else
                    {
                        if (++l.FileRequests > 4 * Window) return false;
                        l.Queue.Enqueue(new FileRequest(want.Sha256, want.Offset));
                        Monitor.PulseAll(_lock);
                    }
                }
                break;
            case Cast.TypeChunk:
                Cast.FilePart part = Cast.DecodeChunk(msg);
                lock (_lock) changed = OnChunk(c, l, part);
                break;
            case Cast.TypeFileError:
                byte[] sha = Cast.DecodeFileError(msg);
                lock (_lock)
                {
                    if (c.Download?.Link == l && c.Download.Sha.AsSpan().SequenceEqual(sha))
                    {
                        FailDownload(c, Lang.T("soubor zatím protějšek nemá"));
                        NextDownload(c);
                    }
                }
                break;
            case Cast.TypePing:
                lock (_lock) l.Send(Cast.EncodeEmpty(Cast.TypePong));
                break;
            case Cast.TypeBye:
                return false;
        }
        if (changed) Changed?.Invoke();
        return true;
    }

    // ---------------------------------------------------------------- uzly v síti

    private Seen? Gossip(Channel c, string hex)
    {
        if (hex == _nodeHex) return null;
        if (c.Gossip.TryGetValue(hex, out Seen? s)) return s;
        return c.Gossip.Count >= MaxPeers ? null : c.Gossip[hex] = new Seen();
    }

    private void Learn(Channel c, List<Cast.Peer> peers)
    {
        foreach (Cast.Peer p in peers)
        {
            if (p.AgeSeconds > 300 || Gossip(c, Crypto.Hex(p.NodeId)) is not { } s) continue;
            s.Name = p.Name;
            foreach (string a in p.Addresses)
                if (s.Addresses.Count < 8 && CastNet.Parse(a) is { } at && !s.Addresses.Contains(at)) s.Addresses.Add(at);
            s.Last = Math.Max(s.Last, Now - p.AgeSeconds * 1000L);
        }
    }

    private List<Cast.Peer> Peers(Channel c, Link to)
    {
        var me = new Cast.Peer(_nodeId, _name, CastNet.Own().Take(8).Select(o => CastNet.HostPort(o.Address, Port)).ToList(), "", 0);
        var all = new List<Cast.Peer> { me };
        foreach (Link l in c.Links)
        {
            if (l == to || l.Browser || l.Info == null) continue;
            List<string> at = c.Gossip.TryGetValue(l.PeerHex, out Seen? s)
                ? s.Addresses.Select(a => CastNet.HostPort(a.Address, a.Port)).ToList() : new List<string>();
            all.Add(new Cast.Peer(l.Session.PeerId, l.Info.Name, at, "", 0));
        }
        return all;
    }

    private void ReceiveLoop(Socket u)
    {
        byte[] buf = new byte[256];
        while (_running)
        {
            try
            {
                EndPoint from = new IPEndPoint(IPAddress.Any, 0);
                int n = u.ReceiveFrom(buf, ref from);
                IPAddress ip = ((IPEndPoint)from).Address;
                if (Cast.DecodeBeacon(buf.AsSpan(0, n)) is { } b && !b.NodeId.AsSpan().SequenceEqual(_nodeId) && CastNet.Local(ip))
                    OnBeacon(Crypto.Hex(b.NodeId), new IPEndPoint(ip, b.Port));
            }
            catch (ObjectDisposedException) { return; }
            catch (SocketException)
            {
                // Windows hlásí i ICMP „port nedostupný“ z dřívějšího odeslání a příliš dlouhé datagramy.
                if (!_running) return;
                Thread.Sleep(50);
            }
        }
    }

    internal void OnBeacon(string hex, IPEndPoint at)
    {
        lock (_lock)
        {
            if (!_seen.TryGetValue(hex, out Seen? s)) _seen[hex] = s = new Seen();
            s.Remember(at);
            if (_seen.Count > MaxPeers) _seen.Remove(_seen.MinBy(e => e.Value.Last).Key);
        }
    }

    private void Announce(Socket u, bool join)
    {
        byte[] b = Cast.EncodeBeacon(_nodeId, Port);
        IPAddress group = IPAddress.Parse(Cast.Multicast);
        var targets = new HashSet<IPAddress> { IPAddress.Broadcast };
        void Try(Action a)
        {
            try { a(); }
            catch (Exception e) when (e is SocketException or ObjectDisposedException) { /* tahle síť teď nejde, ostatní ano */ }
        }
        foreach (CastNet.OwnAddress o in CastNet.Own())
        {
            if (o.Address.AddressFamily != AddressFamily.InterNetwork) continue;
            if (o.Broadcast is { } all) targets.Add(all);
            if (join) Try(() => u.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(group, o.Address)));
            Try(() =>
            {
                u.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, o.Address.GetAddressBytes());
                u.SendTo(b, new IPEndPoint(group, Cast.Port));
            });
        }
        foreach (IPAddress t in targets) Try(() => u.SendTo(b, new IPEndPoint(t, Cast.Port)));
    }

    private void TickLoop()
    {
        for (long n = 0; _running; n++)
        {
            Socket? u;
            lock (_lock)
            {
                long t = Now;
                u = _channels.Count == 0 ? null : _udp;
                foreach ((IDisposable s, var e) in _sockets) if (e.Deadline < t) s.Dispose();
                foreach (string k in _seen.Where(e => t - e.Value.Last > 60_000).Select(e => e.Key).ToList()) _seen.Remove(k);
                foreach (string k in _near.Where(e => t - e.Value.Last > 60_000 && e.Value.BusyUntil < t).Select(e => e.Key).ToList()) _near.Remove(k);
                foreach (Channel c in _channels)
                {
                    foreach (string k in c.Gossip.Where(e => t - e.Value.Last > 300_000 && !Linked(c, e.Key)).Select(e => e.Key).ToList())
                        c.Gossip.Remove(k);
                    foreach (Link l in c.Links)
                    {
                        if (t - l.LastIn > l.Idle) l.Ws.Abort();
                        else if (n % 15 == 14) l.Send(Cast.EncodeEmpty(Cast.TypePing));
                    }
                    NextDownload(c);
                    if (Dialing) Dial(c, t);
                }
            }
            if (u != null && n % 3 == 0) Announce(u, n % 30 == 0);
            Thread.Sleep(1000);
        }
    }

    private static bool Linked(Channel c, string hex) => c.Links.Any(l => l.PeerHex == hex);

    private static Retry RetryOf(Channel c, string key)
    {
        if (c.Retries.TryGetValue(key, out Retry? r)) return r;
        if (c.Retries.Count >= 4 * MaxPeers)
            foreach (string k in c.Retries.Where(e => !e.Value.Busy).Select(e => e.Key).ToList()) c.Retries.Remove(k);
        return c.Retries[key] = new Retry();
    }

    private static int Busy(Channel c, long t)
    {
        while (c.Failures.Count > 0 && t - c.Failures.Peek() > 3_600_000) c.Failures.Dequeue();
        return c.Retries.Values.Count(r => r.Busy);
    }

    /// <summary>Připojí se k uzlům, které jsou v síti vidět nebo je ohlásil jiný uzel. Pod zámkem.</summary>
    private void Dial(Channel c, long t)
    {
        var all = new Dictionary<string, Seen>(_seen);
        foreach ((string k, Seen s) in c.Gossip) all[k] = s;
        int busy = Busy(c, t);
        foreach ((string hex, Seen s) in all)
        {
            if (busy >= 4 || c.Failures.Count + busy >= 10) return;
            if (s.Addresses.Count == 0 || c.Links.Any(l => l.PeerHex == hex && !l.Ws.Ble)) continue;
            // Začíná menší nodeId, druhý až po deseti sekundách.
            if (string.CompareOrdinal(_nodeHex, hex) > 0 && t - s.First < 10_000) continue;
            Retry r = RetryOf(c, hex);
            if (r.Busy || t < r.Next) continue;
            r.Busy = true;
            busy++;
            List<IPEndPoint> at = s.Addresses.ToList();
            Run("cast-dial", () => Call(c, r, at));
        }
    }

    private void Call(Channel c, Retry r, List<IPEndPoint> addresses)
    {
        bool? right = null;
        foreach (IPEndPoint a in addresses)
        {
            if (!_running || right != null) break;
            CastSocket? ws = null;
            try
            {
                ws = CastSocket.Connect(a, 3000);
                right = Greet(c, r, ws);
            }
            catch (Exception e) when (Expected(e)) { /* uzel na téhle adrese není dostupný; zkusí se další */ }
            finally { ws?.Abort(); }
        }
        Settle(c, r, right);
    }

    /// <summary>Představí se a ověří heslo: null = protějšek neodpověděl, false = jiné heslo, true = spojení proběhlo.</summary>
    private bool? Greet(Channel c, Retry r, ICastPipe ws)
    {
        var hs = new Cast.Client(c.Secret, _nodeId, Cast.RoleNode);
        ws.Write(hs.HelloMessage());
        byte[]? offer = ws.Read(1024);
        if (offer == null) return null;
        Cast.Session? session = hs.OnOffer(offer);
        if (session == null) return false;
        ws.Write(session.ConfirmMessage!);
        lock (_lock)
        {
            // Navázané spojení už nezabírá místo mezi čtyřmi souběžnými pokusy.
            r.Wrong = r.Offline = 0;
            r.Busy = false;
            r.Next = Now + 2_000;
        }
        try { Serve(new Link(this, ws, session, c, true)); }
        catch (Exception e) when (Expected(e)) { /* přerušené spojení; heslo bylo správné */ }
        return true;
    }

    private void Settle(Channel c, Retry r, bool? right)
    {
        lock (_lock)
        {
            r.Busy = false;
            if (right == null) r.Next = Now + Math.Min(120_000L, 5_000L << Math.Min(r.Offline++, 5));
            else if (right.Value) r.Next = Now + 2_000;
            else
            {
                c.Failures.Enqueue(Now);
                r.Next = Now + Math.Min(3_600_000L, 30_000L << Math.Min(r.Wrong++, 7));
            }
        }
    }

    // ---------------------------------------------------------------- BLE

    /// <summary>Reklama jiného uzlu (tag = první 4 bajty jeho nodeId). Chodí opakovaně, proto tu není vlastní časovač.</summary>
    public void BleNearby(string mac, int tag)
    {
        ICastRadio? radio = _radio;
        string hex = ((uint)tag).ToString("x8");
        lock (_lock)
        {
            if (!_running || radio == null || tag == 0 || _nodeHex.StartsWith(hex, StringComparison.Ordinal)) return;
            long t = Now;
            if (!_near.TryGetValue(hex, out Near? n))
            {
                if (_near.Count >= MaxPeers) return;
                _near[hex] = n = new Near();
            }
            n.Mac = mac;
            n.Last = t;
            if (t < n.BusyUntil || !ReachOnlyByBle(hex, t)) return;
            // Začíná menší nodeId, druhý až po deseti sekundách.
            if (string.CompareOrdinal(_nodeHex, hex) > 0 && t - n.First < 10_000) return;
            // Jedno spojení = jeden kanál, proto se při neúspěchu kanály střídají.
            Channel? pick = null;
            for (int i = 0; i < _channels.Count && pick == null; i++)
            {
                Channel c = _channels[n.Turn++ % _channels.Count];
                Retry x = RetryOf(c, "ble:" + hex);
                if (x.Busy || t < x.Next || c.Failures.Count + Busy(c, t) >= 10) continue;
                pick = c;
                n.Retry = x;
            }
            if (pick == null) return;
            n.Channel = pick;
            n.BusyUntil = t + 25_000;
        }
        radio.Connect(mac);
    }

    /// <summary>Uzel není připojený v žádném kanálu a ani se k němu právě nejde dostat po síti. Pod zámkem.</summary>
    private bool ReachOnlyByBle(string hex, long t) =>
        !_channels.Any(c => c.Links.Any(l => l.PeerHex.StartsWith(hex, StringComparison.Ordinal)))
        && !_seen.Any(e => e.Key.StartsWith(hex, StringComparison.Ordinal) && t - e.Value.First < 20_000);

    /// <summary>Navázané BLE spojení. Neblokuje.</summary>
    public void BleStream(Stream input, Stream output, Action end, string mac, bool initiator)
    {
        var p = new StreamPipe(input, output, end, "ble:" + mac);
        if (!Admit(p.Key, p.Source, 30_000))
        {
            p.Abort();
            return;
        }
        Run("cast-ble", () =>
        {
            try
            {
                if (initiator) CallBle(p, mac);
                else Accepted(p);
            }
            catch (Exception e) when (Expected(e)) { /* přerušené nebo cizí spojení; nic z něj nezůstává */ }
            finally
            {
                lock (_lock) _sockets.Remove(p.Key);
                p.Abort();
            }
        });
    }

    private void CallBle(StreamPipe p, string mac)
    {
        Near? n;
        Channel c;
        Retry r;
        lock (_lock)
        {
            n = _near.Values.FirstOrDefault(x => x.Mac == mac && x.Channel != null);
            if (n == null) return;
            c = n.Channel!;
            r = n.Retry!;
            n.Channel = null;
            r.Busy = true;
        }
        bool? right = null;
        try { right = Greet(c, r, p); }
        catch (Exception e) when (Expected(e)) { /* spojení se přerušilo během ověřování */ }
        lock (_lock)
        {
            Settle(c, r, right);
            n.BusyUntil = 0;
        }
    }

    /// <summary>Omezení pokusů o heslo: 5 za minutu z jedné adresy a 30 za 10 minut celkem.</summary>
    internal sealed class Attempts
    {
        private readonly List<(string Ip, long Time)> _all = new();

        public bool Begin(string ip, long t)
        {
            lock (_all)
            {
                _all.RemoveAll(a => t - a.Time >= 600_000);
                if (_all.Count >= 30 || _all.Count(a => a.Ip == ip && t - a.Time < 60_000) >= 5) return false;
                _all.Add((ip, t));
                return true;
            }
        }

        public void Success(string ip, long t) { lock (_all) _all.Remove((ip, t)); }
    }

    /// <summary>Monotónní čas: změna hodin nesmí zrušit omezení pokusů.</summary>
    private static long Now => Environment.TickCount64;

    private static void Run(string name, Action a) => new Thread(() => a()) { IsBackground = true, Name = name }.Start();
}
