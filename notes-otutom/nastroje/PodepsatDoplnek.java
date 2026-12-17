import java.io.File;
import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.Paths;
import java.util.Map;
import java.util.TreeMap;
import java.util.stream.Collectors;
import java.util.stream.Stream;
import java.util.zip.ZipEntry;
import java.util.zip.ZipOutputStream;

import com.otutom.notes.core.Crypto;
import com.otutom.notes.plugin.PluginPackage;

/**
 * Sestaví .notesplugin ze složky. S klíčem autora aplikace (PKCS#8 DER) ho podepíše, bez něj vznikne cizí doplněk.
 * Použití: nastroje/doplnek.sh složka výstup.notesplugin [klíč]
 */
public final class PodepsatDoplnek {
    public static void main(String[] a) throws Exception {
        Path dir = Paths.get(a[0]);
        TreeMap<String, byte[]> files = new TreeMap<>();
        try (Stream<Path> s = Files.walk(dir)) {
            for (Path p : s.filter(Files::isRegularFile).collect(Collectors.toList())) {
                files.put(dir.relativize(p).toString().replace(File.separatorChar, '/'), Files.readAllBytes(p));
            }
        }
        if (files.containsKey(PluginPackage.SIGNATURE)) throw new IOException("Složka už obsahuje podpis");
        if (a.length > 2) {
            files.put(PluginPackage.SIGNATURE, Crypto.sign(
                    Crypto.decodePrivate(Files.readAllBytes(Paths.get(a[2]))), PluginPackage.signedData(files)));
        }
        Path out = Paths.get(a[1]);
        try (ZipOutputStream z = new ZipOutputStream(Files.newOutputStream(out))) {
            for (Map.Entry<String, byte[]> e : files.entrySet()) {
                z.putNextEntry(new ZipEntry(e.getKey()));
                z.write(e.getValue());
            }
        }
        if (a.length > 3) return; // jen pro testovací klíč, který aplikace nezná
        PluginPackage p = PluginPackage.read(Files.readAllBytes(out));
        System.out.println(p.name + " " + p.version + (p.byAuthor ? " – od autora aplikace" : " – cizí"));
    }
}
