using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace NotesOtuTom.Core;

/// <summary>
/// Protokol Vysílání (Android) a Lite (Windows), protějšek Cast.java.
/// Popis: spec/04-vysilani.md; shodu obou stran hlídá vectors/cast-vectors.json.
/// </summary>
public static class Cast
{
    public const int Version = 1;
    public const int Port = 6847;
    public const string Multicast = "239.255.68.47";
    public const int NodeLen = 16;
    public const int MinPassword = 6;
    public const int MaxChannels = 4;
    public const int MaxFrame = 1 << 20;
    public const int Chunk = 64 * 1024;
    public const int MaxText = 200_000;
    public const int MaxName = 64;
    public const int MaxTitle = 200;
    public const int MaxList = 10_000;
    /// <summary>2^53-1, ať číslo přesně unese i JavaScript.</summary>
    public const long MaxNum = (1L << 53) - 1;
    private const int Pbkdf2Rounds = 100_000;

    public const int RoleNode = 0, RoleBrowser = 1;
    public const int Hello = 0x01, Offer = 0x02, Confirm = 0x03;
    public const int TypeInfo = 0x10, TypePeers = 0x11, TypeSummary = 0x12, TypeItem = 0x13, TypeGetFile = 0x14,
        TypeChunk = 0x15, TypeFileError = 0x16, TypePing = 0x17, TypePong = 0x18, TypeBye = 0x19;
    public const int KindText = 1, KindLink = 2, KindFile = 3;

    private const string Label = "otn-cast/1";

    // ---------------------------------------------------------------- heslo

    /// <summary>Ořízne mezery, tabulátory a konce řádků na krajích a sjednotí Unicode na NFC.</summary>
    public static string NormalizePassword(string s) =>
        s.Trim(' ', '\t', '\r', '\n').Normalize(NormalizationForm.FormC);

    public static bool PasswordOk(string s) => NormalizePassword(s).EnumerateRunes().Count() >= MinPassword;

    /// <summary>Tajemství kanálu z hesla. Trvá stovky ms – volat jednou a mimo UI vlákno.</summary>
    public static byte[] PasswordToW(string password)
    {
        byte[] dk = Rfc2898DeriveBytes.Pbkdf2(Crypto.Utf8(NormalizePassword(password)),
            Crypto.Utf8(Label + "/kanal"), Pbkdf2Rounds, HashAlgorithmName.SHA256, 40);
        return Spake2.To32(new BigInteger(dk, isUnsigned: true, isBigEndian: true) % Spake2.N);
    }

    // ---------------------------------------------------------------- hledání v síti

    public sealed record Beacon(byte[] NodeId, int Port);

    /// <summary>Oznámení po UDP. Schválně nenese nic odvozeného z hesla.</summary>
    public static byte[] EncodeBeacon(byte[] nodeId, int port) =>
        new BufOut('O').Raw("TN1"u8.ToArray()).U8(Version).Raw(Node(nodeId)).U16(port).Finish();

    public static Beacon? DecodeBeacon(ReadOnlySpan<byte> d)
    {
        if (d.Length != 23 || !d[..4].SequenceEqual("OTN1"u8) || d[4] != Version)
            return null;
        int port = BinaryPrimitives.ReadUInt16BigEndian(d[21..]);
        return port == 0 ? null : new Beacon(d[5..21].ToArray(), port);
    }

    // ---------------------------------------------------------------- navázání spojení

    private static byte[] Aad(int role) => Wire.Concat(Crypto.Utf8(Label), new[] { (byte)role });

    /// <summary>Strana, která se připojuje (A). Zná jen jeden kanál.</summary>
    public sealed class Client
    {
        private readonly Spake2.Secret _secret;
        private readonly byte[] _id;
        private readonly int _role;
        private readonly byte[] _x;
        private readonly byte[] _pA;

        public Client(Spake2.Secret secret, byte[] nodeId, int role)
            : this(secret, nodeId, role, Spake2.RandomScalar()) { }

        internal Client(Spake2.Secret secret, byte[] nodeId, int role, byte[] x)
        {
            _secret = secret;
            _id = (byte[])Node(nodeId).Clone();
            _role = role;
            _x = x;
            _pA = Spake2.ShareA(secret, x);
        }

        public byte[] HelloMessage() =>
            new BufOut(Hello).U8(Version).Raw(_id).U8(_role).Raw(_pA).Finish();

