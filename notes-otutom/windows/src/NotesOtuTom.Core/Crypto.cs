using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace NotesOtuTom.Core;

/// <summary>
/// Kryptografie Vatra: ECDH P-256, AES-256-GCM, ECDSA P-256, HKDF-SHA256.
/// Bajtově kompatibilní s Android app/java/com/otutom/notes/core/Crypto.java.
/// </summary>
public static class Crypto
{
    public const int PubLen = 65;
    public const int IdLen = 16;
    public const int KeyLen = 32;
    public const int NonceLen = 12;
    public const int TagBits = 128;
    public const int TagLen = TagBits / 8;

    // Parametry křivky P-256 (secp256r1).
    private static readonly BigInteger CurveP = FromHexUnsigned(
        "FFFFFFFF00000001000000000000000000000000FFFFFFFFFFFFFFFFFFFFFFFF");
    private static readonly BigInteger CurveA = CurveP - 3;
    private static readonly BigInteger CurveB = FromHexUnsigned(
        "5AC635D8AA3A93E7B3EBBD55769886BC651D06B0CC53B0F63BCE3C3E27D2604B");

    private static BigInteger FromHexUnsigned(string hex) =>
        new(Convert.FromHexString(hex), isUnsigned: true, isBigEndian: true);

    /// <summary>Vygeneruje nový pár soukromého a veřejného klíče P-256.</summary>
    public static ECDsa GenerateKeyPair() =>
        ECDsa.Create(ECCurve.NamedCurves.nistP256);

    /// <summary>65 bajtů: 0x04 || X (32 B big-endian) || Y (32 B big-endian), uncompressed point.</summary>
    public static byte[] EncodePublic(ECDsa key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return EncodePublic(key.ExportParameters(false));
    }

    /// <summary>Stejné kódování veřejného klíče pro ECDiffieHellman.</summary>
    public static byte[] EncodePublic(ECDiffieHellman key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return EncodePublic(key.ExportParameters(false));
    }

    /// <summary>Kóduje veřejný klíč z ECParameters do 65bajtového nekomprimovaného bodu.</summary>
    public static byte[] EncodePublic(ECParameters parameters)
    {
        byte[]? x = parameters.Q.X;
        byte[]? y = parameters.Q.Y;
        if (x is null || y is null)
            throw new CryptographicException("Chybí veřejný bod klíče");

        byte[] output = new byte[PubLen];
        output[0] = 0x04;
        CopyRight(x, output, 1, 32);
        CopyRight(y, output, 33, 32);
        return output;
    }

    private static void CopyRight(byte[] source, byte[] destination, int offset, int length)
    {
        if (source.Length >= length)
        {
            Buffer.BlockCopy(source, source.Length - length, destination, offset, length);
        }
        else
        {
            Buffer.BlockCopy(source, 0, destination, offset + (length - source.Length), source.Length);
        }
    }

