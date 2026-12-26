package com.otutom.notes.plugin;

import android.app.Activity;
import android.app.DatePickerDialog;
import android.content.res.ColorStateList;
import android.graphics.Paint;
import android.graphics.Typeface;
import android.text.Editable;
import android.text.InputType;
import android.text.Layout;
import android.text.TextUtils;
import android.text.TextWatcher;
import android.view.Gravity;
import android.view.MotionEvent;
import android.view.View;
import android.view.ViewGroup;
import android.widget.CheckBox;
import android.widget.EditText;
import android.widget.HorizontalScrollView;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.TextView;

import java.util.ArrayList;
import java.util.Calendar;
import java.util.Collections;
import java.util.HashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Objects;

import com.otutom.notes.App;
import com.otutom.notes.Prefs;
import com.otutom.notes.R;
import com.otutom.notes.ui.Dialogs;
import com.otutom.notes.ui.NoteMarkup;
import com.otutom.notes.ui.Ui;

/**
 * Nativní vykreslení popisu obrazovky doplňku (spec 05, „Prvky obrazovky“).
 * Při překreslení zůstávají prvky, které se nezměnily, aby pole neztratilo fokus ani rozepsaný text.
 * Posluchače proto čtou funkce až při klepnutí z aktuálního popisu.
 */
public final class PluginScreen {
    public interface Events {
        /** Pošle událost doplňku; vrací její pořadí (viz show). */
        int fire(int id, Object value);
    }

    private static final class Node {
        Map<?, ?> spec;
        View view;
        LinearLayout box;
        List<Node> children = new ArrayList<>();
        EditText edit;
        int lastSent;
        boolean setting;
        List<Cell> cells;
    }

    /** Buňka tabulky; base = hodnota, o které doplněk už ví. */
    private static final class Cell {
        TextView view;
        boolean edit;
        String row, column, base;
        Cell below;
    }

    private final Activity a;
    private final Events events;
    private final LinearLayout root;
    private List<Node> nodes = new ArrayList<>();
    private int answered;

    public PluginScreen(Activity a, LinearLayout root, Events events) {
        this.a = a;
        this.root = root;
        this.events = events;
    }

    /**
     * Zobrazí obsah. answered = pořadí události, na kterou popis odpovídá: pole, do kterého se
     * mezitím psalo dál, se nemění. fresh = jiná obrazovka, nic se nepřebírá.
     */
    public void show(List<?> content, int answered, boolean fresh) {
        this.answered = answered;
        if (fresh) {
            root.removeAllViews();
            nodes = new ArrayList<>();
        }
        nodes = reconcile(root, nodes, content, false);
    }

    /** První záložky na obrazovce, nebo null. */
    private Node tabsNode() {
        for (Node n : nodes) if ("zalozky".equals(str(n.spec, "typ"))) return n;
        return null;
    }

    public boolean hasTabs() { return tabsNode() != null; }

    /** Sousední sekce (1 = další, -1 = předchozí), -1 = tím směrem žádná není. */
    private static int neighbour(Node n, int direction) {
        List<Map<?, ?>> l = maps(n.spec.get("polozky"));
        for (int i = 0; i < l.size(); i++) {
            if (!yes(l.get(i), "vybrano")) continue;
            int to = i + direction;
            return to >= 0 && to < l.size() && fn(l.get(to), "onClick") >= 0 ? to : -1;
        }
        return -1;
    }

    public boolean hasTab(int direction) {
        Node n = tabsNode();
        return n != null && neighbour(n, direction) >= 0;
    }

    /** Totéž jako klepnutí na sousední záložku. */
    public void goTab(int direction) {
        Node n = tabsNode();
        int to = n == null ? -1 : neighbour(n, direction);
        if (to >= 0) fire(item(n, to), "onClick", null);
    }

    // ------------------------------------------------------------------ čtení popisu

    public static String str(Map<?, ?> m, String key) {
        Object v = m.get(key);
        if (v == null) return "";
        if (v instanceof Double && (Double) v == Math.rint((Double) v) && Math.abs((Double) v) < 1e15) {
            return String.valueOf(((Double) v).longValue());
        }
        return String.valueOf(v);
    }

    public static boolean yes(Map<?, ?> m, String key) { return Boolean.TRUE.equals(m.get(key)); }

    /** Číslo funkce, -1 = popis ji nemá. */
    public static int fn(Map<?, ?> m, String key) {
        Object f = m.get(key);
        Object id = f instanceof Map ? ((Map<?, ?>) f).get("$f") : null;
        return id instanceof Double ? ((Double) id).intValue() : -1;
    }

    /** Objekty ze seznamu; co objekt není, se přeskočí. */
    public static List<Map<?, ?>> maps(Object list) {
        if (!(list instanceof List)) return Collections.emptyList();
        List<Map<?, ?>> out = new ArrayList<>();
        for (Object o : (List<?>) list) if (o instanceof Map) out.add((Map<?, ?>) o);
        return out;
    }

    /** Stejný popis bez ohledu na čísla funkcí (ta jsou při každém vykreslení nová). */
    static boolean same(Object x, Object y) {
        if (x instanceof Map && y instanceof Map) {
            Map<?, ?> m = (Map<?, ?>) x, n = (Map<?, ?>) y;
            if (m.containsKey("$f") && n.containsKey("$f")) return true;
            if (!m.keySet().equals(n.keySet())) return false;
            for (Object k : m.keySet()) if (!same(m.get(k), n.get(k))) return false;
            return true;
        }
        if (x instanceof List && y instanceof List) {
            List<?> l = (List<?>) x, r = (List<?>) y;
            if (l.size() != r.size()) return false;
            for (int i = 0; i < l.size(); i++) if (!same(l.get(i), r.get(i))) return false;
            return true;
        }
        return Objects.equals(x, y);
    }

