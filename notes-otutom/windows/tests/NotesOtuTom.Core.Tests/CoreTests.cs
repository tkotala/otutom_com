using System.Security.Cryptography;
using System.Text;
using NotesOtuTom.Core;
using Xunit;

namespace NotesOtuTom.Core.Tests;

public class CoreTests
{
    [Fact]
    public void BufOut_BufIn_Utf8_Vectors()
    {
        // Vzor z tests/CoreTest.java; String.Length je počet UTF-16 unitů jako v Javě.
        var cz = new StringBuilder();
        while (cz.Length < Protocol.MaxText)
            cz.Append("žluťoučký kůň 😀 ");
        string longText = cz.ToString().Substring(0, Protocol.MaxText - 1);

        Assert.Equal(7999, longText.Length);
        Assert.Equal(11763, Crypto.Utf8(longText).Length);
        Assert.True(longText.EndsWith("žluťoučký", StringComparison.Ordinal));

        string longName =
            "Příliš žluťoučký kůň úpěl ďábelské ódy – název souboru s diakritikou " +
            "a ještě delším popisem, který má víc než dvě stě bajtů v kódování UTF-8, šťastně.";
        Assert.Equal(150, longName.Length);
        Assert.Equal(185, Crypto.Utf8(longName).Length);
        Assert.Equal(
            "50c599c3ad6c69c5a120c5be6c75c5a56f75c48d6bc3bd206bc5afc58820c3ba70c49b6c20c48fc3a162656c736bc3a920c3b3647920e28093206ec3a17a657620736f75626f72752073206469616b726974696b6f752061206a65c5a174c49b2064656cc5a1c3ad6d20706f706973656d2c206b746572c3bd206dc3a12076c3ad63206e65c5be206476c49b207374c49b2062616a74c5af2076206bc3b3646f76c3a16ec3ad205554462d382c20c5a1c5a56173746ec49b2e",
            Crypto.Hex(Crypto.Utf8(longName)));

        byte[] encoded = new BufOut(0)
            .LStr(longText, Protocol.MaxText)
            .Str(longName, Protocol.MaxFileName)
            .Str("😀😀😀", 5)
            .Finish();

        Assert.Equal((byte)0, encoded[0]);
        var input = new BufIn(encoded[1..]);
        string gotText = input.LStr(Protocol.MaxText);
        string gotName = input.Str(Protocol.MaxFileName);
        string gotEmoji = input.Str(5);
        input.RequireEnd();

        Assert.Equal(longText, gotText);
        Assert.True(longName.StartsWith(gotName, StringComparison.Ordinal));
        Assert.Equal(longName, gotName);
        Assert.True(Crypto.Utf8(gotName).Length <= Protocol.MaxFileName);
        Assert.Equal("😀", gotEmoji);

        byte[] emoji = new BufOut(0).Str("😀😀😀", 5).Finish();
        Assert.Equal(new byte[] { 0x00, 0x04, 0xF0, 0x9F, 0x98, 0x80 }, emoji);

        // lstr může v Javě rozříznout surrogate pár; osamocený surrogate se kóduje jako '?'.
        byte[] split = new BufOut(0).LStr("😀", 1).Finish();
        Assert.Equal(new byte[] { 0x00, 0x00, 0x00, 0x00, 0x01, 0x3F }, split);
    }

    [Fact]
    public void Binary_Buffer_Vector()
    {
        byte[] random = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();
        byte[] raw = new BufOut(Protocol.Text)
            .U16(7)
            .Bytes(random)
            .I64(123)
            .Str("žluťoučký kůň", 100)
            .LStr("dlouhý text", 100)
            .Finish();

        Assert.Equal(67, raw.Length);
        Assert.Equal(
            "1e000700000010" +
            "000102030405060708090a0b0c0d0e0f" +
            "000000000000007b" +
            "13" +
            "c5be6c75c5a56f75c48d6bc3bd206bc5afc588" +
            "0000000c" +
            "646c6f7568c3bd2074657874",
            Crypto.Hex(raw));

        Frame frame = Wire.Parse(raw);
        Assert.Equal(Protocol.Text, frame.Type);
        Assert.Equal(66, frame.Payload.Length);

        var input = new BufIn(frame.Payload);
        Assert.Equal(7, input.U16());
        Assert.Equal(random, input.Bytes(16));
        Assert.Equal(123L, input.I64());
        Assert.Equal("žluťoučký kůň", input.Str(100));
        Assert.Equal("dlouhý text", input.LStr(100));
        Assert.Equal(0, input.Remaining());
        input.RequireEnd();
    }

