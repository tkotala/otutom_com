using System.Globalization;
using System.IO;

namespace NotesOtuTom.Core;

// Datové typy pro payloady sestavované přímo v Engine.java.

/// <summary>Dekódovaný payload TEXT (typ 30).</summary>
public sealed class TextData
{
    public string Id { get; set; } = "";
    public string Text { get; set; } = "";
    public string AttachmentId { get; set; } = "";
    public string AttachmentName { get; set; } = "";
    public long AttachmentSize { get; set; }
    public string AttachmentMime { get; set; } = "";
    public long Timestamp { get; set; }
    public string ReplyTo { get; set; } = "";

    public TextData()
    {
    }

    public TextData(string id, string text, string attachmentId, string attachmentName,
        long attachmentSize, string attachmentMime, long timestamp, string replyTo)
    {
        Id = id;
        Text = text;
        AttachmentId = attachmentId;
        AttachmentName = attachmentName;
        AttachmentSize = attachmentSize;
        AttachmentMime = attachmentMime;
        Timestamp = timestamp;
        ReplyTo = replyTo;
    }
}

/// <summary>Dekódovaný payload RECEIPT (typ 32).</summary>
public sealed class ReceiptData
{
    public string Id { get; set; } = "";
    public int Flag { get; set; } = Protocol.FlagLan;

    public ReceiptData()
    {
    }

    public ReceiptData(string id, int flag)
    {
        Id = id;
        Flag = flag;
    }
}

/// <summary>Dekódovaný payload CONTACT_REQUEST (typ 20).</summary>
public sealed class ContactRequestData
{
    public byte[] Token { get; set; } = Array.Empty<byte>();
    public string Name { get; set; } = "";
    public int Port { get; set; }
    public List<string> Addresses { get; set; } = new();

    public ContactRequestData()
    {
    }

    public ContactRequestData(byte[] token, string name, int port, List<string> addresses)
    {
        Token = token;
        Name = name;
        Port = port;
        Addresses = addresses;
    }
}

/// <summary>Dekódovaný payload CONTACT_ACCEPT (typ 21).</summary>
public sealed class ContactAcceptData
{
    public string Name { get; set; } = "";
    public int Port { get; set; }
    public List<string> Addresses { get; set; } = new();

    public ContactAcceptData()
    {
    }

    public ContactAcceptData(string name, int port, List<string> addresses)
    {
        Name = name;
        Port = port;
        Addresses = addresses;
    }
}

/// <summary>Dekódovaný payload APP_INFO (typ 52).</summary>
public sealed class AppInfoData
{
    public string VersionName { get; set; } = "";
    public int VersionCode { get; set; }

    public AppInfoData()
    {
    }

    public AppInfoData(string versionName, int versionCode)
    {
        VersionName = versionName;
        VersionCode = versionCode;
    }
}

/// <summary>Dekódovaný payload FILE_REQUEST (typ 60).</summary>
public sealed class FileRequestData
{
    public string MessageId { get; set; } = "";
    public string AttachmentId { get; set; } = "";

    public FileRequestData()
    {
    }

    public FileRequestData(string messageId, string attachmentId)
    {
        MessageId = messageId;
        AttachmentId = attachmentId;
    }
}

/// <summary>Dekódovaný payload FILE_CHUNK (typ 61).</summary>
public sealed class FileChunkData
{
    public string MessageId { get; set; } = "";
    public int Seq { get; set; }
    public byte[] Chunk { get; set; } = Array.Empty<byte>();

    public FileChunkData()
    {
    }

    public FileChunkData(string messageId, int seq, byte[] chunk)
    {
        MessageId = messageId;
        Seq = seq;
        Chunk = chunk;
    }
}

/// <summary>Dekódovaný payload FILE_END (typ 62).</summary>
public sealed class FileEndData
{
    public string MessageId { get; set; } = "";
    public string Hash { get; set; } = "";

    public FileEndData()
    {
    }

    public FileEndData(string messageId, string hash)
    {
        MessageId = messageId;
        Hash = hash;
    }
}

/// <summary>Dekódovaný payload FILE_ERROR (typ 63).</summary>
public sealed class FileErrorData
{
    public string MessageId { get; set; } = "";
    public string Reason { get; set; } = "";

