package com.otutom.notes.tasks;

import java.time.LocalDateTime;
import java.util.ArrayList;
import java.util.Collection;
import java.util.Collections;
import java.util.Comparator;
import java.util.HashMap;
import java.util.HashSet;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;

/** Osnova projektu: pořadí, úrovně a přesuny. Přesuny vracejí jen změněné úkoly k uložení. */
public final class TaskTree {
    public enum Move { UP, DOWN, LEFT, RIGHT }

    public static final class Row {
        public final Task task;
        public final int level;
        public final boolean parent;
        Row(Task task, int level, boolean parent) { this.task = task; this.level = level; this.parent = parent; }
    }

    private static final String DIGITS = "0123456789abcdefghijklmnopqrstuvwxyz";
    private static final int STEP = 1000, APPEND_MAX = 36 * 36 * 36 * 36 - STEP - 1;

    private final Map<String, Task> byId = new HashMap<>();
    /** Skutečný rodič: chybějící nebo zacyklený rodič znamená kořen. */
    private final Map<String, String> parents = new HashMap<>();
    private final Map<String, List<Task>> children = new HashMap<>();

    public TaskTree(Collection<Task> tasks) {
        List<Task> all = new ArrayList<>(tasks);
        all.sort(Comparator.comparing((Task t) -> t.order).thenComparing(t -> t.id));
        for (Task t : all) byId.put(t.id, t);
        for (Task t : all) parents.put(t.id, byId.containsKey(t.parent) ? t.parent : "");
        // Dvě zařízení mohla naráz přesunout úkoly pod sebe navzájem: kruh se rozpojí u nejmenšího id.
        List<String> ids = new ArrayList<>(byId.keySet());
        Collections.sort(ids);
        for (String id : ids) {
            Set<String> seen = new HashSet<>();
            String p = id;
            while (!p.isEmpty() && seen.add(p)) p = parents.get(p);
            if (p.equals(id)) parents.put(id, "");
        }
        for (Task t : all) children.computeIfAbsent(parents.get(t.id), k -> new ArrayList<>()).add(t);
    }

    public Task get(String id) { return byId.get(id); }

    public String parentOf(String id) { return parents.getOrDefault(id, ""); }

    public List<Task> childrenOf(String id) { return children.getOrDefault(id, Collections.emptyList()); }

    /** Řádky shora dolů bez obsahu sbalených úkolů. */
    public List<Row> rows(Set<String> folded) {
        List<Row> out = new ArrayList<>();
        add(out, "", 0, folded);
        return out;
    }

    private void add(List<Row> out, String parent, int level, Set<String> folded) {
        for (Task t : childrenOf(parent)) {
            boolean has = !childrenOf(t.id).isEmpty();
            out.add(new Row(t, level, has));
            if (has && !folded.contains(t.id)) add(out, t.id, level + 1, folded);
        }
    }

    /** Úkol a vše pod ním. */
    public List<Task> subtree(String id) {
        List<Task> out = new ArrayList<>();
        Task t = byId.get(id);
        if (t == null) return out;
        out.add(t);
        for (Task c : childrenOf(id)) out.addAll(subtree(c.id));
        return out;
    }

    /** Vybrané úkoly v pořadí osnovy, bez těch, které jsou pod jiným vybraným. */
    public List<Task> top(Collection<String> ids) {
        List<Task> out = new ArrayList<>();
        top(out, "", new HashSet<>(ids));
        return out;
    }

    private void top(List<Task> out, String parent, Set<String> ids) {
        for (Task t : childrenOf(parent)) {
            if (ids.contains(t.id)) out.add(t);
            else top(out, t.id, ids);
        }
    }

    /** Přesune vybrané i s podúkoly. Prázdný seznam = není kam. */
    public List<Task> move(Collection<String> ids, Move how) {
        List<Task> sel = top(ids);
        if (sel.isEmpty()) return sel;
        Task first = sel.get(0), last = sel.get(sel.size() - 1);
        String up = parentOf(first.id);
        switch (how) {
            case UP: {
                Task s = sibling(first.id, -1);
                return s == null ? Collections.emptyList() : place(sel, up, s.id, false);
            }
            case DOWN: {
                Task s = sibling(last.id, 1);
                return s == null ? Collections.emptyList() : place(sel, parentOf(last.id), s.id, true);
            }
            case LEFT:
                return up.isEmpty() ? Collections.emptyList() : place(sel, parentOf(up), up, true);
            default: {
                Task s = sibling(first.id, -1);
                return s == null ? Collections.emptyList() : place(sel, s.id, null, true);
            }
        }
    }

