package com.otutom.notes.plugin;

import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Paths;
import java.time.LocalDate;
import java.time.LocalDateTime;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;

import com.otutom.notes.core.Json;

/** Denní upozornění doplňků: společné případy s C# (windows/vectors/plugin-reminder.json). */
public final class PluginReminderTest {
    private static int count;

    public static void main(String[] a) throws Exception {
        Map<?, ?> v = (Map<?, ?>) Json.parse(new String(Files.readAllBytes(Paths.get(a[0])), StandardCharsets.UTF_8));
        for (Object o : (List<?>) v.get("parse")) {
            Map<?, ?> c = (Map<?, ?>) o;
            PluginReminder r = PluginReminder.parse((String) c.get("json"));
            if (c.get("cas") == null) check(r == null, "parse " + c.get("json"));
            else check(r != null && r.timeText().equals(c.get("cas")) && r.title.equals(c.get("nazev")) && r.collection.equals(c.get("kolekce")), "parse " + c.get("json"));
        }
        for (Object o : (List<?>) v.get("next")) {
            Map<?, ?> c = (Map<?, ?>) o;
            PluginReminder r = reminder((String) c.get("cas"));
            check(r.nextAfter(LocalDateTime.parse((String) c.get("t"))).equals(LocalDateTime.parse((String) c.get("next"))), "next " + c);
        }
        for (Object o : (List<?>) v.get("due")) {
            Map<?, ?> c = (Map<?, ?>) o;
            LocalDateTime d = reminder((String) c.get("cas")).dueBetween(LocalDateTime.parse((String) c.get("last")), LocalDateTime.parse((String) c.get("now")));
            Object want = c.get("due");
            check(want == null ? d == null : d != null && d.equals(LocalDateTime.parse((String) want)), "due " + c);
        }
        for (Object o : (List<?>) v.get("done")) {
            Map<?, ?> c = (Map<?, ?>) o;
            List<String> rows = new ArrayList<>();
            for (Object x : (List<?>) c.get("zaznamy")) rows.add((String) x);
            check(PluginReminder.doneOn(rows, LocalDate.parse((String) c.get("den"))) == (Boolean) c.get("hotovo"), "done " + c);
        }
        System.out.println("Upozornění doplňků: " + count + " případů OK");
    }

    private static PluginReminder reminder(String cas) {
        return PluginReminder.parse("{\"cas\":\"" + cas + "\",\"kolekce\":\"c\"}");
    }

    private static void check(boolean ok, String what) {
        if (!ok) throw new AssertionError(what);
        count++;
    }
}
