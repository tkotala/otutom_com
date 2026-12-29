package com.otutom.notes.ui;

import com.otutom.notes.core.Lang;
import android.app.Activity;
import android.app.Dialog;
import android.content.res.ColorStateList;
import android.text.Editable;
import android.text.InputType;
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
import java.util.List;

import com.otutom.notes.App;
import com.otutom.notes.Bus;
import com.otutom.notes.R;
import com.otutom.notes.core.TagEdit;
import com.otutom.notes.core.TagList;
import com.otutom.notes.data.Db;

/**
 * Okno štítků pro celou aplikaci (0.9.32), stejné jako v doplňku Čtení Bible: hledání bez diakritiky,
 * založení Enterem nebo plusem, všechny štítky se zaškrtnutím a počtem, podržením přejmenovat / sloučit / smazat.
 * Změny se zapíšou až tlačítkem Hotovo (core/TagEdit); Zpět se při změnách zeptá. Seznam je společný celé aplikaci.
 * Ve Windows Views/TagPicker.cs, společná logika core/TagList.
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
    private final boolean filter, notes;
    private final String preview;
    private String[] words;            // jak se počítají záznamy doplňku; null = zprávy nebo poznámky
    private final Closed closed;

    private final Dialog dialog;
    private Ui.AppBar bar;
    private EditText search;
    private TextView shownLabel, empty;
    private LinearLayout create;
    private TextView createLabel;
    private final Adapter adapter = new Adapter();
    private List<String> top;
    private final TagEdit edit;
    private List<TagList.Entry> rows = new ArrayList<>();
    private int untagged = -1;
    private String only;
    private boolean confirmed;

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

    /** Štítky záznamů doplňku; words = tvary „poznámka, poznámky, poznámek“. */
    public static void plugin(Activity a, String scope, List<String> keys, List<String> words, String preview, Closed closed) {
        new TagPicker(a, scope, new ArrayList<>(keys), null, false, preview, closed).words(words).show();
    }

    public static void pluginFilter(Activity a, String scope, List<String> chosen, List<String> words, Closed closed) {
        new TagPicker(a, scope, null, chosen, true, null, closed).words(words).show();
    }

    private TagPicker words(List<String> w) {
        words = w.size() == 3 ? w.toArray(new String[0]) : new String[]{"záznam", "záznamy", "záznamů"};
        return this;
    }

    private TagPicker(Activity a, String scope, List<String> ids, List<String> chosen, boolean filter,
                      String preview, Closed closed) {
        this.a = a;
        this.db = App.get(a).db;
        this.scope = scope;
        this.ids = ids;
        this.chosen = chosen;
        this.filter = filter;
        this.notes = scope.equals(Db.NOTE_TAGS);
        this.preview = preview;
        this.closed = closed;
        List<List<String>> items = new ArrayList<>();
        if (ids == null) {
            items.add(chosen);
        } else {
            java.util.Map<String, List<String>> map = notes ? null
                    : scope.startsWith("d:") ? db.getPluginTags(scope) : db.getTagsForMessages(ids);
            for (String id : ids) {
                List<String> l = notes ? db.getNoteTags(id) : map.get(id);
                items.add(l == null ? new ArrayList<>() : l);
            }
        }
        edit = new TagEdit(db.tagEntries(scope), items, filter, Db.MAX_TAGS);
        dialog = new Dialog(a, Ui.isDark() ? R.style.AppTheme_Dark : R.style.AppTheme) {
            @Override public void onBackPressed() { leave(); }
        };
    }

    private void show() {
        LinearLayout root = Ui.linear(a, LinearLayout.VERTICAL);
        root.setBackgroundColor(Ui.BG);
        bar = Ui.appBar(a, R.drawable.ic_back, this::leave, a.getString(filter ? R.string.tags_filter : R.string.tags), " ");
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
        search = Ui.input(a, a.getString(R.string.tags_search_or_new),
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
            String[] parts = TagList.preview(preview);
            if (!parts[0].isEmpty()) {
                TextView place = Ui.text(a, parts[0], 14, Ui.TEXT, true);
                place.setPadding(0, 0, 0, Ui.dp(a, 4));
                foot.addView(place);
            }
            TextView p = Ui.text(a, parts[1], 14, Ui.TEXT2, false);
            // Celý text: místo (📖) stojí nad ním, vidět jsou tři řádky a zbytek se posune.
            LinearLayout.LayoutParams plp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
            plp.bottomMargin = Ui.dp(a, 10);
            foot.addView(new LinesView(p, 3), plp);
        }
        LinearLayout buttons = Ui.linear(a, LinearLayout.HORIZONTAL);
        if (filter && !chosen.isEmpty()) {
            android.widget.Button none = Ui.button(a, a.getString(R.string.tags_filter_clear), false);
            none.setOnClickListener(v -> {
                edit.item(0).clear();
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
            Ui.fitBars(dialog.getWindow());
        }
        dialog.setOnDismissListener(d -> {
            if (closed != null) closed.run(confirmed);
        });
        top = new ArrayList<>();
        for (TagList.Entry e : edit.all()) if (edit.on(e.name)) top.add(e.name);
        if (filter) untagged = db.countUntagged(scope);
        refresh();
        dialog.show();
    }

    /** Hotovo: teprve teď se změny zapíšou. */
    private void finish() {
        confirmed = true;
        save();
        dialog.dismiss();
    }

    private void save() {
        boolean refresh = edit.changed();
        edit.save(new TagEdit.Target() {
            @Override public void create(String name) { db.addTagName(name); }
            @Override public void set(String name, boolean on) { if (ids != null) db.setTag(scope, ids, name, on); }
            @Override public void replace(String name, String to) { db.replaceTag(name, to); }
        });
        if (chosen != null) {
            List<String> now = new ArrayList<>(edit.item(0));
            chosen.clear();
            chosen.addAll(now);
        }
        if (refresh) Bus.post(Bus.REFRESH, null);
    }

    /** Zpět: když je co ztratit, zeptá se; jinak zavře (výběr filtru platí). */
    private void leave() {
        if (!edit.changed()) {
            save();
            dialog.dismiss();
            return;
        }
        new Dialogs.Builder(a).setTitle(R.string.tags_leave_q)
                .setPositiveButton(R.string.tags_done, (d, w) -> finish())
                .setNegativeButton(R.string.tags_discard, (d, w) -> dialog.dismiss())
                .show();
    }

    private void refresh() {
        String text = search.getText().toString();
        List<TagList.Entry> all = edit.all();
        rows = TagList.show(all, text, top, only);
        int selected = 0;
        for (TagList.Entry e : all) if (edit.on(e.name)) selected++;
        bar.setTitle(bar.title.getText().toString(), (ids != null && ids.size() > 1 ? count(ids.size()) + " · " : "")
                + a.getString(R.string.tags_selected, selected, all.size()));
        shownLabel.setText(a.getString(R.string.tags_shown, rows.size(), all.size()));

        String name = TagList.clean(text);
        boolean exact = name != null && TagList.find(all, name, null) != null;
        create.setVisibility(name != null && !exact ? View.VISIBLE : View.GONE);
        if (name != null) createLabel.setText(a.getString(R.string.tags_create, name));
        boolean nothing = rows.isEmpty() && create.getVisibility() != View.VISIBLE;
        empty.setVisibility(nothing ? View.VISIBLE : View.GONE);
        empty.setText(all.isEmpty() ? a.getString(R.string.tags_empty) + "\n" + a.getString(R.string.tags_empty_new)
                : a.getString(R.string.tags_not_found));
        adapter.notifyDataSetChanged();
    }

    private String count(int n) {
        if (words != null) return Lang.n(n, words[0], words[1], words[2]);
        return notes ? Lang.n(n, "poznámka", "poznámky", "poznámek") : Lang.n(n, "zpráva", "zprávy", "zpráv");
    }

    // ------------------------------------------------------------------ akce

    private void set(String name, boolean on) {
        if (!edit.set(name, on)) Ui.toast(a, a.getString(R.string.tags_full, Db.MAX_TAGS));
        refresh();
    }

    /** Zaškrtnutí v seznamu: přiřazený štítek se po hledání přenese do pole a zůstane v seznamu sám. */
    private void tick(String name, boolean on) {
        if (on && !filter && !TagList.query(search.getText().toString()).isEmpty()) {
            search.setText(name);
            search.setSelection(name.length());
            only = name;
        }
        set(name, on);
    }

    /** Enter nebo plus: vybere přesně takový štítek, a když není, založí ho. */
    private void pick() {
        String name = TagList.clean(search.getText().toString());
        if (name == null) return;
        TagList.Entry e = TagList.find(edit.all(), name, null);
        if (e == null) edit.create(name);
        // Název zůstane v poli a seznam ukáže jen tento štítek, dokud se text nezmění.
        only = e == null ? name : e.name;
        set(only, true);
    }

    private void menu(TagList.Entry e) {
        new Dialogs.Builder(a).setTitle(e.name)
                .setItems(new String[]{a.getString(R.string.tags_rename), a.getString(R.string.tags_delete)},
                        (d, which) -> {
                            if (which == 0) rename(e);
                            else {
                                int[] use = db.tagUse(e.name);
                                Dialogs.confirm(a, a.getString(R.string.tags_delete_q, e.name),
                                        use[0] + use[1] + use[2] == 0 ? a.getString(R.string.tags_unused)
                                                : a.getString(R.string.tags_delete_text, use[0], use[1], use[2]),
                                        a.getString(R.string.delete), () -> replace(e.name, null));
                            }
                        })
                .setNegativeButton(R.string.cancel, null).show();
    }

    private void rename(TagList.Entry e) {
        Dialogs.prompt(a, a.getString(R.string.tags_rename), a.getString(R.string.tags_name), e.name, false, false, text -> {
            String name = TagList.clean(text);
            if (name == null || name.equals(e.name)) return;
            TagList.Entry other = TagList.find(edit.all(), name, e.name);
            if (other == null) {
                replace(e.name, name);
                return;
            }
            Dialogs.confirm(a, a.getString(R.string.tags_merge),
                    a.getString(R.string.tags_merge_text, other.name, e.name),
                    a.getString(R.string.tags_merge_ok), () -> replace(e.name, other.name));
        });
    }

    private void replace(String name, String to) {
        edit.replace(name, to);
        if (to != null && TagList.has(top, name)) top.add(to);
        only = null;
        refresh();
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
            boolean on = edit.on(e.name);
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
                    : a.getString(words != null ? R.string.tags_none_record : notes ? R.string.tags_none_note : R.string.tags_none_message), 13, Ui.TEXT2, false));
            LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
            lp.leftMargin = Ui.dp(a, 8);
            row.addView(col, lp);
            row.setOnClickListener(v -> tick(e.name, !on));
            if (!none) row.setOnLongClickListener(v -> {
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
