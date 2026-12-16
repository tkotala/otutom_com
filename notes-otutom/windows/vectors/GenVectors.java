import com.otutom.notes.core.Crypto;
import com.otutom.notes.core.Wire;

import java.io.ByteArrayOutputStream;
import java.math.BigInteger;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.security.interfaces.ECPrivateKey;
import java.security.interfaces.ECPublicKey;
import java.util.ArrayList;
import java.util.List;

/**
 * Generátor testovacích vektorů pro C# port. Pevné vstupy, Java = zdroj pravdy.
 * Použití: java GenVectors vectors.json
 */
public class GenVectors {
    static final BigInteger P = new BigInteger("FFFFFFFF00000001000000000000000000000000FFFFFFFFFFFFFFFFFFFFFFFF", 16);
    static final BigInteger A = P.subtract(BigInteger.valueOf(3));
    static final BigInteger GX = new BigInteger("6B17D1F2E12C4247F8BCE6E563A440F277037D812DEB33A0F4A13945D898C296", 16);
    static final BigInteger GY = new BigInteger("4FE342E2FE1A7F9B8EE7EB4A7C0F9E162BCE33576B315ECECBB6406837BF51F5", 16);

    // ---- minimální aritmetika P-256 (jen pro odvození veřejného klíče ze skalárů) ----
    static BigInteger[] add(BigInteger[] p, BigInteger[] q) {
        if (p == null) return q;
        if (q == null) return p;
        BigInteger l;
        if (p[0].equals(q[0])) {
            if (!p[1].equals(q[1])) return null;
            l = p[0].multiply(p[0]).multiply(BigInteger.valueOf(3)).add(A)
                    .multiply(p[1].shiftLeft(1).modInverse(P)).mod(P);
        } else {
            l = q[1].subtract(p[1]).multiply(q[0].subtract(p[0]).mod(P).modInverse(P)).mod(P);
        }
        BigInteger x = l.multiply(l).subtract(p[0]).subtract(q[0]).mod(P);
        BigInteger y = l.multiply(p[0].subtract(x)).subtract(p[1]).mod(P);
        return new BigInteger[]{x, y};
    }

    static BigInteger[] mul(BigInteger k, BigInteger[] pt) {
        BigInteger[] r = null;
        BigInteger[] a = pt;
        for (int i = 0; i < k.bitLength(); i++) {
            if (k.testBit(i)) r = add(r, a);
            a = add(a, a);
        }
        return r;
    }

    static byte[] fix32(BigInteger v) {
        byte[] b = v.toByteArray();
        byte[] o = new byte[32];
        if (b.length >= 32) System.arraycopy(b, b.length - 32, o, 0, 32);
        else System.arraycopy(b, 0, o, 32 - b.length, b.length);
        return o;
    }

    static byte[] pub65(BigInteger[] pt) {
        byte[] o = new byte[65];
        o[0] = 4;
        System.arraycopy(fix32(pt[0]), 0, o, 1, 32);
        System.arraycopy(fix32(pt[1]), 0, o, 33, 32);
        return o;
    }

    static byte[] pkcs8(BigInteger d) {
        byte[] head = Crypto.unhex("3041020100301306072a8648ce3d020106082a8648ce3d030107042730250201010420");
        return Wire.concat(head, fix32(d));
    }

    // ---- JSON pomocníci ----
    static final class J {
        final StringBuilder sb = new StringBuilder();
        boolean first = true;
        void key(String k) {
            if (!first) sb.append(",\n");
            first = false;
            sb.append('"').append(k).append("\": ");
        }
    }

    static String h(byte[] b) { return b == null ? "null" : "\"" + Crypto.hex(b) + "\""; }
    static String q(String s) {
        StringBuilder sb = new StringBuilder("\"");
        for (char c : s.toCharArray()) {
            if (c == '"' || c == '\\') sb.append('\\').append(c);
            else if (c < 0x20 || c > 0x7e) sb.append(String.format("\\u%04x", (int) c));
            else sb.append(c);
        }
        return sb.append('"').toString();
    }
    static String units(String s) {
        StringBuilder sb = new StringBuilder("[");
        for (int i = 0; i < s.length(); i++) { if (i > 0) sb.append(','); sb.append((int) s.charAt(i)); }
        return sb.append(']').toString();
    }
    static byte[] seq(int start, int n) {
        byte[] b = new byte[n];
        for (int i = 0; i < n; i++) b[i] = (byte) (start + i);
        return b;
    }

