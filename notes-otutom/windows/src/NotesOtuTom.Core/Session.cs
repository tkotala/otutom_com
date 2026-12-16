using System.IO;

namespace NotesOtuTom.Core;

/// <summary>
/// Odvození klíčů relace, šifrované rámce a streamové čtení/zápis podle Connection.java.
/// </summary>
public static class Session
{
    /// <summary>Timeout handshake pro ne-socketová spojení (BLE), ms.</summary>
    public const int HandshakeTimeoutMs = 25_000;

    /// <summary>
    /// Odvození klíčů relace: salt = SHA-256(initN || respN),
    /// outKey = HKDF(shared, salt, "vatra/1/localId/peerId"),
    /// inKey  = HKDF(shared, salt, "vatra/1/peerId/localId").
    /// Vrací pole { outKey, inKey }, každý 32 bajtů.
    /// </summary>
    public static byte[][] DeriveSession(
        byte[] shared,
        string localId,
        string peerId,
        bool initiator,
        byte[]? initiatorNonce,
        byte[]? responderNonce)
    {
        ArgumentNullException.ThrowIfNull(shared);
        ArgumentNullException.ThrowIfNull(localId);
        ArgumentNullException.ThrowIfNull(peerId);
        _ = initiator; // v Java Wire.deriveSession se parametr nepoužívá

        byte[] salt = Crypto.Sha256(Wire.Concat(initiatorNonce, responderNonce));
        string outInfo = "vatra/1/" + localId + "/" + peerId;
        string inInfo = "vatra/1/" + peerId + "/" + localId;
        byte[] outKey = Crypto.Hkdf(shared, salt, Crypto.Utf8(outInfo));
        byte[] inKey = Crypto.Hkdf(shared, salt, Crypto.Utf8(inInfo));
        return new[] { outKey, inKey };
    }

    /// <summary>
    /// Zašifruje rámec s čerstvým náhodným 12bajtovým nonce (Connection.java používá
    /// Crypto.random(12) pro každý rámec, žádný čítač nonce neexistuje).
    /// Vrací raw rámec: type (u8) | nonce (12) | ciphertext + tag (16).
    /// </summary>
    public static byte[] EncryptFrame(byte[] key, int type, byte[] payload)
    {
        return EncryptFrame(key, type, payload, Crypto.Random(Crypto.NonceLen));
    }

    /// <summary>Stejné jako výše, ale s explicitně zadaným 12bajtovým nonce (pro testy/vektory).</summary>
    public static byte[] EncryptFrame(byte[] key, int type, byte[] payload, byte[] nonce)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(nonce);
        if (nonce.Length != Crypto.NonceLen)
            throw new ArgumentException("nonce must be 12 bytes", nameof(nonce));

        byte[] aad = new byte[] { (byte)type };
        byte[] cipherText = Crypto.AesGcmEncrypt(key, nonce, aad, payload);
        byte[] raw = new byte[1 + Crypto.NonceLen + cipherText.Length];
        raw[0] = (byte)type;
        Buffer.BlockCopy(nonce, 0, raw, 1, Crypto.NonceLen);
        Buffer.BlockCopy(cipherText, 0, raw, 1 + Crypto.NonceLen, cipherText.Length);
        return raw;
    }

    /// <summary>Dešifruje ciphertext || tag s AAD = jediný bajt typu rámce.</summary>
    public static byte[] DecryptFrame(byte[] key, int type, byte[] nonce, byte[] cipherText)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(nonce);
        ArgumentNullException.ThrowIfNull(cipherText);
        byte[] aad = new byte[] { (byte)type };
        return Crypto.AesGcmDecrypt(key, nonce, aad, cipherText);
    }

    /// <summary>
    /// Rozdělí a dešifruje raw rámec (type | nonce | ct+tag) přesně jako Connection.readLoop:
    /// krátký rámec = IOException("short frame"), chyba dešifrování = IOException("decrypt failed", e).
    /// </summary>
    public static Frame DecryptFrame(byte[] key, byte[] raw)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(raw);
        if (raw.Length < 1 + Crypto.NonceLen + Crypto.TagLen)
            throw new IOException("short frame");

        int type = raw[0];
        byte[] nonce = new byte[Crypto.NonceLen];
        Buffer.BlockCopy(raw, 1, nonce, 0, Crypto.NonceLen);
        byte[] cipherText = new byte[raw.Length - 1 - Crypto.NonceLen];
        Buffer.BlockCopy(raw, 1 + Crypto.NonceLen, cipherText, 0, cipherText.Length);

        byte[] payload;
        try
        {
            payload = Crypto.AesGcmDecrypt(key, nonce, new byte[] { (byte)type }, cipherText);
        }
        catch (Exception e)
        {
            throw new IOException("decrypt failed", e);
        }
        return new Frame(type, payload);
    }

    /// <summary>Přečte raw rámec ze streamu s daným limitem (MAX_FRAME / MAX_HELLO).</summary>
    public static byte[] ReadRaw(Stream input, int max) => Wire.ReadRaw(input, max);

    /// <summary>Zapíše raw rámec do streamu (i32 BE délka, data, flush).</summary>
    public static void WriteRaw(Stream output, byte[] data) => Wire.WriteRaw(output, data);

    /// <summary>Přečte raw rámec ze streamu s výchozím limitem MAX_FRAME.</summary>
    public static byte[] ReadFrame(Stream input, int max = Wire.MaxFrame) => Wire.ReadRaw(input, max);

    /// <summary>Zapíše raw rámec do streamu s limitem MAX_FRAME (řeší Wire.WriteRaw).</summary>
    public static void WriteFrame(Stream output, byte[] data) => Wire.WriteRaw(output, data);

    /// <summary>Přečte a dekóduje nešifrovaný HELLO rámec (limit MAX_HELLO).</summary>
    public static Hello ReadHello(Stream input)
    {
        byte[] raw = Wire.ReadRaw(input, Wire.MaxHello);
        Frame frame = Wire.Parse(raw);
        if (frame.Type != Protocol.Hello)
            throw new IOException("expected hello");
        return Hello.Decode(frame);
    }

    /// <summary>Zapíše nešifrovaný HELLO rámec.</summary>
    public static void WriteHello(Stream output, Hello hello)
    {
        ArgumentNullException.ThrowIfNull(hello);
        Wire.WriteRaw(output, hello.Encode());
    }

    /// <summary>Přečte šifrovaný rámec ze streamu a dešifruje klíčem inKey.</summary>
    public static Frame ReadEncryptedFrame(Stream input, byte[] inKey)
    {
        byte[] raw = Wire.ReadRaw(input, Wire.MaxFrame);
        return DecryptFrame(inKey, raw);
    }

    /// <summary>Zašifruje payload (nový náhodný nonce) a zapíše rámec do streamu.</summary>
    public static void WriteEncryptedFrame(Stream output, byte[] outKey, int type, byte[] payload)
    {
        byte[] raw = EncryptFrame(outKey, type, payload);
        Wire.WriteRaw(output, raw);
    }
}
