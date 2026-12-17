package com.otutom.notes.tasks;

import java.io.IOException;
import java.time.LocalDateTime;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;
import java.util.Map;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

import com.otutom.notes.core.Json;

/** Jeden řádek osnovy projektu. Neměnný; změna je nový záznam. */
public final class Task {
    /** Id sekce v úložišti doplňků a kolekce záznamů. */
    public static final String PLUGIN = "otutom.ukoly", PROJECTS = "projekt", TASKS = "ukol", PROJECT_KEY = "p";
    public static final String TODO = "TODO", NEXT = "NEXT", DONE = "DONE";
    private static final Pattern HEAD = Pattern.compile("(?:(TODO|NEXT|DONE)(?:\\s+|$))?(?:\\[#([A-Z])\\]\\s*)?(.*?)(?:(?:^|\\s+):([^\\s:]+(?::[^\\s:]+)*):)?\\s*",
            Pattern.DOTALL);

    public final String id, title, text, parent, order, state, priority;
    public final List<String> tags;
    /** Termín, upozornění a kdy byl uzavřen; null = není. */
    public final TaskTime due, remind, closed;

    public Task(String id, String title, String text, String parent, String order, String state, String priority,
                List<String> tags, TaskTime due, TaskTime remind, TaskTime closed) {
        this.id = id;
        this.title = title;
        this.text = text;
        this.parent = parent;
        this.order = order;
        this.state = state;
        this.priority = priority;
        this.tags = Collections.unmodifiableList(new ArrayList<>(tags));
        this.due = due;
        this.remind = remind;
        this.closed = closed;
    }

    public boolean done() { return DONE.equals(state); }

    public Task at(String parent, String order) {
        return new Task(id, title, text, parent, order, state, priority, tags, due, remind, closed);
    }

    public Task times(TaskTime due, TaskTime remind) {
        return new Task(id, title, text, parent, order, state, priority, tags, due, remind, closed);
    }

    /** První řádek jako v Org: „TODO [#A] Název :štítek1:štítek2:“, další řádky jsou text. */
    public String source() {
        StringBuilder b = new StringBuilder();
        if (!state.isEmpty()) b.append(state).append(' ');
        if (!priority.isEmpty()) b.append("[#").append(priority).append("] ");
        b.append(title);
        if (!tags.isEmpty()) b.append(" :").append(String.join(":", tags)).append(':');
        if (!text.isEmpty()) b.append('\n').append(text);
        return b.toString().trim();
    }

    /** Opak source(). Změna stavu přes zápis se chová stejně jako tlačítko. */
    public Task withSource(String source, LocalDateTime now) {
        String s = source.replace("\r\n", "\n").trim();
        int i = s.indexOf('\n');
        Matcher m = HEAD.matcher(i < 0 ? s : s.substring(0, i));
        if (!m.matches()) return this;
        List<String> t = new ArrayList<>();
        if (m.group(4) != null) Collections.addAll(t, m.group(4).split(":"));
        String to = m.group(1) == null ? "" : m.group(1);
        Task r = new Task(id, m.group(3).trim(), i < 0 ? "" : s.substring(i + 1).trim(), parent, order, state,
                m.group(2) == null ? "" : m.group(2), t, due, remind, closed);
        return to.equals(state) ? r : r.withState(to, now);
    }

    /**
     * Splnění opakovaného úkolu posune jeho časy a stav nechá, jinak se zapíše, kdy byl uzavřen.
     * Termín bez opakovače vedle opakovaného upozornění se zruší.
     */
    public Task withState(String to, LocalDateTime now) {
        if (!DONE.equals(to)) return new Task(id, title, text, parent, order, to, priority, tags, due, remind, null);
        if (!done()) {
            TaskTime d = due == null ? null : due.next(now), r = remind == null ? null : remind.next(now);
            if (d != null || r != null) {
                return new Task(id, title, text, parent, order, state, priority, tags, d, r != null ? r : remind, null);
            }
        }
        return new Task(id, title, text, parent, order, DONE, priority, tags, due, remind,
                new TaskTime(now.toLocalDate(), now.toLocalTime(), null, null, 0, 'd', 0, 'd'));
    }

    public String toJson() {
        StringBuilder b = new StringBuilder("{\"n\":").append(Json.quote(title));
        add(b, "t", text);
        add(b, "r", parent);
        add(b, "p", order);
        add(b, "s", state);
        add(b, "pr", priority);
        add(b, "ti", String.join(":", tags));
        add(b, "pl", due == null ? "" : due.toString());
        add(b, "up", remind == null ? "" : remind.toString());
        add(b, "uz", closed == null ? "" : closed.toString());
        return b.append('}').toString();
    }

    private static void add(StringBuilder b, String key, String value) {
        if (!value.isEmpty()) b.append(",\"").append(key).append("\":").append(Json.quote(value));
    }

    /** Záznam přišel i z cizího zařízení: co nevyhovuje, se bere jako nevyplněné. null = není to úkol. */
    public static Task read(String id, String json) {
        Object o;
        try {
            o = Json.parse(json);
        } catch (IOException e) {
            return null;
        }
        if (!(o instanceof Map)) return null;
        Map<?, ?> m = (Map<?, ?>) o;
        String s = str(m, "s"), pr = str(m, "pr"), ti = str(m, "ti"), p = str(m, "p");
        List<String> tags = new ArrayList<>();
        for (String t : ti.split(":")) if (!t.trim().isEmpty()) tags.add(t.trim());
        return new Task(id, str(m, "n"), str(m, "t"), str(m, "r"), p.matches("[0-9a-z]*") ? p : "",
                s.equals(TODO) || s.equals(NEXT) || s.equals(DONE) ? s : "", pr.matches("[A-Z]") ? pr : "", tags,
                TaskTime.parse(str(m, "pl")), TaskTime.parse(str(m, "up")), TaskTime.parse(str(m, "uz")));
    }

    private static String str(Map<?, ?> m, String key) {
        Object v = m.get(key);
        return v instanceof String ? (String) v : "";
    }
}