    [Fact]
    public void BufOut_BufIn_Integer_RoundTrip_And_Limits()
    {
        byte[] raw = new BufOut(300)
            .U8(0x1FF)
            .U16(0xABCD)
            .I32(-2)
            .I64(-3)
            .Raw(new byte[] { 0xDE, 0xAD })
            .Bytes(null)
            .Finish();

        Assert.Equal((byte)0x2C, raw[0]); // nízkých 8 bitů typu 300
        var input = new BufIn(raw[1..]);
        Assert.Equal(0xFF, input.U8());
        Assert.Equal(0xABCD, input.U16());
        Assert.Equal(-2, input.I32());
        Assert.Equal(-3L, input.I64());
        Assert.Equal(new byte[] { 0xDE, 0xAD }, input.Fixed(2));
        Assert.Equal(0, input.I32()); // Bytes(null) = i32 délka 0
        input.RequireEnd();

        var fixedInput = new BufIn(new byte[] { 0x01, 0x02 });
        Assert.Equal(new byte[] { 0x01, 0x02 }, fixedInput.Fixed(2));
        fixedInput.RequireEnd();

        Assert.Throws<IOException>(() => new BufIn(new byte[] { 1 }).RequireEnd());
        Assert.Throws<IOException>(() => new BufIn(new byte[] { 0x00, 0x00, 0x00, 0x05, 1, 2, 3, 4, 5 }).Bytes(4));
        Assert.Throws<IOException>(() => new BufIn(new byte[] { 5, 1, 2, 3, 4, 5 }).Str(4));
        Assert.Throws<IOException>(() => new BufIn(new byte[] { 0, 0, 0, 13, 1 }).LStr(4));
        Assert.Throws<EndOfStreamException>(() => new BufIn(new byte[] { 1, 2 }).Bytes(10));
        Assert.Throws<EndOfStreamException>(() => new BufIn(new byte[] { 0x12 }).U16());
    }

    [Fact]
    public void Hello_RoundTrip_And_Validation()
    {
        using var key = Crypto.GenerateKeyPair();
        byte[] pub = Crypto.EncodePublic(key);
        byte[] nonce = Crypto.Random(16);
        var hello = new Hello(pub, "Telefon A", 47821, nonce, Protocol.FlagLan);

        byte[] raw = hello.Encode();
        Assert.Equal((byte)Protocol.Hello, raw[0]);
        Assert.Equal((byte)0, raw[1]);
        Assert.Equal((byte)1, raw[2]);

        Frame frame = Wire.Parse(raw);
        Assert.Equal(Protocol.Hello, frame.Type);
        Hello decoded = Hello.Decode(frame);
        Assert.Equal(pub, decoded.Pub);
        Assert.Equal("Telefon A", decoded.Name);
        Assert.Equal(47821, decoded.TcpPort);
        Assert.Equal(nonce, decoded.Nonce);
        Assert.Equal(Protocol.FlagLan, decoded.Flags);

        // Port mimo 0..65535 se normalizuje na 0.
        Hello highPort = new Hello(pub, "X", 70000, nonce, 0);
        Assert.Equal(0, Hello.Decode(Wire.Parse(highPort.Encode())).TcpPort);
        Hello negativePort = new Hello(pub, "X", -5, nonce, 0);
        Assert.Equal(0, Hello.Decode(Wire.Parse(negativePort.Encode())).TcpPort);

        // Dekodér připouští nonce kratší než 16 bajtů (bytes(16) je jen maximum).
        Hello shortNonce = new Hello(pub, "X", 1, new byte[] { 1, 2, 3 }, Protocol.FlagBt);
        Hello shortDecoded = Hello.Decode(Wire.Parse(shortNonce.Encode()));
        Assert.Equal(new byte[] { 1, 2, 3 }, shortDecoded.Nonce);
        Assert.Equal(Protocol.FlagBt, shortDecoded.Flags);

        // Trailing bajty v HELLO jsou odmítnuty.
        byte[] trailing = new byte[raw.Length + 1];
        Buffer.BlockCopy(raw, 0, trailing, 0, raw.Length);
        Assert.Throws<IOException>(() => Hello.Decode(Wire.Parse(trailing)));

        // Špatná verze, špatný typ rámce.
        byte[] badVersion = (byte[])raw.Clone();
        badVersion[2] = 2;
        Assert.Throws<IOException>(() => Hello.Decode(Wire.Parse(badVersion)));
        Assert.Throws<IOException>(() => Hello.Decode(new Frame(Protocol.Ping, frame.Payload)));

        // Neplatný bod na křivce (0,0) se odmítne.
        byte[] offCurve = new byte[Crypto.PubLen];
        offCurve[0] = 0x04;
        Hello badHello = new Hello(offCurve, "X", 1, nonce, 0);
        Assert.Throws<ArgumentException>(() => Hello.Decode(Wire.Parse(badHello.Encode())));
    }

