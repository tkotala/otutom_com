using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace NotesOtuTom.Core;

/// <summary>Typy rámců, verze a limity protokolu (Protocol.java).</summary>
public static class Protocol
{
    public const int Version = 1;

    public const int Hello = 1;

    public const int Ping = 10;
    public const int Pong = 11;

    public const int ContactRequest = 20;
    public const int ContactAccept = 21;
    public const int ContactDecline = 22;
    public const int Profile = 23;
    public const int PairCommit = 24;
    public const int PairNonce = 25;
    public const int PairReveal = 26;
    public const int PairCancel = 27;
    public const int PairConfirm = 28;
    public const int ContactRemovedFrame = 29;

    public const int Text = 30;
    public const int Attach = 31;
    public const int Receipt = 32;

    public const int GroupInvite = 40;
    public const int GroupPost = 41;
    public const int GroupAccept = 42;
    public const int GroupMembers = 43;
    public const int GroupLeave = 44;
    public const int GroupHistoryBegin = 45;
    public const int GroupHistoryEnd = 46;
    public const int GroupKick = 47;
    public const int MessageDelete = 48;

    public const int SyncRequest = 50;
    public const int AppInfo = 52;

    public const int NoteData = 54;
    public const int NoteSyncRequest = 55;
    public const int NoteFileRequest = 56;
    public const int NoteFileChunk = 57;
    public const int NoteFileEnd = 58;
    public const int NoteFileError = 59;

    public const int FileRequest = 60;
    public const int FileChunk = 61;
    public const int FileEnd = 62;
    public const int FileError = 63;

    /// <summary>Záznam doplňku podepsaný autorem (starší verze neznámý rámec přeskočí).</summary>
    public const int PluginData = 64;
    /// <summary>Známé verze záznamů doplňku v jednom úseku klíčů.</summary>
    public const int PluginSyncRequest = 65;
    /// <summary>Které doplňky sdíleného prostoru tu jsou a v jaké verzi.</summary>
    public const int PluginVersions = 66;
    /// <summary>Doplněk tu chybí nebo je starší, prosba o jeho balíček.</summary>
    public const int PluginWant = 67;

    /// <summary>Společné štítky mých zařízení (od 0.9.33): porovnání stavu a samotné změny, viz TagSync.</summary>
    public const int TagState = 68;
    public const int TagData = 69;
    /// <summary>Označil jsem toto zařízení za své?</summary>
    public const int MyDevice = 70;
    /// <summary>Sady zařízení, jen mezi mými zařízeními (0.9.45).</summary>
    public const int DeviceSets = 71;
    /// <summary>Podepsaná sestava sady a souhlasy jejích členů (0.9.55).</summary>
    public const int SetRoster = 72;

    public const int MaxPluginId = 64;
    public const int MaxPluginCollection = 32;
    public const int MaxPluginKey = 100;
    public const int MaxPluginJson = 180_000;
    public const int MaxPluginSync = 2000;

    public const int MaxText = 8000;
    public const int MaxNoteTitle = 200;
    public const int MaxNoteContent = 180_000;
    public const int MaxNoteSyncIds = 1000;
    public const int MaxName = 64;
    public const int MaxGroupName = 80;
    public const int MaxFileName = 200;
    public const int DefaultAttachmentLimit = 1_000_000;
    /// <summary>Technický strop protokolu (pojistka); přenos jde po blocích, limit z Nastavení je jen dotaz „Odeslat i tak?“.</summary>
    public const long MaxAttachment = 1L << 40; // 1 TiB
    /// <summary>Nejvyšší limit, který jde zadat v Nastavení.</summary>
    public const int MaxAttachmentSetting = 2_000_000_000;
    public const int FileChunkSize = 16 * 1024;
    public const int MaxGroupMembers = 100;
    public const int MaxSyncIds = 100;
    public const int MaxSyncSend = 50;

    public const int FlagLan = 1;
    public const int FlagBt = 2;

    public const int ContactPending = 0;
    public const int ContactAccepted = 1;
    public const int ContactRemoved = 2;

    public const int MemberInvited = 0;
    public const int MemberJoined = 1;
    public const int MemberLeft = 2;

    public const int StateIncoming = 0;
    public const int StateQueued = 1;
    public const int StateSent = 2;
    public const int StateDelivered = 3;
    public const int StateFailed = 4;
    public const int StateDeliveredBt = 5;

