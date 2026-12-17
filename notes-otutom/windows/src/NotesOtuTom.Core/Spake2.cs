using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;

namespace NotesOtuTom.Core;

/// <summary>
/// SPAKE2 podle RFC 9382 (P256-SHA256-HKDF-HMAC), protějšek Spake2.java.
/// BigInteger nepočítá v konstantním čase: násobky tajného w se proto počítají
/// jen jednou při založení kanálu, ve spojeních už jen jednorázová x, y.
/// </summary>
public static class Spake2
{
    public const int PointLen = 65;
    public const int ConfirmLen = 32;

    private static readonly BigInteger P = Hex("ffffffff00000001000000000000000000000000ffffffffffffffffffffffff");
    private static readonly BigInteger B = Hex("5ac635d8aa3a93e7b3ebbd55769886bc651d06b0cc53b0f63bce3c3e27d2604b");
    public static readonly BigInteger N = Hex("ffffffff00000000ffffffffffffffffbce6faada7179e84f3b9cac2fc632551");

    private static readonly Point G = new(
        Hex("6b17d1f2e12c4247f8bce6e563a440f277037d812deb33a0f4a13945d898c296"),
        Hex("4fe342e2fe1a7f9b8ee7eb4a7c0f9e162bce33576b315ececbb6406837bf51f5"));
    // Pevné body M a N z RFC 9382 (tabulka 1).
    private static readonly Point PM = Decompress("02886e2f97ace46e55ba9dd7242579f2993b64e16ef3dcab95afd497333d8fa12f");
    private static readonly Point PN = Decompress("03d8bbd6c639c62937b04d997f38c3770719c629d7014d49a24b4f98baa1292b49");

    /// <summary>Tajemství kanálu: w a předpočítané w*M, w*N.</summary>
    public sealed class Secret
    {
        internal readonly byte[] W;
        internal readonly Point WM;
        internal readonly Point WN;

        public Secret(byte[] w32)
        {
            BigInteger v = Scalar(w32);
            W = (byte[])w32.Clone();
            WM = Mul(PM, v)!;
            WN = Mul(PN, v)!;
        }
    }

    /// <summary>Klíč relace Ke a obě potvrzení.</summary>
    public sealed record Keys(byte[] Ke, byte[] ConfirmA, byte[] ConfirmB);

    /// <summary>Náhodné číslo 1..n-1 (32 bajtů).</summary>
    public static byte[] RandomScalar()
    {
        while (true)
        {
            byte[] b = Crypto.Random(32);
            BigInteger v = Num(b);
            if (!v.IsZero && v < N)
                return b;
        }
    }

    /// <summary>pA = x*P + w*M (posílá ten, kdo se připojuje).</summary>
    public static byte[] ShareA(Secret s, byte[] x) => Encode(Add(Mul(G, Scalar(x)), s.WM));

    /// <summary>pB = y*P + w*N (posílá ten, kdo spojení přijal).</summary>
    public static byte[] ShareB(Secret s, byte[] y) => Encode(Add(Mul(G, Scalar(y)), s.WN));

    public static Keys FinishA(Secret s, byte[] x, byte[] idA, byte[] idB, byte[] pA, byte[] pB, byte[] aad) =>
        Derive(s, Mul(Add(Decode(pB), Neg(s.WN)), Scalar(x)), idA, idB, pA, pB, aad);

    public static Keys FinishB(Secret s, byte[] y, byte[] idA, byte[] idB, byte[] pA, byte[] pB, byte[] aad) =>
        Derive(s, Mul(Add(Decode(pA), Neg(s.WM)), Scalar(y)), idA, idB, pA, pB, aad);

    private static Keys Derive(Secret s, Point? k, byte[] idA, byte[] idB, byte[] pA, byte[] pB, byte[] aad)
    {
        using var tt = new MemoryStream(400);
        Span<byte> len = stackalloc byte[8];
        foreach (byte[] part in new[] { idA, idB, pA, pB, Encode(k), s.W })
        {
            BinaryPrimitives.WriteInt64LittleEndian(len, part.Length);
            tt.Write(len);
            tt.Write(part);
        }
        byte[] transcript = tt.ToArray();
        byte[] h = Crypto.Sha256(transcript);
        byte[] kc = Crypto.Hkdf(h[16..], null, Wire.Concat(Crypto.Utf8("ConfirmationKeys"), aad));
        return new Keys(h[..16], Crypto.Hmac(kc[..16], transcript), Crypto.Hmac(kc[16..], transcript));
    }

    // ---------------------------------------------------------------- křivka P-256