    public FileErrorData()
    {
    }

    public FileErrorData(string messageId, string reason)
    {
        MessageId = messageId;
        Reason = reason;
    }
}

/// <summary>Dekódovaný payload NOTE_FILE_REQUEST (typ 56).</summary>
public sealed class NoteFileRequestData
{
    public string AttachmentId { get; set; } = "";

    public NoteFileRequestData()
    {
    }

    public NoteFileRequestData(string attachmentId)
    {
        AttachmentId = attachmentId;
    }
}

/// <summary>Dekódovaný payload NOTE_FILE_CHUNK (typ 57).</summary>
public sealed class NoteFileChunkData
{
    public string AttachmentId { get; set; } = "";
    public int Seq { get; set; }
    public byte[] Chunk { get; set; } = Array.Empty<byte>();

    public NoteFileChunkData()
    {
    }

    public NoteFileChunkData(string attachmentId, int seq, byte[] chunk)
    {
        AttachmentId = attachmentId;
        Seq = seq;
        Chunk = chunk;
    }
}

/// <summary>Dekódovaný payload NOTE_FILE_END (typ 58).</summary>
public sealed class NoteFileEndData
{
    public string AttachmentId { get; set; } = "";
    public string Hash { get; set; } = "";

    public NoteFileEndData()
    {
    }

    public NoteFileEndData(string attachmentId, string hash)
    {
        AttachmentId = attachmentId;
        Hash = hash;
    }
}

/// <summary>Dekódovaný payload NOTE_FILE_ERROR (typ 59).</summary>
public sealed class NoteFileErrorData
{
    public string AttachmentId { get; set; } = "";
    public string Reason { get; set; } = "";

    public NoteFileErrorData()
    {
    }

    public NoteFileErrorData(string attachmentId, string reason)
    {
        AttachmentId = attachmentId;
        Reason = reason;
    }
}

/// <summary>Dekódovaný payload PAIR_COMMIT (typ 24).</summary>
public sealed class PairCommitData
{
    public byte[] Commit { get; set; } = Array.Empty<byte>();
    public List<string> Addresses { get; set; } = new();

    public PairCommitData()
    {
    }

    public PairCommitData(byte[] commit, List<string> addresses)
    {
        Commit = commit;
        Addresses = addresses;
    }
}

/// <summary>Dekódovaný payload PAIR_NONCE (typ 25).</summary>
public sealed class PairNonceData
{
    public byte[] Nonce { get; set; } = Array.Empty<byte>();
    public List<string> Addresses { get; set; } = new();

    public PairNonceData()
    {
    }

    public PairNonceData(byte[] nonce, List<string> addresses)
    {
        Nonce = nonce;
        Addresses = addresses;
    }
}

/// <summary>Dekódovaný payload PAIR_REVEAL (typ 26).</summary>
public sealed class PairRevealData
{
    public byte[] Nonce { get; set; } = Array.Empty<byte>();

    public PairRevealData()
    {
    }

    public PairRevealData(byte[] nonce)
    {
        Nonce = nonce;
    }
}

/// <summary>
/// Payloady rámců, které sestavuje přímo Engine.java (TEXT, RECEIPT, kontakty,
/// párování, soubory, APP_INFO). Všechny metody vracejí payload bez typového bajtu.
/// </summary>
public static class Payloads
{
    private static byte[] StripType(BufOut b) => CodecUtil.DropType(b.Finish());

    // ---------------- TEXT = 30 ----------------

    public static byte[] EncodeText(Message message)
    {
        ArgumentNullException.ThrowIfNull(message);
        BufOut b = new BufOut(0).U8(1)
            .Str(message.Id, 64)
            .LStr(message.Text ?? "", Protocol.MaxText)
            .Str(message.AttachmentId ?? "", 64)
            .Str(message.AttachmentName ?? "", Protocol.MaxFileName)
            .I64(message.AttachmentSize)
            .Str(message.AttachmentMime ?? "", 128)
            .I64(message.Timestamp)
            .Str(message.ReplyTo ?? "", 128);
        return StripType(b);
    }

