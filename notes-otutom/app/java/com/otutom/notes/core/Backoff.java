package com.otutom.notes.core;

import java.util.HashMap;
import java.util.Map;

/**
 * Kdy znovu zkusit zařízení nebo adresu, která neodpověděla, a jak často skenovat Bluetooth.
 * Čas předává volající a musí to být čas od startu telefonu (počítá i spánek).
 */
public final class Backoff {
    private static final long MIN = 60_000L;
    /** Rozestupy po neúspěchu, když zařízení nemá přímé spojení. */
    public static final long[] OFFLINE = {MIN, 2 * MIN, 5 * MIN, 10 * MIN, 20 * MIN, 30 * MIN};
    /** Bluetooth jako záloha vedle navázané LAN. */
    public static final long[] BACKUP = {5 * MIN, 15 * MIN, 30 * MIN};
    /** Zařízení se právě samo ohlásilo (reklama BLE, UDP). */
    public static final long[] NEARBY = {15_000L, 30_000L, 2 * MIN};
    /** Ohlášení bez značky (Windows), za kterým bylo naposledy už spojené zařízení. */
    public static final long[] UNTAGGED = {30 * MIN, 120 * MIN};

    public static final long SCAN_VISIBLE_MS = 12_000L, SCAN_BACKGROUND_MS = 10_000L;
    private static final long RECENT_MS = 10 * MIN;

    /** Klíč → {počet pokusů bez spojení, čas posledního}. */
    private final Map<String, long[]> tries = new HashMap<>();

    public synchronized boolean ready(String key, long now, long[] steps) {
        long[] t = tries.get(key);
        if (t == null) return true;
        long step = steps[(int) Math.min(t[0], steps.length) - 1];
        // Pravidelný průchod je po minutě; malá tolerance, aby pokus nevyšel až na ten další.
        return now - t[1] >= step - Math.min(5_000L, step / 10);
    }

    public synchronized void tried(String key, long now) {
        long[] t = tries.get(key);
        tries.put(key, new long[]{t == null ? 1 : t[0] + 1, now});
    }

    /** Spojení se navázalo, nebo se má zkusit hned. */
    public synchronized void forget(String key) {
        tries.remove(key);
    }

    /** Pauza mezi skeny Bluetooth; sinceChange = jak dávno se ztratilo spojení nebo změnila síť. */
    public static long scanPause(boolean visible, boolean allConnected, long sinceChange) {
        if (visible) return 8_000L;
        if (allConnected) return 10 * MIN - SCAN_BACKGROUND_MS;
        return (sinceChange < RECENT_MS ? MIN : 5 * MIN) - SCAN_BACKGROUND_MS;
    }
}
