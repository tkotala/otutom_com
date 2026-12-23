package com.otutom.notes.ui;

import android.app.Activity;
import android.app.Dialog;
import android.content.res.ColorStateList;
import android.text.Editable;
import android.text.InputType;
import android.text.TextUtils;
import android.text.TextWatcher;
import android.view.Gravity;
import android.view.KeyEvent;
import android.view.View;
import android.view.ViewGroup;
import android.view.WindowManager;
import android.view.inputmethod.EditorInfo;
import android.widget.BaseAdapter;
import android.widget.CheckBox;
import android.widget.EditText;
import android.widget.HorizontalScrollView;
import android.widget.LinearLayout;
import android.widget.ListView;
import android.widget.TextView;

import java.util.ArrayList;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Set;

import com.otutom.notes.App;
import com.otutom.notes.Bus;
import com.otutom.notes.R;
import com.otutom.notes.core.TagList;
import com.otutom.notes.data.Db;

/**
 * Okno štítků pro celou aplikaci (0.9.32), stejné jako v doplňku Čtení Bible: hledání bez diakritiky,
 * založení Enterem nebo plusem, všechny štítky se zaškrtnutím a počtem, podržením přejmenovat / sloučit / smazat.
 * Změny platí hned. Ve Windows Views/TagPicker.cs, společná logika core/TagList.
 */
public final class TagPicker {
    /** Po zavření okna; hotovo = tlačítkem Hotovo nebo Zrušit filtr, ne systémovým Zpět. */
    public interface Closed {
        void run(boolean hotovo);
    }

    private final Activity a;
    private final Db db;
    private final String scope;
    private final List<String> ids;    // zprávy nebo poznámky; null = výběr v chosen
    private final List<String> chosen; // filtr, nebo štítky ještě neuložené poznámky
    private final boolean filter, manage, notes;
    private final String preview;
    private final Closed closed;

    private final Dialog dialog;
    private Ui.AppBar bar;
    private EditText search;
    private TextView shownLabel, empty;
    private LinearLayout create;
    private TextView createLabel;
    private final Adapter adapter = new Adapter();
    private final Set<String> seen = new LinkedHashSet<>(); // odškrtnutý štítek nezmizí, dokud je okno otevřené
    private List<String> top;
    private List<TagList.Entry> all = new ArrayList<>(), rows = new ArrayList<>();
    private int untagged = -1;
    private String only;
    private boolean confirmed, changed;

    /** Štítky zpráv nebo poznámek. */
    public static void edit(Activity a, String scope, List<String> ids, String preview, Closed closed) {
        new TagPicker(a, scope, new ArrayList<>(ids), null, false, preview, closed).show();
    }

    /** Štítky poznámky, která ještě není uložená; mění přímo seznam chosen. */
    public static void draft(Activity a, String scope, List<String> chosen, Closed closed) {
        new TagPicker(a, scope, null, chosen, false, null, closed).show();
    }

    /** Filtr podle štítků (musí mít všechny vybrané); mění přímo seznam chosen. */
    public static void filter(Activity a, String scope, List<String> chosen, Closed closed) {
        new TagPicker(a, scope, null, chosen, true, null, closed).show();
    }

    private TagPicker(Activity a, String scope, List<String> ids, List<String> chosen, boolean filter,
                      String preview, Closed closed) {
        this.a = a;
        this.db = App.get(a).db;
        this.scope = scope;
        this.ids = ids;
        this.chosen = chosen;
        this.filter = filter;
        this.manage = !scope.equals(Db.ALL_GROUP_TAGS);
        this.notes = scope.equals(Db.NOTE_TAGS);
        this.preview = preview;
        this.closed = closed;
        dialog = new Dialog(a, Ui.isDark() ? R.style.AppTheme_Dark : R.style.AppTheme);
    }