    public static TextData DecodeText(byte[] payload)
    {
        var input = new BufIn(payload);
        int ver = input.U8();
        if (ver != 1)
            throw new IOException("text verze");
        string id = input.Str(64);
        string text = input.LStr(Protocol.MaxText);
        string attId = input.Str(64);
        string attName = input.Str(Protocol.MaxFileName);
        long attSize = input.I64();
        string attMime = input.Str(128);
        long timestamp = input.I64();
        string reply = input.Str(128);
        input.RequireEnd();
        if (!CodecUtil.IsHex32(id))
            throw new IOException("id");
        if (attId.Length != 0 && !CodecUtil.IsHex32(attId))
            throw new IOException("att id");
        if (attSize < 0 || attSize > Protocol.MaxAttachment)
            throw new IOException("att size");
        return new TextData(id, text, attId, attName, attSize, attMime, timestamp, reply);
    }

    // ---------------- RECEIPT = 32 ----------------

    public static byte[] EncodeReceipt(string id, string? transport)
    {
        int flag = string.Equals(transport, "BLE", StringComparison.Ordinal)
            ? Protocol.FlagBt
            : Protocol.FlagLan;
        return EncodeReceipt(id, flag);
    }

    public static byte[] EncodeReceipt(string id, int flag)
    {
        return StripType(new BufOut(0).Str(id, 64).U8(flag));
    }

    public static ReceiptData DecodeReceipt(byte[] payload)
    {
        var input = new BufIn(payload);
        string id = input.Str(64);
        // Starší verze posílaly potvrzení bez cesty; nová ji přidává na konec.
        int flag = input.Remaining() > 0 ? input.U8() : Protocol.FlagLan;
        input.RequireEnd();
        return new ReceiptData(id, flag);
    }

    // ---------------- kontakty a profil ----------------

    public static byte[] EncodeContactRequest(byte[]? token, string? name, int port,
        IEnumerable<string?>? addresses)
    {
        var list = addresses is null ? new List<string?>() : new List<string?>(addresses);
        int n = Math.Min(list.Count, 12);
        BufOut b = new BufOut(0).U8(1)
            .Bytes(token)
            .Str(name ?? "", Protocol.MaxName)
            .I32(port)
            .U8(n);
        for (int i = 0; i < n; i++)
            b.Str(list[i] ?? "", 200);
        return StripType(b);
    }

    public static ContactRequestData DecodeContactRequest(byte[] payload)
    {
        var input = new BufIn(payload);
        int ver = input.U8();
        if (ver != 1)
            throw new IOException("contact request verze");
        byte[] token = input.Bytes(16);
        string name = input.Str(Protocol.MaxName);
        int port = input.I32();
        int n = input.U8();
        var addresses = new List<string>();
        for (int i = 0; i < n && i < 16; i++)
            addresses.Add(input.Str(200));
        input.RequireEnd();
        return new ContactRequestData(token, name, port, addresses);
    }

    public static byte[] EncodeContactAccept(string? name, int port,
        IEnumerable<string?>? addresses)
    {
        var list = addresses is null ? new List<string?>() : new List<string?>(addresses);
        int n = Math.Min(list.Count, 12);
        BufOut b = new BufOut(0).U8(1)
            .Str(name ?? "", Protocol.MaxName)
            .I32(port)
            .U8(n);
        for (int i = 0; i < n; i++)
            b.Str(list[i] ?? "", 200);
        return StripType(b);
    }

    public static ContactAcceptData DecodeContactAccept(byte[] payload)
    {
        var input = new BufIn(payload);
        int ver = input.U8();
        if (ver != 1)
            throw new IOException("contact accept verze");
        string name = input.Str(Protocol.MaxName);
        int port = input.I32();
        int n = input.U8();
        var addresses = new List<string>();
        for (int i = 0; i < n && i < 16; i++)
            addresses.Add(input.Str(200));
        input.RequireEnd();
        return new ContactAcceptData(name, port, addresses);
    }

    /// <summary>Payload CONTACT_DECLINE (typ 22): vždy jediný bajt 0x01.</summary>
    public static byte[] EncodeContactDecline() => new byte[] { 1 };

    /// <summary>Payload CONTACT_REMOVED_FRAME (typ 29): vždy jediný bajt 0x01.</summary>
    public static byte[] EncodeContactRemoved() => new byte[] { 1 };

