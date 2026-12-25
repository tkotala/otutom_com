package com.otutom.notes.core;

import java.util.ArrayList;
import java.util.List;

/**
 * Historie nechtěných ukončení aplikace na tomto zařízení (0.9.35). Zůstává jen v zařízení, bez obsahu zpráv. Upozornění v Nastavení
 * se z ní odvodí, až když se ukončování opakuje; co udělal uživatel nebo aktualizace, se nepočítá.
 */
public final class RunHistory {
    public static final String CRASH = "pad", ANR = "nereaguje", MEMORY = "pamet", SYSTEM = "system";
    public static final long DAY = 24 * 3600_000L;
    private static final int KEEP = 50, LIMIT = 3;

    public enum Step { LOG, BATTERY, SHIZUKU, SHOW }

    public static final class Entry {
        public final long end, start;
        public final String cause;
        /** Stálé oznámení bylo skryté. */
        public final boolean hidden;

        public Entry(long end, long start, String cause, boolean hidden) {
            this.end = end;
            this.start = start;
            this.cause = cause;
            this.hidden = hidden;
        }
    }

    public static final class Advice {
        public final int count;
        public final String cause;
        /** Nejdelší výpadek v ms. */
        public final long gap;
        public final Step step;

        Advice(int count, String cause, long gap, Step step) {
            this.count = count;
            this.cause = cause;
            this.gap = gap;
            this.step = step;
        }
    }

    private RunHistory() {}

    /**
     * Příčina podle ApplicationExitInfo (hodnoty REASON_*), nebo null, když nejde o závadu. running = měla běžet služba;
     * ukončení aplikace odložené na pozadí je běžné. lmk = zařízení hlásí nedostatek paměti zvlášť.
     */
    public static String cause(int reason, int status, boolean running, boolean lmk) {
        switch (reason) {
            case 4: case 5: case 7: return CRASH;
            case 6: return ANR;
            case 2:
                if (status != 9) return CRASH; // jiný signál než SIGKILL je chyba aplikace
                return !running ? null : lmk ? SYSTEM : MEMORY;
            case 3: return running ? MEMORY : null;
            case 9: case 13: case 14: return running ? SYSTEM : null;
            default: return null;
        }
    }

    public static List<Entry> parse(String s) {
        List<Entry> out = new ArrayList<>();
        for (String l : (s == null ? "" : s).split("\n")) {
            String[] p = l.split("\\|");
            if (p.length != 4) continue;
            try {
                out.add(new Entry(Long.parseLong(p[0]), Long.parseLong(p[1]), p[2], "1".equals(p[3])));
            } catch (NumberFormatException ignored) {
            }
        }
        return out;
    }

    /** Text k uložení: nejvýš 30 dní a 50 záznamů. */
    public static String format(List<Entry> all, long now) {
        List<Entry> l = new ArrayList<>();
        for (Entry e : all) if (e.end > now - 30 * DAY) l.add(e);
        StringBuilder b = new StringBuilder();
        for (Entry e : l.subList(Math.max(0, l.size() - KEEP), l.size()))
            b.append(e.end).append('|').append(e.start).append('|').append(e.cause).append('|').append(e.hidden ? 1 : 0).append('\n');
        return b.toString();
    }

    /** Doporučení, nebo null: od 3 závad za 7 dní po posledním skrytí upozornění. Rozhoduje nejčastější příčina, při shodě novější. */
    public static Advice advice(List<Entry> all, long now, long dismissed, boolean batteryFree, boolean shizuku) {
        List<Entry> l = new ArrayList<>();
        for (Entry e : all) if (e.end > now - 7 * DAY && e.end > dismissed) l.add(e);
        if (l.size() < LIMIT) return null;
        String cause = null;
        int best = 0;
        long gap = 0;
        boolean hidden = true;
        for (Entry e : l) {
            int n = 0;
            for (Entry x : l) if (x.cause.equals(e.cause)) n++;
            if (n >= best) {
                best = n;
                cause = e.cause;
            }
            gap = Math.max(gap, e.start - e.end);
            hidden &= e.hidden;
        }
        Step step = CRASH.equals(cause) || ANR.equals(cause) ? Step.LOG
                : !batteryFree ? Step.BATTERY : !shizuku ? Step.SHIZUKU : hidden ? Step.SHOW : Step.LOG;
        return new Advice(l.size(), cause, gap, step);
    }
}