        /// <summary>Spojení s vyplněným ConfirmMessage, nebo null, když heslo nesedí s žádným kanálem.</summary>
        public Session? OnOffer(byte[] msg)
        {
            BufIn r = Open(msg, Offer);
            if (r.U8() != Version) throw new IOException("jiná verze protokolu");
            byte[] peer = r.Fixed(NodeLen);
            if (peer.AsSpan().SequenceEqual(_id)) throw new IOException("spojení sám se sebou");
            int count = r.U8();
            if (count is < 1 or > MaxChannels) throw new IOException("počet kanálů " + count);
            Session? found = null;
            for (int i = 0; i < count; i++)
            {
                byte[] pB = r.Fixed(Spake2.PointLen);
                byte[] cB = r.Fixed(Spake2.ConfirmLen);
                if (found != null) continue;
                Spake2.Keys k;
                try { k = Spake2.FinishA(_secret, _x, _id, peer, _pA, pB, Aad(_role)); }
                catch (ArgumentException e) { throw new IOException("neplatný bod", e); }
                if (Crypto.Same(k.ConfirmB, cB))
                    found = new Session(k.Ke, true, peer, _role, i,
                        new BufOut(Confirm).U8(i).Raw(k.ConfirmA).Finish());
            }
            r.RequireEnd();
            return found;
        }
    }

    /// <summary>Strana, která spojení přijala (B). Nabídne všechny své kanály.</summary>
    public sealed class Server
    {
        private readonly byte[] _peer;
        private readonly int _role;
        private readonly Spake2.Keys[] _keys;

        public byte[] OfferMessage { get; }

        public Server(IReadOnlyList<Spake2.Secret> channels, byte[] nodeId, byte[] hello)
            : this(channels, nodeId, hello, null) { }

        internal Server(IReadOnlyList<Spake2.Secret> channels, byte[] nodeId, byte[] hello, IReadOnlyList<byte[]>? fixedY)
        {
            if (channels.Count is < 1 or > MaxChannels) throw new IOException("počet kanálů");
            Node(nodeId);
            BufIn r = Open(hello, Hello);
            if (r.U8() != Version) throw new IOException("jiná verze protokolu");
            _peer = r.Fixed(NodeLen);
            _role = r.U8();
            byte[] pA = r.Fixed(Spake2.PointLen);
            r.RequireEnd();
            if (_role is not (RoleNode or RoleBrowser)) throw new IOException("neznámá role");
            if (_peer.AsSpan().SequenceEqual(nodeId)) throw new IOException("spojení sám se sebou");
            _keys = new Spake2.Keys[channels.Count];
            BufOut o = new BufOut(Offer).U8(Version).Raw(nodeId).U8(_keys.Length);
            for (int i = 0; i < _keys.Length; i++)
            {
                byte[] y = fixedY == null ? Spake2.RandomScalar() : fixedY[i];
                byte[] pB = Spake2.ShareB(channels[i], y);
                try { _keys[i] = Spake2.FinishB(channels[i], y, _peer, nodeId, pA, pB, Aad(_role)); }
                catch (ArgumentException e) { throw new IOException("neplatný bod", e); }
                o.Raw(pB).Raw(_keys[i].ConfirmB);
            }
            OfferMessage = o.Finish();
        }

        /// <summary>Spojení (Channel = pořadí kanálu), nebo null, když potvrzení nesedí.</summary>
        public Session? OnConfirm(byte[] msg)
        {
            BufIn r = Open(msg, Confirm);
            int i = r.U8();
            byte[] cA = r.Fixed(Spake2.ConfirmLen);
            r.RequireEnd();
            if (i >= _keys.Length || !Crypto.Same(_keys[i].ConfirmA, cA)) return null;
            return new Session(_keys[i].Ke, false, _peer, _role, i, null);
        }
    }

    /// <summary>Šifrované spojení: AES-256-GCM, vlastní klíč a počítadlo pro každý směr.</summary>
    public sealed class Session
    {
        private readonly byte[] _sendKey;
        private readonly byte[] _recvKey;
        private readonly object _sendLock = new();
        private readonly object _recvLock = new();
        private long _sent;
        private long _received;

        public byte[] PeerId { get; }
        public int Role { get; }
        public int Channel { get; }
        /// <summary>Potvrzení, které klient pošle jako poslední nešifrovanou zprávu.</summary>
        public byte[]? ConfirmMessage { get; }