    public static byte[] EncodeContactRemovedFrame() => new byte[] { 1 };

    public static byte[] EncodeProfile(string? name)
    {
        return StripType(new BufOut(0).U8(1).Str(name ?? "", Protocol.MaxName));
    }

    public static string DecodeProfile(byte[] payload)
    {
        var input = new BufIn(payload);
        int ver = input.U8();
        if (ver != 1)
            throw new IOException("profile verze");
        string name = input.Str(Protocol.MaxName);
        input.RequireEnd();
        return name;
    }

    // ---------------- verze aplikace ----------------

    public static byte[] EncodeAppInfo(string? versionName, int versionCode)
    {
        return StripType(new BufOut(0).U8(1)
            .Str(versionName ?? "", 32)
            .I32(versionCode));
    }

    /// <summary>
    /// Dekóduje APP_INFO; při jiné verzi než 1 vrátí null (stejně jako handler v Engine).
    /// </summary>
    public static AppInfoData? DecodeAppInfo(byte[] payload)
    {
        var input = new BufIn(payload);
        int ver = input.U8();
        if (ver != 1)
            return null;
        string version = input.Str(32);
        int code = input.I32();
        input.RequireEnd();
        return new AppInfoData(version, code);
    }

    // ---------------- soubory příloh zpráv (60-63) ----------------

    public static byte[] EncodeFileRequest(string messageId, string? attachmentId)
    {
        return StripType(new BufOut(0).U8(1)
            .Str(messageId, 64)
            .Str(attachmentId ?? "", 64));
    }

    public static FileRequestData DecodeFileRequest(byte[] payload)
    {
        var input = new BufIn(payload);
        int ver = input.U8();
        if (ver != 1)
            throw new IOException("file request verze");
        string mid = input.Str(64);
        string attId = input.Str(64);
        input.RequireEnd();
        return new FileRequestData(mid, attId);
    }

    public static byte[] EncodeFileChunk(string messageId, int seq, byte[] chunk)
    {
        return StripType(new BufOut(0)
            .Str(messageId, 64)
            .I32(seq)
            .Bytes(chunk));
    }

    public static FileChunkData DecodeFileChunk(byte[] payload)
    {
        var input = new BufIn(payload);
        string mid = input.Str(64);
        int seq = input.I32();
        byte[] chunk = input.Bytes(Protocol.FileChunkSize + 1024);
        input.RequireEnd();
        return new FileChunkData(mid, seq, chunk);
    }

    public static byte[] EncodeFileEnd(string messageId, string hash)
    {
        return StripType(new BufOut(0)
            .Str(messageId, 64)
            .Str(hash, 128));
    }

    public static FileEndData DecodeFileEnd(byte[] payload)
    {
        var input = new BufIn(payload);
        string mid = input.Str(64);
        string hash = input.Str(128);
        input.RequireEnd();
        return new FileEndData(mid, hash);
    }

    public static byte[] EncodeFileError(string? messageId, string reason)
    {
        return StripType(new BufOut(0)
            .Str(messageId ?? "", 64)
            .Str(reason, 128));
    }

    /// <summary>Handler FILE_ERROR čte jen dvě pole; trailing bajty jsou přijaty.</summary>
    public static FileErrorData DecodeFileError(byte[] payload)
    {
        var input = new BufIn(payload);
        string mid = input.Str(64);
        string reason = input.Str(128);
        return new FileErrorData(mid, reason);
    }

    // ---------------- soubory poznámek (56-59) ----------------

    public static byte[] EncodeNoteFileRequest(string attachmentId)
    {
        return StripType(new BufOut(0).U8(1).Str(attachmentId, 64));
    }

    public static NoteFileRequestData DecodeNoteFileRequest(byte[] payload)
    {
        var input = new BufIn(payload);
        int ver = input.U8();
        if (ver != 1)
            throw new IOException("note file request");
        string attId = input.Str(64);
        input.RequireEnd();
        if (!CodecUtil.IsHex32(attId))
            throw new IOException("att id");
        return new NoteFileRequestData(attId);
    }

