namespace NotesOtuTom.Core;

/// <summary>
/// Pozvánka ve formátu notesotutom://i/&lt;base64url&gt; (core/Invite.java).
/// Bajtově i textově kompatibilní s Android aplikací.
/// </summary>
public sealed class Invite
{
    public const string PREFIX = "notesotutom://i/";
    public const string Prefix = PREFIX;

    private const int VERSION = 1;
    private static readonly byte[] REPLY_MAGIC = new byte[] { (byte)'B', (byte)'T' };

    public string PeerId { get; set; }
    public byte[] Pub { get; set; }
    public string Name { get; set; }
    public int Port { get; set; }
    public List<string> Addresses { get; set; }
    /// <summary>Token pozvánky; null = nebyl zadán, prázdné pole = token délky 0.</summary>
    public byte[]? Token { get; set; }
    public long Created { get; set; }
    /// <summary>Token pozvánky protějšku, pokud jde o druhou polovinu výměny.</summary>
    public byte[]? ReplyToken { get; set; }

    public Invite(string peerId, byte[] pub, string? name, int port,
        IEnumerable<string>? addresses, byte[]? token, long created)
        : this(peerId, pub, name, port, addresses, token, created, null)
    {
    }

    public Invite(string peerId, byte[] pub, string? name, int port,
        IEnumerable<string>? addresses, byte[]? token, long created, byte[]? replyToken)
    {
        PeerId = peerId;
        Pub = pub;
        Name = name ?? "";
        Port = port;
        Addresses = addresses is null
            ? new List<string>()
            : new List<string>(addresses);
        Token = token;
        Created = created;
        ReplyToken = replyToken;
    }

    public static Invite Create(byte[] pub, string? name, int port,
        IEnumerable<string>? addresses, byte[]? token)
    {
        return Create(pub, name, port, addresses, token, null);
    }

    public static Invite Create(byte[] pub, string? name, int port,
        IEnumerable<string>? addresses, byte[]? token, byte[]? replyToken)
    {
        ArgumentNullException.ThrowIfNull(pub);
        string id = Crypto.PeerId(pub);
        if (replyToken is not null && replyToken.Length != 16)
            throw new ArgumentException("reply token", nameof(replyToken));
        return new Invite(id, pub, Trim(name), port, Clean(addresses), token,
            CodecUtil.NowMillis(), replyToken);
    }

    /// <summary>Druhá polovina výměny: naskenovali jsme cizí pozvánku a vracíme svůj klíč.</summary>
    public bool IsResponse()
    {
        return ReplyToken is not null && ReplyToken.Length == 16;
    }

    public string Encode()
    {
        BufOut b = new BufOut(0);
        b.U8(VERSION);
        b.Raw(Pub);
        WriteString(b, Name);
        b.I32(Port);
        b.I64(Created);
        b.U8(Token is null ? 0 : Token.Length);
        if (Token is not null)
            b.Raw(Token);
        int n = Math.Min(Addresses.Count, 12);
        b.U8(n);
        for (int i = 0; i < n; i++)
            WriteString(b, Addresses[i]);
        if (IsResponse())
        {
            b.Raw(REPLY_MAGIC);
            b.Raw(ReplyToken!);
        }
        byte[] raw = CodecUtil.DropType(b.Finish());
        return PREFIX + Crypto.B64(raw);
    }

    public static Invite Parse(string? text)
    {
        if (text is null)
            throw new ArgumentException("text");
        string s = CodecUtil.JavaTrim(text);
        if (!s.StartsWith(PREFIX, StringComparison.Ordinal))
        {
            // Tolerantní varianta: někdo mohl poslat text před prefixem.
            int idx = s.IndexOf(PREFIX, StringComparison.Ordinal);
            if (idx >= 0)
                s = s.Substring(idx);
            else
                throw new ArgumentException("prefix");
        }
        string body = CodecUtil.JavaTrim(s.Substring(PREFIX.Length));
        byte[] raw = Crypto.Unb64(body);
        if (raw.Length < 1 + Crypto.PubLen + 4 + 8 + 1 + 1 || raw.Length > 4096)
            throw new ArgumentException("size");

        var input = new BufIn(raw);
        int ver = input.U8();
        if (ver != VERSION)
            throw new ArgumentException("version");
        byte[] pub = input.Fixed(Crypto.PubLen);
        // Ověříme, že klíč je platný bod křivky.
        using (Crypto.DecodePublic(pub))
        {
        }
        string name = ReadString(input, 255);
        int port = input.I32();
        long created = input.I64();
        int tokenLen = input.U8();
        if (tokenLen != 0 && tokenLen != 16)
            throw new ArgumentException("token");
        byte[] token = tokenLen == 0
            ? Array.Empty<byte>()
            : input.Fixed(tokenLen);
        int n = input.U8();
        if (n > 12)
            throw new ArgumentException("addresses");
        var addresses = new List<string>();
        for (int i = 0; i < n; i++)
        {
            string a = ReadString(input, 200);
            if (a.Length != 0)
                addresses.Add(a);
        }
        byte[]? replyToken = null;
        int rest = input.Remaining();
        if (rest == REPLY_MAGIC.Length + 16)
        {
            byte[] magic = input.Fixed(REPLY_MAGIC.Length);
            if (magic[0] != REPLY_MAGIC[0] || magic[1] != REPLY_MAGIC[1])
                throw new ArgumentException("trailer");
            replyToken = input.Fixed(16);
        }
        // Jiná data za adresami ignorujeme kvůli budoucím rozšířením formátu.
        string id = Crypto.PeerId(pub);
        return new Invite(id, pub, name, port, addresses, token, created, replyToken);
    }

    public static string Trim(string? s)
    {
        if (s is null)
            return "";
        s = CodecUtil.JavaTrim(s);
        if (s.Length > 64)
        {
            int end = char.IsHighSurrogate(s[63]) ? 63 : 64; // nepůlit emoji
            s = s.Substring(0, end);
        }
        return s;
    }

    private static List<string> Clean(IEnumerable<string?>? input)
    {
        var output = new List<string>();
        if (input is null)
            return output;
        foreach (string? s in input)
        {
            if (s is null)
                continue;
            string trimmed = CodecUtil.JavaTrim(s);
            if (trimmed.Length != 0 && s.Length <= 120 && !output.Contains(s))
            {
                output.Add(trimmed);
                if (output.Count >= 12)
                    break;
            }
        }
        return output;
    }

    private static void WriteString(BufOut b, string? s)
    {
        byte[] bytes = Crypto.Utf8(Trim(s));
        b.U8(bytes.Length);
        b.Raw(bytes);
    }

    private static string ReadString(BufIn input, int max)
    {
        int len = input.U8();
        if (len > max)
            throw new ArgumentException("string");
        byte[] bytes = input.Fixed(len);
        return Crypto.Utf8(bytes);
    }
}