    private void show() {
        LinearLayout root = Ui.linear(a, LinearLayout.VERTICAL);
        root.setBackgroundColor(Ui.BG);
        bar = Ui.appBar(a, R.drawable.ic_back, dialog::cancel, a.getString(filter ? R.string.tags_filter : R.string.tags), " ");
        root.addView(bar.root);

        LinearLayout head = Ui.linear(a, LinearLayout.VERTICAL);
        head.setBackgroundColor(Ui.CARD);
        head.setPadding(Ui.dp(a, 12), Ui.dp(a, 6), Ui.dp(a, 6), Ui.dp(a, 8));
        shownLabel = Ui.text(a, "", 13, Ui.TEXT2, false);
        shownLabel.setGravity(Gravity.END);
        shownLabel.setPadding(0, 0, Ui.dp(a, 6), Ui.dp(a, 4));
        head.addView(shownLabel, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));
        LinearLayout line = Ui.linear(a, LinearLayout.HORIZONTAL);
        line.setGravity(Gravity.CENTER_VERTICAL);
        search = Ui.input(a, a.getString(manage ? R.string.tags_search_or_new : R.string.tags_search),
                InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_FLAG_CAP_SENTENCES);
        search.setSingleLine(true);
        search.setImeOptions(EditorInfo.IME_ACTION_DONE | EditorInfo.IME_FLAG_NO_EXTRACT_UI);
        line.addView(search, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        line.addView(Ui.iconButton(a, R.drawable.ic_add, a.getString(R.string.tags_add), Ui.GREEN_DARK, 48, v -> pick()));
        head.addView(line);
        root.addView(head);

        create = Ui.linear(a, LinearLayout.HORIZONTAL);
        create.setPadding(Ui.dp(a, 16), Ui.dp(a, 14), Ui.dp(a, 16), Ui.dp(a, 14));
        create.setBackground(Ui.selectableRow(a));
        createLabel = Ui.text(a, "", 16, Ui.GREEN_DARK, true);
        create.addView(createLabel);
        create.setOnClickListener(v -> pick());
        root.addView(create);
        empty = Ui.text(a, "", 16, Ui.TEXT2, false);
        empty.setGravity(Gravity.CENTER);
        empty.setPadding(Ui.dp(a, 32), Ui.dp(a, 32), Ui.dp(a, 32), Ui.dp(a, 16));
        root.addView(empty);

        ListView list = new ListView(a);
        list.setDivider(null);
        list.setAdapter(adapter);
        root.addView(list, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f));

        root.addView(Ui.divider(a, Ui.DIVIDER, 1));
        LinearLayout foot = Ui.linear(a, LinearLayout.VERTICAL);
        foot.setBackgroundColor(Ui.CARD);
        foot.setPadding(Ui.dp(a, 16), Ui.dp(a, 10), Ui.dp(a, 16), Ui.dp(a, 10));
        if (preview != null && !preview.trim().isEmpty()) {
            TextView p = Ui.text(a, preview.trim(), 14, Ui.TEXT2, false);
            p.setMaxLines(3);
            p.setEllipsize(TextUtils.TruncateAt.END);
            p.setPadding(0, 0, 0, Ui.dp(a, 10));
            foot.addView(p);
        }
        LinearLayout buttons = Ui.linear(a, LinearLayout.HORIZONTAL);
        if (filter && !chosen.isEmpty()) {
            android.widget.Button none = Ui.button(a, a.getString(R.string.tags_filter_clear), false);
            none.setOnClickListener(v -> {
                chosen.clear();
                changed = true;
                finish();
            });
            LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
            lp.rightMargin = Ui.dp(a, 10);
            buttons.addView(none, lp);
        }
        android.widget.Button ok = Ui.button(a, a.getString(R.string.tags_done), true);
        ok.setOnClickListener(v -> finish());
        buttons.addView(ok, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        foot.addView(buttons);
        root.addView(foot);

        search.addTextChangedListener(new TextWatcher() {
            @Override public void beforeTextChanged(CharSequence s, int st, int c, int n) {}
            @Override public void onTextChanged(CharSequence s, int st, int b, int c) {}
            @Override public void afterTextChanged(Editable s) {
                only = null;
                refresh();
            }
        });
        search.setOnEditorActionListener((v, action, e) -> {
            if (e == null || e.getAction() == KeyEvent.ACTION_DOWN) pick();
            return true;
        });

        dialog.setContentView(root);
        if (dialog.getWindow() != null) {
            dialog.getWindow().setLayout(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT);
            dialog.getWindow().setSoftInputMode(WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE
                    | WindowManager.LayoutParams.SOFT_INPUT_STATE_HIDDEN);
        }
        dialog.setOnDismissListener(d -> {
            if (changed) Bus.post(Bus.REFRESH, null);
            if (closed != null) closed.run(confirmed);
        });
        reload();
        dialog.show();
    }

    private void finish() {
        confirmed = true;
        dialog.dismiss();
    }

    // ------------------------------------------------------------------ data