    public static byte[] EncodeNoteFileChunk(string attachmentId, int seq, byte[] chunk)
    {
        return StripType(new BufOut(0)
            .Str(attachmentId, 64)
            .I32(seq)
            .Bytes(chunk));
    }

    public static NoteFileChunkData DecodeNoteFileChunk(byte[] payload)
    {
        var input = new BufIn(payload);
        string attId = input.Str(64);
        int seq = input.I32();
        byte[] chunk = input.Bytes(Protocol.FileChunkSize + 1024);
        input.RequireEnd();
        if (!CodecUtil.IsHex32(attId))
            throw new IOException("att id");
        return new NoteFileChunkData(attId, seq, chunk);
    }

    public static byte[] EncodeNoteFileEnd(string attachmentId, string hash)
    {
        return StripType(new BufOut(0)
            .Str(attachmentId, 64)
            .Str(hash, 128));
    }

    public static NoteFileEndData DecodeNoteFileEnd(byte[] payload)
    {
        var input = new BufIn(payload);
        string attId = input.Str(64);
        string hash = input.Str(128);
        input.RequireEnd();
        return new NoteFileEndData(attId, hash);
    }

    public static byte[] EncodeNoteFileError(string? attachmentId, string reason)
    {
        return StripType(new BufOut(0)
            .Str(attachmentId ?? "", 64)
            .Str(reason, 128));
    }

    public static NoteFileErrorData DecodeNoteFileError(byte[] payload)
    {
        var input = new BufIn(payload);
        string attId = input.Str(64);
        string reason = input.Str(128);
        input.RequireEnd();
        return new NoteFileErrorData(attId, reason);
    }

    // ---------------- párování (24-28) ----------------

    public static byte[] EncodePairCommit(byte[] commit, IEnumerable<string?>? addresses = null)
    {
        ArgumentNullException.ThrowIfNull(commit);
        BufOut b = new BufOut(0).U8(1).Bytes(commit);
        WriteAddresses(b, addresses);
        return StripType(b);
    }

    public static byte[] EncodePairNonce(byte[] nonce, IEnumerable<string?>? addresses = null)
    {
        ArgumentNullException.ThrowIfNull(nonce);
        BufOut b = new BufOut(0).U8(1).Bytes(nonce);
        WriteAddresses(b, addresses);
        return StripType(b);
    }

    public static byte[] EncodePairReveal(byte[] nonce)
    {
        ArgumentNullException.ThrowIfNull(nonce);
        return StripType(new BufOut(0).U8(1).Bytes(nonce));
    }

    /// <summary>Payload PAIR_CANCEL (typ 27): vždy jediný bajt 0x01.</summary>
    public static byte[] EncodePairCancel() => new byte[] { 1 };

    /// <summary>Payload PAIR_CONFIRM (typ 28): vždy jediný bajt 0x01.</summary>
    public static byte[] EncodePairConfirm() => new byte[] { 1 };

    public static PairCommitData DecodePairCommit(byte[] payload)
    {
        var input = new BufIn(payload);
        if (input.U8() != 1)
            throw new IOException("pair verze");
        byte[] commit = input.Bytes(32);
        if (commit.Length != 32)
            throw new IOException("pair commit");
        List<string> addresses = ReadAddresses(input);
        return new PairCommitData(commit, addresses);
    }

    public static PairNonceData DecodePairNonce(byte[] payload)
    {
        var input = new BufIn(payload);
        if (input.U8() != 1)
            throw new IOException("pair verze");
        byte[] nonce = input.Bytes(32);
        List<string> addresses = ReadAddresses(input);
        // Java handlePairNonce: nonce.length != 32 => rámec se tiše zahodí.
        if (nonce.Length != 32)
            throw new IOException("pair nonce");
        return new PairNonceData(nonce, addresses);
    }

    public static PairRevealData DecodePairReveal(byte[] payload)
    {
        var input = new BufIn(payload);
        if (input.U8() != 1)
            throw new IOException("pair verze");
        byte[] nonce = input.Bytes(32);
        return new PairRevealData(nonce);
    }

    private static void WriteAddresses(BufOut b, IEnumerable<string?>? addresses)
    {
        var list = addresses is null ? new List<string?>() : new List<string?>(addresses);
        int n = Math.Min(list.Count, 12);
        b.U8(n);
        for (int i = 0; i < n; i++)
            b.Str(list[i] ?? "", 200);
    }