    [Fact]
    public void Hkdf_Rfc5869_Case1()
    {
        byte[] ikm = Enumerable.Repeat((byte)0x0B, 22).ToArray();
        byte[] salt = Crypto.Unhex("000102030405060708090a0b0c");
        byte[] info = Crypto.Unhex("f0f1f2f3f4f5f6f7f8f9");

        Assert.Equal(
            "077709362c2e32df0ddc3f0dc47bba6390b6c73bb50f9c3122ec844ad7c2b3e5",
            Crypto.Hex(Crypto.Hmac(salt, ikm)));

        byte[] okm = Crypto.Hkdf(ikm, salt, info);
        Assert.Equal(32, okm.Length);
        Assert.Equal(
            "3cb25f25faacd57a90434f64d0362f2a2d2d0a90cf1a5a4c5db02d56ecc4c5bf",
            Crypto.Hex(okm));

        // null, prázdný a 32nulový salt jsou podle Java Crypto.hkdf stejné.
        byte[] nullSalt = Crypto.Hkdf(ikm, null, info);
        byte[] emptySalt = Crypto.Hkdf(ikm, Array.Empty<byte>(), info);
        byte[] zeroSalt = Crypto.Hkdf(ikm, new byte[32], info);
        Assert.Equal(nullSalt, emptySalt);
        Assert.Equal(emptySalt, zeroSalt);
    }

