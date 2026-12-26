package com.otutom.notes.core;

import java.io.File;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.time.ZoneId;
import java.time.ZonedDateTime;
import java.util.ArrayList;
import java.util.List;
import java.util.TreeMap;

/** Jednotné logy: 10 minut bez chyb = nejvýš jeden zápis, 8 dnů s mezerami = 7 souborů, vypnutí, limit, slučování, pád. Stejně LogBookTests.cs. */
public final class LogBookTest {
    static final ZoneId Z = ZoneId.of("Europe/Prague");
    static final String DEV = "TK Tablet";
    static int checks, dirs;

    static final class Mem implements LogBook.Folder {
        final TreeMap<String, String> files = new TreeMap<>();
        int writes;
        boolean broken;

        public List<String> names() { return new ArrayList<>(files.keySet()); }

        public void append(String n, byte[] b) throws Exception {
            if (broken) throw new java.io.IOException("nejde");
            writes++;
            files.merge(n, new String(b, StandardCharsets.UTF_8), String::concat);
        }

        public void delete(String n) { files.remove(n); }
    }

    static void ok(boolean b, String what) {
        checks++;
        if (!b) throw new AssertionError(what);
    }

    static long at(int month, int day, int h, int m) { return ZonedDateTime.of(2026, month, day, h, m, 0, 0, Z).toInstant().toEpochMilli(); }

    static File dir(File root) { return new File(root, "d" + dirs++); }

    static void tick(LogBook b, long now, Mem to) throws Exception {
        b.save(now);
        if (b.due(now)) b.publish(now, to, DEV, "Notes OtuTom 1 · " + DEV + " · Android", 7);
    }