    /** Znovu načte štítky a jejich počty (po změně). */
    private void reload() {
        List<TagList.Entry> raw = new ArrayList<>(db.tagEntries(scope));
        for (String s : seen) raw.add(new TagList.Entry(s, 0));
        if (chosen != null) for (String s : chosen) if (!s.equals(TagList.NONE)) raw.add(new TagList.Entry(s, 0));
        all = TagList.merge(raw);
        for (TagList.Entry e : all) seen.add(e.name);
        loadTicks();
        if (top == null) {
            top = new ArrayList<>();
            for (TagList.Entry e : all) if (on(e.name)) top.add(e.name);
        }
        if (filter) untagged = db.countUntagged(scope);
        refresh();
    }

    private List<List<String>> ticks = new ArrayList<>();

    private void loadTicks() {
        if (ids == null) return;
        ticks = new ArrayList<>();
        java.util.Map<String, List<String>> map = notes ? null : db.getTagsForMessages(ids);
        for (String id : ids) {
            List<String> l = notes ? db.getNoteTags(id) : map.get(id);
            ticks.add(l == null ? new ArrayList<>() : l);
        }
    }

    private boolean on(String name) {
        if (ids == null) return TagList.has(chosen, name);
        for (List<String> l : ticks) if (!TagList.has(l, name)) return false;
        return !ticks.isEmpty();
    }

    private void refresh() {
        String text = search.getText().toString();
        rows = TagList.show(all, text, top, only);
        int selected = 0;
        for (TagList.Entry e : all) if (on(e.name)) selected++;
        bar.setTitle(bar.title.getText().toString(), (ids != null && ids.size() > 1 ? count(ids.size()) + " · " : "")
                + a.getString(R.string.tags_selected, selected, all.size()));
        shownLabel.setText(a.getString(R.string.tags_shown, rows.size(), all.size()));

        String name = TagList.clean(text);
        boolean exact = name != null && TagList.find(all, name, null) != null;
        create.setVisibility(manage && name != null && !exact ? View.VISIBLE : View.GONE);
        if (name != null) createLabel.setText(a.getString(R.string.tags_create, name));
        boolean nothing = rows.isEmpty() && create.getVisibility() != View.VISIBLE;
        empty.setVisibility(nothing ? View.VISIBLE : View.GONE);
        empty.setText(all.isEmpty() ? a.getString(R.string.tags_empty) + (manage ? "\n" + a.getString(R.string.tags_empty_new) : "")
                : a.getString(R.string.tags_not_found));
        adapter.notifyDataSetChanged();
    }

    private String count(int n) {
        return notes ? TagList.count(n, "poznámka", "poznámky", "poznámek") : TagList.count(n, "zpráva", "zprávy", "zpráv");
    }

    // ------------------------------------------------------------------ akce

    private void set(String name, boolean on) {
        changed = true;
        if (ids == null) TagList.toggle(chosen, name, on);
        else if (!db.setTag(scope, ids, name, on)) Ui.toast(a, a.getString(R.string.tags_full, Db.MAX_TAGS));
        reload();
    }

    /** Enter nebo plus: vybere přesně takový štítek, a když není, založí ho. */
    private void pick() {
        String name = TagList.clean(search.getText().toString());
        if (name == null) return;
        TagList.Entry e = TagList.find(all, name, null);
        if (e == null) {
            if (!manage) return;
            db.addTagName(scope, name);
        }
        // Název zůstane v poli a seznam ukáže jen tento štítek, dokud se text nezmění.
        only = e == null ? name : e.name;
        set(only, true);
    }

    private void menu(TagList.Entry e) {
        new Dialogs.Builder(a).setTitle(e.name)
                .setItems(new String[]{a.getString(R.string.tags_rename), a.getString(R.string.tags_delete)},
                        (d, which) -> {
                            if (which == 0) rename(e);
                            else Dialogs.confirm(a, a.getString(R.string.tags_delete_q, e.name),
                                    e.count == 0 ? a.getString(R.string.tags_unused)
                                            : a.getString(notes ? R.string.tags_delete_notes : R.string.tags_delete_messages, e.count),
                                    a.getString(R.string.delete), () -> replace(e.name, null));
                        })
                .setNegativeButton(R.string.cancel, null).show();
    }

    private void rename(TagList.Entry e) {
        Dialogs.prompt(a, a.getString(R.string.tags_rename), a.getString(R.string.tags_name), e.name, false, false, text -> {
            String name = TagList.clean(text);
            if (name == null || name.equals(e.name)) return;
            TagList.Entry other = TagList.find(all, name, e.name);
            if (other == null) {
                replace(e.name, name);
                return;
            }
            Dialogs.confirm(a, a.getString(R.string.tags_merge),
                    a.getString(notes ? R.string.tags_merge_notes : R.string.tags_merge_messages, other.name, e.name),
                    a.getString(R.string.tags_merge_ok), () -> replace(e.name, other.name));
        });
    }

