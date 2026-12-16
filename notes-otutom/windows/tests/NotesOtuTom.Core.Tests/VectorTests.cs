using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NotesOtuTom.Core;
using Xunit;

namespace NotesOtuTom.Core.Tests;

/// <summary>Bajtová kompatibilita s Javou: vectors.json vzniká z vectors/GenVectors.java.</summary>
public class VectorTests
{
    private static string SrcFile([CallerFilePath] string p = "") => p;
    private static readonly JsonElement Root = Load();

    private static JsonElement Load()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "vectors.json");
        return JsonDocument.Parse(File.ReadAllText(path)).RootElement;
    }

    private static byte[] H(JsonElement e) => Convert.FromHexString(e.GetString()!);
    private static byte[]? HN(JsonElement e) => e.ValueKind == JsonValueKind.Null ? null : H(e);
    private static string U(JsonElement e)
    {
        var sb = new StringBuilder();
        foreach (var c in e.EnumerateArray()) sb.Append((char)c.GetInt32());
        return sb.ToString();
    }
    private static string Hx(byte[] b) => Convert.ToHexString(b).ToLowerInvariant();

    private static ECDsa PrivDsa(string k) => Crypto.ImportPrivate(H(Root.GetProperty("keys").GetProperty(k).GetProperty("pkcs8")));
    private static ECDiffieHellman PrivDh(string k) => Crypto.ImportPrivateEcdh(H(Root.GetProperty("keys").GetProperty(k).GetProperty("pkcs8")));
    private static byte[] Pub(string k) => H(Root.GetProperty("keys").GetProperty(k).GetProperty("pub"));

    [Fact]
    public void Keys_EncodePublic_PeerId_Fingerprint()
    {
        foreach (var k in Root.GetProperty("keys").EnumerateObject())
        {
            byte[] pub = H(k.Value.GetProperty("pub"));
            using var dsa = PrivDsa(k.Name);
            Assert.Equal(Hx(pub), Hx(Crypto.EncodePublic(dsa)));
            using var dh = PrivDh(k.Name);
            Assert.Equal(Hx(pub), Hx(Crypto.EncodePublic(dh)));
            using var dec = Crypto.DecodePublic(pub);
            Assert.Equal(Hx(pub), Hx(Crypto.EncodePublic(dec)));
            Assert.Equal(k.Value.GetProperty("peerId").GetString(), Crypto.PeerId(pub));
            Assert.Equal(k.Value.GetProperty("fingerprint").GetString(), Crypto.Fingerprint(pub));
        }
    }

    [Fact]
    public void Hkdf_Vectors()
    {
        foreach (var c in Root.GetProperty("hkdf").EnumerateArray())
            Assert.Equal(c.GetProperty("out").GetString(),
                Hx(Crypto.Hkdf(H(c.GetProperty("ikm")), HN(c.GetProperty("salt")), H(c.GetProperty("info")))));
    }

    [Fact]
    public void Ecdh_Vectors()
    {
        foreach (var c in Root.GetProperty("ecdh").EnumerateArray())
        {
            string own = c.GetProperty("own").GetString()!, peer = c.GetProperty("peer").GetString()!;
            byte[] expected = H(c.GetProperty("shared"));
            Assert.Equal(c.GetProperty("len").GetInt32(), expected.Length);
            using var dh = PrivDh(own);
            Assert.Equal(Hx(expected), Hx(Crypto.SharedSecret(dh, Pub(peer))));
            using var dsa = PrivDsa(own);
            Assert.Equal(Hx(expected), Hx(Crypto.SharedSecret(dsa, Pub(peer))));
        }
    }

    [Fact]
    public void DeriveSession_And_Frames()
    {
        var d = Root.GetProperty("deriveSession");
        byte[] shared = H(d.GetProperty("shared"));
        byte[] ni = H(d.GetProperty("nonceInit")), nr = H(d.GetProperty("nonceResp"));
        string idA = d.GetProperty("idA").GetString()!, idB = d.GetProperty("idB").GetString()!;
        var ka = Wire.DeriveSession(shared, idA, idB, true, ni, nr);
        var kb = Wire.DeriveSession(shared, idB, idA, false, ni, nr);
        Assert.Equal(d.GetProperty("A_initiator").GetProperty("out").GetString(), Hx(ka[0]));
        Assert.Equal(d.GetProperty("A_initiator").GetProperty("in").GetString(), Hx(ka[1]));
        Assert.Equal(d.GetProperty("B_responder").GetProperty("out").GetString(), Hx(kb[0]));
        Assert.Equal(d.GetProperty("B_responder").GetProperty("in").GetString(), Hx(kb[1]));
        Assert.Equal(Hx(ka[0]), Hx(kb[1]));

        // shared z ECDH A<->B odpovídá
        using (var a = PrivDh("A"))
            Assert.Equal(Hx(shared), Hx(Crypto.SharedSecret(a, Pub("B"))));

        foreach (var f in Root.GetProperty("frames").EnumerateArray())
        {
            byte[] key = H(f.GetProperty("key")), nonce = H(f.GetProperty("nonce")), payload = H(f.GetProperty("payload"));
            int type = f.GetProperty("type").GetInt32();
            byte[] raw = Session.EncryptFrame(key, type, payload, nonce);
            Assert.Equal(f.GetProperty("raw").GetString(), Hx(raw));
            var ms = new MemoryStream();
            Wire.WriteRaw(ms, raw);
            Assert.Equal(f.GetProperty("wire").GetString(), Hx(ms.ToArray()));
            ms.Position = 0;
            var back = Session.ReadEncryptedFrame(ms, key);
            Assert.Equal(type, back.Type);
            Assert.Equal(Hx(payload), Hx(back.Payload));
        }
    }

    [Fact]
    public void AesGcm_Vectors()
    {
        foreach (var c in Root.GetProperty("gcm").EnumerateArray())
        {
            byte[] key = H(c.GetProperty("key")), nonce = H(c.GetProperty("nonce"));
            byte[]? aad = HN(c.GetProperty("aad"));
            byte[] plain = H(c.GetProperty("plain"));
            byte[] ct = Crypto.AesGcmEncrypt(key, nonce, aad, plain);
            Assert.Equal(c.GetProperty("out").GetString(), Hx(ct));
            Assert.Equal(Hx(plain), Hx(Crypto.AesGcmDecrypt(key, nonce, aad, ct)));
        }
    }

    [Fact]
    public void Hello_Vectors()
    {
        foreach (var c in Root.GetProperty("hello").EnumerateArray())
        {
            var hello = new Hello(H(c.GetProperty("pub")), U(c.GetProperty("nameU")), c.GetProperty("port").GetInt32(),
                H(c.GetProperty("nonce")), c.GetProperty("flags").GetInt32());
            byte[] enc = hello.Encode();
            Assert.Equal(c.GetProperty("encoded").GetString(), Hx(enc));
            var dec = Hello.Decode(Wire.Parse(enc));
            Assert.Equal(U(c.GetProperty("decName")), dec.Name);
            Assert.Equal(c.GetProperty("decPort").GetInt32(), dec.TcpPort);
        }
    }

    [Fact]
    public void BufOut_Vectors()
    {
        foreach (var c in Root.GetProperty("bufout").EnumerateArray())
        {
            var b = new BufOut(c.GetProperty("type").GetInt32());
            foreach (var op in c.GetProperty("ops").EnumerateArray())
            {
                string name = op.GetProperty("op").GetString()!;
                switch (name)
                {
                    case "u8": b.U8(int.Parse(op.GetProperty("v").GetString()!)); break;
                    case "u16": b.U16(int.Parse(op.GetProperty("v").GetString()!)); break;
                    case "i32": b.I32(int.Parse(op.GetProperty("v").GetString()!)); break;
                    case "i64": b.I64(long.Parse(op.GetProperty("v").GetString()!)); break;
                    case "bytes": b.Bytes(HN(op.GetProperty("h"))); break;
                    case "raw": b.Raw(H(op.GetProperty("h"))); break;
                    case "str":
                    case "lstr":
                        var u = op.GetProperty("u");
                        string? s = u.ValueKind == JsonValueKind.Null ? null : U(u);
                        int max = op.GetProperty("max").GetInt32();
                        if (name == "str") b.Str(s, max); else b.LStr(s, max);
                        break;
                    default: throw new InvalidOperationException(name);
                }
            }
            Assert.Equal(c.GetProperty("out").GetString(), Hx(b.Finish()));
            Assert.Equal(c.GetProperty("size").GetInt32(), b.Size());
        }
    }

    [Fact]
    public void Base64_Hex_Utf8_Vectors()
    {
        foreach (var c in Root.GetProperty("b64").EnumerateArray())
        {
            byte[] raw = H(c.GetProperty("raw"));
            Assert.Equal(c.GetProperty("b64").GetString(), Crypto.B64(raw));
            Assert.Equal(Hx(raw), Hx(Crypto.Unb64(c.GetProperty("b64").GetString())));
        }
        foreach (var c in Root.GetProperty("unb64").EnumerateArray())
        {
            string s = c.GetProperty("s").GetString()!;
            if (c.GetProperty("ok").GetBoolean())
                Assert.True(Hx(H(c.GetProperty("raw"))) == Hx(Crypto.Unb64(s)), "unb64 '" + s + "'");
            else
                Assert.True(Throws(() => Crypto.Unb64(s)), "unb64 měl selhat: '" + s + "'");
        }
        foreach (var c in Root.GetProperty("unhex").EnumerateArray())
        {
            string s = c.GetProperty("s").GetString()!;
            if (c.GetProperty("ok").GetBoolean())
                Assert.Equal(Hx(H(c.GetProperty("raw"))), Hx(Crypto.Unhex(s)));
            else
                Assert.True(Throws(() => Crypto.Unhex(s)), "unhex měl selhat: '" + s + "'");
        }
        foreach (var c in Root.GetProperty("utf8").EnumerateArray())
            Assert.Equal(c.GetProperty("bytes").GetString(), Hx(Crypto.Utf8(U(c.GetProperty("u")))));
        foreach (var c in Root.GetProperty("utf8decode").EnumerateArray())
        {
            string got = Crypto.Utf8(H(c.GetProperty("bytes")));
            string exp = U(c.GetProperty("u"));
            Assert.True(exp == got, "utf8decode " + c.GetProperty("bytes").GetString());
        }
    }

    private static bool Throws(Action a)
    {
        try { a(); return false; } catch (ArgumentException) { return true; }
    }

    [Fact]
    public void Signatures_Java_Verified_And_CSharp_Written()
    {
        foreach (var c in Root.GetProperty("signatures").EnumerateArray())
        {
            string k = c.GetProperty("key").GetString()!;
            using var pub = Crypto.DecodePublic(Pub(k));
            byte[] data = H(c.GetProperty("data")), sig = H(c.GetProperty("sig"));
            Assert.True(Crypto.Verify(pub, data, sig));
            byte[] bad = (byte[])data.Clone();
            if (bad.Length > 0) { bad[0] ^= 1; Assert.False(Crypto.Verify(pub, bad, sig)); }
            Assert.False(Crypto.Verify(pub, data, Array.Empty<byte>()));
            Assert.False(Crypto.Verify(pub, data, new byte[] { 1, 2, 3 }));
        }

        // C# podpisy, které ověří Java (vectors/Verify.java přes gen.sh --verify-cs).
        var lines = new List<string>();
        foreach (string k in new[] { "A", "B" })
        {
            using var priv = PrivDsa(k);
            foreach (byte[] data in new[] { Array.Empty<byte>(), Encoding.UTF8.GetBytes("ahoj"), new byte[5000] })
            {
                byte[] sig = Crypto.Sign(priv, data);
                using var pub = Crypto.DecodePublic(Pub(k));
                Assert.True(Crypto.Verify(pub, data, sig));
                lines.Add($"{Hx(Pub(k))} {Hx(data)} {Hx(sig)} true");
                byte[] other = data.Length == 0 ? new byte[] { 1 } : new byte[data.Length + 1];
                lines.Add($"{Hx(Pub(k))} {Hx(other)} {Hx(sig)} false");
            }
        }
        string dir = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(SrcFile())!, "..", "..", "vectors"));
        if (Directory.Exists(dir))
            File.WriteAllLines(Path.Combine(dir, "cs-sigs.txt"), lines);
    }
}