    static String bigEmoji(int n) {
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < n; i++) sb.append("😀");
        return sb.toString();
    }

    public static void main(String[] args) throws Exception {
        String outFile = args.length > 0 ? args[0] : "vectors.json";
        BigInteger[] G = {GX, GY};

        BigInteger dA = new BigInteger("1a2b3c4d5e6f708192a3b4c5d6e7f8091a2b3c4d5e6f708192a3b4c5d6e7f809", 16);
        BigInteger dB = new BigInteger("0f1e2d3c4b5a69788796a5b4c3d2e1f00f1e2d3c4b5a69788796a5b4c3d2e1f0", 16);
        BigInteger[] qA = mul(dA, G), qB = mul(dB, G);

        // klíče s nulou na začátku X / Y (kontrola doplnění zleva v encodePublic)
        BigInteger kx0 = null, ky0 = null;
        BigInteger[] pt = G;
        for (int k = 1; k < 200000 && (kx0 == null || ky0 == null); k++) {
            if (kx0 == null && pt[0].bitLength() <= 248) kx0 = BigInteger.valueOf(k);
            if (ky0 == null && pt[1].bitLength() <= 248) ky0 = BigInteger.valueOf(k);
            pt = add(pt, G);
        }
        // peer, jehož ECDH s dA dá X s vedoucí nulou (sdílené tajemství kratší než 32 B v toByteArray)
        BigInteger[] qd = qA; // d*G
        BigInteger kz = null;
        pt = mul(dB, G); // dummy init
        BigInteger[] sh = qA;
        for (int k = 1; k < 200000; k++) {
            // sdílené tajemství dB * (k*G) = k * (dB*G)
            if (k > 1) sh = add(sh, qB);
            if (k == 1) sh = qB;
            if (sh[0].bitLength() <= 248) { kz = BigInteger.valueOf(k); break; }
        }

        J j = new J();
        j.sb.append("{\n");

        // --- klíče ---
        List<String> keys = new ArrayList<>();
        j.key("keys");
        StringBuilder ks = new StringBuilder("{\n");
        String[] names = {"A", "B", "X0", "Y0", "Z"};
        BigInteger[] ds = {dA, dB, kx0, ky0, kz};
        // Z: privátní klíč dB, ale k*G jako peer => použijeme jako samostatný pár (d=kz, pub=kz*G)
        for (int i = 0; i < names.length; i++) {
            BigInteger[] qq = mul(ds[i], G);
            byte[] pub = pub65(qq);
            ECPrivateKey pk = Crypto.decodePrivate(pkcs8(ds[i]));
            if (!pk.getS().equals(ds[i])) throw new IllegalStateException("scalar");
            // kontrola: Java podpis ověřený odvozeným veřejným klíčem
            ECPublicKey jpub = Crypto.decodePublic(pub);
            byte[] sig = Crypto.sign(pk, new byte[]{1, 2, 3});
            if (!Crypto.verify(jpub, new byte[]{1, 2, 3}, sig)) throw new IllegalStateException("pub derive " + names[i]);
            if (!Crypto.same(Crypto.encodePublic(jpub), pub)) throw new IllegalStateException("encodePublic " + names[i]);
            ks.append("    \"").append(names[i]).append("\": {\"pkcs8\": ").append(h(pkcs8(ds[i])))
                    .append(", \"pub\": ").append(h(Crypto.encodePublic(jpub)))
                    .append(", \"peerId\": ").append(q(Crypto.peerId(pub)))
                    .append(", \"fingerprint\": ").append(q(Crypto.fingerprint(pub))).append("}");
            ks.append(i < names.length - 1 ? ",\n" : "\n");
        }
        j.sb.append(ks).append("  }");

        // --- ECDH: A<->B a "nulové" X: privátní kz vs. pub dB ---
        j.key("ecdh");
        j.sb.append("[\n");
        String[][] pairs = {{"A", "B"}, {"B", "A"}, {"X0", "A"}, {"A", "Y0"}, {"Z", "B"}, {"B", "Z"}};
        BigInteger[] dd = {dA, dB, kx0, ky0, kz};
        java.util.Map<String, BigInteger> dm = new java.util.HashMap<>();
        for (int i = 0; i < names.length; i++) dm.put(names[i], ds[i]);
        for (int i = 0; i < pairs.length; i++) {
            ECPrivateKey own = Crypto.decodePrivate(pkcs8(dm.get(pairs[i][0])));
            ECPublicKey peer = Crypto.decodePublic(pub65(mul(dm.get(pairs[i][1]), G)));
            byte[] s = Crypto.sharedSecret(own, peer);
            j.sb.append("    {\"own\": \"").append(pairs[i][0]).append("\", \"peer\": \"").append(pairs[i][1])
                    .append("\", \"len\": ").append(s.length).append(", \"shared\": ").append(h(s)).append("}")
                    .append(i < pairs.length - 1 ? ",\n" : "\n");
        }
        j.sb.append("  ]");
        // ECDH s vedoucí nulou: sdílené tajemství Z-pár: dB x (kz*G)
        {
            // dB * (kz*G) = kz*(dB*G); najdeme klíč s d = kz a protistranu dB -> již v pairs ("Z","B")
        }

        // --- hkdf ---
        j.key("hkdf");
        byte[][][] hk = {
                {seq(0, 32), null, "info".getBytes()},
                {seq(0, 32), new byte[0], "info".getBytes()},
                {seq(0, 32), new byte[32], "info".getBytes()},
                {seq(1, 22), seq(100, 16), "vatra/1/a/b".getBytes()},
                {seq(1, 32), seq(5, 64), new byte[0]},
                {new byte[0], seq(7, 3), seq(9, 200)},
                {seq(0, 32), seq(0, 32), seq(0, 255)}
        };
        j.sb.append("[\n");
        for (int i = 0; i < hk.length; i++) {
            j.sb.append("    {\"ikm\": ").append(h(hk[i][0])).append(", \"salt\": ").append(h(hk[i][1]))
                    .append(", \"info\": ").append(h(hk[i][2])).append(", \"out\": ")
                    .append(h(Crypto.hkdf(hk[i][0], hk[i][1], hk[i][2]))).append("}")
                    .append(i < hk.length - 1 ? ",\n" : "\n");
        }
        j.sb.append("  ]");

        // --- deriveSession + šifrovaný rámec ---
        byte[] pubA = pub65(qA), pubB = pub65(qB);
        String idA = Crypto.peerId(pubA), idB = Crypto.peerId(pubB);
        byte[] shared = Crypto.sharedSecret(Crypto.decodePrivate(pkcs8(dA)), Crypto.decodePublic(pubB));
        byte[] nInit = seq(0x10, 16), nResp = seq(0xA0, 16);
        byte[][] kA = Wire.deriveSession(shared, idA, idB, true, nInit, nResp);
        byte[][] kB = Wire.deriveSession(shared, idB, idA, false, nInit, nResp);
        j.key("deriveSession");
        j.sb.append("{\n    \"shared\": ").append(h(shared)).append(",\n    \"idA\": ").append(q(idA))
                .append(", \"idB\": ").append(q(idB)).append(",\n    \"nonceInit\": ").append(h(nInit))
                .append(", \"nonceResp\": ").append(h(nResp))
                .append(",\n    \"A_initiator\": {\"out\": ").append(h(kA[0])).append(", \"in\": ").append(h(kA[1])).append("}")
                .append(",\n    \"B_responder\": {\"out\": ").append(h(kB[0])).append(", \"in\": ").append(h(kB[1])).append("}\n  }");

        // rámce: replikace Connection.send/readLoop
        j.key("frames");
        j.sb.append("[\n");
        Object[][] fr = {
                {30, seq(0, 5), seq(0x40, 12)},
                {10, new byte[0], seq(0x01, 12)},
                {31, seq(0, 200), seq(0xF0, 12)},
                {63, "Příliš žluťoučký kůň 😀".getBytes(StandardCharsets.UTF_8), new byte[12]}
        };
        for (int i = 0; i < fr.length; i++) {
            int type = (Integer) fr[i][0];
            byte[] payload = (byte[]) fr[i][1], nonce = (byte[]) fr[i][2];
            byte[] ct = Crypto.aesGcmEncrypt(kA[0], nonce, new byte[]{(byte) type}, payload);
            byte[] raw = new byte[1 + nonce.length + ct.length];
            raw[0] = (byte) type;
            System.arraycopy(nonce, 0, raw, 1, nonce.length);
            System.arraycopy(ct, 0, raw, 1 + nonce.length, ct.length);
            ByteArrayOutputStream bos = new ByteArrayOutputStream();
            Wire.writeRaw(bos, raw);
            j.sb.append("    {\"key\": ").append(h(kA[0])).append(", \"type\": ").append(type)
                    .append(", \"nonce\": ").append(h(nonce)).append(", \"payload\": ").append(h(payload))
                    .append(", \"raw\": ").append(h(raw)).append(", \"wire\": ").append(h(bos.toByteArray())).append("}")
                    .append(i < fr.length - 1 ? ",\n" : "\n");
        }
        j.sb.append("  ]");

        // přímé AES-GCM s AAD / bez AAD
        j.key("gcm");
        j.sb.append("[\n");
        byte[] gk = seq(0x20, 32), gn = seq(0, 12);
        byte[][] gaad = {null, new byte[0], new byte[]{7}, seq(0, 20)};
        for (int i = 0; i < gaad.length; i++) {
            byte[] pl = seq(3, 33);
            j.sb.append("    {\"key\": ").append(h(gk)).append(", \"nonce\": ").append(h(gn)).append(", \"aad\": ")
                    .append(h(gaad[i])).append(", \"plain\": ").append(h(pl)).append(", \"out\": ")
                    .append(h(Crypto.aesGcmEncrypt(gk, gn, gaad[i], pl))).append("}")
                    .append(i < gaad.length - 1 ? ",\n" : "\n");
        }
        j.sb.append("  ]");

        // --- Hello ---
        j.key("hello");
        j.sb.append("[\n");
        String[] hn = {"Tomáš 😀", "", "x", "Příliš žluťoučký kůň úpěl ďábelské ódy ??? Příliš žluťoučký kůň", bigEmoji(40),
                "ab" + bigEmoji(40), "\uD83D", "a\uD83Db"};
        int[][] hp = {{4242, 3}, {0, 0}, {65535, 1}, {70000, 2}, {-5, 3}, {1, 0}, {2, 2}, {3, 1}};
        for (int i = 0; i < hn.length; i++) {
            byte[] nonce = seq(0x30 + i, 16);
            Wire.Hello hello = new Wire.Hello(pubA, hn[i], hp[i][0], nonce, hp[i][1]);
            byte[] enc = hello.encode();
            // zpětný dekód v Javě: jméno, port
            Wire.Hello d = Wire.Hello.decode(Wire.parse(enc));
            j.sb.append("    {\"pub\": ").append(h(pubA)).append(", \"nameU\": ").append(units(hn[i]))
                    .append(", \"port\": ").append(hp[i][0]).append(", \"flags\": ").append(hp[i][1])
                    .append(", \"nonce\": ").append(h(nonce)).append(", \"encoded\": ").append(h(enc))
                    .append(", \"decName\": ").append(units(d.name)).append(", \"decPort\": ").append(d.tcpPort)
                    .append("}").append(i < hn.length - 1 ? ",\n" : "\n");
        }
        j.sb.append("  ]");

        // --- BufOut sekvence ---
        j.key("bufout");
        j.sb.append("[\n");
        String longCz = "žluťoučký kůň 😀 ".repeat(40);
        String[] strs = {"", "abc", "Příliš žluťoučký kůň", "😀😀😀", "a😀", "ab😀cd", "\uD83D", "x\uDE00y",
                bigEmoji(100), longCz, "€€€€€€€€€€", "\u0000\u007f\u0080߿ࠀ￿"};
        int[] maxes = {64, 5, 3, 1, 200, 255, 300, 4};
        List<String> cases = new ArrayList<>();
        // 1) jednoduché typy
        {
            Wire.BufOut b = new Wire.BufOut(0)
                    .u8(0).u8(255).u8(256).u8(-1).u16(0).u16(65535).u16(65536).u16(-2)
                    .i32(0).i32(1).i32(-1).i32(Integer.MAX_VALUE).i32(Integer.MIN_VALUE)
                    .i64(0).i64(-1).i64(Long.MAX_VALUE).i64(Long.MIN_VALUE).i64(0x0102030405060708L)
                    .bytes(null).bytes(new byte[0]).bytes(seq(0, 7)).raw(seq(9, 3));
            cases.add("{\"type\": 0, \"ops\": [{\"op\":\"u8\",\"v\":\"0\"},{\"op\":\"u8\",\"v\":\"255\"},{\"op\":\"u8\",\"v\":\"256\"},{\"op\":\"u8\",\"v\":\"-1\"},"
                    + "{\"op\":\"u16\",\"v\":\"0\"},{\"op\":\"u16\",\"v\":\"65535\"},{\"op\":\"u16\",\"v\":\"65536\"},{\"op\":\"u16\",\"v\":\"-2\"},"
                    + "{\"op\":\"i32\",\"v\":\"0\"},{\"op\":\"i32\",\"v\":\"1\"},{\"op\":\"i32\",\"v\":\"-1\"},{\"op\":\"i32\",\"v\":\"2147483647\"},{\"op\":\"i32\",\"v\":\"-2147483648\"},"
                    + "{\"op\":\"i64\",\"v\":\"0\"},{\"op\":\"i64\",\"v\":\"-1\"},{\"op\":\"i64\",\"v\":\"9223372036854775807\"},{\"op\":\"i64\",\"v\":\"-9223372036854775808\"},{\"op\":\"i64\",\"v\":\"72623859790382856\"},"
                    + "{\"op\":\"bytes\",\"h\":null},{\"op\":\"bytes\",\"h\":\"\"},{\"op\":\"bytes\",\"h\":" + h(seq(0, 7)) + "},{\"op\":\"raw\",\"h\":" + h(seq(9, 3)) + "}],"
                    + " \"out\": " + h(b.finish()) + ", \"size\": " + b.size() + "}");
        }
        // 2) str/lstr s různými limity
        for (String s : strs) {
            for (int m : maxes) {
                Wire.BufOut b = new Wire.BufOut(77).str(s, m).lstr(s, m);
                cases.add("{\"type\": 77, \"ops\": [{\"op\":\"str\",\"u\":" + units(s) + ",\"max\":" + m + "},{\"op\":\"lstr\",\"u\":" + units(s) + ",\"max\":" + m + "}],"
                        + " \"out\": " + h(b.finish()) + ", \"size\": " + b.size() + "}");
            }
        }
        // null řetězce
        {
            Wire.BufOut b = new Wire.BufOut(5).str(null, 10).lstr(null, 10);
            cases.add("{\"type\": 5, \"ops\": [{\"op\":\"str\",\"u\":null,\"max\":10},{\"op\":\"lstr\",\"u\":null,\"max\":10}], \"out\": " + h(b.finish()) + ", \"size\": " + b.size() + "}");
        }
        for (int i = 0; i < cases.size(); i++) j.sb.append("    ").append(cases.get(i)).append(i < cases.size() - 1 ? ",\n" : "\n");
        j.sb.append("  ]");

        // --- base64 / hex / utf8 ---
        j.key("b64");
        j.sb.append("[\n");
        byte[][] bb = {new byte[0], seq(0, 1), seq(0, 2), seq(0, 3), seq(0, 4), seq(0, 5),
                {(byte) 0xfb, (byte) 0xff, (byte) 0xbe}, {(byte) 0xff, (byte) 0xff}, seq(0, 255), seq(0xf0, 16)};
        for (int i = 0; i < bb.length; i++) {
            j.sb.append("    {\"raw\": ").append(h(bb[i])).append(", \"b64\": ").append(q(Crypto.b64(bb[i]))).append("}")
                    .append(i < bb.length - 1 ? ",\n" : "\n");
        }
        j.sb.append("  ]");

        j.key("unb64");
        j.sb.append("[\n");
        String[] ub = {"", "AQ", "AQ==", "AQ=", "A", "A===", "AQI", "AQI=", "AQI==", "+/", "-_", "-_-_", "+/+/", " AQ", "AQ\n", "AQ==AQ==", "A=Q=", "====",
                "AR", "AQJ", "AB==", "ab", "aA", "Zm9v", "Zm9vYg", "Zm9vYg==", "Zm9vYg=", "Zm9vYmE=", "Zm9vYmE", "!!", "AQI=x"};
        for (int i = 0; i < ub.length; i++) {
            byte[] r = null;
            try { r = Crypto.unb64(ub[i]); } catch (IllegalArgumentException e) { }
            j.sb.append("    {\"s\": ").append(q(ub[i])).append(", \"ok\": ").append(r != null).append(", \"raw\": ").append(h(r)).append("}")
                    .append(i < ub.length - 1 ? ",\n" : "\n");
        }
        j.sb.append("  ]");

        j.key("unhex");
        j.sb.append("[\n");
        String[] uh = {"", "00", "0aFf", "abc", "zz", "0g", "0x", "ABCDEF", "abcdef", "+1", "-1", " 1", "１２"};
        for (int i = 0; i < uh.length; i++) {
            byte[] r = null;
            try { r = Crypto.unhex(uh[i]); } catch (IllegalArgumentException e) { }
            j.sb.append("    {\"s\": ").append(q(uh[i])).append(", \"ok\": ").append(r != null).append(", \"raw\": ").append(h(r)).append("}")
                    .append(i < uh.length - 1 ? ",\n" : "\n");
        }
        j.sb.append("  ]");

        j.key("utf8");
        j.sb.append("[\n");
        String[] us = {"", "abc", "Příliš žluťoučký kůň", "😀", "a\uD83Db", "\uDE00", "\uD83D", "\uDE00\uD83D", "€", "\u0000", "\uD83D😀"};
        for (int i = 0; i < us.length; i++) {
            j.sb.append("    {\"u\": ").append(units(us[i])).append(", \"bytes\": ").append(h(Crypto.utf8(us[i]))).append("}")
                    .append(i < us.length - 1 ? ",\n" : "\n");
        }
        j.sb.append("  ]");

        j.key("utf8decode");
        j.sb.append("[\n");
        byte[][] ud = {new byte[0], "Příliš 😀".getBytes(StandardCharsets.UTF_8), {(byte) 0xff}, {(byte) 0xc3}, {(byte) 0xf0, (byte) 0x9f},
                {(byte) 0xed, (byte) 0xa0, (byte) 0x80}, {(byte) 0xc0, (byte) 0x80}, {(byte) 0xe2, (byte) 0x82}, {'a', (byte) 0x80, 'b'}, {(byte) 0xf0, (byte) 0x9f, (byte) 0x98, 'x'},
                {(byte) 0xe0, (byte) 0x80, (byte) 0x80}, {(byte) 0xe0, (byte) 0x9f}, {(byte) 0xe2, 0x41}, {(byte) 0xe2, (byte) 0x82, 0x41},
                {(byte) 0xf4, (byte) 0x90, (byte) 0x80, (byte) 0x80}, {(byte) 0xf0, (byte) 0x80, (byte) 0x80, (byte) 0x80}, {(byte) 0xf8, (byte) 0x88, (byte) 0x80},
                {(byte) 0x80}, {(byte) 0xc1, (byte) 0xbf}, {(byte) 0xed, (byte) 0xa0, (byte) 0x80, 0x41}, {(byte) 0xf0, (byte) 0x9f, (byte) 0x98},
                {(byte) 0xf0, (byte) 0x9f, 0x41}, {(byte) 0xf0, 0x41}, {(byte) 0xef, (byte) 0xbf, (byte) 0xbf}, {(byte) 0xf4, (byte) 0x8f, (byte) 0xbf, (byte) 0xbf},
                {(byte) 0xf5, (byte) 0x80, (byte) 0x80, (byte) 0x80}, {(byte) 0xf0, (byte) 0x9f, (byte) 0x98, 0x41, 0x42}, {(byte) 0xc3, (byte) 0xa9, (byte) 0xe2}, {(byte) 0xff, (byte) 0xfe}};
        for (int i = 0; i < ud.length; i++) {
            j.sb.append("    {\"bytes\": ").append(h(ud[i])).append(", \"u\": ").append(units(Crypto.utf8(ud[i]))).append("}")
                    .append(i < ud.length - 1 ? ",\n" : "\n");
        }
        j.sb.append("  ]");

        // --- podpisy z Javy (více, náhodnost ECDSA) ---
        j.key("signatures");
        j.sb.append("[\n");
        byte[][] sd = {new byte[0], "ahoj".getBytes(), seq(0, 255), new byte[5000]};
        String[] sk = {"A", "B", "A", "B"};
        for (int i = 0; i < sd.length; i++) {
            ECPrivateKey pk = Crypto.decodePrivate(pkcs8(dm.get(sk[i])));
            byte[] sig = Crypto.sign(pk, sd[i]);
            j.sb.append("    {\"key\": \"").append(sk[i]).append("\", \"data\": ").append(h(sd[i])).append(", \"sig\": ").append(h(sig)).append("}")
                    .append(i < sd.length - 1 ? ",\n" : "\n");
        }
        j.sb.append("  ]");

        j.sb.append("\n}\n");
        Files.writeString(Path.of(outFile), j.sb.toString());
        System.out.println("zapsáno " + outFile);
    }
}
