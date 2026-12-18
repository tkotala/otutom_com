package com.otutom.notes.tasks;

import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Paths;
import java.time.LocalDate;
import java.time.LocalDateTime;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.List;
import java.util.Map;
import java.util.Objects;
import java.util.Random;

import com.otutom.notes.core.Json;

/** Sekce Úkoly: společné případy s C# (windows/vectors/tasks.json). */
public final class TasksTest {
    private static int count;

    static void eq(Object want, Object got, String what) {
        if (!Objects.equals(want, got)) throw new AssertionError(what + "\n čekáno " + want + "\n je      " + got);
        count++;
    }

    static List<?> list(Object o) { return (List<?>) o; }

    static Task task(String id, Object json) {
        StringBuilder b = new StringBuilder("{");
        for (Map.Entry<?, ?> e : ((Map<?, ?>) json).entrySet()) {
            if (b.length() > 1) b.append(',');
            b.append(Json.quote((String) e.getKey())).append(':').append(Json.quote((String) e.getValue()));
        }
        return Task.read(id, b.append('}').toString());
    }

    /** „a(b c) d“ → úkoly se správným pořadím. */
    static List<Task> outline(String s) {
        List<Task> out = new ArrayList<>();
        String parent = "", last = "", order = "";
        List<String> stack = new ArrayList<>();
        for (char ch : s.toCharArray()) {
            if (ch == '(') { stack.add(parent); parent = last; }
            else if (ch == ')') { last = parent; parent = stack.remove(stack.size() - 1); }
            else if (ch != ' ') {
                order = TaskTree.between(order, null);
                last = String.valueOf(ch);
                out.add(task(last, Map.of("n", last)).at(parent, order));
            }
        }
        return out;
    }

    static String outline(TaskTree t, String parent) {
        List<String> l = new ArrayList<>();
        for (Task c : t.childrenOf(parent)) l.add(c.id + (t.childrenOf(c.id).isEmpty() ? "" : "(" + outline(t, c.id) + ")"));
        return String.join(" ", l);
    }

    static TaskTree apply(List<Task> all, List<Task> changed) {
        List<Task> out = new ArrayList<>(all);
        for (Task c : changed) out.replaceAll(t -> t.id.equals(c.id) ? c : t);
        return new TaskTree(out);
    }

