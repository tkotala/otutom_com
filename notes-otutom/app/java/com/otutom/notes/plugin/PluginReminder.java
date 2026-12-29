package com.otutom.notes.plugin;

import com.otutom.notes.core.Lang;
import java.io.IOException;
import java.time.LocalDate;
import java.time.LocalDateTime;
import java.time.LocalTime;
import java.util.Map;

import com.otutom.notes.core.Json;

/**
 * Denní upozornění doplňku (od 0.9.29, oprávnění „upozorneni“): každý den v daný čas, pokud kolekce ještě nemá
 * záznam s dnešním polem „datum“ (RRRR-MM-DD). Aplikace to pozná sama, doplněk se ke kontrole nespouští, takže
 * platí i záznamy z jiného zařízení. Nastavení je jen v tomto zařízení (místní hodnota doplňku pod LOCAL_KEY,
 * kterou doplněk přes notes.local nevidí). Stejné chování: PluginReminder.cs, případy windows/vectors/plugin-reminder.json.
 */
public final class PluginReminder {
    /** Klíč místní hodnoty; „#“ doplněk v notes.local použít nesmí. */
    public static final String LOCAL_KEY = "#upozorneni";
    public static final int MAX_TEXT = 200;

    public final LocalTime time;
    public final String title, text, collection;

    private PluginReminder(LocalTime time, String title, String text, String collection) {
        this.time = time;
        this.title = title;
        this.text = text;
        this.collection = collection;
    }

    /** Uložené nastavení; null = vypnuto nebo nečitelné. */
    public static PluginReminder parse(String json) {
        if (json == null) return null;
        try {
            Object o = Json.parse(json);
            return o instanceof Map ? from((Map<?, ?>) o, null) : null;
        } catch (IOException | RuntimeException e) {
            return null;
        }
    }

    /** Ověří zadání doplňku a vrátí JSON k uložení; null = vypnout. */
    public static String normalize(PluginPackage pkg, String json) throws IOException {
        if (!pkg.permissions.contains("upozorneni")) throw new IOException(Lang.t("Doplněk nemá oprávnění k upozorněním"));
        if (json == null) return null;
        Object o = Json.parse(json);
        if (o == null) return null;
        if (!(o instanceof Map)) throw new IOException(Lang.t("Upozornění musí být objekt"));
        PluginReminder r = from((Map<?, ?>) o, pkg);
        return "{\"cas\":" + Json.quote(r.timeText()) + ",\"nazev\":" + Json.quote(r.title) + ",\"text\":" + Json.quote(r.text)
                + ",\"kolekce\":" + Json.quote(r.collection) + "}";
    }

    private static PluginReminder from(Map<?, ?> m, PluginPackage pkg) throws IOException {
        Object cas = m.get("cas"), kolekce = m.get("kolekce");
        if (!(cas instanceof String) || !((String) cas).matches("([01]?\\d|2[0-3]):[0-5]\\d")) throw new IOException(Lang.t("Čas upozornění musí být HH:MM"));
        String[] hm = ((String) cas).split(":");
        if (!(kolekce instanceof String)) throw new IOException(Lang.t("Upozornění nemá kolekci"));
        if (pkg != null) {
            boolean known = false;
            for (PluginPackage.Collection x : pkg.collections) known |= x.id.equals(kolekce);
            if (!known) throw new IOException(Lang.t("Doplněk nemá kolekci {0}", kolekce));
        }
        String title = text(m.get("nazev")), body = text(m.get("text"));
        if (title.isEmpty()) title = pkg != null ? pkg.title() : "";
        return new PluginReminder(LocalTime.of(Integer.parseInt(hm[0]), Integer.parseInt(hm[1])), title, body, (String) kolekce);
    }

    private static String text(Object o) {
        String s = o instanceof String ? ((String) o).trim() : "";
        return s.length() > MAX_TEXT ? s.substring(0, MAX_TEXT) : s;
    }

    public String timeText() { return String.format(java.util.Locale.ROOT, "%02d:%02d", time.getHour(), time.getMinute()); }

    /** Nejbližší čas upozornění ostře po t. */
    public LocalDateTime nextAfter(LocalDateTime t) {
        LocalDateTime d = t.toLocalDate().atTime(time);
        return d.isAfter(t) ? d : d.plusDays(1);
    }

    /** Má kolekce záznam s polem „datum“ rovným dni? (Záznamy jako JSON text, smazané už vynechané.) */
    public static boolean doneOn(Iterable<String> records, LocalDate day) {
        String d = day.toString();
        for (String j : records) {
            if (j == null || !j.contains(d)) continue;
            try {
                Object o = Json.parse(j);
                if (o instanceof Map && d.equals(((Map<?, ?>) o).get("datum"))) return true;
            } catch (IOException | RuntimeException ignored) {
                // poškozený záznam se nepočítá
            }
        }
        return false;
    }

    /**
     * Kontrola od last do now: čas upozornění, který mezitím nastal, pokud je ze dne now (pozdě v noci se včerejší
     * neukazuje ráno); jinak null. Ukázat jen tehdy, když doneOn(…, výsledek.toLocalDate()) je false.
     */
    public LocalDateTime dueBetween(LocalDateTime last, LocalDateTime now) {
        LocalDateTime today = now.toLocalDate().atTime(time);
        return !today.isAfter(now) && today.isAfter(last) ? today : null;
    }
}