    /// <summary>
    /// Tolerantní čtení volitelných adres u párování. Chyby v tailu se spolknou,
    /// duplicity a prázdné adresy se přeskočí (stejně jako Engine.readAddresses).
    /// </summary>
    private static List<string> ReadAddresses(BufIn input)
    {
        var output = new List<string>();
        try
        {
            if (input.Remaining() <= 0)
                return output;
            int n = Math.Min(input.U8(), 12);
            for (int i = 0; i < n; i++)
            {
                string a = CodecUtil.JavaTrim(input.Str(200));
                if (a.Length != 0 && !output.Contains(a))
                    output.Add(a);
            }
        }
        catch
        {
            // Stejně jako Java: poškozený tail adres se ignoruje.
        }
        return output;
    }
}

/// <summary>
/// Koncové odvození ověřovacích kódů párování (Engine.java: PAIR_C, PAIR_S,
/// computeCodes, sixDigits).
/// </summary>
public static class PairCodes
{
    public const string CommitLabel = "NotesOtuTom-pair-commit";
    public const string CodeLabel = "NotesOtuTom-pair-code";

    /// <summary>commit = SHA-256("NotesOtuTom-pair-commit" || pub || nonce).</summary>
    public static byte[] Commit(byte[] pub, byte[] nonce)
    {
        ArgumentNullException.ThrowIfNull(pub);
        ArgumentNullException.ThrowIfNull(nonce);
        return Crypto.Sha256(Wire.Concat(
            Crypto.Utf8(CommitLabel), pub, nonce));
    }

    /// <summary>Ověření závazku v konstantním čase (MessageDigest.isEqual).</summary>
    public static bool VerifyCommit(byte[] pub, byte[] nonce, byte[]? expectedCommit)
    {
        if (expectedCommit is null)
            return false;
        byte[] actual = Commit(pub, nonce);
        return Crypto.Same(actual, expectedCommit);
    }

    /// <summary>h = SHA-256("NotesOtuTom-pair-code" || pubI || pubR || nI || nR).</summary>
    public static byte[] CodeHash(byte[] pubI, byte[] pubR, byte[] nI, byte[] nR)
    {
        ArgumentNullException.ThrowIfNull(pubI);
        ArgumentNullException.ThrowIfNull(pubR);
        ArgumentNullException.ThrowIfNull(nI);
        ArgumentNullException.ThrowIfNull(nR);
        return Crypto.Sha256(Wire.Concat(
            Crypto.Utf8(CodeLabel), pubI, pubR, nI, nR));
    }

    /// <summary>Vrací %06d z unsigned 32-bitového big-endian čísla na offsetu.</summary>
    public static string SixDigits(byte[] h, int off)
    {
        ArgumentNullException.ThrowIfNull(h);
        long v = ((h[off] & 0xFFL) << 24)
            | ((h[off + 1] & 0xFFL) << 16)
            | ((h[off + 2] & 0xFFL) << 8)
            | (h[off + 3] & 0xFFL);
        return (v % 1_000_000L).ToString("D6", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Vypočítá oba kódy. Iniciátor má myCode = codeI, responder myCode = codeR.
    /// </summary>
    public static PairCodesResult Compute(byte[] pubI, byte[] pubR, byte[] nI, byte[] nR,
        bool initiator = true)
    {
        byte[] h = CodeHash(pubI, pubR, nI, nR);
        string codeI = SixDigits(h, 0);
        string codeR = SixDigits(h, 4);
        return new PairCodesResult(codeI, codeR, initiator);
    }
}

/// <summary>Výsledek odvození párovacích kódů.</summary>
public sealed class PairCodesResult
{
    public string CodeI { get; }
    public string CodeR { get; }
    public string MyCode { get; }
    public string PeerCode { get; }
    public bool Initiator { get; }

    public PairCodesResult(string codeI, string codeR, bool initiator)
    {
        CodeI = codeI;
        CodeR = codeR;
        Initiator = initiator;
        MyCode = initiator ? codeI : codeR;
        PeerCode = initiator ? codeR : codeI;
    }
}