    private Task sibling(String id, int step) {
        List<Task> l = childrenOf(parentOf(id));
        int i = l.indexOf(byId.get(id)) + step;
        return i < 0 || i >= l.size() ? null : l.get(i);
    }

    /** Zařadí úkoly pod rodiče před/za daného sourozence; bez sourozence na konec (after) nebo začátek. */
    public List<Task> place(List<Task> tasks, String parent, String next, boolean after) {
        Set<String> moving = new HashSet<>();
        for (Task t : tasks) moving.add(t.id);
        List<Task> rest = new ArrayList<>();
        int at = -1;
        for (Task t : childrenOf(parent)) {
            if (t.id.equals(next)) at = rest.size() + (after && !moving.contains(t.id) ? 1 : 0);
            if (!moving.contains(t.id)) rest.add(t);
        }
        if (at < 0) at = after ? rest.size() : 0;
        String a = at == 0 ? "" : rest.get(at - 1).order, b = at == rest.size() ? null : rest.get(at).order;
        List<Task> out = new ArrayList<>();
        if (b == null || a.compareTo(b) < 0) {
            for (Task t : tasks) {
                a = between(a, b);
                out.add(t.at(parent, a));
            }
            return out;
        }
        // Sourozenci se stejným pořadím (souběh na dvou zařízeních): očísluje se celá úroveň.
        rest.addAll(at, tasks);
        a = "";
        for (Task t : rest) {
            a = between(a, null);
            if (moving.contains(t.id) || !a.equals(t.order)) out.add(t.at(parent, a));
        }
        return out;
    }

    /** Pořadí mezi dvěma řetězci; b null = bez horní meze. Nikdy nekončí nulou, aby šlo vždy vložit před něj. */
    static String between(String a, String b) {
        if (b == null) {
            int n = 0;
            for (int i = 0; i < 4; i++) n = n * 36 + (i < a.length() ? DIGITS.indexOf(a.charAt(i)) : 0);
            if (n <= APPEND_MAX) {
                n += STEP;
                if (n % 36 == 0) n++;
                char[] c = new char[4];
                for (int i = 3; i >= 0; i--, n /= 36) c[i] = DIGITS.charAt(n % 36);
                return new String(c);
            }
        } else {
            int k = 0;
            while (k < b.length() && (k < a.length() ? a.charAt(k) : '0') == b.charAt(k)) k++;
            if (k > 0) return b.substring(0, k) + between(k < a.length() ? a.substring(k) : "", b.substring(k));
        }
        int x = a.isEmpty() ? 0 : DIGITS.indexOf(a.charAt(0)), y = b == null ? 36 : DIGITS.indexOf(b.charAt(0));
        if (y - x > 1) return String.valueOf(DIGITS.charAt((x + y) / 2));
        if (b != null && b.length() > 1) return b.substring(0, 1);
        return DIGITS.charAt(x) + between2(a.isEmpty() ? "" : a.substring(1));
    }

    /** Něco za a, bez horní meze, po jednom znaku. */
    private static String between2(String a) {
        int x = a.isEmpty() ? 0 : DIGITS.indexOf(a.charAt(0));
        return x < 35 ? String.valueOf(DIGITS.charAt((x + 37) / 2)) : "z" + between2(a.substring(1));
    }

    /** Jsou-li všechny splněné, vrátí je mezi nesplněné, jinak splní zbývající. */
    public List<Task> toggle(Collection<String> ids, LocalDateTime now) {
        List<Task> sel = new ArrayList<>();
        boolean all = true;
        for (String id : new LinkedHashSet<>(ids)) {
            Task t = byId.get(id);
            if (t == null) continue;
            sel.add(t);
            all &= t.done();
        }
        List<Task> out = new ArrayList<>();
        for (Task t : sel) {
            if (all) out.add(t.withState(Task.TODO, now));
            else if (!t.done()) out.add(t.withState(Task.DONE, now));
        }
        return out;
    }

    /** Název s [/] a [%] doplněnými podle přímých podúkolů, které mají stav. */
    public String shownTitle(Task t) {
        if (!t.title.matches("(?s).*\\[\\d*(%|/\\d*)\\].*")) return t.title;
        int done = 0, total = 0;
        for (Task c : childrenOf(t.id)) {
            if (c.state.isEmpty()) continue;
            total++;
            if (c.done()) done++;
        }
        long pct = total == 0 ? 0 : Math.round(100.0 * done / total);
        return t.title.replaceAll("\\[\\d*%\\]", "[" + pct + "%]").replaceAll("\\[\\d*/\\d*\\]", "[" + done + "/" + total + "]");
    }
}