    // Aliasy jmen z Java Protocol.java.
    public const int VERSION = Version;
    public const int HELLO = Hello;
    public const int PING = Ping;
    public const int PONG = Pong;
    public const int TEXT = Text;
    public const int ATTACH = Attach;
    public const int RECEIPT = Receipt;
    public const int MAX_TEXT = MaxText;
    public const int MAX_NAME = MaxName;
    public const int MAX_GROUP_NAME = MaxGroupName;
    public const int MAX_FILE_NAME = MaxFileName;
    public const int FLAG_LAN = FlagLan;
    public const int FLAG_BT = FlagBt;
}

/// <summary>Raw rámec na drátě: typ (u8) + payload.</summary>
public sealed class Frame
{
    public int Type { get; }
    public byte[] Payload { get; }

    public Frame(int type, byte[] payload)
    {
        Type = type;
        Payload = payload;
    }
}

/// <summary>Streamové rámování, Hello a binární BufOut/BufIn (Wire.java).</summary>
public static class Wire
{
    public const int MaxFrame = 1_300_000;
    public const int MaxHello = 1024;

    // Aliasy jmen z Java Wire.java.
    public const int MAX_FRAME = MaxFrame;
    public const int MAX_HELLO = MaxHello;

    /// <summary>Rozdělí raw rámec na typ (0..255) a payload bez typového bajtu.</summary>
    public static Frame Parse(byte[]? raw)
    {
        if (raw is null || raw.Length < 1)
            throw new ArgumentException("empty frame", nameof(raw));
        return new Frame(raw[0], raw[1..]);
    }

    /// <summary>Přečte i32 BE délku a přesně len bajtů; vyžaduje 0 &lt; len &lt;= max.</summary>
    public static byte[] ReadRaw(Stream input, int max)
    {
        ArgumentNullException.ThrowIfNull(input);
        int len = ReadInt(input);
        if (len <= 0 || len > max)
            throw new IOException("bad frame length " + len);
        byte[] data = new byte[len];
        ReadFully(input, data);
        return data;
    }

    /// <summary>Zapíše i32 BE délku, data a flush; vyžaduje 0 &lt; len &lt;= MAX_FRAME.</summary>
    public static void WriteRaw(Stream output, byte[]? data)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (data is null || data.Length == 0 || data.Length > MaxFrame)
            throw new IOException("bad frame");
        WriteInt(output, data.Length);
        output.Write(data, 0, data.Length);
        output.Flush();
    }

    /// <summary>Přečte 4 bajty big-endian jako signed int; předčasný konec = EndOfStreamException.</summary>
    public static int ReadInt(Stream input)
    {
        ArgumentNullException.ThrowIfNull(input);
        int a = input.ReadByte();
        int b = input.ReadByte();
        int c = input.ReadByte();
        int d = input.ReadByte();
        if ((a | b | c | d) < 0)
            throw new EndOfStreamException();
        return (a << 24) | (b << 16) | (c << 8) | d;
    }

    /// <summary>Zapíše 4 bajty big-endian.</summary>
    public static void WriteInt(Stream output, int v)
    {
        ArgumentNullException.ThrowIfNull(output);
        output.WriteByte((byte)((v >> 24) & 0xFF));
        output.WriteByte((byte)((v >> 16) & 0xFF));
        output.WriteByte((byte)((v >> 8) & 0xFF));
        output.WriteByte((byte)(v & 0xFF));
    }

    /// <summary>Přečte přesně celý buffer; předčasný konec = EndOfStreamException.</summary>
    public static void ReadFully(Stream input, byte[] buffer)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(buffer);
        int offset = 0;
        while (offset < buffer.Length)
        {
            int n = input.Read(buffer, offset, buffer.Length - offset);
            if (n <= 0)
                throw new EndOfStreamException();
            offset += n;
        }
    }

    /// <summary>Spojí pole; null části přeskočí (nepřidá ani délku).</summary>
    public static byte[] Concat(params byte[]?[] parts)
    {
        int total = 0;
        foreach (byte[]? part in parts)
        {
            if (part is not null)
                total += part.Length;
        }

        byte[] output = new byte[total];
        int offset = 0;
        foreach (byte[]? part in parts)
        {
            if (part is null)
                continue;
            Buffer.BlockCopy(part, 0, output, offset, part.Length);
            offset += part.Length;
        }
        return output;
    }

    /// <summary>Wrapper na Session.DeriveSession (stejné jméno jako Java Wire.deriveSession).</summary>
    public static byte[][] DeriveSession(
        byte[] shared,
        string localId,
        string peerId,
        bool initiator,
        byte[]? initiatorNonce,
        byte[]? responderNonce) =>
        Session.DeriveSession(shared, localId, peerId, initiator, initiatorNonce, responderNonce);
}

