package com.otutom.notes.core;

import java.io.ByteArrayOutputStream;
import java.math.BigInteger;
import java.util.Arrays;

/**
 * SPAKE2 podle RFC 9382, sada P256-SHA256-HKDF-HMAC. Obě strany si heslem
 * ověří druhou stranu, aniž by z přenosu šlo heslo hádat mimo síť.
 * Bez Android API (testuje se na JVM vektory z RFC, viz windows/vectors).
 *
 * Aritmetika je nad BigInteger, tedy ne v konstantním čase. Násobky tajného w
 * se proto počítají jen jednou při založení kanálu (Secret) a v jednotlivých
 * spojeních se násobí už jen jednorázovými čísly x, y.
 */
public final class Spake2 {
    public static final int POINT_LEN = 65;
    public static final int CONFIRM_LEN = 32;

    private static final BigInteger P = hex("ffffffff00000001000000000000000000000000ffffffffffffffffffffffff");
    private static final BigInteger B = hex("5ac635d8aa3a93e7b3ebbd55769886bc651d06b0cc53b0f63bce3c3e27d2604b");
    public static final BigInteger N = hex("ffffffff00000000ffffffffffffffffbce6faada7179e84f3b9cac2fc632551");
    private static final BigInteger THREE = BigInteger.valueOf(3);

    private static final Point G = new Point(
            hex("6b17d1f2e12c4247f8bce6e563a440f277037d812deb33a0f4a13945d898c296"),
            hex("4fe342e2fe1a7f9b8ee7eb4a7c0f9e162bce33576b315ececbb6406837bf51f5"));
    /** Pevné body M a N z RFC 9382 (tabulka 1), rozbalené ze zkráceného tvaru. */
    private static final Point PM = decompress("02886e2f97ace46e55ba9dd7242579f2993b64e16ef3dcab95afd497333d8fa12f");
    private static final Point PN = decompress("03d8bbd6c639c62937b04d997f38c3770719c629d7014d49a24b4f98baa1292b49");

    private Spake2() {}

    /** Tajemství kanálu: w a předpočítané w*M, w*N. */
    public static final class Secret {
        final byte[] w;
        final Point wM;
        final Point wN;

        public Secret(byte[] w32) {
            BigInteger v = new BigInteger(1, w32);
            if (w32.length != 32 || v.signum() == 0 || v.compareTo(N) >= 0) {
                throw new IllegalArgumentException("Neplatné w");
            }
            w = w32.clone();
            wM = mul(PM, v);
            wN = mul(PN, v);
        }
    }

    /** Výsledek: klíč relace Ke a obě potvrzení. */
    public static final class Keys {
        public final byte[] ke;
        public final byte[] confirmA;
        public final byte[] confirmB;

        Keys(byte[] ke, byte[] confirmA, byte[] confirmB) {
            this.ke = ke;
            this.confirmA = confirmA;
            this.confirmB = confirmB;
        }
    }

    /** Náhodné číslo 1..n-1 (32 bajtů). */
    public static byte[] randomScalar() {
        while (true) {
            byte[] b = Crypto.random(32);
            BigInteger v = new BigInteger(1, b);
            if (v.signum() > 0 && v.compareTo(N) < 0) return b;
        }
    }

    /** pA = x*P + w*M (posílá A, ten kdo se připojuje). */
    public static byte[] shareA(Secret s, byte[] x) {
        return encode(add(mul(G, scalar(x)), s.wM));
    }

    /** pB = y*P + w*N (posílá B, ten kdo spojení přijal). */
    public static byte[] shareB(Secret s, byte[] y) {
        return encode(add(mul(G, scalar(y)), s.wN));
    }

    public static Keys finishA(Secret s, byte[] x, byte[] idA, byte[] idB, byte[] pA, byte[] pB, byte[] aad) {
        return derive(s, mul(add(decode(pB), neg(s.wN)), scalar(x)), idA, idB, pA, pB, aad);
    }

    public static Keys finishB(Secret s, byte[] y, byte[] idA, byte[] idB, byte[] pA, byte[] pB, byte[] aad) {
        return derive(s, mul(add(decode(pA), neg(s.wM)), scalar(y)), idA, idB, pA, pB, aad);
    }

    private static Keys derive(Secret s, Point k, byte[] idA, byte[] idB, byte[] pA, byte[] pB, byte[] aad) {
        if (k == null) throw new IllegalArgumentException("Neplatný bod");
        ByteArrayOutputStream tt = new ByteArrayOutputStream(400);
        for (byte[] part : new byte[][]{idA, idB, pA, pB, encode(k), s.w}) {
            for (int i = 0; i < 8; i++) tt.write((int) (((long) part.length) >>> (8 * i)));
            tt.write(part, 0, part.length);
        }
        byte[] transcript = tt.toByteArray();
        byte[] h = Crypto.sha256(transcript);
        byte[] ka = Arrays.copyOfRange(h, 16, 32);
        byte[] kc = Crypto.hkdf(ka, null, Wire.concat(Crypto.utf8("ConfirmationKeys"), aad));
        return new Keys(Arrays.copyOf(h, 16),
                Crypto.hmac(Arrays.copyOf(kc, 16), transcript),
                Crypto.hmac(Arrays.copyOfRange(kc, 16, 32), transcript));
    }