    private void replace(String name, String to) {
        changed = true;
        db.replaceTag(scope, name, to);
        seen.removeIf(s -> s.equalsIgnoreCase(name));
        if (to != null) seen.add(to);
        if (chosen != null && TagList.has(chosen, name)) {
            TagList.toggle(chosen, name, false);
            if (to != null) TagList.toggle(chosen, to, true);
        }
        if (to != null && TagList.has(top, name)) top.add(to);
        only = null;
        reload();
    }

    // ------------------------------------------------------------------ řádky

    private final class Adapter extends BaseAdapter {
        /** První řádek filtru je „Bez štítku“, dokud se nehledá. */
        private int first() {
            return filter && untagged >= 0 && TagList.query(search.getText().toString()).isEmpty() ? 1 : 0;
        }

        @Override public int getCount() { return rows.size() + first(); }
        @Override public Object getItem(int i) { return i; }
        @Override public long getItemId(int i) { return i; }

        @Override
        public View getView(int i, View old, ViewGroup parent) {
            boolean none = i < first();
            TagList.Entry e = none ? new TagList.Entry(TagList.NONE, untagged) : rows.get(i - first());
            boolean on = on(e.name);
            LinearLayout row = Ui.linear(a, LinearLayout.HORIZONTAL);
            row.setGravity(Gravity.CENTER_VERTICAL);
            row.setPadding(Ui.dp(a, 12), Ui.dp(a, 8), Ui.dp(a, 16), Ui.dp(a, 8));
            row.setMinimumHeight(Ui.dp(a, 56));
            row.setBackground(Ui.selectableRow(a));
            CheckBox box = new CheckBox(a);
            box.setChecked(on);
            box.setButtonTintList(ColorStateList.valueOf(on ? Ui.GREEN : Ui.TEXT2));
            box.setClickable(false);
            box.setFocusable(false);
            row.addView(box);
            LinearLayout col = Ui.linear(a, LinearLayout.VERTICAL);
            col.addView(Ui.text(a, label(a, e.name), 16, Ui.TEXT, on));
            col.addView(Ui.text(a, e.count > 0 || none ? count(e.count)
                    : a.getString(notes ? R.string.tags_none_note : R.string.tags_none_message), 13, Ui.TEXT2, false));
            LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
            lp.leftMargin = Ui.dp(a, 8);
            row.addView(col, lp);
            row.setOnClickListener(v -> set(e.name, !on));
            if (manage && !none) row.setOnLongClickListener(v -> {
                menu(e);
                return true;
            });
            return row;
        }
    }

    public static String label(Activity a, String name) {
        return name.equals(TagList.NONE) ? a.getString(R.string.tags_without) : name;
    }

    /** Řádek filtru: tlačítko Štítky (otevře okno) a vybrané štítky, klepnutím se odeberou. */
    public static View filterRow(Activity a, String scope, List<String> filter, Runnable changed) {
        LinearLayout row = Ui.linear(a, LinearLayout.HORIZONTAL);
        row.setPadding(Ui.dp(a, 12), Ui.dp(a, 6), Ui.dp(a, 12), Ui.dp(a, 6));
        addChip(a, row, "🏷 " + a.getString(R.string.tags), () -> filter(a, scope, filter, h -> changed.run()));
        for (String t : new ArrayList<>(filter)) {
            addChip(a, row, label(a, t) + "  ✕", () -> {
                filter.remove(t);
                changed.run();
            }).setContentDescription(a.getString(R.string.tags_filter_remove, label(a, t)));
        }
        HorizontalScrollView hs = new HorizontalScrollView(a);
        hs.setHorizontalScrollBarEnabled(false);
        hs.addView(row);
        return hs;
    }

    private static TextView addChip(Activity a, LinearLayout row, String text, Runnable click) {
        TextView chip = Ui.text(a, text, 14, Ui.GREEN_DARK, true);
        chip.setPadding(Ui.dp(a, 12), Ui.dp(a, 8), Ui.dp(a, 12), Ui.dp(a, 8));
        chip.setBackground(Ui.round(Ui.GREEN_LIGHT, Ui.dp(a, 20)));
        chip.setOnClickListener(v -> click.run());
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        lp.rightMargin = Ui.dp(a, 6);
        row.addView(chip, lp);
        return chip;
    }
}
