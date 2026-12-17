package com.otutom.notes.tasks;

import java.time.DateTimeException;
import java.time.LocalDate;
import java.time.LocalDateTime;
import java.time.LocalTime;
import java.time.temporal.ChronoUnit;
import java.util.ArrayList;
import java.util.List;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

/**
 * Čas úkolu v zápisu Org bez závorek: „2026-12-17 19:39-20:00 .+1w -1d“.
 * Opakovač: + přičte jednou, ++ přičítá do budoucna, .+ počítá ode dneška. „-1d“ = posun zobrazení.
 */
public final class TaskTime {
    private static final Pattern FORM = Pattern.compile(
            "(\\d{4})-(\\d{2})-(\\d{2})(?: (\\d{1,2}):(\\d{2})(?:-(\\d{1,2}):(\\d{2}))?)?"
                    + "(?: (\\+\\+|\\.\\+|\\+)(\\d{1,3})([hdwmy]))?(?: -(\\d{1,3})([hdwmy]))?");

    public final LocalDate date;
    /** null = celý den. */
    public final LocalTime time, end;
    /** „+“, „++“, „.+“, nebo null = neopakuje se. */
    public final String repeat;
    public final int every;
    public final char everyUnit;
    /** 0 = bez posunu. */
    public final int shift;
    public final char shiftUnit;

    public TaskTime(LocalDate date, LocalTime time, LocalTime end, String repeat, int every, char everyUnit, int shift, char shiftUnit) {
        this.date = date;
        this.time = time;
        this.end = time == null ? null : end;
        this.repeat = every > 0 ? repeat : null;
        this.every = this.repeat == null ? 0 : every;
        this.everyUnit = this.repeat == null ? 'd' : everyUnit;
        this.shift = shift;
        this.shiftUnit = shift == 0 ? 'd' : shiftUnit;
    }

    /** null = prázdný nebo neplatný zápis. */
    public static TaskTime parse(String s) {
        if (s == null) return null;
        Matcher m = FORM.matcher(s);
        if (!m.matches()) return null;
        try {
            return new TaskTime(LocalDate.of(n(m, 1), n(m, 2), n(m, 3)),
                    m.group(4) == null ? null : LocalTime.of(n(m, 4), n(m, 5)),
                    m.group(6) == null ? null : LocalTime.of(n(m, 6), n(m, 7)),
                    m.group(8), m.group(9) == null ? 0 : n(m, 9), m.group(10) == null ? 'd' : m.group(10).charAt(0),
                    m.group(11) == null ? 0 : n(m, 11), m.group(12) == null ? 'd' : m.group(12).charAt(0));
        } catch (DateTimeException e) {
            return null;
        }
    }

    private static int n(Matcher m, int g) { return Integer.parseInt(m.group(g)); }

    @Override
    public String toString() {
        StringBuilder b = new StringBuilder(date.toString());
        if (time != null) b.append(' ').append(hm(time));
        if (end != null) b.append('-').append(hm(end));
        if (repeat != null) b.append(' ').append(repeat).append(every).append(everyUnit);
        if (shift != 0) b.append(" -").append(shift).append(shiftUnit);
        return b.toString();
    }

    private static String hm(LocalTime t) {
        return (t.getHour() < 10 ? "0" : "") + t.getHour() + (t.getMinute() < 10 ? ":0" : ":") + t.getMinute();
    }

    public LocalDateTime start() { return date.atTime(time == null ? LocalTime.MIDNIGHT : time); }

    static LocalDateTime plus(LocalDateTime t, long n, char unit) {
        switch (unit) {
            case 'h': return t.plusHours(n);
            case 'w': return t.plusWeeks(n);
            case 'm': return t.plusMonths(n);
            case 'y': return t.plusYears(n);
            default: return t.plusDays(n);
        }
    }

    /** Další výskyt po splnění, null = neopakuje se. */
    public TaskTime next(LocalDateTime now) {
        if (repeat == null) return null;
        LocalDateTime t = start();
        if (repeat.equals(".+")) {
            t = now.toLocalDate().atTime(t.toLocalTime());
            if (everyUnit == 'h') t = t.withHour(now.getHour());
            t = plus(t, every, everyUnit);
        } else if (repeat.equals("+")) {
            t = plus(t, every, everyUnit);
        } else {
            do t = plus(t, every, everyUnit); while (!t.isAfter(now));
        }
        LocalTime e = end == null ? null : end.plusMinutes(ChronoUnit.MINUTES.between(time, t.toLocalTime()));
        // Hodinový opakovač potřebuje čas i u celodenního úkolu, jinak by se neposunul.
        LocalTime s = time == null && everyUnit != 'h' ? null : t.toLocalTime();
        return new TaskTime(t.toLocalDate(), s, e, repeat, every, everyUnit, shift, shiftUnit);
    }

    /** Začátek s posunem zobrazení: předstih (early) dřív, zpoždění později. */
    LocalDateTime shown(boolean early) { return plus(start(), early ? -shift : shift, shiftUnit); }

    /** Dny od from (včetně), na které úkol během days dnů připadá. */
    List<LocalDate> days(boolean early, LocalDate from, int days) {
        List<LocalDate> out = new ArrayList<>();
        LocalDateTime first = shown(early), a = from.atStartOfDay(), b = from.plusDays(days).atStartOfDay();
        if (repeat == null) {
            if (!first.isBefore(a) && first.isBefore(b)) out.add(first.toLocalDate());
            return out;
        }
        long i = 0;
        if (first.isBefore(a)) {
            ChronoUnit u = everyUnit == 'h' ? ChronoUnit.HOURS : everyUnit == 'w' ? ChronoUnit.WEEKS : everyUnit == 'm' ? ChronoUnit.MONTHS
                    : everyUnit == 'y' ? ChronoUnit.YEARS : ChronoUnit.DAYS;
            i = u.between(first, a) / every;
        }
        for (; ; i++) {
            LocalDateTime t = plus(first, i * every, everyUnit);
            if (!t.isBefore(b)) return out;
            if (t.isBefore(a)) continue;
            LocalDate d = t.toLocalDate();
            if (out.isEmpty() || !out.get(out.size() - 1).equals(d)) out.add(d);
        }
    }

    /** Kdy oznámit: začátek s předstihem, celodenní úkol v 9:00. */
    public LocalDateTime alarm() {
        return plus(date.atTime(time == null ? LocalTime.of(9, 0) : time), -shift, shiftUnit);
    }
}
