package com.otutom.notes.ui;

import android.app.Activity;
import android.view.Gravity;
import android.view.View;
import android.widget.GridLayout;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.TextView;

import java.util.ArrayList;
import java.util.Arrays;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Set;

import com.otutom.notes.App;
import com.otutom.notes.R;

/**
 * Tlačítka po přejetí úkolu (od 0.9.25, vzor Orgzly „Popup menu buttons“): čtyři sady Projekt/Agenda × doleva/doprava.
 * Uživatel si v mřížce ikon vybere, které chce; jediná vybraná akce proběhne hned po přejetí, bez ikon.
 * Uloženo v předvolbách jako jména akcí oddělená mezerou, pořadí vždy podle katalogu. Windows: Views/Tasks/TaskSwipe.cs.
 */
public final class TaskSwipe {
    /** Akce: jméno v předvolbách, ikona (0 = text), text místo ikony, popisek. */
    public static final class Action {
        public final String id, glyph;
        public final int icon, label;
        final boolean project, agenda;

        Action(String id, int icon, String glyph, int label, boolean project, boolean agenda) {
            this.id = id;
            this.icon = icon;
            this.glyph = glyph;
            this.label = label;
            this.project = project;
            this.agenda = agenda;
        }
    }

    public static final List<Action> ALL = Arrays.asList(
            new Action("done", R.drawable.ic_check, null, R.string.task_done, true, true),
            new Action("due", R.drawable.ic_calendar, null, R.string.task_due, true, true),
            new Action("remind", R.drawable.ic_alarm, null, R.string.task_remind, true, true),
            new Action("postpone", R.drawable.ic_snooze, null, R.string.task_postpone, true, true),
            new Action("edit", R.drawable.ic_edit, null, R.string.task_edit, true, true),
            new Action("show", R.drawable.ic_folder, null, R.string.task_show, false, true),
            new Action("new-above", 0, "+↑", R.string.task_new_above, true, false),
            new Action("new-under", 0, "+↳", R.string.task_new_under, true, false),
            new Action("new-below", 0, "+↓", R.string.task_new_below, true, false),
            new Action("move-up", R.drawable.ic_arrow_up, null, R.string.task_up, true, false),
            new Action("move-down", R.drawable.ic_arrow_down, null, R.string.task_down, true, false),
            new Action("move-left", R.drawable.ic_arrow_left, null, R.string.task_left, true, false),
            new Action("move-right", R.drawable.ic_arrow_right, null, R.string.task_right, true, false),
            new Action("delete", R.drawable.ic_trash, null, R.string.delete, true, true));

    // Výchozí = dosavadní pevná tlačítka, po aktualizaci se nic nezmění.
    private static final String[][] SETS = {
            {"project_right", "done due remind"},
            {"project_left", "delete new-above new-under new-below"},
            {"agenda_right", "done due remind"},
            {"agenda_left", "show"},
    };

    private TaskSwipe() {}

    private static String key(boolean agenda, boolean left) {
        return (agenda ? "agenda" : "project") + (left ? "_left" : "_right");
    }

    private static String fallback(String key) {
        for (String[] s : SETS) if (s[0].equals(key)) return s[1];
        return "";
    }

    /** Vybrané akce v pořadí katalogu. */
    public static List<Action> chosen(Activity a, boolean agenda, boolean left) {
        String k = key(agenda, left);
        Set<String> on = new LinkedHashSet<>(Arrays.asList(App.get(a).prefs.taskSwipe(k, fallback(k)).trim().split(" +")));
        List<Action> out = new ArrayList<>();
        for (Action x : ALL) if (on.contains(x.id) && (agenda ? x.agenda : x.project)) out.add(x);
        return out;
    }