    public static int icon(String name) {
        switch (name) {
            case "pridat": return R.drawable.ic_add;
            case "hledat": return R.drawable.ic_search;
            case "stitek": return R.drawable.ic_tag;
            case "osoba": return R.drawable.ic_contacts;
            case "lide": return R.drawable.ic_groups;
            case "upravit": return R.drawable.ic_edit;
            case "smazat": return R.drawable.ic_trash;
            case "hotovo": return R.drawable.ic_check;
            case "zavrit": return R.drawable.ic_close;
            case "ulozit": return R.drawable.ic_save;
            case "razeni": return R.drawable.ic_sort;
            case "ukoly": return R.drawable.ic_list_check;
            case "poznamka": return R.drawable.ic_notes;
            case "kalendar": return R.drawable.ic_calendar;
            case "pripnout": return R.drawable.ic_pin;
            case "dalsi": return R.drawable.ic_chevron;
            case "sdilet": return R.drawable.ic_share;
            case "varovani": return R.drawable.ic_warning;
            case "kniha": return R.drawable.ic_book;
            case "odkaz": return R.drawable.ic_link;
            case "nastaveni": return R.drawable.ic_settings;
            case "zpet": return R.drawable.ic_undo;
            case "kopirovat": return R.drawable.ic_copy;
            case "obnovit": return R.drawable.ic_refresh;
            case "odeslat": return R.drawable.ic_send;
            default: return R.drawable.ic_info;
        }
    }

    // ------------------------------------------------------------------ překreslení

    private List<Node> reconcile(LinearLayout parent, List<Node> old, List<?> specs, boolean row) {
        Map<String, Node> known = new HashMap<>();
        Map<String, Integer> count = new HashMap<>();
        for (Node n : old) known.put(identity(n.spec, count), n);
        count.clear();
        List<Node> out = new ArrayList<>();
        for (Map<?, ?> spec : maps(specs)) {
            Node n = known.remove(identity(spec, count));
            if (n == null || !update(n, spec)) {
                n = new Node();
                n.spec = spec;
                build(n, row);
            }
            out.add(n);
        }
        for (int i = parent.getChildCount() - 1; i >= 0; i--) {
            View v = parent.getChildAt(i);
            boolean keep = false;
            for (Node n : out) keep |= n.view == v;
            if (!keep) parent.removeViewAt(i);
        }
        for (int i = 0; i < out.size(); i++) {
            View v = out.get(i).view;
            if (parent.getChildAt(i) == v) continue;
            if (v.getParent() == parent) parent.removeView(v);
            parent.addView(v, i);
        }
        return out;
    }

    /** Klíč z popisu, jinak pořadí mezi prvky stejného typu. */
    private static String identity(Map<?, ?> spec, Map<String, Integer> count) {
        String type = str(spec, "typ");
        if (spec.get("klic") != null) return type + "=" + str(spec, "klic");
        int i = count.merge(type, 1, Integer::sum);
        return type + "#" + i;
    }

    /** Převezme nový popis do stávajícího prvku; false = prvek se musí postavit znovu. */
    private boolean update(Node n, Map<?, ?> spec) {
        boolean equal = same(n.spec, spec);
        if (n.box != null) {
            Map<?, ?> before = n.spec;
            if (fn(before, "onClick") >= 0 != fn(spec, "onClick") >= 0 || fn(before, "onDvojklik") >= 0 != fn(spec, "onDvojklik") >= 0 || yes(before, "zvyraznit") != yes(spec, "zvyraznit")) return false;
            n.spec = spec;
            n.children = reconcile(n.box, n.children, (List<?>) listOf(spec, "obsah"), "radek".equals(str(spec, "typ")));
            return true;
        }
        if (n.edit != null) {
            for (String k : new String[]{"popisek", "napoveda", "vice", "nizke", "ikona"}) {
                if (!same(n.spec.get(k), spec.get(k))) return false;
            }
            n.spec = spec;
            String value = str(spec, "hodnota");
            // Hodnota z doplňku platí vždy, jen ne dřív, než odpoví na poslední napsaný znak.
            if (answered >= n.lastSent && !n.edit.getText().toString().equals(value)) {
                n.setting = true;
                // Rozepsané slovo klávesnice by se po přepsání vrátilo (např. po „Založit“ zůstal název v poli).
                android.view.inputmethod.BaseInputConnection.removeComposingSpans(n.edit.getText());
                n.edit.setText(value);
                n.edit.setSelection(n.edit.getText().length());
                android.view.inputmethod.InputMethodManager imm = (android.view.inputmethod.InputMethodManager)
                        a.getSystemService(android.content.Context.INPUT_METHOD_SERVICE);
                if (imm != null && n.edit.hasFocus()) imm.restartInput(n.edit);
                n.setting = false;
            }
            return true;
        }
        if (n.cells != null) {
            if (!sameTable(n.spec, spec)) return false;
            n.spec = spec;
            int i = 0;
            for (Map<?, ?> row : maps(spec.get("radky"))) {
                for (Object v : (List<?>) listOf(row, "bunky")) fill(n, n.cells.get(i++), v);
            }
            return true;
        }
        if (!equal) return false;
        n.spec = spec;
        return true;
    }

    private static Object listOf(Map<?, ?> m, String key) {
        Object v = m.get(key);
        return v instanceof List ? v : Collections.emptyList();
    }

    private void fire(Map<?, ?> spec, String name, Object value) {
        int id = fn(spec, name);
        if (id >= 0) events.fire(id, value);
    }

    private static Map<?, ?> item(Node n, int i) {
        List<Map<?, ?>> l = maps(n.spec.get("polozky"));
        return i < l.size() ? l.get(i) : Collections.emptyMap();
    }

    // ------------------------------------------------------------------ prvky