    /// <summary>
    /// Dekóduje 65bajtový nekomprimovaný veřejný klíč P-256 a ověří, že bod leží na křivce.
    /// </summary>
    public static ECDsa DecodePublic(byte[]? enc)
    {
        if (enc is null || enc.Length != PubLen || enc[0] != 0x04)
            throw new ArgumentException("Neplatný veřejný klíč");

        byte[] x = enc[1..33];
        byte[] y = enc[33..65];
        ValidatePointOnCurve(x, y);

        ECParameters parameters = new()
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = x, Y = y }
        };

        ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        try
        {
            key.ImportParameters(parameters);
            return key;
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    private static void ValidatePointOnCurve(byte[] xBytes, byte[] yBytes)
    {
        BigInteger x = new(xBytes, isUnsigned: true, isBigEndian: true);
        BigInteger y = new(yBytes, isUnsigned: true, isBigEndian: true);
        if (x >= CurveP || y >= CurveP)
            throw new ArgumentException("Neplatný veřejný klíč");

        BigInteger left = (y * y) % CurveP;
        BigInteger right = ((((x * x) % CurveP) * x) + CurveA * x + CurveB) % CurveP;
        if (left != right)
            throw new ArgumentException("Neplatný veřejný klíč");
    }

    /// <summary>Načte soukromý klíč z PKCS#8 DER (stejný formát jako Java PKCS8EncodedKeySpec).</summary>
    public static ECDsa ImportPrivate(byte[] pkcs8)
    {
        ArgumentNullException.ThrowIfNull(pkcs8);
        ECDsa key = ECDsa.Create();
        try
        {
            key.ImportPkcs8PrivateKey(pkcs8, out _);
            return key;
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    /// <summary>Alias podle Java Crypto.decodePrivate.</summary>
    public static ECDsa DecodePrivate(byte[] pkcs8) => ImportPrivate(pkcs8);

    /// <summary>Export soukromého klíče do PKCS#8 DER.</summary>
    public static byte[] ExportPrivate(ECDsa key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return key.ExportPkcs8PrivateKey();
    }

    /// <summary>Načte soukromý klíč z PKCS#8 DER pro ECDiffieHellman.</summary>
    public static ECDiffieHellman ImportPrivateEcdh(byte[] pkcs8)
    {
        ArgumentNullException.ThrowIfNull(pkcs8);
        ECDiffieHellman key = ECDiffieHellman.Create();
        try
        {
            key.ImportPkcs8PrivateKey(pkcs8, out _);
            return key;
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    /// <summary>Export soukromého klíče ECDiffieHellman do PKCS#8 DER.</summary>
    public static byte[] ExportPrivate(ECDiffieHellman key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return key.ExportPkcs8PrivateKey();
    }

    /// <summary>SHA-256, výstup 32 bajtů.</summary>
    public static byte[] Sha256(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return SHA256.HashData(data);
    }

    /// <summary>HMAC-SHA256(key, data), výstup 32 bajtů.</summary>
    public static byte[] Hmac(byte[] key, byte[] data)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(data);
        using var mac = new HMACSHA256(key);
        return mac.ComputeHash(data);
    }

    /// <summary>
    /// HKDF-SHA256 přesně jako Java: jednoblokový výstup 32 bajtů,
    /// null/prázdný salt se nahradí 32 nulovými bajty.
    /// </summary>
    public static byte[] Hkdf(byte[] ikm, byte[]? salt, byte[] info)
    {
        ArgumentNullException.ThrowIfNull(ikm);
        ArgumentNullException.ThrowIfNull(info);

        byte[] useSalt = (salt is null || salt.Length == 0) ? new byte[32] : salt;
        byte[] prk = Hmac(useSalt, ikm);
        byte[] t = new byte[info.Length + 1];
        Buffer.BlockCopy(info, 0, t, 0, info.Length);
        t[info.Length] = 0x01;
        return Hmac(prk, t);
    }

    /// <summary>ECDH P-256, výstup je surová 32bajtová big-endian X-souřadnice.</summary>
    public static byte[] SharedSecret(ECDiffieHellman own, ECDiffieHellman peer)
    {
        ArgumentNullException.ThrowIfNull(own);
        ArgumentNullException.ThrowIfNull(peer);
        byte[] raw = own.DeriveRawSecretAgreement(peer.PublicKey);
        return NormalizeSecret(raw);
    }

    public static byte[] SharedSecret(ECDiffieHellman own, ECDsa peer)
    {
        ArgumentNullException.ThrowIfNull(own);
        ArgumentNullException.ThrowIfNull(peer);
        using ECDiffieHellman peerEcdh = ToEcdh(peer, includePrivate: false);
        return SharedSecret(own, peerEcdh);
    }

    public static byte[] SharedSecret(ECDsa own, ECDiffieHellman peer)
    {
        ArgumentNullException.ThrowIfNull(own);
        ArgumentNullException.ThrowIfNull(peer);
        using ECDiffieHellman ownEcdh = ToEcdh(own, includePrivate: true);
        return SharedSecret(ownEcdh, peer);
    }

    public static byte[] SharedSecret(ECDsa own, ECDsa peer)
    {
        ArgumentNullException.ThrowIfNull(own);
        ArgumentNullException.ThrowIfNull(peer);
        using ECDiffieHellman ownEcdh = ToEcdh(own, includePrivate: true);
        using ECDiffieHellman peerEcdh = ToEcdh(peer, includePrivate: false);
        return SharedSecret(ownEcdh, peerEcdh);
    }

    public static byte[] SharedSecret(ECDsa own, byte[] peerPub)
    {
        ArgumentNullException.ThrowIfNull(own);
        using ECDsa peer = DecodePublic(peerPub);
        return SharedSecret(own, peer);
    }

    public static byte[] SharedSecret(ECDiffieHellman own, byte[] peerPub)
    {
        ArgumentNullException.ThrowIfNull(own);
        using ECDsa peer = DecodePublic(peerPub);
        return SharedSecret(own, peer);
    }

    private static ECDiffieHellman ToEcdh(ECDsa key, bool includePrivate)
    {
        ECParameters parameters = key.ExportParameters(includePrivate);
        ECDiffieHellman ecdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        try
        {
            ecdh.ImportParameters(parameters);
            return ecdh;
        }
        catch
        {
            ecdh.Dispose();
            throw;
        }
    }

    private static byte[] NormalizeSecret(byte[] raw)
    {
        if (raw.Length == KeyLen)
            return raw;

        // Java JCE vrací pro P-256 vždy 32 bajtů (big-endian X). Kdyby
        // platformní DeriveRawSecretAgreement vedoucí nuly ořízl, doplníme je.
        byte[] secret = new byte[KeyLen];
        if (raw.Length > KeyLen)
            Buffer.BlockCopy(raw, raw.Length - KeyLen, secret, 0, KeyLen);
        else
            Buffer.BlockCopy(raw, 0, secret, KeyLen - raw.Length, raw.Length);
        return secret;
    }

    /// <summary>AES-256-GCM, vrací ciphertext || 16bajtový tag.</summary>
    public static byte[] AesGcmEncrypt(byte[] key, byte[] nonce, byte[]? aad, byte[] plain)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(nonce);
        ArgumentNullException.ThrowIfNull(plain);

        byte[] output = new byte[plain.Length + TagLen];
        ReadOnlySpan<byte> aadSpan = default;
        if (aad is not null)
            aadSpan = aad;
        using var aes = new AesGcm(key.AsSpan(), TagLen);
        aes.Encrypt(
            nonce,
            plain,
            output.AsSpan(0, plain.Length),
            output.AsSpan(plain.Length, TagLen),
            aadSpan);
        return output;
    }

    /// <summary>AES-256-GCM, očekává ciphertext || 16bajtový tag.</summary>
    public static byte[] AesGcmDecrypt(byte[] key, byte[] nonce, byte[]? aad, byte[] cipherText)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(nonce);
        ArgumentNullException.ThrowIfNull(cipherText);
        if (cipherText.Length < TagLen)
            throw new CryptographicException("Neplatný ciphertext");

        int ctLen = cipherText.Length - TagLen;
        byte[] plain = new byte[ctLen];
        ReadOnlySpan<byte> aadSpan = default;
        if (aad is not null)
            aadSpan = aad;
        using var aes = new AesGcm(key.AsSpan(), TagLen);
        aes.Decrypt(
            nonce,
            cipherText.AsSpan(0, ctLen),
            cipherText.AsSpan(ctLen, TagLen),
            plain,
            aadSpan);
        return plain;
    }

    /// <summary>ECDSA P-256 + SHA-256, výstup ASN.1 DER (jako Java SHA256withECDSA).</summary>
    public static byte[] Sign(ECDsa key, byte[] data)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(data);
        return key.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
    }

    /// <summary>Ověření DER podpisu ECDSA P-256 + SHA-256; chyba či prázdný podpis = false.</summary>
    public static bool Verify(ECDsa key, byte[] data, byte[]? sig)
    {
        if (sig is null || sig.Length == 0)
            return false;
        try
        {
            return key.VerifyData(
                data,
                sig,
                HashAlgorithmName.SHA256,
                DSASignatureFormat.Rfc3279DerSequence);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Kryptografický náhodný výstup dané délky.</summary>
    public static byte[] Random(int len) => RandomNumberGenerator.GetBytes(len);

    /// <summary>Peer ID: malý hex prvních 16 bajtů SHA-256(veřejný klíč), 32 znaků.</summary>
    public static string PeerId(byte[] pub)
    {
        byte[] hash = Sha256(pub);
        return Hex(hash[..IdLen]);
    }

    /// <summary>Fingerprint: velký hex SHA-256(pub) po skupinách 8 znaků oddělených mezerou (71 znaků).</summary>
    public static string Fingerprint(byte[] pub)
    {
        string hashHex = Hex(Sha256(pub)).ToUpperInvariant();
        StringBuilder sb = new(71);
        for (int i = 0; i < hashHex.Length; i += 8)
        {
            if (i > 0)
                sb.Append(' ');
            sb.Append(hashHex, i, Math.Min(8, hashHex.Length - i));
        }
        return sb.ToString();
    }

    /// <summary>Malý hex 0-9a-f, 2 znaky na bajt.</summary>
    public static string Hex(byte[] b)
    {
        ArgumentNullException.ThrowIfNull(b);
        const string digits = "0123456789abcdef";
        char[] output = new char[b.Length * 2];
        for (int i = 0; i < b.Length; i++)
        {
            int value = b[i];
            output[i * 2] = digits[value >> 4];
            output[i * 2 + 1] = digits[value & 0x0F];
        }
        return new string(output);
    }

    /// <summary>Převede hex (malá i velká písmena) na bajty; lichá délka či neplatný znak = ArgumentException("hex").</summary>
    public static byte[] Unhex(string? s)
    {
        if (s is null || (s.Length & 1) != 0)
            throw new ArgumentException("hex");

        byte[] output = new byte[s.Length / 2];
        for (int i = 0; i < output.Length; i++)
        {
            int hi = HexDigit(s[i * 2]);
            int lo = HexDigit(s[i * 2 + 1]);
            if (hi < 0 || lo < 0)
                throw new ArgumentException("hex");
            output[i] = (byte)((hi << 4) | lo);
        }
        return output;
    }

    // Java Character.digit(c, 16) přijímá i Unicode číslice (např. fullwidth) a fullwidth A-F.
    private static int HexDigit(char c)
    {
        if (c >= '0' && c <= '9') return c - '0';
        if (c >= 'a' && c <= 'f') return c - 'a' + 10;
        if (c >= 'A' && c <= 'F') return c - 'A' + 10;
        if (c >= '\uFF21' && c <= '\uFF26') return c - '\uFF21' + 10;
        if (c >= '\uFF41' && c <= '\uFF46') return c - '\uFF41' + 10;
        if (c > 0x7F && char.IsDigit(c))
        {
            int v = (int)char.GetNumericValue(c);
            return v is >= 0 and < 10 ? v : -1;
        }
        return -1;
    }

    /// <summary>URL-safe Base64 bez paddingu (Java Base64.getUrlEncoder().withoutPadding()).</summary>
    public static string B64(byte[] b)
    {
        ArgumentNullException.ThrowIfNull(b);
        return Convert.ToBase64String(b)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    /// <summary>Dekóduje URL-safe Base64 (Java Base64.getUrlDecoder()), přijímá i doplněné '='.</summary>
    public static byte[] Unb64(string? s)
    {
        if (s is null)
            throw new ArgumentNullException(nameof(s));

        int pad = 0;
        while (pad < s.Length && s[s.Length - 1 - pad] == '=')
            pad++;
        if (pad > 2 || (pad > 0 && (s.Length & 3) != 0))
            throw new ArgumentException("base64", nameof(s));

        int dataLen = s.Length - pad;
        if ((dataLen & 3) == 1)
            throw new ArgumentException("base64", nameof(s));

        int fullLen = dataLen + ((4 - (dataLen & 3)) & 3);
        char[] chars = new char[fullLen];
        for (int i = 0; i < dataLen; i++)
        {
            char c = s[i];
            chars[i] = c switch
            {
                '-' => '+',
                '_' => '/',
                >= 'A' and <= 'Z' => c,
                >= 'a' and <= 'z' => c,
                >= '0' and <= '9' => c,
                _ => throw new ArgumentException("base64", nameof(s))
            };
        }
        for (int i = dataLen; i < fullLen; i++)
            chars[i] = '=';

        try
        {
            return Convert.FromBase64String(new string(chars));
        }
        catch (FormatException e)
        {
            throw new ArgumentException("base64", nameof(s), e);
        }
    }

    /// <summary>Porovnání v konstantním čase; různá délka = false.</summary>
    public static bool Same(byte[] a, byte[] b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return CryptographicOperations.FixedTimeEquals(a, b);
    }

    /// <summary>UTF-8 bajty řetězce; null = prázdné pole. Kódování odpovídá Java (osamocený surrogate = '?').</summary>
    public static byte[] Utf8(string? s)
    {
        if (s is null)
            return Array.Empty<byte>();
        return EncodeUtf8Java(s);
    }

    /// <summary>Dekóduje UTF-8 bajty na řetězec (neplatné sekvence → U+FFFD jako Java).</summary>
    public static string Utf8(byte[] b)
    {
        ArgumentNullException.ThrowIfNull(b);
        return DecodeUtf8Java(b);
    }

    private static bool NotCont(int b) => (b & 0xC0) != 0x80;

    /// <summary>
    /// UTF-8 dekódování s nahrazením chyb přesně podle JDK (new String(b, UTF_8)):
    /// stejný počet U+FFFD pro různé typy poškozených sekvencí.
    /// </summary>
    internal static string DecodeUtf8Java(byte[] src)
    {
        const char Repl = '\uFFFD';
        var sb = new StringBuilder(src.Length);
        int sp = 0, sl = src.Length;
        while (sp < sl)
        {
            int b1 = src[sp++];
            if (b1 < 0x80)
            {
                sb.Append((char)b1);
            }
            else if ((b1 >> 5) == 0x6 && (b1 & 0x1E) != 0)
            {
                if (sp < sl)
                {
                    int b2 = src[sp++];
                    if (NotCont(b2)) { sb.Append(Repl); sp--; }
                    else sb.Append((char)(((b1 & 0x1F) << 6) | (b2 & 0x3F)));
                    continue;
                }
                sb.Append(Repl);
                break;
            }
            else if ((b1 >> 4) == 0xE)
            {
                if (sp + 1 < sl)
                {
                    int b2 = src[sp++], b3 = src[sp++];
                    bool bad3 = (b1 == 0xE0 && (b2 & 0xE0) == 0x80) || NotCont(b2) || NotCont(b3);
                    if (bad3)
                    {
                        sb.Append(Repl);
                        sp -= 3;
                        sp += ((b1 == 0xE0 && (b2 & 0xE0) == 0x80) || NotCont(b2)) ? 1 : 2;
                    }
                    else
                    {
                        char c = (char)(((b1 & 0x0F) << 12) | ((b2 & 0x3F) << 6) | (b3 & 0x3F));
                        sb.Append(char.IsSurrogate(c) ? Repl : c);
                    }
                    continue;
                }
                if (sp < sl)
                {
                    int b2 = src[sp];
                    if ((b1 == 0xE0 && (b2 & 0xE0) == 0x80) || NotCont(b2)) { sb.Append(Repl); continue; }
                }
                sb.Append(Repl);
                break;
            }
            else if ((b1 >> 3) == 0x1E)
            {
                if (sp + 2 < sl)
                {
                    int b2 = src[sp++], b3 = src[sp++], b4 = src[sp++];
                    int uc = (((b1 & 0x07) << 18) | ((b2 & 0x3F) << 12) | ((b3 & 0x3F) << 6) | (b4 & 0x3F));
                    if (NotCont(b2) || NotCont(b3) || NotCont(b4) || uc < 0x10000 || uc > 0x10FFFF)
                    {
                        sb.Append(Repl);
                        sp -= 4;
                        int c1 = src[sp++], c2 = src[sp++];
                        int n;
                        if (c1 > 0xF4 || (c1 == 0xF0 && (c2 < 0x90 || c2 > 0xBF))
                            || (c1 == 0xF4 && (c2 & 0xF0) != 0x80) || NotCont(c2)) n = 1;
                        else if (NotCont(src[sp])) n = 2;
                        else n = 3;
                        sp += n - 2;
                    }
                    else
                    {
                        sb.Append(char.ConvertFromUtf32(uc));
                    }
                    continue;
                }
                if (b1 > 0xF4 || (sp < sl && ((b1 == 0xF0 && (src[sp] < 0x90 || src[sp] > 0xBF))
                    || (b1 == 0xF4 && (src[sp] & 0xF0) != 0x80) || NotCont(src[sp]))))
                {
                    sb.Append(Repl);
                    continue;
                }
                sp++;
                if (sp < sl && NotCont(src[sp])) { sb.Append(Repl); continue; }
                sb.Append(Repl);
                break;
            }
            else
            {
                sb.Append(Repl);
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// UTF-8 kódování s chováním Java StandardCharsets.UTF_8: korektní
    /// surrogate pár = 4 bajty, osamocený surrogate = 0x3F ('?').
    /// </summary>
    internal static byte[] EncodeUtf8Java(string s)
    {
        if (s.Length == 0)
            return Array.Empty<byte>();

        byte[] buffer = new byte[s.Length * 3];
        int n = 0;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c < 0x80)
            {
                buffer[n++] = (byte)c;
            }
            else if (c < 0x800)
            {
                buffer[n++] = (byte)(0xC0 | (c >> 6));
                buffer[n++] = (byte)(0x80 | (c & 0x3F));
            }
            else if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
            {
                int cp = char.ConvertToUtf32(c, s[i + 1]);
                i++;
                buffer[n++] = (byte)(0xF0 | (cp >> 18));
                buffer[n++] = (byte)(0x80 | ((cp >> 12) & 0x3F));
                buffer[n++] = (byte)(0x80 | ((cp >> 6) & 0x3F));
                buffer[n++] = (byte)(0x80 | (cp & 0x3F));
            }
            else if (char.IsSurrogate(c))
            {
                buffer[n++] = (byte)'?';
            }
            else
            {
                buffer[n++] = (byte)(0xE0 | (c >> 12));
                buffer[n++] = (byte)(0x80 | ((c >> 6) & 0x3F));
                buffer[n++] = (byte)(0x80 | (c & 0x3F));
            }
        }
        return n == buffer.Length ? buffer : buffer[..n];
    }
}