/// <summary>První nešifrovaný rámec HELLO (Wire.Hello).</summary>
public sealed class Hello
{
    public byte[] Pub { get; }
    public string Name { get; }
    public int TcpPort { get; }
    public byte[] Nonce { get; }
    public int Flags { get; }

    public Hello(byte[] pub, string name, int tcpPort, byte[] nonce, int flags)
    {
        Pub = pub;
        Name = name;
        TcpPort = tcpPort;
        Nonce = nonce;
        Flags = flags;
    }

    /// <summary>Vytvoří raw rámec včetně typového bajtu Protocol.HELLO.</summary>
    public byte[] Encode()
    {
        return new BufOut(Protocol.Hello)
            .U16(Protocol.Version)
            .Bytes(Pub)
            .Str(Name, Protocol.MaxName)
            .I32(TcpPort)
            .Bytes(Nonce)
            .I32(Flags)
            .Finish();
    }

    /// <summary>Dekóduje a ověří HELLO; port mimo 0..65535 se normalizuje na 0.</summary>
    public static Hello Decode(Frame f)
    {
        ArgumentNullException.ThrowIfNull(f);
        if (f.Type != Protocol.Hello)
            throw new IOException("not hello");

        var b = new BufIn(f.Payload);
        int version = b.U16();
        if (version != Protocol.Version)
            throw new IOException("protocol version " + version);

        byte[] pub = b.Bytes(Crypto.PubLen);
        using (Crypto.DecodePublic(pub))
        {
            // Jen validace bodu na křivce (stejně jako Java).
        }

        string name = b.Str(Protocol.MaxName);
        int port = b.I32();
        byte[] nonce = b.Bytes(16);
        int flags = b.I32();
        if (b.Remaining() != 0)
            throw new IOException("hello trailing");
        if (port < 0 || port > 65535)
            port = 0;
        return new Hello(pub, name, port, nonce, flags);
    }
}

/// <summary>Big-endian binární zapisovač s typovým bajtem na začátku (Wire.BufOut).</summary>
public sealed class BufOut
{
    private readonly MemoryStream _out = new(128);

    public BufOut(int type)
    {
        _out.WriteByte((byte)type);
    }

    public BufOut U8(int v)
    {
        _out.WriteByte((byte)v);
        return this;
    }

    public BufOut U16(int v)
    {
        _out.WriteByte((byte)((v >> 8) & 0xFF));
        _out.WriteByte((byte)(v & 0xFF));
        return this;
    }