    /** Nastavení Úkolů: čtyři řádky jako v Orgzly, každý otevře mřížku ikon. */
    public static void settings(Activity a, Runnable changed) {
        LinearLayout box = Ui.linear(a, LinearLayout.VERTICAL);
        box.setPadding(0, Ui.dp(a, 4), 0, 0);
        TextView head = Ui.text(a, a.getString(R.string.task_swipe_title), 15, Ui.TEXT2, true);
        head.setPadding(Ui.dp(a, 24), Ui.dp(a, 4), Ui.dp(a, 24), Ui.dp(a, 4));
        box.addView(head);
        TextView hint = Ui.text(a, a.getString(R.string.task_swipe_hint), 14, Ui.TEXT2, false);
        hint.setPadding(Ui.dp(a, 24), 0, Ui.dp(a, 24), Ui.dp(a, 8));
        box.addView(hint);
        int[] names = {R.string.task_swipe_project_left, R.string.task_swipe_project_right,
                R.string.task_swipe_agenda_left, R.string.task_swipe_agenda_right};
        for (int i = 0; i < 4; i++) {
            boolean agenda = i >= 2, left = i % 2 == 0;
            String title = a.getString(names[i]);
            LinearLayout row = Ui.linear(a, LinearLayout.VERTICAL);
            row.setPadding(Ui.dp(a, 24), Ui.dp(a, 12), Ui.dp(a, 24), Ui.dp(a, 12));
            row.setBackground(Ui.selectableRow(a));
            row.addView(Ui.text(a, title, 16, Ui.TEXT, false));
            TextView count = Ui.text(a, summary(a, agenda, left), 14, Ui.TEXT2, false);
            count.setPadding(0, Ui.dp(a, 3), 0, 0);
            row.addView(count);
            row.setOnClickListener(v -> grid(a, title, agenda, left, () -> {
                count.setText(summary(a, agenda, left));
                if (changed != null) changed.run();
            }));
            box.addView(row);
        }
        new Dialogs.Builder(a).setTitle(a.getString(R.string.task_settings)).setView(box)
                .setPositiveButton(R.string.close, null).show();
    }

    private static String summary(Activity a, boolean agenda, boolean left) {
        List<Action> on = chosen(a, agenda, left);
        if (on.isEmpty()) return a.getString(R.string.task_swipe_none);
        StringBuilder b = new StringBuilder();
        for (Action x : on) b.append(b.length() == 0 ? "" : ", ").append(a.getString(x.label));
        return b.toString();
    }

    /** Mřížka ikon s vícenásobným výběrem; vybraná má světlé pozadí. */
    private static void grid(Activity a, String title, boolean agenda, boolean left, Runnable saved) {
        Set<String> on = new LinkedHashSet<>();
        for (Action x : chosen(a, agenda, left)) on.add(x.id);
        GridLayout g = new GridLayout(a);
        g.setColumnCount(4);
        g.setPadding(Ui.dp(a, 12), Ui.dp(a, 8), Ui.dp(a, 12), 0);
        for (Action x : ALL) {
            if (!(agenda ? x.agenda : x.project)) continue;
            LinearLayout cell = Ui.linear(a, LinearLayout.VERTICAL);
            cell.setGravity(Gravity.CENTER_HORIZONTAL);
            cell.setPadding(Ui.dp(a, 2), Ui.dp(a, 6), Ui.dp(a, 2), Ui.dp(a, 6));
            View icon = icon(a, x);
            cell.addView(icon, new LinearLayout.LayoutParams(Ui.dp(a, 52), Ui.dp(a, 52)));
            TextView name = Ui.text(a, a.getString(x.label), 12, Ui.TEXT2, false);
            name.setGravity(Gravity.CENTER);
            name.setMaxLines(2);
            name.setPadding(0, Ui.dp(a, 4), 0, 0);
            cell.addView(name, new LinearLayout.LayoutParams(Ui.dp(a, 72), LinearLayout.LayoutParams.WRAP_CONTENT));
            Runnable paint = () -> mark(icon, on.contains(x.id));
            paint.run();
            cell.setOnClickListener(v -> {
                if (!on.remove(x.id)) on.add(x.id);
                paint.run();
            });
            g.addView(cell);
        }
        new Dialogs.Builder(a).setTitle(title).setView(g)
                .setPositiveButton(R.string.ok, (d, w) -> {
                    StringBuilder b = new StringBuilder();
                    for (Action x : ALL) if (on.contains(x.id)) b.append(b.length() == 0 ? "" : " ").append(x.id);
                    App.get(a).prefs.setTaskSwipe(key(agenda, left), b.toString());
                    saved.run();
                })
                .setNegativeButton(R.string.cancel, null).show();
    }

    /** Kulaté tlačítko akce (stejné v řádku úkolu i v mřížce). */
    public static View icon(Activity a, Action x) {
        View b;
        if (x.icon != 0) {
            ImageView i = new ImageView(a);
            i.setImageResource(x.icon);
            int p = Ui.dp(a, 12);
            i.setPadding(p, p, p, p);
            b = i;
        } else {
            TextView t = Ui.text(a, x.glyph, 17, Ui.WHITE, true);
            t.setGravity(Gravity.CENTER);
            b = t;
        }
        b.setContentDescription(a.getString(x.label));
        mark(b, false);
        return b;
    }

    private static void mark(View b, boolean on) {
        int fg = on ? Ui.NAVY : Ui.WHITE;
        b.setBackground(Ui.round(on ? 0xFFA8C7FA : Ui.NAVY, Ui.dp(b.getContext(), 26)));
        if (b instanceof ImageView) ((ImageView) b).setColorFilter(fg);
        else ((TextView) b).setTextColor(fg);
    }
}