    private void build(Node n, boolean row) {
        Map<?, ?> s = n.spec;
        switch (str(s, "typ")) {
            case "nadpis": n.view = Ui.section(a, str(s, "text")); break;
            case "text": n.view = text(n); break;
            case "tlacitko": n.view = button(n); break;
            case "pole": n.view = field(n); break;
            case "datum": n.view = date(n); break;
            case "vyber": n.view = choice(n); break;
            case "zaskrtnuti": n.view = check(n); break;
            case "stitky": n.view = chips(n); break;
            case "zalozky": n.view = tabs(n); break;
            case "seznam": n.view = list(n); break;
            case "prubeh": n.view = progress(s); break;
            case "prazdno": n.view = empty(s); break;
            case "tabulka": n.view = table(n); break;
            case "oddelovac": n.view = Ui.divider(a, Ui.DIVIDER, 1); break;
            case "karta":
            case "radek": {
                boolean card = "karta".equals(str(s, "typ"));
                n.box = card ? Ui.card(a) : Ui.linear(a, LinearLayout.HORIZONTAL);
                if (!card) n.box.setGravity(Gravity.CENTER_VERTICAL);
                if (card && yes(s, "zvyraznit")) n.box.setBackground(Ui.rounded(a, Ui.REPLY_BG, Ui.GREEN, 14, 1));
                if (fn(s, "onClick") >= 0) n.box.setOnClickListener(v -> fire(n.spec, "onClick", null));
                else if (fn(s, "onDvojklik") >= 0) doubleTap(n, n.box);
                if (fn(s, "onPodrzeni") >= 0) n.box.setOnLongClickListener(v -> { fire(n.spec, "onPodrzeni", null); return true; });
                n.children = reconcile(n.box, n.children, (List<?>) listOf(s, "obsah"), !card);
                n.view = n.box;
                break;
            }
            default:
                // Novější prvek, který tato verze nezná.
                n.view = Ui.text(a, a.getString(R.string.plugin_unknown_element, str(s, "typ")), 14, Ui.WARN, false);
        }
        boolean wide = !"nadpis".equals(str(s, "typ")) && !(row && ("tlacitko".equals(str(s, "typ"))
                || "text".equals(str(s, "typ")) && yes(s, "vpravo")));
        if (row) {
            LinearLayout.LayoutParams lp = wide
                    ? new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f)
                    : new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
            lp.rightMargin = Ui.dp(a, 6);
            n.view.setLayoutParams(lp);
        } else if (!(n.view.getLayoutParams() instanceof LinearLayout.LayoutParams)) {
            LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
            lp.bottomMargin = Ui.dp(a, 10);
            n.view.setLayoutParams(lp);
        }
    }

    private static int tone(Map<?, ?> s, int normal) {
        switch (str(s, "barva")) {
            case "tlumena": return Ui.TEXT2;
            case "varovani": return Ui.WARN;
            case "nebezpeci": return Ui.DANGER;
            case "zelena": return Ui.GREEN_DARK;
            default: return normal;
        }
    }

    private View text(Node n) {
        Map<?, ?> s = n.spec;
        String style = str(s, "styl");
        TextView t = Ui.text(a, str(s, "text"), "drobny".equals(style) ? 14 : "velky".equals(style) ? 20 : 16,
                tone(s, Ui.TEXT), "tucny".equals(style) || "velky".equals(style));
        t.setLineSpacing(Ui.dp(a, 3), 1f);
        if (yes(s, "vpravo")) t.setGravity(Gravity.END);
        if (yes(s, "znacky")) {
            Prefs p = App.get(a).prefs;
            t.setText(NoteMarkup.parse(a, str(s, "text"), NoteMarkup.style(p.noteFontSp(), p.noteHeadingStep(),
                    p.noteHeadingSpace(), p.noteBlockSpace())));
            t.setTextSize(android.util.TypedValue.COMPLEX_UNIT_SP, p.noteFontSp());
            taskTouch(n, t);
        }
        // odkazy (od 0.9.39): adresy http(s) v textu jdou otevřít klepnutím.
        else if (yes(s, "odkazy")) Ui.webLinks(t);
        // radku (od 0.9.26): nejvýš tolik řádků, zbytek „…“.
        int scroll = 0;
        Object lines = s.get("radku");
        if (lines instanceof Number && ((Number) lines).intValue() > 0) {
            // posuv (od 0.9.33): celý text, vidět je jen tolik řádků a zbytek se posune prstem.
            if (yes(s, "posuv")) scroll = ((Number) lines).intValue();
            else {
                t.setMaxLines(((Number) lines).intValue());
                t.setEllipsize(android.text.TextUtils.TruncateAt.END);
            }
        }
        if ("citat".equals(style)) {
            // Svislý pruh vlevo jako u citované zprávy.
            android.graphics.drawable.LayerDrawable bar = new android.graphics.drawable.LayerDrawable(
                    new android.graphics.drawable.Drawable[]{Ui.round(Ui.GREEN, Ui.dp(a, 2))});
            bar.setLayerGravity(0, Gravity.START | Gravity.FILL_VERTICAL);
            bar.setLayerWidth(0, Ui.dp(a, 3));
            t.setBackground(bar);
            t.setPadding(Ui.dp(a, 12), Ui.dp(a, 2), 0, Ui.dp(a, 2));
        }
        if (fn(s, "onClick") >= 0) t.setOnClickListener(v -> { if (!Ui.linkJustOpened()) fire(n.spec, "onClick", null); });
        else if (fn(s, "onDvojklik") >= 0) doubleTap(n, t);
        if (fn(s, "onPodrzeni") >= 0) t.setOnLongClickListener(v -> { fire(n.spec, "onPodrzeni", null); return true; });
        return scroll > 0 ? new com.otutom.notes.ui.LinesView(t, scroll) : t;
    }

    /** onDvojklik (od 0.9.37): dvě klepnutí krátce po sobě; prvek s onClick ho nemá, klepnutí by se provedlo hned. */
    private void doubleTap(Node n, View v) {
        long[] last = {0};
        v.setOnClickListener(x -> {
            if (Ui.linkJustOpened()) return;
            long now = android.os.SystemClock.uptimeMillis();
            boolean twice = now - last[0] <= 400;
            last[0] = twice ? 0 : now;
            if (twice) fire(n.spec, "onDvojklik", null);
        });
    }

    /** Klepnutí na políčko úkolu pošle číslo řádku (od nuly), ostatní klepnutí nechá textu. */
    private void taskTouch(Node n, TextView t) {
        if (fn(n.spec, "onUkol") < 0) return;
        int[] down = {-1};
        t.setOnTouchListener((v, e) -> {
            if (e.getActionMasked() == MotionEvent.ACTION_DOWN) {
                down[0] = taskLine(t, e.getX(), e.getY());
                return down[0] >= 0;
            }
            if (down[0] < 0) return false;
            if (e.getActionMasked() == MotionEvent.ACTION_UP && taskLine(t, e.getX(), e.getY()) == down[0]) {
                fire(n.spec, "onUkol", (double) down[0]);
            }
            return true;
        });
    }

    private int taskLine(TextView t, float x, float y) {
        Layout l = t.getLayout();
        if (l == null || x - t.getTotalPaddingLeft() > Ui.dp(a, 36)) return -1;
        CharSequence c = t.getText();
        int start = l.getLineStart(l.getLineForVertical((int) y - t.getTotalPaddingTop()));
        if (!NoteMarkup.isTaskStart(c, start)) return -1;
        int line = 0;
        for (int i = 0; i < start; i++) if (c.charAt(i) == '\n') line++;
        return line;
    }

    private View button(Node n) {
        Map<?, ?> s = n.spec;
        String style = str(s, "styl");
        if (str(s, "text").isEmpty()) {
            return Ui.iconButton(a, icon(str(s, "ikona")), str(s, "popisek"), tone(s, Ui.GREEN_DARK), 44,
                    v -> fire(n.spec, "onClick", null));
        }
        android.widget.Button b = Ui.button(a, str(s, "text"), "hlavni".equals(style));
        if ("nebezpecne".equals(style)) {
            b.setTextColor(Ui.WHITE);
            b.setBackground(Ui.round(0xFFC62828, Ui.dp(a, 12)));
        }
        if (!str(s, "ikona").isEmpty()) {
            b.setCompoundDrawablesWithIntrinsicBounds(icon(str(s, "ikona")), 0, 0, 0);
            b.setCompoundDrawableTintList(ColorStateList.valueOf(b.getCurrentTextColor()));
            b.setCompoundDrawablePadding(Ui.dp(a, 8));
        }
        b.setOnClickListener(v -> fire(n.spec, "onClick", null));
        return b;
    }

    /** Popisek nad prvkem formuláře. */
    private View labelled(Map<?, ?> s, View v) {
        if (str(s, "popisek").isEmpty()) return v;
        LinearLayout box = Ui.linear(a, LinearLayout.VERTICAL);
        TextView label = Ui.text(a, str(s, "popisek"), 14, Ui.TEXT2, false);
        label.setPadding(Ui.dp(a, 2), 0, 0, Ui.dp(a, 5));
        box.addView(label);
        box.addView(v, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));
        return box;
    }

    private View field(Node n) {
        Map<?, ?> s = n.spec;
        boolean multi = yes(s, "vice");
        EditText e = Ui.input(a, str(s, "napoveda"), InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_FLAG_CAP_SENTENCES
                | (multi ? InputType.TYPE_TEXT_FLAG_MULTI_LINE : 0));
        if (multi) {
            if (yes(s, "nizke")) e.setMaxLines(6);
            else e.setMinLines(3);
            e.setGravity(Gravity.TOP | Gravity.START);
        } else {
            e.setSingleLine(true);
        }
        if (!str(s, "ikona").isEmpty()) {
            e.setCompoundDrawablesWithIntrinsicBounds(icon(str(s, "ikona")), 0, 0, 0);
            e.setCompoundDrawableTintList(ColorStateList.valueOf(Ui.TEXT2));
            e.setCompoundDrawablePadding(Ui.dp(a, 8));
        }
        e.setText(str(s, "hodnota"));
        // Hledání (od 0.9.37): křížek na konci pole ho vymaže.
        View clear = multi || !"hledat".equals(str(s, "ikona")) ? null
                : Ui.iconButton(a, R.drawable.ic_close, a.getString(R.string.plugin_clear_search), Ui.TEXT2, 44, v -> e.setText(""));
        if (clear != null) clear.setVisibility(e.length() == 0 ? View.GONE : View.VISIBLE);
        e.addTextChangedListener(new TextWatcher() {
            @Override public void beforeTextChanged(CharSequence c, int st, int b, int d) { }
            @Override public void onTextChanged(CharSequence c, int st, int b, int d) { }

            @Override
            public void afterTextChanged(Editable c) {
                if (clear != null) clear.setVisibility(c.length() == 0 ? View.GONE : View.VISIBLE);
                int id = fn(n.spec, "onChange");
                if (!n.setting && id >= 0) n.lastSent = events.fire(id, c.toString());
            }
        });
        e.setOnEditorActionListener((v, action, ev) -> {
            if (multi || fn(n.spec, "onHotovo") < 0) return false;
            fire(n.spec, "onHotovo", e.getText().toString());
            return true;
        });
        n.edit = e;
        if (clear == null) return labelled(s, e);
        e.setPadding(e.getPaddingLeft(), e.getPaddingTop(), Ui.dp(a, 48), e.getPaddingBottom());
        android.widget.FrameLayout box = new android.widget.FrameLayout(a);
        box.addView(e, new android.widget.FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));
        box.addView(clear, new android.widget.FrameLayout.LayoutParams(Ui.dp(a, 44), Ui.dp(a, 44), Gravity.END | Gravity.CENTER_VERTICAL));
        return labelled(s, box);
    }

    private TextView formValue(String value, int icon) {
        TextView t = Ui.text(a, value, 16, Ui.TEXT, false);
        t.setGravity(Gravity.CENTER_VERTICAL);
        t.setMinHeight(Ui.dp(a, 48));
        t.setPadding(Ui.dp(a, 14), Ui.dp(a, 12), Ui.dp(a, 14), Ui.dp(a, 12));
        t.setBackground(Ui.rounded(a, Ui.CARD, Ui.DIVIDER, 12, 1));
        t.setCompoundDrawablesWithIntrinsicBounds(icon, 0, 0, 0);
        t.setCompoundDrawableTintList(ColorStateList.valueOf(Ui.TEXT2));
        t.setCompoundDrawablePadding(Ui.dp(a, 8));
        return t;
    }

    private View date(Node n) {
        Map<?, ?> s = n.spec;
        String value = str(s, "hodnota");
        TextView t = formValue(value.isEmpty() ? a.getString(R.string.plugin_no_date) : dateText(value), R.drawable.ic_calendar);
        t.setOnClickListener(v -> pickDate(a, str(n.spec, "hodnota"), d -> fire(n.spec, "onChange", d)));
        if (value.isEmpty() || !yes(s, "mazat")) return labelled(s, t);
        LinearLayout row = Ui.linear(a, LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.addView(t, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        row.addView(Ui.iconButton(a, R.drawable.ic_close, a.getString(R.string.plugin_clear_date), Ui.TEXT2, 44,
                v -> fire(n.spec, "onChange", "")));
        return labelled(s, row);
    }

    public interface DateCallback { void onDate(String iso); }

    private static int[] parts(String iso) {
        if (!iso.matches("\\d{4}-\\d{2}-\\d{2}")) return null;
        return new int[]{Integer.parseInt(iso.substring(0, 4)), Integer.parseInt(iso.substring(5, 7)), Integer.parseInt(iso.substring(8))};
    }

    private static String dateText(String iso) {
        int[] d = parts(iso);
        return d == null ? iso : d[2] + ". " + d[1] + ". " + d[0];
    }

    /** Výběr data; prázdná nebo neplatná hodnota začíná dneškem. */
    public static void pickDate(Activity a, String iso, DateCallback cb) {
        int[] d = parts(iso);
        Calendar c = Calendar.getInstance();
        if (d != null) c.set(d[0], d[1] - 1, d[2]);
        new DatePickerDialog(a, (v, y, m, day) -> cb.onDate(String.format(Locale.ROOT, "%04d-%02d-%02d", y, m + 1, day)),
                c.get(Calendar.YEAR), c.get(Calendar.MONTH), c.get(Calendar.DAY_OF_MONTH)).show();
    }

    private View choice(Node n) {
        Map<?, ?> s = n.spec;
        String label = "";
        for (Map<?, ?> o : maps(s.get("moznosti"))) if (Objects.equals(o.get("hodnota"), s.get("hodnota"))) label = str(o, "text");
        TextView t = formValue(label, R.drawable.ic_list);
        t.setOnClickListener(v -> {
            List<Map<?, ?>> options = maps(n.spec.get("moznosti"));
            CharSequence[] names = new CharSequence[options.size()];
            int checked = -1;
            for (int i = 0; i < names.length; i++) {
                names[i] = str(options.get(i), "text");
                if (Objects.equals(options.get(i).get("hodnota"), n.spec.get("hodnota"))) checked = i;
            }
            new Dialogs.Builder(a).setTitle(str(n.spec, "popisek"))
                    .setSingleChoiceItems(names, checked, (d, i) -> {
                        fire(n.spec, "onChange", options.get(i).get("hodnota"));
                        d.dismiss();
                    })
                    .setNegativeButton(R.string.cancel, null).show();
        });
        return labelled(s, t);
    }

    private CheckBox checkBox(boolean on, String desc) {
        CheckBox c = new CheckBox(a);
        c.setChecked(on);
        c.setButtonTintList(new ColorStateList(new int[][]{{android.R.attr.state_checked}, {}}, new int[]{Ui.GREEN, Ui.TEXT2}));
        c.setContentDescription(desc);
        return c;
    }

    private View check(Node n) {
        CheckBox c = checkBox(yes(n.spec, "hodnota"), null);
        c.setText(str(n.spec, "text"));
        c.setTextSize(android.util.TypedValue.COMPLEX_UNIT_SP, 16);
        c.setTextColor(Ui.TEXT);
        c.setMinHeight(Ui.dp(a, 44));
        c.setOnClickListener(v -> {
            boolean on = c.isChecked();
            // Stav určuje doplněk: prvek ukazuje popis, dokud nepřijde nový.
            c.setChecked(yes(n.spec, "hodnota"));
            fire(n.spec, "onChange", on);
        });
        return c;
    }

    private TextView pill(Map<?, ?> s, int sp, int padH, int padV, boolean selected) {
        TextView t = Ui.text(a, str(s, "text"), sp, selected ? Ui.WHITE : tone(s, Ui.GREEN_DARK), selected);
        t.setPadding(Ui.dp(a, padH), Ui.dp(a, padV), Ui.dp(a, padH), Ui.dp(a, padV));
        t.setGravity(Gravity.CENTER_VERTICAL);
        t.setSingleLine(true);
        t.setEllipsize(TextUtils.TruncateAt.END);
        t.setBackground(Ui.round(selected ? Ui.GREEN : "".equals(str(s, "barva")) ? Ui.GREEN_LIGHT : Ui.INPUT_BG, Ui.dp(a, 20)));
        if (!str(s, "ikona").isEmpty()) {
            android.graphics.drawable.Drawable d = a.getDrawable(icon(str(s, "ikona"))).mutate();
            int size = Ui.dp(a, sp + 2);
            d.setBounds(0, 0, size, size);
            d.setTint(t.getCurrentTextColor());
            t.setCompoundDrawables(d, null, null, null);
            // Pilulka jen s ikonou (např. nastavení štítků) zůstane kulatá a souměrná.
            boolean bare = str(s, "text").isEmpty();
            t.setCompoundDrawablePadding(bare ? 0 : Ui.dp(a, 5));
            if (bare) t.setContentDescription(str(s, "ikona"));
        }
        return t;
    }

    private View chips(Node n) {
        boolean scroll = yes(n.spec, "posun");
        ViewGroup box = scroll ? Ui.linear(a, LinearLayout.HORIZONTAL) : new Flow(a, Ui.dp(a, 8));
        List<Map<?, ?>> items = maps(n.spec.get("polozky"));
        for (int i = 0; i < items.size(); i++) {
            int index = i;
            TextView t = pill(items.get(i), 15, 14, 10, yes(items.get(i), "vybrano"));
            t.setSelected(yes(items.get(i), "vybrano"));
            if (fn(items.get(i), "onClick") >= 0) t.setOnClickListener(v -> fire(item(n, index), "onClick", null));
            if (scroll) {
                LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                        ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
                lp.rightMargin = Ui.dp(a, 8);
                box.addView(t, lp);
            } else {
                box.addView(t);
            }
        }
        if (!scroll) return box;
        HorizontalScrollView sv = new HorizontalScrollView(a);
        sv.setHorizontalScrollBarEnabled(false);
        sv.addView(box);
        // Vybraná pilulka zůstane vidět i po překreslení.
        for (int i = 0; i < items.size(); i++) {
            View on = box.getChildAt(i);
            if (yes(items.get(i), "vybrano")) sv.post(() -> sv.scrollTo(Math.max(0, on.getLeft() - (sv.getWidth() - on.getWidth()) / 2), 0));
        }
        return sv;
    }

    // ------------------------------------------------------------------ tabulka

    /** Stejné sloupce a řádky, liší se jen hodnoty. */
    private static boolean sameTable(Map<?, ?> x, Map<?, ?> y) {
        for (String k : new String[]{"sloupce", "popisek", "zahlavi", "sirkaPopisu"}) if (!same(x.get(k), y.get(k))) return false;
        List<Map<?, ?>> l = maps(x.get("radky")), r = maps(y.get("radky"));
        if (l.size() != r.size() || fn(x, "onChange") >= 0 != fn(y, "onChange") >= 0) return false;
        for (int i = 0; i < l.size(); i++) {
            for (String k : new String[]{"klic", "popis", "styl"}) if (!same(l.get(i).get(k), r.get(i).get(k))) return false;
            if (((List<?>) listOf(l.get(i), "bunky")).size() != ((List<?>) listOf(r.get(i), "bunky")).size()) return false;
        }
        return true;
    }

    private static float weight(Object v) { return v instanceof Double && (Double) v > 0 ? ((Double) v).floatValue() : 1f; }

    private View table(Node n) {
        Map<?, ?> s = n.spec;
        List<Map<?, ?>> columns = maps(s.get("sloupce"));
        n.cells = new ArrayList<>();
        LinearLayout box = Ui.linear(a, LinearLayout.VERTICAL);
        box.setBackground(Ui.rounded(a, Ui.CARD, Ui.DIVIDER, 10, 1));
        box.setClipToOutline(true);
        float first = weight(s.get("sirkaPopisu"));
        if (yes(s, "zahlavi")) {
            LinearLayout head = tableRow(box, "sedy", 34);
            addCell(head, tableText(str(s, "popisek"), 14, Ui.TEXT2), first);
            for (Map<?, ?> c : columns) addCell(head, tableText(str(c, "nazev"), 14, Ui.TEXT2), weight(c.get("sirka")));
        }
        Cell[] above = new Cell[columns.size()];
        for (Map<?, ?> r : maps(s.get("radky"))) {
            LinearLayout row = tableRow(box, str(r, "styl"), 44);
            boolean today = "dnes".equals(str(r, "styl"));
            TextView label = tableText(str(r, "popis"), 16, Ui.TEXT);
            if (today) label.setTypeface(android.graphics.Typeface.DEFAULT_BOLD);
            addCell(row, label, first);
            List<?> values = (List<?>) listOf(r, "bunky");
            for (int i = 0; i < values.size(); i++) {
                Map<?, ?> column = i < columns.size() ? columns.get(i) : Collections.emptyMap();
                Cell c = new Cell();
                c.row = str(r, "klic");
                c.column = str(column, "klic");
                c.edit = fn(s, "onChange") >= 0;
                c.view = c.edit ? editor(n, c, "cislo".equals(str(column, "druh"))) : tableText("", 16, Ui.TEXT);
                c.view.setContentDescription(c.edit ? str(r, "popis") + ", " + str(column, "nazev") : null);
                fill(n, c, values.get(i));
                addCell(row, c.view, weight(column.get("sirka")));
                n.cells.add(c);
                if (i < above.length) {
                    if (above[i] != null) above[i].below = c;
                    above[i] = c;
                }
            }
            // Až po rozvržení a po návratu obrazovky na začátek.
            if (s.get("kRadku") != null && str(s, "kRadku").equals(str(r, "klic"))) row.post(() -> row.post(() ->
                    row.requestRectangleOnScreen(new android.graphics.Rect(0, -row.getHeight() * 4, row.getWidth(), row.getHeight() * 5), true)));
        }
        return box;
    }

    private LinearLayout tableRow(LinearLayout box, String style, int height) {
        if (box.getChildCount() > 0) box.addView(Ui.divider(a, Ui.DIVIDER, 1));
        LinearLayout row = Ui.linear(a, LinearLayout.HORIZONTAL);
        row.setMinimumHeight(Ui.dp(a, height));
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.setBaselineAligned(false);
        // Svislé čáry kreslí řádek sám: View s MATCH_PARENT by se v pevném pruhu nad obsahem roztáhlo na celou obrazovku.
        android.graphics.drawable.GradientDrawable line = new android.graphics.drawable.GradientDrawable();
        line.setColor(Ui.DIVIDER);
        line.setSize(Math.max(1, Ui.dp(a, 1)), 1);
        row.setDividerDrawable(line);
        row.setShowDividers(LinearLayout.SHOW_DIVIDER_MIDDLE);
        if ("sedy".equals(style)) row.setBackgroundColor(Ui.DIVIDER & 0xFFFFFF | 0x90000000);
        else if ("dnes".equals(style)) row.setBackgroundColor(Ui.GREEN_LIGHT);
        box.addView(row, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));
        return row;
    }

    private void addCell(LinearLayout row, View v, float weight) {
        row.addView(v, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, weight));
    }

    private TextView tableText(String text, int size, int color) {
        TextView t = Ui.text(a, text, size, color, false);
        t.setGravity(Gravity.CENTER);
        t.setPadding(Ui.dp(a, 3), Ui.dp(a, 4), Ui.dp(a, 3), Ui.dp(a, 4));
        return t;
    }

    private EditText editor(Node n, Cell c, boolean number) {
        EditText e = Ui.input(a, "", InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_FLAG_CAP_SENTENCES);
        if (number) {
            // Číselná klávesnice, ale i s desetinnou čárkou.
            e.setKeyListener(android.text.method.DigitsKeyListener.getInstance("0123456789,.-"));
            e.setRawInputType(InputType.TYPE_CLASS_NUMBER | InputType.TYPE_NUMBER_FLAG_DECIMAL | InputType.TYPE_NUMBER_FLAG_SIGNED);
            e.setSingleLine(true);
            e.setSelectAllOnFocus(true);
        } else {
            // Delší text se zalomí, Enter přitom dál skáče na další řádek tabulky.
            e.setHorizontallyScrolling(false);
            e.setMaxLines(20);
        }
        e.setGravity(number ? Gravity.CENTER : Gravity.CENTER_VERTICAL | Gravity.START);
        e.setBackground(null);
        e.setMinHeight(Ui.dp(a, 44));
        e.setPadding(Ui.dp(a, number ? 3 : 8), Ui.dp(a, 6), Ui.dp(a, number ? 3 : 8), Ui.dp(a, 6));
        e.setImeOptions(android.view.inputmethod.EditorInfo.IME_ACTION_NEXT | android.view.inputmethod.EditorInfo.IME_FLAG_NO_EXTRACT_UI);
        e.setOnEditorActionListener((v, action, ev) -> {
            if (ev != null && ev.getAction() != android.view.KeyEvent.ACTION_DOWN) return true;
            if (c.below != null) {
                c.below.view.requestFocus();
            } else {
                e.clearFocus();
                Ui.hideKeyboard(a);
            }
            return true;
        });
        e.setOnFocusChangeListener((v, on) -> {
            e.setBackground(on ? Ui.rounded(a, Ui.CARD, Ui.GREEN, 4, 2) : null);
            e.setPadding(Ui.dp(a, number ? 3 : 8), Ui.dp(a, 6), Ui.dp(a, number ? 3 : 8), Ui.dp(a, 6));
            if (!on) commit(n, c, events);
        });
        return e;
    }

    /** Hodnota z doplňku; rozepsanou buňku nemění. */
    private void fill(Node n, Cell c, Object value) {
        Map<?, ?> m = value instanceof Map ? (Map<?, ?>) value : Collections.singletonMap("text", value);
        String text = str(m, "text"), now = c.view.getText().toString();
        if (!c.edit) {
            c.view.setText(text);
            c.view.setTextColor(tone(m, Ui.TEXT));
            c.view.setTypeface(yes(m, "tucne") ? android.graphics.Typeface.DEFAULT_BOLD : android.graphics.Typeface.DEFAULT);
            return;
        }
        if (c.base != null && (!now.equals(c.base) || answered < n.lastSent)) return;
        c.base = text;
        if (!now.equals(text)) c.view.setText(text);
    }

    private static void commit(Node n, Cell c, Events to) {
        String text = c.view.getText().toString();
        int id = fn(n.spec, "onChange");
        if (!c.edit || id < 0 || text.equals(c.base)) return;
        c.base = text;
        n.lastSent = to.fire(id, new String[]{c.row, c.column, text});
    }

    /** Odešle rozepsanou buňku, než přijde jiná událost. */
    public void commit(Events to) { commit(nodes, to); }

    private static void commit(List<Node> nodes, Events to) {
        for (Node n : nodes) {
            if (n.cells != null) for (Cell c : n.cells) commit(n, c, to);
            commit(n.children, to);
        }
    }

    private View tabs(Node n) {
        LinearLayout box = Ui.linear(a, LinearLayout.HORIZONTAL);
        box.setBackground(Ui.rounded(a, Ui.CARD, Ui.DIVIDER, 12, 1));
        List<Map<?, ?>> items = maps(n.spec.get("polozky"));
        for (int i = 0; i < items.size(); i++) {
            int index = i;
            boolean on = yes(items.get(i), "vybrano");
            TextView t = Ui.text(a, str(items.get(i), "text"), 16, on ? Ui.WHITE : Ui.TEXT, on);
            t.setGravity(Gravity.CENTER);
            t.setMinHeight(Ui.dp(a, 44));
            t.setSelected(on);
            if (on) t.setBackground(Ui.round(Ui.GREEN, Ui.dp(a, 12)));
            t.setOnClickListener(v -> fire(item(n, index), "onClick", null));
            box.addView(t, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        }
        return box;
    }

    private View list(Node n) {
        LinearLayout box = Ui.linear(a, LinearLayout.VERTICAL);
        box.setBackground(Ui.rounded(a, Ui.CARD, Ui.DIVIDER, 14, 1));
        box.setClipToOutline(true);
        List<Map<?, ?>> items = maps(n.spec.get("polozky"));
        for (int i = 0; i < items.size(); i++) {
            if (i > 0) box.addView(Ui.divider(a, Ui.DIVIDER, 1));
            box.addView(listRow(n, i, items.get(i)));
        }
        return box;
    }

    private View listRow(Node n, int i, Map<?, ?> s) {
        LinearLayout row = Ui.linear(a, LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.setMinimumHeight(Ui.dp(a, 56));
        row.setPadding(Ui.dp(a, 12), Ui.dp(a, 8), Ui.dp(a, 6), Ui.dp(a, 8));
        if (yes(s, "vybrano")) row.setBackgroundColor(Ui.GREEN_LIGHT);
        else if (fn(s, "onClick") >= 0) row.setBackground(Ui.selectableRow(a));
        if (s.get("zaskrtnuto") instanceof Boolean) {
            boolean on = yes(s, "zaskrtnuto");
            CheckBox c = checkBox(on, str(s, "text"));
            c.setMinWidth(Ui.dp(a, 44));
            c.setMinHeight(Ui.dp(a, 44));
            c.setOnClickListener(v -> {
                c.setChecked(on);
                fire(item(n, i), "onZaskrtnout", !on);
            });
            row.addView(c);
        }
        if (!str(s, "avatar").isEmpty()) {
            TextView av = Ui.avatar(a, str(s, "avatar"), 40);
            ((LinearLayout.LayoutParams) av.getLayoutParams()).rightMargin = Ui.dp(a, 12);
            row.addView(av);
        } else if (!str(s, "ikona").isEmpty()) {
            ImageView img = new ImageView(a);
            img.setImageResource(icon(str(s, "ikona")));
            img.setColorFilter(Ui.GREEN_DARK);
            LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(Ui.dp(a, 24), Ui.dp(a, 24));
            lp.rightMargin = Ui.dp(a, 14);
            row.addView(img, lp);
        }
        LinearLayout col = Ui.linear(a, LinearLayout.VERTICAL);
        boolean done = yes(s, "preskrtnuto");
        TextView title = Ui.text(a, str(s, "text"), 16, done ? Ui.TEXT2 : tone(s, Ui.TEXT), false);
        title.setTypeface(Typeface.create("sans-serif-medium", Typeface.NORMAL));
        if (done) title.setPaintFlags(title.getPaintFlags() | Paint.STRIKE_THRU_TEXT_FLAG);
        col.addView(title);
        if (!str(s, "popis").isEmpty()) {
            TextView sub = Ui.text(a, str(s, "popis"), 14, Ui.TEXT2, false);
            sub.setMaxLines(2);
            sub.setEllipsize(TextUtils.TruncateAt.END);
            sub.setPadding(0, Ui.dp(a, 4), 0, 0);
            col.addView(sub);
        }
        List<Map<?, ?>> tags = maps(s.get("znacky"));
        if (!tags.isEmpty()) {
            Flow flow = new Flow(a, Ui.dp(a, 6));
            flow.setPadding(0, Ui.dp(a, 6), 0, 0);
            for (int k = 0; k < tags.size(); k++) {
                int index = k;
                TextView t = pill(tags.get(k), 13, 8, 4, false);
                if (fn(tags.get(k), "onClick") >= 0) t.setOnClickListener(v -> {
                    List<Map<?, ?>> now = maps(item(n, i).get("znacky"));
                    if (index < now.size()) fire(now.get(index), "onClick", null);
                });
                flow.addView(t);
            }
            col.addView(flow);
        }
        row.addView(col, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        if (s.get("akce") instanceof Map) {
            Map<?, ?> act = (Map<?, ?>) s.get("akce");
            row.addView(Ui.iconButton(a, icon(str(act, "ikona")), str(act, "text"), tone(act, Ui.TEXT2), 44, v -> {
                Object now = item(n, i).get("akce");
                if (now instanceof Map) fire((Map<?, ?>) now, "onClick", null);
            }));
        }
        if (fn(s, "onClick") >= 0) row.setOnClickListener(v -> fire(item(n, i), "onClick", null));
        if (fn(s, "onPodrzeni") >= 0) row.setOnLongClickListener(v -> { fire(item(n, i), "onPodrzeni", null); return true; });
        return row;
    }

    private View progress(Map<?, ?> s) {
        android.widget.ProgressBar p = new android.widget.ProgressBar(a, null, android.R.attr.progressBarStyleHorizontal);
        p.setMax(1000);
        Object v = s.get("hodnota");
        p.setProgress(v instanceof Double ? (int) Math.round(1000 * Math.max(0, Math.min(1, (Double) v))) : 0);
        p.setProgressTintList(ColorStateList.valueOf(Ui.GREEN));
        return p;
    }

    private View empty(Map<?, ?> s) {
        LinearLayout box = Ui.linear(a, LinearLayout.VERTICAL);
        box.setGravity(Gravity.CENTER_HORIZONTAL);
        box.setPadding(Ui.dp(a, 24), Ui.dp(a, 48), Ui.dp(a, 24), Ui.dp(a, 24));
        ImageView img = new ImageView(a);
        img.setImageResource(icon(str(s, "ikona")));
        img.setColorFilter(Ui.TEXT2);
        box.addView(img, new LinearLayout.LayoutParams(Ui.dp(a, 48), Ui.dp(a, 48)));
        TextView t = Ui.text(a, str(s, "text"), 17, Ui.TEXT, true);
        t.setGravity(Gravity.CENTER);
        t.setPadding(0, Ui.dp(a, 10), 0, Ui.dp(a, 6));
        box.addView(t);
        if (!str(s, "popis").isEmpty()) {
            TextView d = Ui.text(a, str(s, "popis"), 16, Ui.TEXT2, false);
            d.setGravity(Gravity.CENTER);
            d.setLineSpacing(Ui.dp(a, 3), 1f);
            box.addView(d);
        }
        return box;
    }

    /** Řada štítků, která se na úzké obrazovce zalomí. */
    private static final class Flow extends ViewGroup {
        private final int gap;

        Flow(android.content.Context c, int gap) {
            super(c);
            this.gap = gap;
        }

        @Override
        protected void onMeasure(int widthSpec, int heightSpec) {
            boolean bounded = MeasureSpec.getMode(widthSpec) != MeasureSpec.UNSPECIFIED;
            int max = bounded ? MeasureSpec.getSize(widthSpec) : Integer.MAX_VALUE;
            int inner = Math.max(0, max - getPaddingLeft() - getPaddingRight());
            for (int i = 0; i < getChildCount(); i++) {
                getChildAt(i).measure(bounded ? MeasureSpec.makeMeasureSpec(inner, MeasureSpec.AT_MOST)
                        : MeasureSpec.makeMeasureSpec(0, MeasureSpec.UNSPECIFIED), MeasureSpec.makeMeasureSpec(0, MeasureSpec.UNSPECIFIED));
            }
            int[] size = place(inner, false);
            setMeasuredDimension(resolveSize(size[0] + getPaddingLeft() + getPaddingRight(), widthSpec),
                    size[1] + getPaddingTop() + getPaddingBottom());
        }

        @Override
        protected void onLayout(boolean changed, int l, int t, int r, int b) {
            place(r - l - getPaddingLeft() - getPaddingRight(), true);
        }

        private int[] place(int inner, boolean layout) {
            int x = 0, y = 0, line = 0, widest = 0;
            for (int i = 0; i < getChildCount(); i++) {
                View v = getChildAt(i);
                int w = v.getMeasuredWidth(), h = v.getMeasuredHeight();
                if (x > 0 && x + w > inner) {
                    x = 0;
                    y += line + gap;
                    line = 0;
                }
                if (layout) v.layout(getPaddingLeft() + x, getPaddingTop() + y, getPaddingLeft() + x + w, getPaddingTop() + y + h);
                x += w + gap;
                line = Math.max(line, h);
                widest = Math.max(widest, x - gap);
            }
            return new int[]{widest, y + line};
        }
    }
}