    [Fact]
    public void Crypto_Helpers_And_Key_Encoding()
    {
        using var a = Crypto.GenerateKeyPair();
        using var b = Crypto.GenerateKeyPair();
        byte[] ap = Crypto.EncodePublic(a);
        byte[] bp = Crypto.EncodePublic(b);

        Assert.Equal(Crypto.PubLen, ap.Length);
        Assert.Equal(Crypto.PubLen, bp.Length);
        Assert.Equal((byte)0x04, ap[0]);

        using var apDecoded = Crypto.DecodePublic(ap);
        Assert.Equal(ap, Crypto.EncodePublic(apDecoded));

        string id = Crypto.PeerId(ap);
        Assert.Equal(32, id.Length);
        Assert.Equal(id.ToLowerInvariant(), id);
        Assert.Equal(id, Crypto.Hex(Crypto.Sha256(ap)[..Crypto.IdLen]));

        string fingerprint = Crypto.Fingerprint(ap);
        Assert.Equal(71, fingerprint.Length);
        string[] groups = fingerprint.Split(' ');
        Assert.Equal(8, groups.Length);
        Assert.All(groups, group => Assert.Equal(8, group.Length));
        Assert.Equal(fingerprint.ToUpperInvariant(), fingerprint);

        // PKCS#8 export/import soukromého klíče.
        byte[] pkcs8 = Crypto.ExportPrivate(a);
        using var imported = Crypto.ImportPrivate(pkcs8);
        Assert.Equal(ap, Crypto.EncodePublic(imported));
        using var decodedPrivate = Crypto.DecodePrivate(pkcs8);
        Assert.Equal(ap, Crypto.EncodePublic(decodedPrivate));

        byte[] data = Crypto.Utf8("test");
        byte[] signature = Crypto.Sign(a, data);
        Assert.True(Crypto.Verify(imported, data, signature));

        // Neplatné veřejné klíče.
        Assert.Throws<ArgumentException>(() => Crypto.DecodePublic((byte[]?)null));
        Assert.Throws<ArgumentException>(() => Crypto.DecodePublic(new byte[64]));
        Assert.Throws<ArgumentException>(() => Crypto.DecodePublic(new byte[65]));
        byte[] offCurve = new byte[65];
        offCurve[0] = 0x04;
        Assert.Throws<ArgumentException>(() => Crypto.DecodePublic(offCurve));

        // Hex.
        Assert.Equal("000fa5ff", Crypto.Hex(new byte[] { 0x00, 0x0F, 0xA5, 0xFF }));
        Assert.Equal(new byte[] { 0x00, 0x0F, 0xA5, 0xFF }, Crypto.Unhex("000FA5FF"));
        Assert.Throws<ArgumentException>(() => Crypto.Unhex("abc"));
        Assert.Throws<ArgumentException>(() => Crypto.Unhex("zz"));
        Assert.Throws<ArgumentException>(() => Crypto.Unhex((string?)null));

        // URL-safe Base64 bez paddingu.
        Assert.Equal("-_8", Crypto.B64(new byte[] { 0xFB, 0xFF }));
        Assert.Equal(new byte[] { 0xFB, 0xFF }, Crypto.Unb64("-_8"));
        Assert.Equal(new byte[] { 0xFB, 0xFF }, Crypto.Unb64("-_8="));
        Assert.Empty(Crypto.Unb64(""));
        byte[] randomBytes = Crypto.Random(37);
        Assert.Equal(randomBytes, Crypto.Unb64(Crypto.B64(randomBytes)));
        Assert.Throws<ArgumentException>(() => Crypto.Unb64("ab+/"));

        // Same.
        Assert.True(Crypto.Same(new byte[] { 1, 2, 3 }, new byte[] { 1, 2, 3 }));
        Assert.False(Crypto.Same(new byte[] { 1, 2, 3 }, new byte[] { 1, 2, 4 }));
        Assert.False(Crypto.Same(new byte[] { 1, 2 }, new byte[] { 1, 2, 3 }));

        // Utf8.
        Assert.Empty(Crypto.Utf8((string?)null));
        Assert.Empty(Crypto.Utf8(Array.Empty<byte>()));
        Assert.Equal("Ahoj světe! 🔥", Crypto.Utf8(Crypto.Utf8("Ahoj světe! 🔥")));
        Assert.Equal("?", Crypto.Utf8(Crypto.Utf8("\uD83D"))); // osamocený high surrogate → '?'
    }

    [Fact]
    public void Crypto_Ecdh_Hkdf_AesGcm_Sign()
    {
        using var a = Crypto.GenerateKeyPair();
        using var b = Crypto.GenerateKeyPair();
        byte[] ap = Crypto.EncodePublic(a);
        byte[] bp = Crypto.EncodePublic(b);
        using var aPub = Crypto.DecodePublic(ap);
        using var bPub = Crypto.DecodePublic(bp);

        byte[] sa = Crypto.SharedSecret(a, bPub);
        byte[] sb = Crypto.SharedSecret(b, aPub);
        Assert.Equal(Crypto.KeyLen, sa.Length);
        Assert.Equal(sa, sb);

        // ECDiffieHellman varianta + veřejný klíč dekódovaný jako ECDsa.
        using var aEcdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        using var bEcdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        byte[] apE = Crypto.EncodePublic(aEcdh);
        byte[] bpE = Crypto.EncodePublic(bEcdh);
        using var apEPub = Crypto.DecodePublic(apE);
        using var bpEPub = Crypto.DecodePublic(bpE);
        byte[] saE = Crypto.SharedSecret(aEcdh, bpEPub);
        byte[] sbE = Crypto.SharedSecret(bEcdh, apEPub);
        Assert.Equal(Crypto.KeyLen, saE.Length);
        Assert.Equal(saE, sbE);

        // Stejný privátní klíč exportovaný do PKCS#8 jde načíst i jako ECDH.
        byte[] pkcs8 = Crypto.ExportPrivate(a);
        using var aEcdhImported = Crypto.ImportPrivateEcdh(pkcs8);
        Assert.Equal(sa, Crypto.SharedSecret(aEcdhImported, bPub));

        byte[] salt = Crypto.Random(16);
        byte[] k1 = Crypto.Hkdf(sa, salt, Crypto.Utf8("info"));
        byte[] k2 = Crypto.Hkdf(sb, salt, Crypto.Utf8("info"));
        Assert.Equal(Crypto.KeyLen, k1.Length);
        Assert.Equal(k1, k2);

        byte[] nonce = Crypto.Random(Crypto.NonceLen);
        byte[] plain = Crypto.Utf8("Ahoj světe! 🔥");
        byte[] cipherText = Crypto.AesGcmEncrypt(k1, nonce, new byte[] { 1 }, plain);
        Assert.Equal(plain.Length + Crypto.TagLen, cipherText.Length);
        Assert.Equal(plain, Crypto.AesGcmDecrypt(k2, nonce, new byte[] { 1 }, cipherText));

        // Prázdné AAD se chová stejně jako null.
        byte[] noAad = Crypto.AesGcmEncrypt(k1, nonce, null, plain);
        Assert.Equal(plain, Crypto.AesGcmDecrypt(k1, nonce, Array.Empty<byte>(), noAad));

        byte[] bad = (byte[])cipherText.Clone();
        bad[0] ^= 1;
        Assert.ThrowsAny<Exception>(() => Crypto.AesGcmDecrypt(k2, nonce, new byte[] { 1 }, bad));

        byte[] signature = Crypto.Sign(a, plain);
        Assert.NotEmpty(signature);
        Assert.Equal((byte)0x30, signature[0]); // ASN.1 DER SEQUENCE
        Assert.True(Crypto.Verify(a, plain, signature));
        Assert.False(Crypto.Verify(b, plain, signature));
        Assert.False(Crypto.Verify(a, Crypto.Utf8("jiná zpráva"), signature));
        Assert.False(Crypto.Verify(a, plain, Array.Empty<byte>()));
        Assert.False(Crypto.Verify(a, plain, new byte[] { 1, 2, 3 }));
        Assert.False(Crypto.Verify(a, plain, null));
    }

