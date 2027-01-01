package com.otutom.notes;

import android.graphics.drawable.Drawable;
import android.text.Editable;
import android.text.TextWatcher;
import android.util.TypedValue;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.widget.EditText;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;

import com.otutom.notes.ui.Dialogs;
import com.otutom.notes.ui.SettingsFilter;
import com.otutom.notes.ui.Ui;

import java.util.ArrayList;
import java.util.List;
import java.util.Locale;
import java.util.function.Supplier;

/**
 * Nastavení jako úvod s řádky a podstránky (0.9.52). Karty všech podstránek leží v jednom sloupci a vidět je jen vybraná;
 * hledání proto prochází všechny a ve výsledku jsou skutečné přepínače. Windows: Views/Other/SettingsView.Pages.cs.
 */
final class SettingsPages {
    static final int HOME = -1, PROFILE = 0, LOOK = 1, LINK = 2, RUN = 3, QUIET = 4, CONTENT = 5, PLUGINS = 6, STORAGE = 7, ABOUT = 8;

    private static final class Page {
        final int icon;
        final String title;
        final Supplier<String> state;

        Page(int icon, String title, Supplier<String> state) {
            this.icon = icon;
            this.title = title;
            this.state = state;
        }
    }

    /** Nadpis oddílu (label není null) nebo karta. */
    private static final class Part {
        final int page;
        final View view;
        final String label;
        final boolean hint;

        Part(int page, View view, String label, boolean hint) {
            this.page = page;
            this.view = view;
            this.label = label;
            this.hint = hint;
        }
    }

    final LinearLayout root;
    private final MainActivity a;
    private final Ui.AppBar bar;
    private final List<Page> pages = new ArrayList<>();
    private final List<Part> parts = new ArrayList<>();
    private final LinearLayout home, groups;
    private final ScrollView scroll;
    private final EditText search;
    private final TextView none;
    private final SettingsFilter filter;
    private Supplier<View> warning = () -> null;
    private int homeScroll;

