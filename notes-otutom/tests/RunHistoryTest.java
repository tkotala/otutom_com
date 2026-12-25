package com.otutom.notes.core;

import java.util.ArrayList;
import java.util.List;
import java.util.Objects;

/** Běh na pozadí: co je závada, ukládání historie a kdy upozornit. */
public final class RunHistoryTest {
    private static int count;
    private static final long NOW = 1_800_000_000_000L, H = 3600_000L;

    public static void main(String[] a) {
        eq(RunHistory.cause(4, 0, false, true), "pad");
        eq(RunHistory.cause(5, 11, false, true), "pad");
        eq(RunHistory.cause(6, 0, false, true), "nereaguje");
        eq(RunHistory.cause(2, 9, true, true), "system");
        eq(RunHistory.cause(2, 9, true, false), "pamet");
        eq(RunHistory.cause(2, 9, false, false), null);
        eq(RunHistory.cause(2, 31, true, true), "pad");
        eq(RunHistory.cause(3, 0, true, true), "pamet");
        eq(RunHistory.cause(3, 0, false, true), null);
        for (int r : new int[]{0, 1, 8, 10, 11, 12, 15, 16}) eq(RunHistory.cause(r, 0, true, true), null);
        for (int r : new int[]{9, 13, 14}) eq(RunHistory.cause(r, 0, true, true), "system");

        List<RunHistory.Entry> l = new ArrayList<>();
        l.add(e(31 * 24, "system", false));
        for (int i = 60; i > 0; i--) l.add(e(i, "pamet", true));
        List<RunHistory.Entry> back = RunHistory.parse(RunHistory.format(l, NOW));
        eq(back.size(), 50);
        eq(back.get(49).end, NOW - H);
        eq(back.get(49).cause, "pamet");
        eq(back.get(49).hidden, true);
        eq(RunHistory.parse(null).size(), 0);
        eq(RunHistory.parse("x|y|z|1\n\n1|2|3").size(), 0);

        l.clear();
        l.add(e(8 * 24, "system", true));
        l.add(e(3, "system", true));
        l.add(e(2, "system", true));
        eq(RunHistory.advice(l, NOW, 0, true, true), null); // jen dvě za 7 dní
        l.add(e(1, "pad", true));
        RunHistory.Advice d = RunHistory.advice(l, NOW, 0, false, false);
        eq(d.count, 3);
        eq(d.cause, "system");
        eq(d.gap, 60_000L);
        eq(d.step, RunHistory.Step.BATTERY);
        eq(RunHistory.advice(l, NOW, 0, true, false).step, RunHistory.Step.SHIZUKU);
        eq(RunHistory.advice(l, NOW, 0, true, true).step, RunHistory.Step.SHOW);
        eq(RunHistory.advice(l, NOW, NOW - 3 * H, true, true), null); // po skrytí se počítá znovu
        l.add(e(0, "pad", false));
        eq(RunHistory.advice(l, NOW, 0, false, false).step, RunHistory.Step.LOG); // shoda 2:2, novější je pád
        l.add(e(0, "system", false));
        eq(RunHistory.advice(l, NOW, 0, true, true).step, RunHistory.Step.LOG); // s viditelným oznámením padá také
        System.out.println("Běh na pozadí: " + count + " případů OK");
    }

    private static RunHistory.Entry e(long hoursAgo, String cause, boolean hidden) {
        return new RunHistory.Entry(NOW - hoursAgo * H, NOW - hoursAgo * H + 60_000L, cause, hidden);
    }

    private static void eq(Object got, Object want) {
        count++;
        if (!Objects.equals(got, want)) throw new AssertionError(count + ". má být " + want + ", je " + got);
    }
}
