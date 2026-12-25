package com.otutom.notes.core;

import java.util.ArrayList;
import java.util.List;

/**
 * Rozdělaná práce v okně štítků (0.9.33): mění se jen v paměti, do databáze ji zapíše až Hotovo, Zahodit ji zapomene.
 * Totéž v C# (TagEdit.cs), společné případy v windows/vectors/tag-edit.json.
 */
public final class TagEdit {
    /** Zápis do databáze, volá se při Hotovo ve stejném pořadí, jak uživatel klepal. */
    public interface Target {
        void create(String name);
        void set(String name, boolean on);
        void replace(String name, String to);
    }

    private static final class Op {
        final int kind; // 0 založit, 1 zaškrtnout, 2 odškrtnout, 3 přejmenovat nebo smazat
        final String name, to;

        Op(int kind, String name, String to) {
            this.kind = kind;
            this.name = name;
            this.to = to;
        }
    }

    private final boolean filter;
    private final int max;
    private final List<List<String>> items = new ArrayList<>(), before = new ArrayList<>();
    private final List<Op> ops = new ArrayList<>();
    private List<TagList.Entry> all;
    private boolean list; // změnil se sám seznam štítků

    /** items = štítky jednotlivých zpráv (poznámek); u filtru a neuložené poznámky jediný seznam vybraných. */
    public TagEdit(List<TagList.Entry> all, List<List<String>> items, boolean filter, int max) {
        this.filter = filter;
        this.max = max;
        List<TagList.Entry> raw = new ArrayList<>(all);
        for (List<String> l : items) {
            this.items.add(new ArrayList<>(l));
            before.add(new ArrayList<>(l));
            for (String t : l) if (!t.equals(TagList.NONE)) raw.add(new TagList.Entry(t, 0));
        }
        this.all = TagList.merge(raw);
    }

    public List<TagList.Entry> all() { return all; }

    public List<String> item(int i) { return items.get(i); }

    public boolean on(String name) {
        for (List<String> l : items) if (!TagList.has(l, name)) return false;
        return !items.isEmpty();
    }

    /** false = někde už je štítků nejvyšší počet. */
    public boolean set(String name, boolean on) {
        if (filter) {
            TagList.toggle(items.get(0), name, on);
            return true;
        }
        boolean fits = true;
        int n = 0;
        for (List<String> l : items) {
            if (TagList.has(l, name) == on) continue;
            if (on && l.size() >= max) {
                fits = false;
                continue;
            }
            TagList.toggle(l, name, on);
            n++;
        }
        ops.add(new Op(on ? 1 : 2, name, null));
        count(name, on ? n : -n);
        return fits;
    }

    public void create(String name) {
        ops.add(new Op(0, name, null));
        list = true;
        count(name, 0);
    }

    /** Přejmenuje nebo sloučí; to = null smaže. */
    public void replace(String name, String to) {
        ops.add(new Op(3, name, to));
        list = true;
        int n = 0;
        List<TagList.Entry> rest = new ArrayList<>();
        for (TagList.Entry e : all) {
            if (e.name.equalsIgnoreCase(name)) n = e.count;
            else rest.add(e);
        }
        all = rest;
        for (List<String> l : items) {
            if (!TagList.has(l, name)) continue;
            TagList.toggle(l, name, false);
            if (to != null && !TagList.has(l, to)) l.add(to);
        }
        if (to != null) count(to, n);
    }

    private void count(String name, int add) {
        List<TagList.Entry> next = new ArrayList<>();
        boolean found = false;
        for (TagList.Entry e : all) {
            boolean it = e.name.equalsIgnoreCase(name);
            found |= it;
            next.add(it ? new TagList.Entry(e.name, Math.max(0, e.count + add)) : e);
        }
        if (!found) next.add(new TagList.Entry(name, Math.max(0, add)));
        all = TagList.merge(next);
    }

    /** Je co ztratit? Samotný výběr filtru se neptá, zaškrtnuté a zase odškrtnuté také ne. */
    public boolean changed() {
        if (list) return true;
        if (filter) return false;
        for (int i = 0; i < items.size(); i++) {
            List<String> a = items.get(i), b = before.get(i);
            if (a.size() != b.size()) return true;
            for (String t : a) if (!TagList.has(b, t)) return true;
        }
        return false;
    }

    public void save(Target t) {
        for (Op o : ops) {
            if (o.kind == 0) t.create(o.name);
            else if (o.kind == 3) t.replace(o.name, o.to);
            else t.set(o.name, o.kind == 1);
        }
        ops.clear();
    }
}