    // ---------------------------------------------------------------- křivka P-256

    /** Bod v afinních souřadnicích; null = bod v nekonečnu. */
    static final class Point {
        final BigInteger x;
        final BigInteger y;

        Point(BigInteger x, BigInteger y) {
            this.x = x;
            this.y = y;
        }
    }

    private static BigInteger hex(String s) { return new BigInteger(s, 16); }

    private static BigInteger scalar(byte[] b) {
        BigInteger v = new BigInteger(1, b);
        if (b.length != 32 || v.signum() == 0 || v.compareTo(N) >= 0) {
            throw new IllegalArgumentException("Neplatné číslo");
        }
        return v;
    }

    private static BigInteger rhs(BigInteger x) {
        return x.multiply(x).subtract(THREE).multiply(x).add(B).mod(P);
    }

    private static Point decompress(String s) {
        BigInteger x = hex(s.substring(2));
        BigInteger y = rhs(x).modPow(P.add(BigInteger.ONE).shiftRight(2), P);
        if (y.testBit(0) != s.startsWith("03")) y = P.subtract(y);
        return new Point(x, y);
    }

    static Point decode(byte[] b) {
        if (b == null || b.length != POINT_LEN || b[0] != 4) throw new IllegalArgumentException("Neplatný bod");
        BigInteger x = new BigInteger(1, Arrays.copyOfRange(b, 1, 33));
        BigInteger y = new BigInteger(1, Arrays.copyOfRange(b, 33, 65));
        if (x.compareTo(P) >= 0 || y.compareTo(P) >= 0 || !y.multiply(y).mod(P).equals(rhs(x))) {
            throw new IllegalArgumentException("Neplatný bod");
        }
        return new Point(x, y);
    }

    static byte[] encode(Point p) {
        if (p == null) throw new IllegalArgumentException("Neplatný bod");
        byte[] out = new byte[POINT_LEN];
        out[0] = 4;
        put(p.x, out, 1);
        put(p.y, out, 33);
        return out;
    }

    private static void put(BigInteger v, byte[] out, int off) {
        byte[] b = v.toByteArray();
        int n = Math.min(b.length, 32);
        System.arraycopy(b, b.length - n, out, off + 32 - n, n);
    }

    private static Point neg(Point p) {
        return p == null ? null : new Point(p.x, P.subtract(p.y).mod(P));
    }

    private static Point add(Point a, Point b) {
        if (a == null) return b;
        if (b == null) return a;
        return affine(addMixed(new BigInteger[]{a.x, a.y, BigInteger.ONE}, b));
    }

    private static Point mul(Point p, BigInteger k) {
        if (p == null) return null;
        BigInteger[] r = null;
        for (int i = k.bitLength() - 1; i >= 0; i--) {
            r = dbl(r);
            if (k.testBit(i)) r = addMixed(r, p);
        }
        return affine(r);
    }

    /** Zdvojení v Jacobiho souřadnicích (a = -3). */
    private static BigInteger[] dbl(BigInteger[] p) {
        if (p == null || p[1].signum() == 0) return null;
        BigInteger zz = p[2].multiply(p[2]).mod(P);
        BigInteger yy = p[1].multiply(p[1]).mod(P);
        BigInteger s = p[0].multiply(yy).shiftLeft(2).mod(P);
        BigInteger m = p[0].subtract(zz).multiply(p[0].add(zz)).multiply(THREE).mod(P);
        BigInteger x = m.multiply(m).subtract(s.shiftLeft(1)).mod(P);
        BigInteger y = m.multiply(s.subtract(x)).subtract(yy.multiply(yy).shiftLeft(3)).mod(P);
        return new BigInteger[]{x, y, p[1].multiply(p[2]).shiftLeft(1).mod(P)};
    }

    private static BigInteger[] addMixed(BigInteger[] p, Point q) {
        if (p == null) return new BigInteger[]{q.x, q.y, BigInteger.ONE};
        BigInteger zz = p[2].multiply(p[2]).mod(P);
        BigInteger h = q.x.multiply(zz).subtract(p[0]).mod(P);
        BigInteger r = q.y.multiply(zz).multiply(p[2]).subtract(p[1]).mod(P);
        if (h.signum() == 0) return r.signum() == 0 ? dbl(p) : null;
        BigInteger hh = h.multiply(h).mod(P);
        BigInteger hhh = hh.multiply(h).mod(P);
        BigInteger v = p[0].multiply(hh).mod(P);
        BigInteger x = r.multiply(r).subtract(hhh).subtract(v.shiftLeft(1)).mod(P);
        BigInteger y = r.multiply(v.subtract(x)).subtract(p[1].multiply(hhh)).mod(P);
        return new BigInteger[]{x, y, p[2].multiply(h).mod(P)};
    }

    private static Point affine(BigInteger[] p) {
        if (p == null) return null;
        BigInteger zi = p[2].modInverse(P);
        BigInteger zz = zi.multiply(zi).mod(P);
        return new Point(p[0].multiply(zz).mod(P), p[1].multiply(zz).multiply(zi).mod(P));
    }
}
