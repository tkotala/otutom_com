package com.otutom.notes.tasks;

import java.time.LocalDate;
import java.time.LocalTime;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.List;

/** Nesplněné úkoly ze všech projektů po dnech. */
public final class Agenda {
    public static final int DAYS = 7;

    /** Řádek: nadpis (task null; day null = Po termínu), nebo úkol. */
    public static final class Row {
        public final LocalDate day;
        public final Task task;
        /** Řádek patří upozornění, jinak termínu. */
        public final boolean remind;
        Row(LocalDate day, Task task, boolean remind) { this.day = day; this.task = task; this.remind = remind; }
        public TaskTime time() { return remind ? task.remind : task.due; }
    }

    private Agenda() {}

    /** Zmeškané upozornění a zmeškaný termín opakovaného úkolu jsou Po termínu, jiný zmeškaný termín se přenáší na dnešek.
     *  Opakovaný úkol je jen jednou: zpožděný Po termínu, jinak v nejbližším svém dni. */
    public static List<Row> of(List<Task> tasks, LocalDate today, int days) {
        List<Row> late = new ArrayList<>(), carried = new ArrayList<>();
        List<List<Row>> byDay = new ArrayList<>();
        for (int i = 0; i < days; i++) byDay.add(new ArrayList<>());
        for (Task t : tasks) {
            if (t.done()) continue;
            for (int k = 0; k < 2; k++) {
                boolean remind = k == 1;
                TaskTime time = remind ? t.remind : t.due;
                if (time == null) continue;
                boolean past = remind ? time.date.isBefore(today) : time.shown(false).toLocalDate().isBefore(today);
                if (past) {
                    // Opakovaný úkol s prošlým termínem je zpožděný (od 0.9.25): splnění ho posune za dnešek.
                    (remind || time.repeat != null ? late : carried).add(new Row(null, t, remind));
                }
                // Opakovaný úkol je v Agendě jen jednou (uživatel 18. 12.): zpožděný Po termínu, jinak v nejbližším dni.
                if (past && time.repeat != null) continue;
                for (LocalDate d : time.days(remind, today, days)) {
                    byDay.get((int) (d.toEpochDay() - today.toEpochDay())).add(new Row(d, t, remind));
                    if (time.repeat != null) break;
                }
            }
        }
        // Celodenní se řadí za ty s hodinou téhož dne.
        late.sort(Comparator.comparing((Row r) -> r.time().time == null ? r.time().start().plusDays(1) : r.time().start()));
        Comparator<Row> inDay = Comparator.comparing((Row r) -> r.time().time, Comparator.nullsLast(Comparator.<LocalTime>naturalOrder()));
        List<Row> out = new ArrayList<>();
        if (!late.isEmpty()) {
            out.add(new Row(null, null, true));
            out.addAll(late);
        }
        carried.sort(inDay);
        for (int i = 0; i < days; i++) {
            List<Row> l = byDay.get(i);
            l.sort(inDay);
            if (i == 0) {
                int own = l.size();
                for (Row r : carried) {
                    boolean there = false;
                    for (int j = 0; j < own; j++) there |= l.get(j).task == r.task;
                    if (!there) l.add(new Row(today, r.task, false));
                }
            }
            out.add(new Row(today.plusDays(i), null, false));
            out.addAll(l);
        }
        return out;
    }
}
