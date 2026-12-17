import com.otutom.notes.core.Crypto;
import com.otutom.notes.core.Invite;
import com.otutom.notes.net.Codec;
import com.otutom.notes.net.PluginCodec;

import java.nio.file.Files;
import java.nio.file.Path;
import java.security.interfaces.ECPublicKey;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.List;

/**
 * Ověří v Javě rámce vytvořené v C# (CodecVectorTests zapisuje cs-codec.txt).
 * Řádek: "druh payloadhex pubhex" (podepsané: Java decode + verify musí projít) nebo
 * "druh payloadhex -" (nepodepsané: Java decode + opětovné zakódování musí dát stejné bajty)
 * nebo "invitelink text -".
 * Použití: java VerifyCodec cs-codec.txt
 */
public class VerifyCodec {
    public static void main(String[] args) throws Exception {
        int ok = 0, bad = 0;
        for (String line : Files.readAllLines(Path.of(args[0]))) {
            if (line.isBlank()) continue;
            String[] p = line.trim().split(" ", -1);
            boolean r;
            try {
                r = check(p[0], p[1], p[2]);
            } catch (Throwable t) {
                System.out.println("VÝJIMKA " + p[0] + ": " + t);
                r = false;
            }
            if (r) ok++; else { bad++; System.out.println("NESEDI: " + p[0] + " " + p[1].substring(0, Math.min(60, p[1].length()))); }
        }
        System.out.println("Java verify codec: " + ok + " ok, " + bad + " chyb");
        System.exit(bad == 0 ? 0 : 1);
    }

    static boolean check(String kind, String data, String pubHex) throws Exception {
        ECPublicKey pub = pubHex.equals("-") ? null : Crypto.decodePublic(Crypto.unhex(pubHex));
        if (kind.equals("invitelink")) {
            Invite i = Invite.parse(data);
            return i.encode().equals(data);
        }
        byte[] b = Crypto.unhex(data);
        switch (kind) {
            case "post": return Codec.verifyPost(Codec.decodePost(b), pub) || verifyPostSigned(b, pub);
            case "invite": return Codec.verifyInvite(Codec.decodeInvite(b), pub);
            case "members": return Codec.verifyMembers(Codec.decodeMembers(b), pub);
            case "accept": return Codec.verifyAccept(Codec.decodeAccept(b));
            case "leave": return Codec.verifyLeave(Codec.decodeLeave(b), pub);
            case "kick": return Codec.verifyKick(Codec.decodeKick(b), pub);
            case "delete": return Codec.verifyDelete(Codec.decodeDelete(b), pub);
            case "note": return Codec.verifyNote(Codec.decodeNote(b), pub);
            case "history": {
                Codec.HistoryData d = Codec.decodeHistoryMarker(b);
                return Arrays.equals(b, Codec.encodeHistoryMarker(d.groupId, d.count));
            }
            case "sync": {
                List<String> g = new ArrayList<>();
                List<List<String>> k = new ArrayList<>();
                for (Codec.SyncData d : Codec.decodeSyncRequest(b)) { g.add(d.groupId); k.add(d.knownIds); }
                return Arrays.equals(b, Codec.encodeSyncRequest(g, k));
            }
            case "notesync": return Arrays.equals(b, Codec.encodeNoteSyncRequest(Codec.decodeNoteSyncRequest(b)));
            case "plugin": return PluginCodec.verify(PluginCodec.decode(b), pub);
            case "pluginsync": return Arrays.equals(b, PluginCodec.encodeSync(PluginCodec.decodeSync(b)));
            default: throw new IllegalArgumentException(kind);
        }
    }

    /** decodePost vrací zprávu s podpisem, takže verifyPost stačí; metoda je jen záloha. */
    static boolean verifyPostSigned(byte[] b, ECPublicKey pub) throws Exception {
        return Codec.verifyPost(Codec.decodePost(b), pub);
    }
}