    public static void main(String[] a) throws Exception {
        File root = Files.createTempDirectory("logy").toFile();
        // Bod 13: hláška každou sekundu, kontrola co 5 s; 10 minut = jeden zápis, další až po 30 minutách, i po novém spuštění.
        Mem to = new Mem();
        File d = dir(root);
        LogBook b = new LogBook(d, Z);
        long t = at(12, 1, 8, 0);
        for (int s = 0; s < 600; s++) {
            b.add(t + s * 1000L, 'I', "Síť", "hláška " + Integer.toString(s, 36).replaceAll("\\d", "x") + (char) ('a' + s % 26) + (char) ('a' + s / 26), null);
            if (s % 5 == 0) tick(b, t + s * 1000L, to);
        }
        ok(to.writes == 1, "zápisů za 10 minut: " + to.writes);
        b.save(t + 600_000);
        b = new LogBook(d, Z);
        tick(b, t + 1_200_000, to);
        ok(to.writes == 1, "nové spuštění nepíše dřív");
        tick(b, t + 1_800_000, to);
        ok(to.writes == 2, "po 30 minutách");
        tick(b, t + 7_200_000, to);
        ok(to.writes == 2, "nic nepřibylo");
        String text = to.files.get("TK Tablet 2026-12-01.log.txt");
        ok(text.startsWith("Notes OtuTom 1 · TK Tablet · Android\n2026-12-01 08:00:00.000 I/Síť: hláška") && text.indexOf("Notes OtuTom 1", 5) < 0, "hlavička jednou");
        ok(text.split("\n").length == 601, "řádků " + text.split("\n").length);
        // Chyba hned, stejná jen jednou za 30 minut; různé nejvýš jednou za minutu.
        long e = t + 7_300_000;
        b.add(e, 'W', "Db", "chyba", "java.lang.X");
        b.error(e, "Db");
        tick(b, e, to);
        ok(to.writes == 3, "chyba hned");
        b.add(e + 5000, 'W', "Db", "jiná", null);
        b.error(e + 5000, "Db");
        tick(b, e + 90_000, to);
        ok(to.writes == 3, "stejná chyba čeká");
        b.error(e + 95_000, "Jiná");
        tick(b, e + 95_000, to);
        ok(to.writes == 4, "jiná chyba hned");
        // Pád: do složky až při dalším startu, zato hned.
        b.crash(e + 100_000, "pád\n\tat X");
        ok(to.writes == 4, "při pádu se do složky nepíše");
        b = new LogBook(d, Z);
        tick(b, e + 101_000, to);
        ok(to.writes == 5 && to.files.get("TK Tablet 2026-12-01.log.txt").contains("E/Crash: pád"), "po pádu při startu");

        // Bod 14: 8 dnů provozu s mezerami = 7 souborů, cizí zůstanou; dlouhá pauza nic nesmaže.
        to = new Mem();
        String[] foreign = {"TK 2026-01-01.log.txt", "TK Tablet 2 2026-01-01.log.txt", "TK Tablet 2026-01-01.log (konflikt).txt", "TK Tablet 2026-01-01.txt",
                "notesotutom-Tablet-2026-01-01.log.txt", "Mobil 2026-01-02.log.txt", "poznamka.txt"};
        for (String f : foreign) to.files.put(f, "cizí");
        b = new LogBook(dir(root), Z);
        int[][] days = {{11, 1}, {11, 2}, {11, 3}, {11, 9}, {11, 10}, {11, 20}, {12, 1}};
        for (int[] x : days) {
            b.add(at(x[0], x[1], 9, 0), 'I', "App", "běh", null);
            tick(b, at(x[0], x[1], 9, 0), to);
        }
        ok(LogBook.own(to, DEV).size() == 7, "7 dnů");
        b.add(at(12, 24, 9, 0), 'I', "App", "běh", null);
        tick(b, at(12, 24, 9, 0), to);
        List<String> own = LogBook.own(to, DEV);
        ok(own.size() == 7 && own.get(0).contains("2026-12-24") && own.get(6).contains("2026-11-02"), "zůstalo " + own);
        for (String f : foreign) ok("cizí".equals(to.files.get(f)), f);
        // Zápis v rozdělaném dnu nemaže, ani když je nově nastaveno méně dnů.
        b.add(at(12, 24, 12, 0), 'I', "App", "dál", null);
        b.publish(at(12, 24, 12, 0), to, DEV, "h", 2);
        ok(LogBook.own(to, DEV).size() == 7, "maže se jen po novém dni");

        // Bod 15: vypnuto = LogStore nevolá add ani publish; zahození nechá soubory být.
        b.add(at(12, 24, 13, 0), 'I', "App", "zahodit", null);
        b.drop();
        ok(!b.due(at(12, 25, 13, 0)) && LogBook.own(to, DEV).size() == 7, "vypnutí");

        // Nedostupná složka: text zůstane a dopíše se, přes půlnoc do souboru svého dne.
        to.broken = true;
        b.add(at(12, 24, 23, 59), 'I', "App", "večer", null);
        try {
            b.publish(at(12, 24, 23, 59), to, DEV, "h", 7);
            ok(false, "měl selhat");
        } catch (java.io.IOException x) {
            to.broken = false;
        }
        b.add(at(12, 25, 0, 1), 'I', "App", "ráno", null);
        tick(b, at(12, 25, 0, 5), to);
        ok(!to.files.containsKey("TK Tablet 2026-12-25.log.txt"), "po chybě až za 30 minut");
        tick(b, at(12, 25, 0, 30), to);
        ok(to.files.get("TK Tablet 2026-12-24.log.txt").endsWith("I/App: večer\n") && to.files.get("TK Tablet 2026-12-25.log.txt").endsWith("I/App: ráno\n"), "každý den zvlášť");

        // Slučování a denní limit 2 MB: na varování a chyby zbyde místo.
        to = new Mem();
        b = new LogBook(dir(root), Z);
        t = at(12, 3, 6, 0);
        for (int i = 0; i < 1000; i++) b.add(t + i * 1000L, 'I', "BLE", "připojuji 2C:6D:C1:34:75:" + (10 + i % 80) + " za " + i + " ms", null);
        b.add(t + 1_900_000, 'I', "BLE", "připojuji 2C:6D:C1:34:75:3C za 5 ms", null);
        b.publish(t + 1_900_000, to, DEV, "h", 7);
        String[] l = to.files.get("TK Tablet 2026-12-03.log.txt").split("\n");
        ok(l.length == 6 && l[4].contains("opakováno ještě 997× od 06:00, naposledy I/BLE: připojuji 2C:6D:C1:34:75:"), "sloučeno: " + String.join("|", l));
        String big = new String(new char[4000]).replace('\0', 'ž');
        for (int i = 0; i < 1000; i++) b.add(t + 2_000_000 + i, 'I', "V" + (char) ('a' + i % 26) + (char) ('a' + i / 26 % 26) + (char) ('a' + i / 676), big, null);
        b.add(t + 2_100_000, 'W', "Db", "důležité", null);
        for (int i = 0; i < 1000; i++) b.add(t + 2_200_000 + i, 'W', "W" + (char) ('a' + i % 26) + (char) ('a' + i / 26 % 26) + (char) ('a' + i / 676), big, null);
        b.publish(t + 2_300_000, to, DEV, "h", 7);
        text = to.files.get("TK Tablet 2026-12-03.log.txt");
        int size = text.getBytes(StandardCharsets.UTF_8).length;
        ok(size <= LogBook.DAY_MAX && size > LogBook.DAY_MAX - 20_000 && text.contains("denní limit") && text.contains("důležité"), "velikost " + size);

        // Smazání jen vlastních.
        to.files.put("Mobil 2026-12-03.log.txt", "cizí");
        b.add(t + 2_400_000, 'I', "App", "ještě", null);
        ok(b.clear(to, DEV) == 1 && to.files.size() == 1 && !b.due(t + 90_000_000), "smazáno " + to.files.keySet());
        ok("TK Tablet 1".equals(LogBook.device("  TK/Tablet:  1. ")) && LogBook.device(null).isEmpty() && "Tomášův telefon".equals(LogBook.device("Tomášův telefon")), "název");
        System.out.println("Logy: " + checks + " kontrol OK");
    }
}