    SettingsPages(MainActivity a, Ui.AppBar bar) {
        this.a = a;
        this.bar = bar;
        root = Ui.linear(a, LinearLayout.VERTICAL);
        root.setBackgroundColor(Ui.BG);
        root.setFocusableInTouchMode(true); // jinak by po skrytí hledání dostalo kurzor pole Jméno
        search = Ui.singleLineInput(a, a.getString(R.string.settings_search_hint));
        search.setCompoundDrawablesRelativeWithIntrinsicBounds(R.drawable.ic_search, 0, 0, 0);
        search.setCompoundDrawablePadding(Ui.dp(a, 8));
        if (search.getCompoundDrawablesRelative()[0] != null) search.getCompoundDrawablesRelative()[0].setTint(Ui.TEXT2);
        search.setTextSize(TypedValue.COMPLEX_UNIT_SP, 16);
        LinearLayout.LayoutParams sp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        sp.setMargins(Ui.dp(a, 14), Ui.dp(a, 10), Ui.dp(a, 14), Ui.dp(a, 4));
        root.addView(search, sp);
        scroll = new ScrollView(a);
        root.addView(scroll, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f));
        LinearLayout box = Ui.linear(a, LinearLayout.VERTICAL);
        box.setPadding(Ui.dp(a, 14), Ui.dp(a, 6), Ui.dp(a, 14), Ui.dp(a, 24));
        scroll.addView(box);
        none = Ui.text(a, a.getString(R.string.settings_search_none), 16, Ui.TEXT2, false);
        none.setGravity(Gravity.CENTER);
        none.setPadding(0, Ui.dp(a, 24), 0, 0);
        home = Ui.linear(a, LinearLayout.VERTICAL);
        groups = Ui.linear(a, LinearLayout.VERTICAL);
        box.addView(none);
        box.addView(home);
        box.addView(groups);
        filter = new SettingsFilter(groups);
    }

    /** Podstránky se přidávají v pořadí svých čísel. */
    void page(int icon, String title, Supplier<String> state) { pages.add(new Page(icon, title, state)); }

    /** Nadpis oddílu; delší vysvětlení se otevře klepnutím na ⓘ. */
    void section(int page, String label, String hint) {
        TextView t = Ui.section(a, label);
        if (hint != null) {
            Drawable d = a.getDrawable(R.drawable.ic_info).mutate();
            d.setTint(Ui.TEXT2);
            d.setBounds(0, 0, Ui.dp(a, 20), Ui.dp(a, 20));
            t.setCompoundDrawablesRelative(null, null, d, null);
            t.setCompoundDrawablePadding(Ui.dp(a, 8));
            t.setGravity(Gravity.CENTER_VERTICAL);
            t.setMinHeight(Ui.dp(a, 48));
            t.setPadding(0, 0, Ui.dp(a, 12), 0);
            LinearLayout.LayoutParams lp = (LinearLayout.LayoutParams) t.getLayoutParams();
            lp.topMargin = lp.bottomMargin = 0;
            t.setBackground(Ui.selectableRow(a));
            t.setOnClickListener(v -> Dialogs.info(a, label, hint));
        }
        parts.add(new Part(page, t, label, hint != null));
    }

    void card(int page, View v) { parts.add(new Part(page, v, null, false)); }

    /** Karta s upozorněním nahoře na úvodu, nebo null. */
    void warning(Supplier<View> w) { warning = w; }

    View finish() {
        for (int p = 0; p < pages.size(); p++) for (Part x : parts) if (x.page == p) groups.addView(x.view);
        search.setText(a.settingsQuery);
        search.addTextChangedListener(new TextWatcher() {
            @Override public void beforeTextChanged(CharSequence c, int s, int b, int d) {}
            @Override public void onTextChanged(CharSequence c, int s, int b, int d) {}
            @Override public void afterTextChanged(Editable e) {
                a.settingsQuery = e.toString();
                show();
                scroll.scrollTo(0, 0);
            }
        });
        show();
        return root;
    }

    private void show() {
        boolean find = !a.settingsQuery.trim().isEmpty(), start = a.settingsPage == HOME && !find;
        // Název podstránky rozhoduje, až když nesedí žádný oddíl ani řádek; jinak by „logy“ ukázaly i smazání dat.
        boolean any = filter(find, false) || find && filter(true, true);
        if (find) headings(true);
        else for (Part p : parts) p.view.setVisibility(p.page == a.settingsPage && (p.label == null || p.hint || sections(p.page) > 1) ? View.VISIBLE : View.GONE);
        none.setVisibility(find && !any ? View.VISIBLE : View.GONE);
        search.setVisibility(a.settingsPage == HOME ? View.VISIBLE : View.GONE);
        home.setVisibility(start ? View.VISIBLE : View.GONE);
        if (start) buildHome();
        bar.setTitle(a.settingsPage == HOME ? a.getString(R.string.settings) : pages.get(a.settingsPage).title, null);
        bar.setBack(a, a.settingsPage == HOME ? null : this::back);
    }

    private boolean filter(boolean find, boolean path) {
        headings(path);
        // Filtr si pamatuje viditelnost z prvního dotyku, proto napřed ukázat všechno.
        for (Part p : parts) p.view.setVisibility(View.VISIBLE);
        filter.apply(find ? a.settingsQuery : "");
        for (Part p : parts) if (p.view.getVisibility() == View.VISIBLE) return true;
        return false;
    }

    /** Ve výsledcích hledání je vidět i podstránka: „Připojení › Síť“. */
    private void headings(boolean path) {
        for (Part p : parts) {
            if (p.label == null) continue;
            String page = pages.get(p.page).title;
            ((TextView) p.view).setText((!path ? p.label : page.equals(p.label) ? page : page + " › " + p.label).toUpperCase(Locale.getDefault()));
        }
    }

    private int sections(int page) {
        int n = 0;
        for (Part p : parts) if (p.page == page && p.label != null) n++;
        return n;
    }

    /** Řádky s aktuálním stavem; staví se znovu při každém návratu na úvod. */
    private void buildHome() {
        home.removeAllViews();
        View w = warning.get();
        if (w != null) home.addView(w);
        LinearLayout card = Ui.card(a);
        for (int i = 0; i < pages.size(); i++) {
            int at = i;
            Page p = pages.get(i);
            if (i > 0) card.addView(Ui.divider(a, Ui.DIVIDER, 1));
            LinearLayout row = a.valueRow(p.title, p.state.get(), () -> { if (at == PLUGINS) a.openPlugins(); else open(at); });
            row.setMinimumHeight(Ui.dp(a, 60));
            ImageView icon = new ImageView(a);
            icon.setImageResource(p.icon);
            icon.setColorFilter(Ui.GREEN_DARK);
            LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(Ui.dp(a, 24), Ui.dp(a, 24));
            lp.rightMargin = Ui.dp(a, 16);
            row.addView(icon, 0, lp);
            card.addView(row);
        }
        home.addView(card);
    }

    private void open(int page) {
        homeScroll = scroll.getScrollY();
        a.settingsPage = page;
        Ui.hideKeyboard(a);
        root.requestFocus();
        show();
        scroll.scrollTo(0, 0);
    }

    /** Zpět: z hledání a z podstránky na úvod; false = na úvodu už je. */
    boolean back() {
        if (!a.settingsQuery.isEmpty()) {
            search.setText("");
            return true;
        }
        if (a.settingsPage == HOME) return false;
        a.settingsPage = HOME;
        Ui.hideKeyboard(a);
        root.requestFocus();
        show();
        scrollTo(homeScroll);
        return true;
    }

    int scrollY() { return scroll.getScrollY(); }

    void scrollTo(int y) { scroll.post(() -> scroll.scrollTo(0, y)); }

    /** Po návratu z nastavení systému se stavy na úvodu přečtou znovu. */
    void resume() { if (a.settingsPage == HOME && a.settingsQuery.trim().isEmpty()) show(); }
}
