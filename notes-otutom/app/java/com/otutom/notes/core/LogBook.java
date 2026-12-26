package com.otutom.notes.core;

import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.time.Instant;
import java.time.ZoneId;
import java.time.format.DateTimeFormatter;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collections;
import java.util.HashMap;
import java.util.Iterator;
import java.util.List;
import java.util.Map;
import java.util.regex.Pattern;

/**
 * Jednotný systém logů (od 0.9.42), stejně LogBook.cs. Průběžný log leží uvnitř aplikace (soubor na den); do složky se připíše nejvýš
 * jednou za 30 minut a jen když něco přibylo, hned jen při chybě, po pádu a na pokyn. Ve složce jsou soubory „Zařízení RRRR-MM-DD.log.txt“,
 * jeden za den provozu, a po zápisu nového dne se nejstarší nad nastavený počet smažou. Není vláknově bezpečný, zamyká LogStore.
 */
public final class LogBook {
    public static final long PERIOD = 30 * 60_000L, ERROR_GAP = 60_000L;
    public static final int DAY_MAX = 2 * 1024 * 1024, DAYS = 7;
    /** Část denního limitu, kterou smějí zaplnit jen varování a chyby. */
    static final int RESERVE = 256 * 1024;
    private static final int FIRST = 3, LONGEST = 16_000, TEMPLATES = 2000;
    private static final Pattern MAC = Pattern.compile("\\b(?:[0-9A-Fa-f]{2}:){5}[0-9A-Fa-f]{2}\\b"), HEX = Pattern.compile("\\b[0-9a-fA-F]{8,}\\b"),
            NUMBER = Pattern.compile("\\d+");
    private static final DateTimeFormatter TIME = DateTimeFormatter.ofPattern("yyyy-MM-dd HH:mm:ss.SSS"), DAY = DateTimeFormatter.ofPattern("yyyy-MM-dd");

    /** Cílová složka aplikace; vidí a maže jen soubory, které se dají přečíst jménem. */
    public interface Folder {
        List<String> names() throws Exception;

        void append(String name, byte[] data) throws Exception;

        void delete(String name) throws Exception;
    }

    private static final class Repeat {
        long from;
        int count;
        String last;
    }

    private final File dir;
    private final ZoneId zone;
    private final Map<String, Repeat> repeats = new HashMap<>();
    private final Map<String, Long> errors = new HashMap<>();
    private final StringBuilder buffer = new StringBuilder();
    private String bufferDay = "", day = "";
    private long published;
    private int bytes;
    private boolean urgent, crashed, full;

    public LogBook(File dir, ZoneId zone) {
        this.dir = dir;
        this.zone = zone;
        try {
            String[] s = new String(read(new File(dir, "stav")), StandardCharsets.UTF_8).split("\n");
            published = Long.parseLong(s[0]);
            day = s[1];
            bytes = Integer.parseInt(s[2]);
            crashed = urgent = "1".equals(s[3]);
        } catch (Exception ignored) {
            // První spuštění, nebo poškozený stav: začne se znovu.
        }
    }

    /** Hláška; opakované (lišící se jen čísly a adresami) se po třetí za půl hodiny jen počítají. */
    public void add(long now, char level, String tag, String message, String trace) {
        String key = tag + '|' + NUMBER.matcher(HEX.matcher(MAC.matcher(message).replaceAll("#")).replaceAll("#")).replaceAll("#");
        Repeat r = repeats.get(key);
        if (r != null && (now - r.from >= PERIOD || now < r.from)) {
            summary(now, r);
            r = null;
        }
        if (r == null) {
            if (repeats.size() >= TEMPLATES) sweep(now, true);
            repeats.put(key, r = new Repeat());
            r.from = now;
        }
        String text = level + "/" + tag + ": " + (message.length() > LONGEST ? message.substring(0, LONGEST) + " …" : message);
        r.last = text;
        if (++r.count > FIRST && level != 'E') return;
        line(now, level != 'I', text + (trace == null || trace.isEmpty() ? "" : "\n" + (trace.length() > LONGEST ? trace.substring(0, LONGEST) + " …" : trace)));
    }

    /** Chyba: do složky hned, stejná nejvýš jednou za 30 minut. */
    public void error(long now, String key) {
        Long last = errors.get(key);
        if (last != null && now >= last && now - last < PERIOD) return;
        if (errors.size() >= TEMPLATES) errors.clear();
        errors.put(key, now);
        urgent = true;
    }

    /** Pád: uloží se uvnitř aplikace a do složky se dostane hned při dalším startu. */
    public void crash(long now, String text) throws IOException {
        line(now, true, "E/Crash: " + text);
        crashed = urgent = true;
        save(now);
    }

    private void summary(long now, Repeat r) {
        if (r.count > FIRST) line(now, false, "opakováno ještě " + (r.count - FIRST) + "× od " + TIME.format(Instant.ofEpochMilli(r.from).atZone(zone)).substring(11, 16) + ", naposledy " + r.last);
    }

    private void sweep(long now, boolean all) {
        for (Iterator<Repeat> i = repeats.values().iterator(); i.hasNext(); ) {
            Repeat r = i.next();
            if (!all && now >= r.from && now - r.from < PERIOD) continue;
            summary(now, r);
            i.remove();
        }
    }