        internal Session(byte[] ke, bool client, byte[] peerId, int role, int channel, byte[]? confirm)
        {
            PeerId = peerId;
            Role = role;
            Channel = channel;
            ConfirmMessage = confirm;
            byte[] ab = Crypto.Hkdf(ke, null, Crypto.Utf8(Label + " A>B"));
            byte[] ba = Crypto.Hkdf(ke, null, Crypto.Utf8(Label + " B>A"));
            _sendKey = client ? ab : ba;
            _recvKey = client ? ba : ab;
        }

        /// <summary>Pořadí zašifrování musí být pořadím odeslání (volat pod zámkem odesílání).</summary>
        public byte[] Seal(byte[] plain)
        {
            if (plain.Length + 16 > MaxFrame) throw new IOException("zpráva je moc velká");
            lock (_sendLock)
                return Crypto.AesGcmEncrypt(_sendKey, Nonce(_sent++), null, plain);
        }

        /// <summary>Výjimka u poškozené, zopakované nebo přehozené zprávy; spojení se pak zavře.</summary>
        public byte[] Open(byte[] frame)
        {
            if (frame.Length is < 17 or > MaxFrame) throw new IOException("délka rámce");
            lock (_recvLock)
            {
                byte[] plain = Crypto.AesGcmDecrypt(_recvKey, Nonce(_received), null, frame);
                _received++;
                return plain;
            }
        }

        private static byte[] Nonce(long n)
        {
            byte[] b = new byte[Crypto.NonceLen];
            BinaryPrimitives.WriteInt64BigEndian(b.AsSpan(4), n);
            return b;
        }
    }

    // ---------------------------------------------------------------- zprávy

    /// <summary>Položka kanálu. Novější je ta s vyšším Version, při shodě s vyšším Writer.</summary>
    public sealed class Item
    {
        public byte[] Id = Array.Empty<byte>();
        public int Kind = KindText;
        public bool Deleted;
        public long Version;
        public byte[] Writer = Array.Empty<byte>();
        public long Time;
        public string Author = "";
        public string Title = "";
        public string Text = "";
        public byte[]? Sha256;
        public long Size;
        public string Mime = "";
    }

    public sealed record Mark(byte[] Id, long Version, byte[] Writer);

    /// <summary>Uzel kanálu a kde se dá najít. Stáří místo času: hodiny uzlů se liší.</summary>
    public sealed record Peer(byte[] NodeId, string Name, IReadOnlyList<string> Addresses, string Ble, int AgeSeconds);

    public sealed record Info(string Name, string Platform, int Port);

    public sealed record FilePart(byte[] Sha256, long Offset, byte[] Data);

    public static bool Newer(long versionA, byte[] writerA, long versionB, byte[] writerB) =>
        versionA != versionB ? versionA > versionB : writerA.AsSpan().SequenceCompareTo(writerB) > 0;

    public static byte[] EncodeInfo(Info v) =>
        new BufOut(TypeInfo).Str(v.Name, MaxName).Str(v.Platform, MaxName).U16(v.Port).Finish();

    public static Info DecodeInfo(byte[] msg)
    {
        BufIn r = Open(msg, TypeInfo);
        var v = new Info(r.Str(255), r.Str(255), r.U16());
        r.RequireEnd();
        return v;
    }

    public static byte[] EncodePeers(IReadOnlyList<Peer> peers)
    {
        BufOut o = new BufOut(TypePeers).U16(peers.Count);
        foreach (Peer p in peers)
        {
            o.Raw(Node(p.NodeId)).Str(p.Name, MaxName).U8(p.Addresses.Count);
            foreach (string a in p.Addresses) o.Str(a, MaxName);
            o.Str(p.Ble, MaxName).I32(p.AgeSeconds);
        }
        return o.Finish();
    }

    public static List<Peer> DecodePeers(byte[] msg)
    {
        BufIn r = Open(msg, TypePeers);
        int n = r.U16();
        var list = new List<Peer>();
        for (int i = 0; i < n; i++)
        {
            byte[] id = r.Fixed(NodeLen);
            string name = r.Str(255);
            var addresses = new string[r.U8()];
            for (int j = 0; j < addresses.Length; j++) addresses[j] = r.Str(255);
            string ble = r.Str(255);
            int age = r.I32();
            if (age < 0) throw new IOException("stáří uzlu");
            list.Add(new Peer(id, name, addresses, ble, age));
        }
        r.RequireEnd();
        return list;
    }

