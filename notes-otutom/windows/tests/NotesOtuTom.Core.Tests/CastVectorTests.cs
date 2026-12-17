using System.Text;
using System.Text.Json;
using Xunit;

namespace NotesOtuTom.Core.Tests;

/// <summary>Vysílání/Lite: RFC 9382 a bajtová shoda s Javou (vectors/cast/GenCastVectors.java).</summary>
public class CastVectorTests
{
    private static readonly JsonElement Root =
        JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "cast-vectors.json"))).RootElement;

    private static byte[] H(string s) => Convert.FromHexString(s);
    private static byte[] H(JsonElement e, string name) => H(e.GetProperty(name).GetString()!);
    private static string Hx(byte[] b) => Convert.ToHexString(b).ToLowerInvariant();
    private static Spake2.Secret Secret(string password) => new(Cast.PasswordToW(password));

    [Fact]
    public void Spake2_Matches_Rfc9382()
    {
        string[] lines = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "spake2-rfc9382.txt"))
            .Where(l => l.Length > 0 && l[0] != '#').ToArray();
        Assert.Equal(4, lines.Length);
        foreach (string line in lines)
        {
            string[] f = line.Split(' ');
            byte[] idA = Encoding.ASCII.GetBytes(f[0] == "-" ? "" : f[0]);
            byte[] idB = Encoding.ASCII.GetBytes(f[1] == "-" ? "" : f[1]);
            var s = new Spake2.Secret(H(f[2]));
            byte[] x = H(f[3]), y = H(f[4]), pA = H(f[5]), pB = H(f[6]);
            Assert.Equal(f[5], Hx(Spake2.ShareA(s, x)));
            Assert.Equal(f[6], Hx(Spake2.ShareB(s, y)));
            foreach (var k in new[]
            {
                Spake2.FinishA(s, x, idA, idB, pA, pB, Array.Empty<byte>()),
                Spake2.FinishB(s, y, idA, idB, pA, pB, Array.Empty<byte>()),
            })
            {
                Assert.Equal(f[7], Hx(k.Ke));
                Assert.Equal(f[8], Hx(k.ConfirmA));
                Assert.Equal(f[9], Hx(k.ConfirmB));
            }
        }
    }

    [Fact]
    public void Passwords_Match_Java()
    {
        foreach (var p in Root.GetProperty("passwords").EnumerateArray())
            Assert.Equal(p.GetProperty("w").GetString(), Hx(Cast.PasswordToW(p.GetProperty("password").GetString()!)));
        Assert.True(Cast.PasswordOk("123456"));
        Assert.False(Cast.PasswordOk("12345 "));
        Assert.False(Cast.PasswordOk("🔑🔑🔑"));
    }

    [Fact]
    public void Handshake_And_Frames_Match_Java()
    {
        var all = Root.GetProperty("handshakes").EnumerateArray().ToArray();
        Assert.Equal(2, all.Length);
        Spake2.Secret[] channels = all[0].GetProperty("passwords").EnumerateArray()
            .Select(p => Secret(p.GetString()!)).ToArray();
        foreach (var h in all)
        {
            byte[] idA = H(h, "idA"), idB = H(h, "idB");
            byte[][] ys = h.GetProperty("y").EnumerateArray().Select(e => H(e.GetString()!)).ToArray();
            var client = new Cast.Client(channels[1], idA, h.GetProperty("role").GetInt32(), H(h, "x"));
            Assert.Equal(h.GetProperty("hello").GetString(), Hx(client.HelloMessage()));
            var server = new Cast.Server(channels, idB, client.HelloMessage(), ys);
            Assert.Equal(h.GetProperty("offer").GetString(), Hx(server.OfferMessage));
            Cast.Session a = client.OnOffer(server.OfferMessage)!;
            Assert.Equal(h.GetProperty("confirm").GetString(), Hx(a.ConfirmMessage!));
            Cast.Session b = server.OnConfirm(a.ConfirmMessage!)!;
            Assert.Equal(1, b.Channel);
            string[] ab = h.GetProperty("framesAB").EnumerateArray().Select(e => e.GetString()!).ToArray();
            string[] ba = h.GetProperty("framesBA").EnumerateArray().Select(e => e.GetString()!).ToArray();
            for (int i = 0; i < ab.Length; i++)
            {
                byte[] plain = Encoding.UTF8.GetBytes("zpráva " + i);
                Assert.Equal(ab[i], Hx(a.Seal(plain)));
                Assert.Equal(ba[i], Hx(b.Seal(plain)));
                Assert.Equal(plain, b.Open(H(ab[i])));
                Assert.Equal(plain, a.Open(H(ba[i])));
            }
        }
    }

    [Fact]
    public void Messages_Reencode_To_Same_Bytes_As_Java()
    {
        var seen = new HashSet<string>();
        foreach (var m in Root.GetProperty("messages").EnumerateArray())
        {
            string type = m.GetProperty("type").GetString()!;
            byte[] raw = H(m, "hex");
            seen.Add(type);
            byte[] again = type switch
            {
                "beacon" => Cast.DecodeBeacon(raw) is { } b ? Cast.EncodeBeacon(b.NodeId, b.Port) : Array.Empty<byte>(),
                "info" => Cast.EncodeInfo(Cast.DecodeInfo(raw)),
                "peers" => Cast.EncodePeers(Cast.DecodePeers(raw)),
                "summary" => Cast.EncodeSummary(Cast.DecodeSummary(raw)),
                "item" => Cast.EncodeItem(Cast.DecodeItem(raw)),
                "getFile" => Cast.DecodeGetFile(raw) is var g ? Cast.EncodeGetFile(g.Sha256, g.Offset) : raw,
                "chunk" => Cast.EncodeChunk(Cast.DecodeChunk(raw)),
                "fileError" => Cast.EncodeFileError(Cast.DecodeFileError(raw)),
                _ => throw new InvalidOperationException(type),
            };
            Assert.Equal(Hx(raw), Hx(again));
            // Useknutá ani prodloužená zpráva nesmí projít.
            if (type != "beacon")
            {
                Assert.ThrowsAny<IOException>(() => Decode(type, raw[..^1]));
                Assert.ThrowsAny<IOException>(() => Decode(type, raw.Append((byte)0).ToArray()));
            }
        }
        Assert.Equal(8, seen.Count);
        var info = Cast.DecodeInfo(H(Root.GetProperty("messages").EnumerateArray()
            .First(m => m.GetProperty("type").GetString() == "info"), "hex"));
        Assert.Equal("Tomášův mobil 📱", info.Name);
    }

    private static object Decode(string type, byte[] b) => type switch
    {
        "info" => Cast.DecodeInfo(b),
        "peers" => Cast.DecodePeers(b),
        "summary" => Cast.DecodeSummary(b),
        "item" => Cast.DecodeItem(b),
        "getFile" => Cast.DecodeGetFile(b),
        "chunk" => Cast.DecodeChunk(b),
        _ => Cast.DecodeFileError(b),
    };

    [Fact]
    public void Wrong_Password_Tampering_And_Replay_Are_Rejected()
    {
        Spake2.Secret right = Secret("482913"), other = Secret("482914");
        byte[] idA = Enumerable.Repeat((byte)1, 16).ToArray(), idB = Enumerable.Repeat((byte)2, 16).ToArray();

        var client = new Cast.Client(right, idA, Cast.RoleNode);
        var wrong = new Cast.Server(new[] { other }, idB, client.HelloMessage());
        Assert.Null(client.OnOffer(wrong.OfferMessage));
        byte[] fake = new BufOut(Cast.Confirm).U8(0).Raw(new byte[32]).Finish();
        Assert.Null(wrong.OnConfirm(fake));

        byte[] bad = client.HelloMessage();
        bad[^1] ^= 1;
        Assert.Throws<IOException>(() => new Cast.Server(new[] { right }, idB, bad));
        byte[] role = client.HelloMessage();
        role[18] = Cast.RoleBrowser;
        Assert.Null(client.OnOffer(new Cast.Server(new[] { right }, idB, role).OfferMessage));
        Assert.Throws<IOException>(() => new Cast.Server(new[] { right }, idA, client.HelloMessage()));

        var server = new Cast.Server(new[] { right }, idB, client.HelloMessage());
        Cast.Session a = client.OnOffer(server.OfferMessage)!;
        Cast.Session b = server.OnConfirm(a.ConfirmMessage!)!;
        byte[] f0 = a.Seal(new byte[] { 1 }), f1 = a.Seal(new byte[] { 2 });
        Assert.ThrowsAny<Exception>(() => b.Open(f1));
        Assert.Equal(new byte[] { 1 }, b.Open(f0));
        Assert.ThrowsAny<Exception>(() => b.Open(f0));
        Assert.ThrowsAny<Exception>(() => a.Open(f1));
    }

    [Fact]
    public void Newer_Compares_Version_Then_Writer_Unsigned()
    {
        byte[] lo = Enumerable.Repeat((byte)0x7F, 16).ToArray(), hi = Enumerable.Repeat((byte)0x80, 16).ToArray();
        Assert.True(Cast.Newer(2, lo, 1, hi));
        Assert.True(Cast.Newer(1, hi, 1, lo));
        Assert.False(Cast.Newer(1, hi, 1, hi));
    }
}
