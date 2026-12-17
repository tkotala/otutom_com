import com.otutom.notes.core.*;
import java.security.KeyPair;
import java.security.interfaces.ECPublicKey;
import java.util.*;

public class CoreTest {
    static void check(boolean ok, String msg) {
        if (!ok) throw new RuntimeException("FAIL: " + msg);
        System.out.println("OK  " + msg);
    }

    public static void main(String[] args) throws Exception {
        // UTF-8: limity příjemce jsou v bajtech, čeština má víc bajtů než znaků.
        StringBuilder cz = new StringBuilder();
        while (cz.length() < Protocol.MAX_TEXT) cz.append("žluťoučký kůň 😀 ");
        String longText = cz.substring(0, Protocol.MAX_TEXT - 1);
        String longName = "Příliš žluťoučký kůň úpěl ďábelské ódy – název souboru s diakritikou "
                + "a ještě delším popisem, který má víc než dvě stě bajtů v kódování UTF-8, šťastně.";
        byte[] enc = new Wire.BufOut(0).lstr(longText, Protocol.MAX_TEXT)
                .str(longName, Protocol.MAX_FILE_NAME).str("😀😀😀", 5).finish();
        Wire.BufIn win = new Wire.BufIn(Arrays.copyOfRange(enc, 1, enc.length));
        String gotText = win.lstr(Protocol.MAX_TEXT);
        String gotName = win.str(Protocol.MAX_FILE_NAME);
        String gotEmoji = win.str(5);
        win.requireEnd();
        check(gotText.equals(longText), "UTF-8 long text within char limit");
        check(longName.startsWith(gotName) && gotName.getBytes("UTF-8").length <= Protocol.MAX_FILE_NAME,
                "UTF-8 str cut by bytes on char boundary");
        check(gotEmoji.equals("😀"), "UTF-8 str keeps surrogate pairs whole");

        KeyPair a = Crypto.generateKeyPair();
        KeyPair b = Crypto.generateKeyPair();
        byte[] ap = Crypto.encodePublic((ECPublicKey) a.getPublic());
        byte[] bp = Crypto.encodePublic((ECPublicKey) b.getPublic());
        check(ap.length == 65 && ap[0] == 4, "public key encoding");
        check(Crypto.peerId(ap).length() == 32, "peer id");
        byte[] sa = Crypto.sharedSecret(a.getPrivate(), Crypto.decodePublic(bp));
        byte[] sb = Crypto.sharedSecret(b.getPrivate(), Crypto.decodePublic(ap));
        check(Arrays.equals(sa, sb), "ECDH shared secret");

        byte[] salt = Crypto.random(16);
        byte[] k1 = Crypto.hkdf(sa, salt, Crypto.utf8("info"));
        byte[] k2 = Crypto.hkdf(sb, salt, Crypto.utf8("info"));
        check(Arrays.equals(k1, k2) && k1.length == 32, "HKDF");

        byte[] nonce = Crypto.random(12);
        byte[] pt = Crypto.utf8("Ahoj světe! 🔥");
        byte[] ct = Crypto.aesGcmEncrypt(k1, nonce, new byte[]{1}, pt);
        byte[] dec = Crypto.aesGcmDecrypt(k2, nonce, new byte[]{1}, ct);
        check(Arrays.equals(pt, dec), "AES-GCM roundtrip");
        boolean tamper = false;
        try {
            byte[] bad = ct.clone();
            bad[0] ^= 1;
            Crypto.aesGcmDecrypt(k2, nonce, new byte[]{1}, bad);
        } catch (Exception e) {
            tamper = true;
        }
        check(tamper, "AES-GCM rejects tamper");

        byte[] sig = Crypto.sign((java.security.interfaces.ECPrivateKey) a.getPrivate(), pt);
        check(Crypto.verify((ECPublicKey) a.getPublic(), pt, sig), "ECDSA sign/verify");
        check(!Crypto.verify((ECPublicKey) b.getPublic(), pt, sig), "ECDSA wrong key");

        byte[][] keys = Wire.deriveSession(sa, Crypto.peerId(ap), Crypto.peerId(bp), true,
                Crypto.random(16), Crypto.random(16));
        check(keys[0].length == 32 && keys[1].length == 32, "session key sizes");

        List<String> addrs = Arrays.asList("192.168.1.5", "100.101.102.103", "fd7a::1");
        byte[] token = Crypto.random(16);
        Invite inv = Invite.create(bp, "Telefon B", 47821, addrs, token);
        String code = inv.encode();
        System.out.println("invite length = " + code.length());
        Invite parsed = Invite.parse(code);
        check(parsed.pub.length == 65 && Arrays.equals(parsed.pub, bp), "invite pubkey");
        check(parsed.peerId.equals(Crypto.peerId(bp)), "invite peer id");
        check(parsed.port == 47821 && parsed.addresses.size() == 3, "invite fields");
        check(Arrays.equals(parsed.token, token), "invite token");
        check(parsed.name.equals("Telefon B"), "invite name");
        check(!parsed.isResponse(), "first invite is not response");

        Invite response = Invite.create(ap, "Telefon A", 47821, addrs, null, token);
        String responseCode = response.encode();
        Invite parsedResponse = Invite.parse(responseCode);
        check(parsedResponse.isResponse(), "response detected");
        check(Arrays.equals(parsedResponse.replyToken, token), "response reply token");
        check(Arrays.equals(parsedResponse.pub, ap), "response pubkey");
        // Starší klient čte jen prvních pět polí a zbytek ignoruje.
        check(parsedResponse.name.equals("Telefon A"), "response name");
        System.out.println("response length = " + responseCode.length());

        Wire.BufOut out = new Wire.BufOut(Protocol.TEXT).u16(7).bytes(Crypto.random(16)).i64(123)
                .str("žluťoučký kůň", 100).lstr("dlouhý text", 100);
        byte[] raw = out.finish();
        Wire.Frame f = Wire.parse(raw);
        Wire.BufIn in = new Wire.BufIn(f.payload);
        check(f.type == Protocol.TEXT && in.u16() == 7 && in.bytes(16).length == 16
                && in.i64() == 123 && in.str(100).equals("žluťoučký kůň")
                && in.lstr(100).equals("dlouhý text") && in.remaining() == 0, "binary buffer");

        // Zavřený BLE link musí uvolnit vlákno čekající na handshake (readInt čte po bajtech).
        for (int cut = 0; cut < 6; cut++) {
            ChunkInput in2 = new ChunkInput();
            if (cut > 0) in2.offer(Arrays.copyOf(new byte[]{0, 0, 0, 9, 1}, cut));
            boolean[] ended = {false};
            Thread reader = new Thread(() -> {
                try { Wire.readRaw(in2, 1000); } catch (java.io.IOException e) { ended[0] = true; }
            });
            reader.setDaemon(true);
            reader.start();
            in2.eof();
            reader.join(3000);
            check(ended[0] && in2.read() == -1, "closed BLE link ends read after " + cut + " bytes");
        }

        System.out.println("Všechny testy prošly.");
    }
}