    private void line(long now, boolean important, String text) {
        String t = TIME.format(Instant.ofEpochMilli(now).atZone(zone)), d = t.substring(0, 10);
        if (!d.equals(day)) {
            day = d;
            bytes = 0;
            full = false;
        }
        if (!d.equals(bufferDay)) {
            flushQuietly();
            bufferDay = d;
        }
        String s = t + " " + text + "\n";
        int n = s.getBytes(StandardCharsets.UTF_8).length, limit = DAY_MAX - 1024 - (important ? 0 : RESERVE);
        if (bytes + n > limit) {
            if (full) return;
            full = true;
            s = t + " I/Log: denní limit 2 MB, dál jen varování a chyby, dokud se vejdou\n";
            n = s.getBytes(StandardCharsets.UTF_8).length;
            if (bytes + n > DAY_MAX - 512) return;
        }
        buffer.append(s);
        bytes += n;
    }

    private void flushQuietly() {
        try {
            flush();
        } catch (IOException ignored) {
            buffer.setLength(0);
        }
    }

    private void flush() throws IOException {
        if (buffer.length() == 0) return;
        write(new File(dir, bufferDay + ".txt"), buffer.toString().getBytes(StandardCharsets.UTF_8), true);
        buffer.setLength(0);
    }

    /** Uloží hlášky uvnitř aplikace. */
    public void save(long now) throws IOException {
        sweep(now, false);
        boolean any = buffer.length() > 0;
        flush();
        if (any) state();
    }

    private void state() throws IOException {
        write(new File(dir, "stav"), (published + "\n" + day + "\n" + bytes + "\n" + (crashed ? 1 : 0) + "\n").getBytes(StandardCharsets.UTF_8), false);
    }

    /** Má se teď psát do složky? */
    public boolean due(long now) {
        if (buffer.length() == 0 && waiting().isEmpty()) return false;
        return crashed || now < published || now - published >= (urgent ? ERROR_GAP : PERIOD);
    }

    /** Připíše vše uložené do složky. Vrací název posledního souboru, null = nebylo co psát. */
    public String publish(long now, Folder to, String device, String header, int keep) throws Exception {
        save(now);
        List<File> files = waiting();
        String last = null;
        // Neúspěšný zápis se zkusí až za 30 minut, text zůstává uvnitř aplikace.
        published = now;
        urgent = crashed = false;
        state();
        for (File f : files) {
            String name = name(device, f.getName().substring(0, 10));
            boolean fresh = !to.names().contains(name);
            byte[] text = read(f);
            if (fresh) {
                byte[] h = (header + "\n").getBytes(StandardCharsets.UTF_8), all = Arrays.copyOf(h, h.length + text.length);
                System.arraycopy(text, 0, all, h.length, text.length);
                text = all;
            }
            to.append(name, text);
            f.delete();
            last = name;
            if (fresh) prune(to, device, keep);
        }
        return last;
    }

    private static void prune(Folder to, String device, int keep) throws Exception {
        List<String> own = own(to, device);
        for (int i = Math.max(1, keep); i < own.size(); i++) to.delete(own.get(i));
    }

    /** Logy tohoto zařízení přesného tvaru názvu, nejnovější první. */
    public static List<String> own(Folder to, String device) throws Exception {
        Pattern p = Pattern.compile(Pattern.quote(device) + " \\d{4}-\\d{2}-\\d{2}\\.log\\.txt");
        List<String> l = new ArrayList<>();
        for (String n : to.names()) if (p.matcher(n).matches()) l.add(n);
        Collections.sort(l, Collections.reverseOrder());
        return l;
    }

    /** Smaže logy tohoto zařízení ve složce i uvnitř aplikace. Vrací počet souborů ve složce. */
    public int clear(Folder to, String device) throws Exception {
        buffer.setLength(0);
        repeats.clear();
        urgent = crashed = false;
        for (File f : waiting()) f.delete();
        List<String> own = own(to, device);
        for (String n : own) to.delete(n);
        return own.size();
    }

    /** Vypnutí: co se ještě neuložilo, se zahodí; uložené soubory zůstanou. */
    public void drop() {
        buffer.setLength(0);
        repeats.clear();
        urgent = false;
    }

    private List<File> waiting() {
        List<File> l = new ArrayList<>();
        File[] all = dir.listFiles();
        if (all != null) for (File f : all) if (f.getName().matches("\\d{4}-\\d{2}-\\d{2}\\.txt")) l.add(f);
        Collections.sort(l);
        return l;
    }

    public static String name(String device, String day) {
        return device + " " + day + ".log.txt";
    }

    public static String today(long now, ZoneId zone) {
        return DAY.format(Instant.ofEpochMilli(now).atZone(zone));
    }

    /** Název zařízení pro název souboru: bez znaků, které Windows nebo Android v názvu nedovolí. */
    public static String device(String name) {
        String n = (name == null ? "" : name).replaceAll("[\\\\/:*?\"<>|\\p{Cntrl}]+", " ").replaceAll("\\s+", " ").trim();
        if (n.length() > 40) n = n.substring(0, 40).trim();
        return n.replaceAll("^[. ]+|[. ]+$", "");
    }

    private static byte[] read(File f) throws IOException {
        byte[] b = new byte[(int) f.length()];
        int n = 0;
        try (FileInputStream in = new FileInputStream(f)) {
            for (int k; n < b.length && (k = in.read(b, n, b.length - n)) > 0; ) n += k;
        }
        return n == b.length ? b : Arrays.copyOf(b, n);
    }

    private static void write(File f, byte[] data, boolean append) throws IOException {
        f.getParentFile().mkdirs();
        try (FileOutputStream out = new FileOutputStream(f, append)) {
            out.write(data);
        }
    }
}