    /// <summary>Bod v afinních souřadnicích; null = bod v nekonečnu.</summary>
    internal sealed record Point(BigInteger X, BigInteger Y);

    private readonly record struct Jac(BigInteger X, BigInteger Y, BigInteger Z)
    {
        public bool Infinity => Z.IsZero;
    }

    private static BigInteger Hex(string s) =>
        BigInteger.Parse("0" + s, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

    private static BigInteger Num(ReadOnlySpan<byte> b) => new(b, isUnsigned: true, isBigEndian: true);

    private static BigInteger Mod(BigInteger v)
    {
        BigInteger r = v % P;
        return r.Sign < 0 ? r + P : r;
    }

    private static BigInteger Scalar(byte[] b)
    {
        BigInteger v = Num(b);
        if (b.Length != 32 || v.IsZero || v >= N)
            throw new ArgumentException("Neplatné číslo");
        return v;
    }

    private static BigInteger Rhs(BigInteger x) => Mod((x * x - 3) * x + B);

    private static Point Decompress(string s)
    {
        BigInteger x = Hex(s[2..]);
        BigInteger y = BigInteger.ModPow(Rhs(x), (P + 1) / 4, P);
        if (y.IsEven == s.StartsWith("03", StringComparison.Ordinal))
            y = P - y;
        return new Point(x, y);
    }

    internal static Point Decode(byte[]? b)
    {
        if (b == null || b.Length != PointLen || b[0] != 4)
            throw new ArgumentException("Neplatný bod");
        BigInteger x = Num(b.AsSpan(1, 32));
        BigInteger y = Num(b.AsSpan(33, 32));
        if (x >= P || y >= P || Mod(y * y) != Rhs(x))
            throw new ArgumentException("Neplatný bod");
        return new Point(x, y);
    }

    internal static byte[] Encode(Point? p)
    {
        if (p == null)
            throw new ArgumentException("Neplatný bod");
        byte[] o = new byte[PointLen];
        o[0] = 4;
        To32(p.X).CopyTo(o, 1);
        To32(p.Y).CopyTo(o, 33);
        return o;
    }

    /// <summary>Nezáporné číslo jako 32 bajtů big-endian.</summary>
    internal static byte[] To32(BigInteger v)
    {
        byte[] b = v.ToByteArray(isUnsigned: true, isBigEndian: true);
        byte[] o = new byte[32];
        b.CopyTo(o, 32 - b.Length);
        return o;
    }

    private static Point Neg(Point p) => new(p.X, Mod(-p.Y));

    private static Point? Add(Point? a, Point? b)
    {
        if (a == null) return b;
        if (b == null) return a;
        return Affine(AddMixed(new Jac(a.X, a.Y, BigInteger.One), b));
    }

    private static Point? Mul(Point? p, BigInteger k)
    {
        if (p == null) return null;
        Jac r = default;
        for (int i = (int)k.GetBitLength() - 1; i >= 0; i--)
        {
            r = Dbl(r);
            if (!((k >> i).IsEven))
                r = AddMixed(r, p);
        }
        return Affine(r);
    }

    private static Jac Dbl(Jac p)
    {
        if (p.Infinity || p.Y.IsZero) return default;
        BigInteger zz = Mod(p.Z * p.Z);
        BigInteger yy = Mod(p.Y * p.Y);
        BigInteger s = Mod(4 * p.X * yy);
        BigInteger m = Mod(3 * (p.X - zz) * (p.X + zz));
        BigInteger x = Mod(m * m - 2 * s);
        return new Jac(x, Mod(m * (s - x) - 8 * yy * yy), Mod(2 * p.Y * p.Z));
    }

    private static Jac AddMixed(Jac p, Point q)
    {
        if (p.Infinity) return new Jac(q.X, q.Y, BigInteger.One);
        BigInteger zz = Mod(p.Z * p.Z);
        BigInteger h = Mod(q.X * zz - p.X);
        BigInteger r = Mod(q.Y * zz * p.Z - p.Y);
        if (h.IsZero) return r.IsZero ? Dbl(p) : default;
        BigInteger hh = Mod(h * h);
        BigInteger hhh = Mod(hh * h);
        BigInteger v = Mod(p.X * hh);
        BigInteger x = Mod(r * r - hhh - 2 * v);
        return new Jac(x, Mod(r * (v - x) - p.Y * hhh), Mod(p.Z * h));
    }

    private static Point? Affine(Jac p)
    {
        if (p.Infinity) return null;
        BigInteger zi = BigInteger.ModPow(p.Z, P - 2, P);
        BigInteger zz = Mod(zi * zi);
        return new Point(Mod(p.X * zz), Mod(Mod(p.Y * zz) * zi));
    }
}
