package com.otutom.notes.core;

/** Rozestupy pokusů o spojení a skenování Bluetooth. */
public final class BackoffTest {
    private static int count;
    private static final long M = 60_000L;

    public static void main(String[] a) {
        // Zařízení mimo dosah, průchod každou minutu po celý den.
        is(minutes(Backoff.OFFLINE, 68).equals("0 1 3 8 18 38 68 "), "rozestupy " + minutes(Backoff.OFFLINE, 68));
        is(minutes(Backoff.BACKUP, 80).equals("0 5 20 50 80 "), "záloha " + minutes(Backoff.BACKUP, 80));
        is(minutes(Backoff.OFFLINE, 1440).split(" ").length <= 54, "za den nejvýš 54 pokusů");

        Backoff b = new Backoff();
        for (int i = 0; i < 20; i++) b.tried("x", 0);
        is(!b.ready("x", 29 * M, Backoff.OFFLINE), "po mnoha neúspěších 30 min");
        is(b.ready("x", 30 * M, Backoff.OFFLINE), "strop je 30 min");
        is(b.ready("jiné", 0, Backoff.OFFLINE), "jiná adresa není dotčená");
        // Zařízení se ohlásilo: dřív, ale ne pořád.
        is(!b.ready("x", 90_000L, Backoff.NEARBY), "ohlášené ne hned po pokusu");
        is(b.ready("x", 2 * M, Backoff.NEARBY), "ohlášené po 2 min");
        b.forget("x");
        is(b.ready("x", 1, Backoff.OFFLINE), "po spojení hned");
        b.tried("x", 0);
        is(b.ready("x", 15_000L, Backoff.NEARBY), "první opakování ohlášeného po 15 s");
        // Ohlášení bez značky od už spojeného zařízení; po výpadku spojení se zkouší zase hned.
        is(minutes(Backoff.UNTAGGED, 300).equals("0 30 150 270 "), "bez značky: " + minutes(Backoff.UNTAGGED, 300));
        b.tried("bez", 0);
        is(!b.ready("bez", 10 * M, Backoff.UNTAGGED), "změna adresy po 10 min spojení nezkouší");
        b.forget("bez");
        is(b.ready("bez", 10 * M, Backoff.UNTAGGED), "po výpadku hned");
        // LAN spadla: kratší rozestup platí hned.
        is(!b.ready("x", 2 * M, Backoff.BACKUP) && b.ready("x", 2 * M, Backoff.OFFLINE), "přechod ze zálohy");
        // Průchod o chvilku dřív než za minutu.
        is(b.ready("x", M - 200, Backoff.OFFLINE), "tolerance průchodu");

        is(Backoff.scanPause(true, true, 99 * M) == 8_000L, "na obrazovce jako dřív");
        is(Backoff.scanPause(false, false, M) == 50_000L, "krátce po ztrátě");
        is(Backoff.scanPause(false, false, 11 * M) == 290_000L, "déle bez spojení");
        is(Backoff.scanPause(false, true, M) == 590_000L, "všechna spojena");
        System.out.println("Backoff: " + count + " kontrol OK");
    }

    private static String minutes(long[] steps, int until) {
        Backoff b = new Backoff();
        StringBuilder s = new StringBuilder();
        for (int m = 0; m <= until; m++) {
            if (!b.ready("k", m * M, steps)) continue;
            b.tried("k", m * M);
            s.append(m).append(' ');
        }
        return s.toString();
    }

    private static void is(boolean ok, String what) {
        if (!ok) throw new AssertionError(what);
        count++;
    }
}
