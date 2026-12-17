using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace NotesOtuTom.Core;

/// <summary>Nejmenší potřebný WebSocket (RFC 6455): jen binární zprávy. Protějšek Android cast/WebSocket.java.</summary>
internal sealed class CastSocket : ICastPipe
{
    private const string Guid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
    private const int MaxHead = 8192;

    public readonly Socket Socket;
    private readonly Stream _in;
    private readonly NetworkStream _out;
    private readonly bool _client;
    private readonly object _writeLock = new();
    private bool _closeSent;

    public CastSocket(Socket socket, Stream input, NetworkStream output, bool client)
    {
        Socket = socket;
        _in = input;
        _out = output;
        _client = client;
    }

    public string Source => Address.ToString();
    public IDisposable Key => Socket;
    public bool Ble => false;
    public IPAddress Address => CastNet.Plain(((IPEndPoint)Socket.RemoteEndPoint!).Address);

    /// <summary>Hlavička HTTP: první řádek pod klíčem "" a názvy malými písmeny.</summary>
    public static Dictionary<string, string> ReadHead(Stream s)
    {
        var b = new List<byte>(512);
        uint tail = 0;
        while (tail != 0x0D0A0D0A)
        {
            int c = s.ReadByte();
            if (c < 0) throw new EndOfStreamException();
            if (b.Count >= MaxHead) throw new IOException("dlouhá hlavička");
            b.Add((byte)c);
            tail = (tail << 8) | (uint)c;
        }
        string[] lines = Encoding.Latin1.GetString(b.ToArray()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        var h = new Dictionary<string, string> { [""] = lines.Length > 0 ? lines[0] : "" };
        foreach (string line in lines.Skip(1))
        {
            int colon = line.IndexOf(':');
            if (colon <= 0) throw new IOException("hlavička");
            string k = line[..colon].ToLowerInvariant();
            // Dvojí Host nebo Origin by obešel kontrolu – odmítnout.
            if (k is "host" or "origin" && h.ContainsKey(k)) throw new IOException("dvojí " + k);
            h[k] = line[(colon + 1)..].Trim();
        }
        return h;
    }

    public static string AcceptKey(string key) =>
        Convert.ToBase64String(SHA1.HashData(Encoding.Latin1.GetBytes(key + Guid)));

    /// <summary>Připojí se k /ws jiného uzlu.</summary>
    public static CastSocket Connect(IPEndPoint at, int timeoutMs)
    {
        var s = new Socket(at.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            using (var cts = new CancellationTokenSource(timeoutMs))
                s.ConnectAsync(at, cts.Token).AsTask().GetAwaiter().GetResult();
            s.ReceiveTimeout = timeoutMs * 2;
            var net = new NetworkStream(s, true);
            string key = Convert.ToBase64String(Crypto.Random(16));
            net.Write(Encoding.Latin1.GetBytes($"GET /ws HTTP/1.1\r\nHost: {CastNet.HostPort(at.Address, at.Port)}\r\n"
                + "Upgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Version: 13\r\n"
                + $"Sec-WebSocket-Key: {key}\r\n\r\n"));
            var input = new BufferedStream(net, 32 * 1024);
            Dictionary<string, string> h = ReadHead(input);
            if (!h[""].StartsWith("HTTP/1.1 101", StringComparison.Ordinal)
                || h.GetValueOrDefault("sec-websocket-accept") != AcceptKey(key)) throw new IOException("není WebSocket");
            return new CastSocket(s, input, net, true);
        }
        catch
        {
            s.Dispose();
            throw;
        }
    }

    /// <summary>Další binární zpráva, nebo null po řádném zavření.</summary>
    public byte[]? Read(int max)
    {
        MemoryStream? parts = null;
        while (true)
        {
            int b0 = U8(), b1 = U8();
            bool fin = (b0 & 0x80) != 0, masked = (b1 & 0x80) != 0;
            int op = b0 & 0x0F;
            long len = b1 & 0x7F;
            if ((b0 & 0x70) != 0 || masked == _client) throw new IOException("rámec WebSocketu");
            if (op >= 8 && (!fin || len > 125)) throw new IOException("řídicí rámec");
            if (len == 126) len = (U8() << 8) | U8();
            else if (len == 127)
            {
                len = 0;
                for (int i = 0; i < 8; i++)
                {
                    if (len >> 48 != 0) throw new IOException("délka rámce");
                    len = (len << 8) | (long)U8();
                }
            }
            if (op < 8 && len + (parts?.Length ?? 0) > max) throw new IOException("zpráva je moc velká");
            byte[] mask = new byte[4];
            if (masked) _in.ReadExactly(mask);
            byte[] data = new byte[len];
            _in.ReadExactly(data);
            if (masked) for (int i = 0; i < data.Length; i++) data[i] ^= mask[i & 3];
            if (op == 8) return null;
            if (op == 9) { Frame(10, data); continue; }
            if (op == 10) continue;
            if (op == 2 ? parts != null : op != 0 || parts == null) throw new IOException("druh rámce " + op);
            if (fin && parts == null) return data;
            parts ??= new MemoryStream();
            parts.Write(data);
            if (fin) return parts.ToArray();
        }
    }

    private int U8()
    {
        int c = _in.ReadByte();
        return c < 0 ? throw new EndOfStreamException() : c;
    }

    public void Write(byte[] msg) => Frame(2, msg);

    private void Frame(int op, byte[] data)
    {
        int n = data.Length, ext = n < 126 ? 0 : n < 65536 ? 2 : 8, head = 2 + ext + (_client ? 4 : 0);
        byte[] f = new byte[head + n];
        f[0] = (byte)(0x80 | op);
        f[1] = (byte)((_client ? 0x80 : 0) | (ext == 0 ? n : ext == 2 ? 126 : 127));
        for (int i = 0; i < ext; i++) f[2 + i] = (byte)((ulong)n >> (8 * (ext - 1 - i)));
        data.CopyTo(f, head);
        if (_client)
        {
            byte[] mask = Crypto.Random(4);
            mask.CopyTo(f, head - 4);
            for (int i = 0; i < n; i++) f[head + i] ^= mask[i & 3];
        }
        lock (_writeLock)
        {
            if (_closeSent) throw new IOException("zavřeno");
            if (op == 8) _closeSent = true;
            _out.Write(f);
        }
    }

    /// <summary>Pošle důvod zavření a spojení ukončí. Jen z vlákna, které smí čekat na síť.</summary>
    public void Close(int code)
    {
        try { Frame(8, new[] { (byte)(code >> 8), (byte)code }); }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { /* protějšek už odešel */ }
        // Na Windows by samotné Dispose s nepřečtenými daty poslalo RST a důvod by se ztratil.
        try { Socket.Shutdown(SocketShutdown.Send); }
        catch (Exception e) when (e is SocketException or ObjectDisposedException) { /* už zavřeno */ }
        Abort();
    }

    /// <summary>Ukončí spojení hned; neblokuje.</summary>
    public void Abort() => Socket.Dispose();
}
