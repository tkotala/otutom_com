package com.otutom.notes.ui;

import android.view.View;
import android.view.ViewGroup;
import android.widget.EditText;
import android.widget.TextView;

import java.text.Normalizer;
import java.util.ArrayList;
import java.util.List;
import java.util.Locale;
import java.util.WeakHashMap;

/**
 * Vyhledávání v Nastavení: filtruje karty a jejich řádky podle textu
 * (bez ohledu na diakritiku a velikost písmen). Obsah Nastavení je sled
 * nadpisů sekcí (TextView) a karet; shoda v nadpisu ukáže celou kartu,
 * jinak se v kartě ukážou jen řádky se shodou a karty bez shody zmizí.
 */
public final class SettingsFilter {
    private final ViewGroup box;
    private final WeakHashMap<View, Integer> original = new WeakHashMap<>();

    public SettingsFilter(ViewGroup box) {
        this.box = box;
    }

    /** Text bez diakritiky, malými písmeny. */
    public static String fold(CharSequence s) {
        if (s == null) return "";
        String n = Normalizer.normalize(s.toString(), Normalizer.Form.NFD);
        return n.replaceAll("\\p{M}+", "").toLowerCase(Locale.ROOT);
    }

    /** Shoda: každé slovo dotazu se v textu vyskytuje. */
    public static boolean matches(String foldedText, String foldedQuery) {
        for (String w : foldedQuery.trim().split("\\s+")) {
            if (!w.isEmpty() && !foldedText.contains(w)) return false;
        }
        return true;
    }

    public void apply(String query) {
        String q = fold(query).trim();
        int n = box.getChildCount();
        if (q.isEmpty()) {
            for (int i = 0; i < n; i++) restore(box.getChildAt(i), true);
            return;
        }
        TextView section = null;
        boolean sectionHit = false;
        List<View> group = new ArrayList<>();
        for (int i = 0; i <= n; i++) {
            View v = i < n ? box.getChildAt(i) : null;
            boolean header = v instanceof TextView && !(v instanceof EditText);
            if (v == null || header) {
                finishGroup(section, sectionHit, group, q);
                group.clear();
                section = (TextView) v;
                sectionHit = section != null && matches(fold(section.getText()), q);
            } else {
                group.add(v);
            }
        }
    }

    private void finishGroup(TextView section, boolean sectionHit, List<View> group, String q) {
        boolean any = false;
        for (View card : group) {
            boolean visible;
            if (sectionHit) {
                restore(card, true);
                visible = orig(card) == View.VISIBLE;
            } else if (card instanceof ViewGroup && !(card instanceof EditText)) {
                visible = filterCard((ViewGroup) card, q);
            } else {
                visible = orig(card) == View.VISIBLE && matches(textOf(card), q);
                set(card, visible);
            }
            any |= visible;
        }
        if (section != null) set(section, any);
    }

    /** V kartě ukáže řádky se shodou; vrátí, zda je karta vidět. */
    private boolean filterCard(ViewGroup card, String q) {
        if (orig(card) != View.VISIBLE) {
            set(card, false);
            return false;
        }
        int n = card.getChildCount();
        boolean any = false;
        for (int i = 0; i < n; i++) {
            View row = card.getChildAt(i);
            if (orig(row) != View.VISIBLE) continue;
            String t = textOf(row);
            if (t.isEmpty()) {
                set(row, false);          // oddělovače a prázdné prvky
                continue;
            }
            boolean hit = matches(t, q);
            set(row, hit);
            any |= hit;
        }
        set(card, any);
        return any;
    }

    private int orig(View v) {
        Integer o = original.get(v);
        if (o == null) {
            o = v.getVisibility();
            original.put(v, o);
        }
        return o;
    }

    private void set(View v, boolean visible) {
        orig(v);
        v.setVisibility(visible && orig(v) == View.VISIBLE ? View.VISIBLE : View.GONE);
    }

    private void restore(View v, boolean deep) {
        Integer o = original.get(v);
        if (o != null) v.setVisibility(o);
        if (deep && v instanceof ViewGroup && !(v instanceof EditText)) {
            ViewGroup g = (ViewGroup) v;
            for (int i = 0; i < g.getChildCount(); i++) restore(g.getChildAt(i), true);
        }
    }

    /** Všechny texty prvku (popisky, hodnoty, nápovědy polí, popisy ikon). */
    static String textOf(View v) {
        StringBuilder b = new StringBuilder();
        collect(v, b);
        return fold(b);
    }

    private static void collect(View v, StringBuilder b) {
        if (v.getContentDescription() != null) b.append(' ').append(v.getContentDescription());
        if (v instanceof TextView) {
            TextView t = (TextView) v;
            if (t.getText() != null) b.append(' ').append(t.getText());
            if (t instanceof EditText && t.getHint() != null) b.append(' ').append(t.getHint());
        } else if (v instanceof ViewGroup) {
            ViewGroup g = (ViewGroup) v;
            for (int i = 0; i < g.getChildCount(); i++) collect(g.getChildAt(i), b);
        }
    }
}
