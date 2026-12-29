package com.otutom.notes;

import com.otutom.notes.core.Lang;
import android.app.TimePickerDialog;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.TextView;

import java.time.LocalTime;
import java.util.ArrayList;
import java.util.List;

import com.otutom.notes.service.TaskReminders;
import com.otutom.notes.tasks.QuietHours;
import com.otutom.notes.ui.Dialogs;
import com.otutom.notes.ui.Ui;

/**
 * Nastavení → Noční klid (od 0.9.25): seznam období, kdy aplikace pozastaví všechna upozornění
 * (zprávy, žádosti, úkoly); co mezitím přijde, ukáže se po konci klidu. Windows: Views/Other/SettingsView.Quiet.cs.
 */
final class QuietSettings {
    private static String[] days() { return new String[]{Lang.t("po"), Lang.t("út"), Lang.t("st"), Lang.t("čt"), Lang.t("pá"), Lang.t("so"), Lang.t("ne")}; }

    private QuietSettings() {}

    /** Stav na úvodu Nastavení: první období, případně kolik je dalších. */
    static String summary(MainActivity a) {
        List<QuietHours.Rule> r = QuietHours.parse(App.get(a).prefs.quietHours()).rules;
        return r.isEmpty() ? Lang.t("Vypnutý") : time(r.get(0).from) + " – " + time(r.get(0).to) + (r.size() > 1 ? " · +" + (r.size() - 1) : "");
    }

    static View card(MainActivity a) {
        LinearLayout card = Ui.card(a);
        QuietHours q = QuietHours.parse(App.get(a).prefs.quietHours());
        for (int i = 0; i < q.rules.size(); i++) {
            QuietHours.Rule r = q.rules.get(i);
            int at = i;
            card.addView(a.valueRow(days(r.days), time(r.from) + " – " + time(r.to), () -> edit(a, at, r)));
            card.addView(Ui.divider(a, Ui.DIVIDER, 1));
        }
        card.addView(a.valueRow(a.getString(R.string.quiet_add), q.rules.isEmpty() ? a.getString(R.string.quiet_none) : "",
                () -> edit(a, -1, new QuietHours.Rule(127, LocalTime.of(22, 0), LocalTime.of(6, 0)))));
        return card;
    }

    static String days(int d) {
        if (d == 127) return Lang.t("Každý den");
        if (d == 31) return Lang.t("Po–Pá");
        if (d == 96) return Lang.t("So, Ne");
        StringBuilder b = new StringBuilder();
        for (int i = 0; i < 7; i++) if ((d & (1 << i)) != 0) b.append(b.length() == 0 ? "" : ", ").append(days()[i]);
        return b.toString();
    }

    private static String time(LocalTime t) { return String.format(java.util.Locale.ROOT, "%d:%02d", t.getHour(), t.getMinute()); }

    private static void save(MainActivity a, int at, QuietHours.Rule r) {
        App app = App.get(a);
        List<QuietHours.Rule> all = new ArrayList<>(QuietHours.parse(app.prefs.quietHours()).rules);
        if (at < 0) all.add(r);
        else if (r == null) all.remove(at);
        else all.set(at, r);
        app.prefs.setQuietHours(new QuietHours(all).toString());
        // Upozornění, která čekala, a budík na konec klidu se přepočítají.
        TaskReminders.changed(a);
        a.refreshSettings();
    }

    /** Okno období: dny v týdnu (rychle Každý den / Po–Pá / So, Ne), od, do; přes půlnoc, když do je dřív než od. */
    private static void edit(MainActivity a, int at, QuietHours.Rule r) {
        int[] days = {r.days};
        LocalTime[] from = {r.from}, to = {r.to};
        LinearLayout v = Ui.linear(a, LinearLayout.VERTICAL);
        int pad = Ui.dp(a, 20);
        v.setPadding(pad, 0, pad, 0);
        TextView hint = Ui.text(a, a.getString(R.string.quiet_hint), 14, Ui.TEXT2, false);
        v.addView(hint);
        LinearLayout dayRow = Ui.linear(a, LinearLayout.HORIZONTAL), quick = Ui.linear(a, LinearLayout.HORIZONTAL);
        LinearLayout times = Ui.linear(a, LinearLayout.HORIZONTAL);
        Runnable[] paint = new Runnable[1];
        paint[0] = () -> {
            dayRow.removeAllViews();
            for (int i = 0; i < 7; i++) {
                int bit = 1 << i;
                TextView c = Ui.text(a, days()[i], 15, (days[0] & bit) != 0 ? Ui.WHITE : Ui.TEXT, true);
                c.setGravity(Gravity.CENTER);
                c.setMinHeight(Ui.dp(a, 44));
                c.setBackground(Ui.rounded(a, (days[0] & bit) != 0 ? Ui.GREEN : Ui.INPUT_BG, Ui.DIVIDER, 10, 1));
                c.setOnClickListener(x -> {
                    days[0] ^= bit;
                    paint[0].run();
                });
                LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
                lp.setMargins(Ui.dp(a, 2), Ui.dp(a, 10), Ui.dp(a, 2), Ui.dp(a, 4));
                dayRow.addView(c, lp);
            }
            quick.removeAllViews();
            String[] names = {Lang.t("Každý den"), Lang.t("Po–Pá"), Lang.t("So, Ne")};
            int[] masks = {127, 31, 96};
            for (int i = 0; i < 3; i++) {
                int m = masks[i];
                Button b = Ui.button(a, names[i], days[0] == m);
                b.setOnClickListener(x -> {
                    days[0] = m;
                    paint[0].run();
                });
                LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
                if (i > 0) lp.leftMargin = Ui.dp(a, 6);
                quick.addView(b, lp);
            }
            times.removeAllViews();
            for (int k = 0; k < 2; k++) {
                LocalTime[] which = k == 0 ? from : to;
                Button b = Ui.button(a, (k == 0 ? Lang.t("Od ") : Lang.t("Do ")) + time(which[0]), true);
                b.setOnClickListener(x -> new TimePickerDialog(a, (tp, h, m) -> {
                    which[0] = LocalTime.of(h, m);
                    paint[0].run();
                }, which[0].getHour(), which[0].getMinute(), true).show());
                LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
                if (k > 0) lp.leftMargin = Ui.dp(a, 8);
                times.addView(b, lp);
            }
        };
        paint[0].run();
        v.addView(quick);
        v.addView(dayRow);
        LinearLayout.LayoutParams tlp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        tlp.topMargin = Ui.dp(a, 10);
        v.addView(times, tlp);
        Dialogs.Builder b = new Dialogs.Builder(a).setTitle(a.getString(R.string.quiet_title)).setView(v)
                .setPositiveButton(R.string.save, (d, w) -> {
                    if (days[0] == 0) {
                        Ui.toast(a, a.getString(R.string.quiet_no_days));
                        return;
                    }
                    save(a, at, new QuietHours.Rule(days[0], from[0], to[0]));
                })
                .setNegativeButton(R.string.cancel, null);
        if (at >= 0) b.setNeutralButton(R.string.delete, (d, w) -> save(a, at, null));
        b.show();
    }
}
