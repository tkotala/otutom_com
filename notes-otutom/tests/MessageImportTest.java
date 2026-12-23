package com.otutom.notes.core;

import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Paths;
import java.util.List;
import java.util.Map;

/** Import zpráv do skupiny: společné případy s C# (windows/vectors/message-import.json). Další argument = soubor k ověření. */
public final class MessageImportTest {
    public static void main(String[] a) throws Exception {
        Map<?, ?> v = (Map<?, ?>) Json.parse(new String(Files.readAllBytes(Paths.get(a[0])), StandardCharsets.UTF_8));
        int n = 0;
        for (Object o : (List<?>) v.get("pripady")) {
            Map<?, ?> c = (Map<?, ?>) o;
            String got;
            try {
                got = "ok " + MessageImport.read(((String) c.get("soubor")).getBytes(StandardCharsets.UTF_8)).size();
            } catch (IOException e) { got = e.getMessage(); }
            if (!got.equals(c.get("vysledek"))) throw new AssertionError(c.get("nazev") + " = " + got);
            n++;
        }
        for (Object o : (List<?>) v.get("id")) {
            Map<?, ?> c = (Map<?, ?>) o;
            String got = MessageImport.id((String) c.get("skupina"), (String) c.get("klic"), (Boolean) c.get("priloha"));
            if (!got.equals(c.get("id"))) throw new AssertionError("id " + c + " = " + got);
            n++;
        }
        System.out.println("Import zpráv: " + n + " případů OK");
        if (a.length > 1) System.out.println("Soubor: " + MessageImport.read(Files.readAllBytes(Paths.get(a[1]))).size() + " zpráv");
    }
}