    public static void main(String[] args) throws Exception {
        Map<?, ?> v = (Map<?, ?>) Json.parse(new String(Files.readAllBytes(Paths.get(args[0])), StandardCharsets.UTF_8));
        LocalDateTime now = LocalDateTime.parse("2026-12-17T19:39");
        for (Object o : list(v.get("cas"))) {
            TaskTime t = TaskTime.parse((String) list(o).get(0));
            eq(list(o).get(1), t == null ? null : t.toString(), "čas " + o);
        }
        for (Object o : list(v.get("dalsi"))) {
            TaskTime t = TaskTime.parse((String) list(o).get(0)).next(LocalDateTime.parse((String) list(o).get(1)));
            eq(list(o).get(2), t == null ? null : t.toString(), "další " + o);
        }
        for (Object o : list(v.get("upozorneni"))) {
            eq(list(o).get(1), TaskTime.parse((String) list(o).get(0)).alarm().toString(), "upozornění " + o);
        }
        for (Object o : list(v.get("opakovane"))) {
            LocalDateTime t = TaskTime.parse((String) list(o).get(0)).alarmAfter(LocalDateTime.parse((String) list(o).get(1)));
            eq(list(o).get(2), t == null ? null : t.toString(), "opakované upozornění " + o);
        }
        for (Object o : list(v.get("klid"))) {
            eq(list(o).get(2), QuietHours.parse((String) list(o).get(0)).release(LocalDateTime.parse((String) list(o).get(1))).toString(), "klid " + o);
        }
        for (Object o : list(v.get("zapis"))) {
            String s = (String) list(o).get(0);
            Task t = task("x", Map.of()).withSource(s, now);
            eq(task("x", list(o).get(1)).toJson(), t.toJson(), "zápis " + o);
            eq(s, t.source(), "zpět na zápis");
        }
        for (Object o : list(v.get("stav"))) {
            eq(task("x", list(o).get(2)).toJson(), task("x", list(o).get(0)).withState((String) list(o).get(1), now).toJson(), "stav " + o);
        }
        for (Object o : list(v.get("odlozeni"))) {
            List<?> c = list(o);
            eq(task("x", c.get(4)).toJson(), task("x", c.get(0)).postponed(((Number) c.get(1)).longValue(), ((Number) c.get(2)).intValue(),
                    LocalDateTime.parse((String) c.get(3))).toJson(), "odložení " + o);
        }
        for (Object o : list(v.get("presuny"))) {
            List<Task> all = outline((String) list(o).get(0));
            List<Task> ch = new TaskTree(all).move(Arrays.asList(((String) list(o).get(1)).split(" ")), TaskTree.Move.valueOf((String) list(o).get(2)));
            eq(list(o).get(3), ch.isEmpty() ? null : outline(apply(all, ch), ""), "přesun " + o);
        }
        Map<?, ?> ag = (Map<?, ?>) v.get("agenda");
        List<Task> tasks = new ArrayList<>();
        for (Map.Entry<?, ?> e : ((Map<?, ?>) ag.get("ukoly")).entrySet()) tasks.add(task((String) e.getKey(), e.getValue()));
        List<String> rows = new ArrayList<>();
        for (Agenda.Row r : Agenda.of(tasks, LocalDate.parse((String) ag.get("dnes")), Agenda.DAYS)) {
            rows.add(r.task != null ? r.task.id + (r.remind ? "!" : "") : r.day == null ? "Po termínu" : r.day.toString());
        }
        eq(list(ag.get("radky")), rows, "agenda");

        // Vložení kamkoli dá ostře rostoucí pořadí bez nuly na konci.
        Random rnd = new Random(5);
        List<String> keys = new ArrayList<>();
        for (int i = 0; i < 4000; i++) {
            int at = i < 1500 ? keys.size() : i < 2000 ? 0 : i < 2200 ? keys.size() / 2 : rnd.nextInt(keys.size() + 1);
            keys.add(at, TaskTree.between(at == 0 ? "" : keys.get(at - 1), at == keys.size() ? null : keys.get(at)));
        }
        for (int i = 0; i < keys.size(); i++) {
            if (i > 0 && keys.get(i - 1).compareTo(keys.get(i)) >= 0 || keys.get(i).endsWith("0")) throw new AssertionError("pořadí " + i + " " + keys.get(i));
        }
        // Stejné pořadí, chybějící rodič a kruh.
        List<Task> same = new ArrayList<>();
        for (String id : new String[]{"a", "b", "c"}) same.add(task(id, Map.of("n", id)).at("", "5"));
        eq("b a c", outline(apply(same, new TaskTree(same).move(List.of("b"), TaskTree.Move.UP)), ""), "stejné pořadí");
        eq("a(b) c", outline(new TaskTree(List.of(task("a", Map.of("r", "b", "p", "1")), task("b", Map.of("r", "a", "p", "1")), task("c", Map.of("r", "x", "p", "2")))), ""), "kruh");
        TaskTree p = new TaskTree(List.of(task("a", Map.of("n", "Dům [/] [%]")), task("b", Map.of("r", "a", "s", "DONE")), task("c", Map.of("r", "a", "s", "TODO")),
                task("d", Map.of("r", "a", "s", "TODO")), task("e", Map.of("r", "a"))));
        eq("Dům [1/3] [33%]", p.shownTitle(p.get("a")), "počet hotových");
        eq(2, p.toggle(Arrays.asList("b", "c", "d"), now).size(), "splnit zbývající");
        eq("TODO", p.toggle(List.of("b"), now).get(0).state, "vrátit splněný");
        System.out.println("Úkoly: " + count + " případů OK");
    }
}