    [Fact]
    public void DeriveSession_And_Encrypted_Frames_Both_Directions()
    {
        using var a = Crypto.GenerateKeyPair();
        using var b = Crypto.GenerateKeyPair();
        byte[] ap = Crypto.EncodePublic(a);
        byte[] bp = Crypto.EncodePublic(b);
        using var aPub = Crypto.DecodePublic(ap);
        using var bPub = Crypto.DecodePublic(bp);

        string idA = Crypto.PeerId(ap);
        string idB = Crypto.PeerId(bp);
        byte[] sharedA = Crypto.SharedSecret(a, bPub);
        byte[] sharedB = Crypto.SharedSecret(b, aPub);
        byte[] initN = Crypto.Random(16);
        byte[] respN = Crypto.Random(16);

        byte[][] keysA = Session.DeriveSession(sharedA, idA, idB, true, initN, respN);
        byte[][] keysB = Session.DeriveSession(sharedB, idB, idA, false, initN, respN);

        Assert.Equal(2, keysA.Length);
        Assert.Equal(Crypto.KeyLen, keysA[0].Length);
        Assert.Equal(Crypto.KeyLen, keysA[1].Length);
        // A.outKey == B.inKey, A.inKey == B.outKey.
        Assert.Equal(keysA[0], keysB[1]);
        Assert.Equal(keysA[1], keysB[0]);

        // Salt a info přesně podle Wire.deriveSession.
        byte[] salt = Crypto.Sha256(Wire.Concat(initN, respN));
        Assert.Equal(Crypto.Hkdf(sharedA, salt, Crypto.Utf8("vatra/1/" + idA + "/" + idB)), keysA[0]);
        Assert.Equal(Crypto.Hkdf(sharedA, salt, Crypto.Utf8("vatra/1/" + idB + "/" + idA)), keysA[1]);
        // Parametr initiator se v těle nepoužívá.
        Assert.Equal(keysA[0], Session.DeriveSession(sharedA, idA, idB, false, initN, respN)[0]);
        Assert.Equal(keysA[0], Wire.DeriveSession(sharedA, idA, idB, true, initN, respN)[0]);

        byte[] payloadA = Crypto.Utf8("Zpráva z A");
        byte[] payloadB = Crypto.Utf8("Odpověď z B");

        byte[] rawAB = Session.EncryptFrame(keysA[0], Protocol.Text, payloadA);
        Assert.Equal((byte)Protocol.Text, rawAB[0]);
        Assert.Equal(1 + Crypto.NonceLen + payloadA.Length + Crypto.TagLen, rawAB.Length);
        Frame decB = Session.DecryptFrame(keysB[1], rawAB);
        Assert.Equal(Protocol.Text, decB.Type);
        Assert.Equal(payloadA, decB.Payload);

        byte[] rawBA = Session.EncryptFrame(keysB[0], Protocol.Text, payloadB);
        Frame decA = Session.DecryptFrame(keysA[1], rawBA);
        Assert.Equal(Protocol.Text, decA.Type);
        Assert.Equal(payloadB, decA.Payload);

        // Explicitní rozklad nonce + ciphertext + tag.
        byte[] nonceAB = rawAB[1..(1 + Crypto.NonceLen)];
        byte[] ctAB = rawAB[(1 + Crypto.NonceLen)..];
        Assert.Equal(payloadA, Session.DecryptFrame(keysB[1], Protocol.Text, nonceAB, ctAB));

        // Každý rámec má nový náhodný nonce (žádný čítač).
        byte[] rawAB2 = Session.EncryptFrame(keysA[0], Protocol.Text, payloadA);
        Assert.False(rawAB.Skip(1).Take(Crypto.NonceLen)
            .SequenceEqual(rawAB2.Skip(1).Take(Crypto.NonceLen)));

        // AAD = typ rámce: změna typu, ciphertextu či nonce selže.
        byte[] badType = (byte[])rawAB.Clone();
        badType[0] = (byte)Protocol.Ping;
        Assert.Throws<IOException>(() => Session.DecryptFrame(keysB[1], badType));
        byte[] badCt = (byte[])rawAB.Clone();
        badCt[^1] ^= 1;
        Assert.Throws<IOException>(() => Session.DecryptFrame(keysB[1], badCt));
        byte[] badNonce = (byte[])rawAB.Clone();
        badNonce[1] ^= 1;
        Assert.Throws<IOException>(() => Session.DecryptFrame(keysB[1], badNonce));
        Assert.Throws<IOException>(() => Session.DecryptFrame(keysB[1], new byte[28]));

        // Stream: HELLO + šifrovaný PING rámec s i32 BE délkovým prefixem.
        using var helloStream = new MemoryStream();
        var hello = new Hello(ap, "Telefon A", 47821, initN, Protocol.FlagLan);
        Session.WriteHello(helloStream, hello);
        helloStream.Position = 0;
        Hello decodedHello = Session.ReadHello(helloStream);
        Assert.Equal(ap, decodedHello.Pub);
        Assert.Equal("Telefon A", decodedHello.Name);
        Assert.Equal(47821, decodedHello.TcpPort);
        Assert.Equal(initN, decodedHello.Nonce);
        Assert.Equal(Protocol.FlagLan, decodedHello.Flags);

        // Session.ReadHello odmítne rám delší než MAX_HELLO (jen z délkového prefixu).
        using var tooLong = new MemoryStream();
        Wire.WriteInt(tooLong, Wire.MaxHello + 1);
        tooLong.Position = 0;
        Assert.Throws<IOException>(() => Session.ReadHello(tooLong));

        byte[] pingPayload = new BufOut(Protocol.Ping)
            .I64(1_700_000_000_000L)
            .Finish()[1..];
        using var frameStream = new MemoryStream();
        Session.WriteEncryptedFrame(frameStream, keysA[0], Protocol.Ping, pingPayload);
        byte[] wire = frameStream.ToArray();
        int announced = (wire[0] << 24) | (wire[1] << 16) | (wire[2] << 8) | wire[3];
        Assert.Equal(wire.Length - 4, announced);
        frameStream.Position = 0;
        Frame ping = Session.ReadEncryptedFrame(frameStream, keysB[1]);
        Assert.Equal(Protocol.Ping, ping.Type);
        Assert.Equal(pingPayload, ping.Payload);
        Assert.Equal(8, ping.Payload.Length);

        // WriteRaw / ReadRaw limity.
        using var badFrame = new MemoryStream();
        Assert.Throws<IOException>(() => Wire.WriteRaw(badFrame, Array.Empty<byte>()));
        Assert.Throws<IOException>(() => Wire.WriteRaw(badFrame, new byte[Wire.MaxFrame + 1]));
        using var badLen = new MemoryStream(new byte[] { 0, 0, 0, 0 });
        Assert.Throws<IOException>(() => Wire.ReadRaw(badLen, Wire.MaxFrame));
    }
}