    public BufOut I32(int v)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(buffer, v);
        _out.Write(buffer);
        return this;
    }

    public BufOut I64(long v)
    {
        Span<byte> buffer = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(buffer, v);
        _out.Write(buffer);
        return this;
    }

    public BufOut Bytes(byte[]? b)
    {
        b ??= Array.Empty<byte>();
        I32(b.Length);
        _out.Write(b, 0, b.Length);
        return this;
    }

    public BufOut Raw(byte[] b)
    {
        ArgumentNullException.ThrowIfNull(b);
        _out.Write(b, 0, b.Length);
        return this;
    }

    public BufOut Str(string? s, int max)
    {
        string value = FitUtf8(s ?? "", max, Math.Min(max, 255));
        byte[] b = Crypto.Utf8(value);
        _out.WriteByte((byte)b.Length);
        _out.Write(b, 0, b.Length);
        return this;
    }

    public BufOut LStr(string? s, int max)
    {
        s ??= "";
        if (s.Length > max)
            s = s.Substring(0, max);
        byte[] b = Crypto.Utf8(s);
        I32(b.Length);
        _out.Write(b, 0, b.Length);
        return this;
    }

    /// <summary>Zkrátí na maxChars UTF-16 unitů a maxBytes UTF-8 bajtů, vždy na hranici code pointu.</summary>
    internal static string FitUtf8(string s, int maxChars, int maxBytes)
    {
        int end = Math.Min(s.Length, maxChars);
        if (end > 0 && end < s.Length && char.IsHighSurrogate(s[end - 1]))
            end--;

        int bytes = 0;
        for (int i = 0; i < end;)
        {
            int cp = CodePointAt(s, i);
            int n = cp < 0x80 ? 1 : cp < 0x800 ? 2 : cp < 0x10000 ? 3 : 4;
            if (bytes + n > maxBytes)
                return s.Substring(0, i);
            bytes += n;
            i += cp >= 0x10000 ? 2 : 1;
        }
        return s.Substring(0, end);
    }

    private static int CodePointAt(string s, int index)
    {
        char c1 = s[index];
        if (char.IsHighSurrogate(c1) && index + 1 < s.Length)
        {
            char c2 = s[index + 1];
            if (char.IsLowSurrogate(c2))
                return char.ConvertToUtf32(c1, c2);
        }
        return c1;
    }

    public byte[] Finish() => _out.ToArray();

    public int Size() => (int)_out.Length;

    // Aliasy jmen z Java Wire.BufOut.
    public BufOut u8(int v) => U8(v);
    public BufOut u16(int v) => U16(v);
    public BufOut i32(int v) => I32(v);
    public BufOut i64(long v) => I64(v);
    public BufOut bytes(byte[]? b) => Bytes(b);
    public BufOut raw(byte[] b) => Raw(b);
    public BufOut str(string? s, int max) => Str(s, max);
    public BufOut lstr(string? s, int max) => LStr(s, max);
    public byte[] finish() => Finish();
    public int size() => Size();
}

/// <summary>Big-endian binární čtenář (Wire.BufIn).</summary>
public sealed class BufIn
{
    private readonly byte[] _data;
    private int _pos;

    public BufIn(byte[]? data)
    {
        _data = data ?? Array.Empty<byte>();
    }

    private int ReadByteOrThrow()
    {
        if (_pos >= _data.Length)
            throw new EndOfStreamException();
        return _data[_pos++];
    }

    private void ReadFully(Span<byte> target)
    {
        if (_data.Length - _pos < target.Length)
            throw new EndOfStreamException();
        _data.AsSpan(_pos, target.Length).CopyTo(target);
        _pos += target.Length;
    }

    public int U8() => ReadByteOrThrow();

    public int U16()
    {
        int hi = ReadByteOrThrow();
        int lo = ReadByteOrThrow();
        return (hi << 8) | lo;
    }

    public int I32()
    {
        Span<byte> buffer = stackalloc byte[4];
        ReadFully(buffer);
        return BinaryPrimitives.ReadInt32BigEndian(buffer);
    }

    public long I64()
    {
        Span<byte> buffer = stackalloc byte[8];
        ReadFully(buffer);
        return BinaryPrimitives.ReadInt64BigEndian(buffer);
    }

    public byte[] Bytes(int max)
    {
        int len = I32();
        if (len < 0 || len > max)
            throw new IOException("bad byte length " + len);
        byte[] b = new byte[len];
        ReadFully(b);
        return b;
    }

    public byte[] Fixed(int len)
    {
        byte[] b = new byte[len];
        ReadFully(b);
        return b;
    }

    public string Str(int max)
    {
        int len = U8();
        if (len > max)
            throw new IOException("bad string length");
        byte[] b = new byte[len];
        ReadFully(b);
        return Crypto.Utf8(b);
    }

    public string LStr(int max)
    {
        int len = I32();
        if (len < 0 || (long)len > (long)max * 3)
            throw new IOException("bad long string length " + len);
        byte[] b = new byte[len];
        ReadFully(b);
        return Crypto.Utf8(b);
    }

    public int Remaining() => _data.Length - _pos;

    public void RequireEnd()
    {
        if (Remaining() != 0)
            throw new IOException("trailing bytes");
    }

    // Aliasy jmen z Java Wire.BufIn.
    public int u8() => U8();
    public int u16() => U16();
    public int i32() => I32();
    public long i64() => I64();
    public byte[] bytes(int max) => Bytes(max);
    public byte[] @fixed(int len) => Fixed(len);
    public string str(int max) => Str(max);
    public string lstr(int max) => LStr(max);
    public int remaining() => Remaining();
    public void requireEnd() => RequireEnd();
}