    public static byte[] EncodeSummary(IReadOnlyList<Mark> marks)
    {
        if (marks.Count > MaxList) throw new ArgumentException("moc položek");
        BufOut o = new BufOut(TypeSummary).U16(marks.Count);
        foreach (Mark m in marks) o.Raw(Node(m.Id)).I64(m.Version).Raw(Node(m.Writer));
        return o.Finish();
    }

    public static List<Mark> DecodeSummary(byte[] msg)
    {
        BufIn r = Open(msg, TypeSummary);
        int n = r.U16();
        if (n > MaxList) throw new IOException("moc položek");
        var list = new List<Mark>();
        for (int i = 0; i < n; i++) list.Add(new Mark(r.Fixed(NodeLen), Num(r), r.Fixed(NodeLen)));
        r.RequireEnd();
        return list;
    }

    public static byte[] EncodeItem(Item v)
    {
        BufOut o = new BufOut(TypeItem).Raw(Node(v.Id)).U8(v.Kind).U8(v.Deleted ? 1 : 0)
            .I64(v.Version).Raw(Node(v.Writer)).I64(v.Time).Str(v.Author, MaxName);
        if (v.Deleted) return o.Finish();
        o.Str(v.Title, MaxTitle).LStr(v.Text, MaxText);
        if (v.Kind == KindFile)
        {
            if (v.Sha256 is not { Length: 32 }) throw new ArgumentException("sha256");
            o.Raw(v.Sha256).I64(v.Size).Str(v.Mime, MaxName);
        }
        return o.Finish();
    }

    public static Item DecodeItem(byte[] msg)
    {
        BufIn r = Open(msg, TypeItem);
        var v = new Item { Id = r.Fixed(NodeLen), Kind = r.U8() };
        if (v.Kind is < KindText or > KindFile) throw new IOException("druh položky " + v.Kind);
        int deleted = r.U8();
        if (deleted > 1) throw new IOException("příznak smazání");
        v.Deleted = deleted == 1;
        v.Version = Num(r);
        v.Writer = r.Fixed(NodeLen);
        v.Time = Num(r);
        v.Author = r.Str(255);
        if (!v.Deleted)
        {
            v.Title = r.Str(255);
            v.Text = r.LStr(MaxText);
            if (v.Kind == KindFile)
            {
                v.Sha256 = r.Fixed(32);
                v.Size = Num(r);
                v.Mime = r.Str(255);
            }
        }
        r.RequireEnd();
        return v;
    }

    public static byte[] EncodeGetFile(byte[] sha256, long offset) =>
        new BufOut(TypeGetFile).Raw(sha256).I64(offset).Finish();

    public static FilePart DecodeGetFile(byte[] msg)
    {
        BufIn r = Open(msg, TypeGetFile);
        var v = new FilePart(r.Fixed(32), Num(r), Array.Empty<byte>());
        r.RequireEnd();
        return v;
    }

    public static byte[] EncodeChunk(FilePart v)
    {
        if (v.Data.Length > Chunk) throw new ArgumentException("blok");
        return new BufOut(TypeChunk).Raw(v.Sha256).I64(v.Offset).Bytes(v.Data).Finish();
    }

    public static FilePart DecodeChunk(byte[] msg)
    {
        BufIn r = Open(msg, TypeChunk);
        var v = new FilePart(r.Fixed(32), Num(r), r.Bytes(Chunk));
        r.RequireEnd();
        return v;
    }

    public static byte[] EncodeFileError(byte[] sha256) => new BufOut(TypeFileError).Raw(sha256).Finish();

    public static byte[] DecodeFileError(byte[] msg)
    {
        BufIn r = Open(msg, TypeFileError);
        byte[] sha = r.Fixed(32);
        r.RequireEnd();
        return sha;
    }

    /// <summary>PING, PONG a BYE nemají obsah.</summary>
    public static byte[] EncodeEmpty(int type) => new[] { (byte)type };

    private static long Num(BufIn r)
    {
        long v = r.I64();
        if (v is < 0 or > MaxNum) throw new IOException("číslo mimo rozsah");
        return v;
    }

    private static BufIn Open(byte[] msg, int type)
    {
        var r = new BufIn(msg);
        int t = r.U8();
        if (t != type) throw new IOException("typ zprávy " + t);
        return r;
    }

    private static byte[] Node(byte[]? b) =>
        b is { Length: NodeLen } ? b : throw new ArgumentException("délka id");
}
