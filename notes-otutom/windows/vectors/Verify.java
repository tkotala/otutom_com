import com.otutom.notes.core.Crypto;

import java.nio.file.Files;
import java.nio.file.Path;

/**
 * Ověří v Javě podpisy vytvořené v C#. Vstup: textový soubor, řádky "pubhex datahex sighex expected(true/false)".
 * Použití: java Verify cs-sigs.txt
 */
public class Verify {
    public static void main(String[] args) throws Exception {
        int ok = 0, bad = 0;
        for (String line : Files.readAllLines(Path.of(args[0]))) {
            if (line.isBlank()) continue;
            String[] p = line.trim().split(" ", -1);
            boolean r = Crypto.verify(Crypto.decodePublic(Crypto.unhex(p[0])), Crypto.unhex(p[1]), Crypto.unhex(p[2]));
            boolean expected = Boolean.parseBoolean(p[3]);
            if (r == expected) ok++; else { bad++; System.out.println("NESEDI: " + line); }
        }
        System.out.println("Java verify: " + ok + " ok, " + bad + " chyb");
        System.exit(bad == 0 ? 0 : 1);
    }
}
