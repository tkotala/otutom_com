package com.otutom.notes.tasks;

import java.time.LocalDate;
import java.time.LocalDateTime;
import java.time.LocalTime;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

/**
 * Noční klid (od 0.9.25): období, kdy aplikace pozastaví všechna upozornění; po jeho konci se doručí.
 * Zápis v předvolbách: pravidla oddělená „;“, každé „dny HH:MM-HH:MM“, dny = bity po=1, út=2 … ne=64.
 * Konec před začátkem = přes půlnoc (začíná ve vybraný den, končí další den); stejný začátek a konec = celý den.
 * Windows: Core/Tasks/QuietHours.cs, vektory „klid“ v windows/vectors/tasks.json.
 */
public final class QuietHours {
    private static final Pattern RULE = Pattern.compile("(\\d{1,3}) (\\d{1,2}):(\\d{2})-(\\d{1,2}):(\\d{2})");

    public static final class Rule {
        public final int days;
        public final LocalTime from, to;

        public Rule(int days, LocalTime from, LocalTime to) {
            this.days = days & 127;
            this.from = from;
            this.to = to;
        }

        boolean on(LocalDate d) { return (days & (1 << (d.getDayOfWeek().getValue() - 1))) != 0; }

        @Override
        public String toString() { return days + " " + hm(from) + "-" + hm(to); }
    }

    public final List<Rule> rules;

    public QuietHours(List<Rule> rules) { this.rules = Collections.unmodifiableList(new ArrayList<>(rules)); }

    public static QuietHours parse(String s) {
        List<Rule> out = new ArrayList<>();
        if (s != null) {
            for (String part : s.split(";")) {
                Matcher m = RULE.matcher(part.trim());
                if (!m.matches()) continue;
                int h1 = Integer.parseInt(m.group(2)), m1 = Integer.parseInt(m.group(3)), h2 = Integer.parseInt(m.group(4)), m2 = Integer.parseInt(m.group(5));
                if (h1 > 23 || h2 > 23 || m1 > 59 || m2 > 59) continue;
                Rule r = new Rule(Integer.parseInt(m.group(1)), LocalTime.of(h1, m1), LocalTime.of(h2, m2));
                if (r.days != 0) out.add(r);
            }
        }
        return new QuietHours(out);
    }

    @Override
    public String toString() {
        StringBuilder b = new StringBuilder();
        for (Rule r : rules) b.append(b.length() == 0 ? "" : ";").append(r);
        return b.toString();
    }

    static String hm(LocalTime t) {
        return (t.getHour() < 10 ? "0" : "") + t.getHour() + (t.getMinute() < 10 ? ":0" : ":") + t.getMinute();
    }

    /** Kdy smí upozornění z času t ven: t mimo klid, jinak konec klidu (navazující období se spojí). */
    public LocalDateTime release(LocalDateTime t) {
        for (int guard = 0; guard < 32; guard++) {
            LocalDateTime end = null;
            for (Rule r : rules) {
                for (int back = 1; back >= 0; back--) {
                    LocalDate d = t.toLocalDate().minusDays(back);
                    if (!r.on(d)) continue;
                    LocalDateTime a = d.atTime(r.from), b = r.to.isAfter(r.from) ? d.atTime(r.to) : d.plusDays(1).atTime(r.to);
                    if (!t.isBefore(a) && t.isBefore(b) && (end == null || b.isAfter(end))) end = b;
                }
            }
            if (end == null) return t;
            t = end;
        }
        return t;
    }

    public boolean quiet(LocalDateTime t) { return !release(t).equals(t); }
}
