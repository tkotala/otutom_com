package com.otutom.notes.ui;

import android.annotation.SuppressLint;
import android.app.Activity;
import android.graphics.Canvas;
import android.graphics.Paint;
import android.graphics.Typeface;
import android.text.SpannableStringBuilder;
import android.text.Spanned;
import android.text.style.ForegroundColorSpan;
import android.text.style.RelativeSizeSpan;
import android.text.style.StyleSpan;
import android.view.Gravity;
import android.view.MotionEvent;
import android.view.View;
import android.view.ViewConfiguration;
import android.view.ViewGroup;
import android.widget.EditText;
import android.widget.FrameLayout;
import android.widget.HorizontalScrollView;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;

import java.time.LocalDate;
import java.time.LocalDateTime;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collection;
import java.util.Collections;
import java.util.HashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;

import com.otutom.notes.App;
import com.otutom.notes.R;
import com.otutom.notes.tasks.Agenda;
import com.otutom.notes.tasks.Task;
import com.otutom.notes.tasks.TaskStore;
import com.otutom.notes.tasks.TaskTime;
import com.otutom.notes.tasks.TaskTree;

/** Sekce Úkoly: Agenda a osnovy projektů. */
public final class TasksPanel {
    /** Úkol i s projektem, ve kterém leží. */
    private static final class Item {
        final String space;
        final Task task;
        final int level;
        final boolean parent;
        /** Jednoznačný řádek: opakovaný úkol je v Agendě vícekrát. */
        final String key;
        Item(String space, Task task, int level, boolean parent, String key) {
            this.space = space;
            this.task = task;
            this.level = level;
            this.parent = parent;
            this.key = key;
        }
    }

    private final Activity a;
    private final App app;
    private final TaskStore store;
    private final Runnable chrome;
    private final LinearLayout root, tabs, list, tools;
    private final HorizontalScrollView tabScroll;
    private final ScrollView scroll;
    private final Set<String> selected = new LinkedHashSet<>(), folded;
    private List<TaskStore.Project> projects = new ArrayList<>();
    private TaskTree tree;
    private LocalDate drawn;
    /** Otevřený projekt, "" = Agenda. */
    private String space;
    private String openRow = "";
    private boolean openLeft;

    /** chrome = překreslit lištu a tlačítko +. */
    public TasksPanel(Activity a, Runnable chrome) {
        this.a = a;
        this.chrome = chrome;
        app = App.get(a);
        store = new TaskStore(a);
        space = app.prefs.tasksProject();
        folded = new LinkedHashSet<>(app.prefs.tasksFolded());
        root = Ui.linear(a, LinearLayout.VERTICAL);
        root.setBackgroundColor(Ui.BG);
        tabs = Ui.linear(a, LinearLayout.HORIZONTAL);
        tabs.setPadding(Ui.dp(a, 8), Ui.dp(a, 6), Ui.dp(a, 8), Ui.dp(a, 6));
        tabScroll = new HorizontalScrollView(a);
        tabScroll.setHorizontalScrollBarEnabled(false);
        tabScroll.setBackgroundColor(Ui.CARD);
        tabScroll.addView(tabs);
        root.addView(tabScroll);
        root.addView(Ui.divider(a, Ui.DIVIDER, 1));
        list = Ui.linear(a, LinearLayout.VERTICAL);
        list.setPadding(0, Ui.dp(a, 6), 0, Ui.dp(a, 96));
        scroll = new ScrollView(a);
        scroll.addView(list);
        root.addView(scroll, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f));
        tools = Ui.linear(a, LinearLayout.HORIZONTAL);
        tools.setBackgroundColor(Ui.NAVY);
        root.addView(tools);
        refresh();
    }

    public View view() { return root; }

    public boolean agenda() { return space.isEmpty(); }

    public boolean selecting() { return !selected.isEmpty(); }

    public String title() {
        for (TaskStore.Project p : projects) if (p.space.equals(space)) return p.name;
        return a.getString(R.string.nav_tasks);
    }

    /** Zpět nejdřív zruší výběr. */
    public boolean back() {
        if (selected.isEmpty()) return false;
        selected.clear();
        refresh();
        return true;
    }

    /** Otevře projekt s úkolem (klepnutí na upozornění). */
    public void reveal(String toSpace, String id) {
        if (store.project(toSpace) == null) return;
        TaskTree t = store.tree(toSpace);
        for (String p = t.parentOf(id); !p.isEmpty(); p = t.parentOf(p)) folded.remove(p);
        open(toSpace);
        View row = list.findViewWithTag(id);
        if (row != null) scroll.post(() -> scroll.smoothScrollTo(0, Math.max(0, row.getTop() - Ui.dp(a, 80))));
    }

    private void open(String to) {
        space = to;
        app.prefs.setTasksProject(to);
        if (!to.isEmpty()) app.prefs.setTasksLastProject(to);
        selected.clear();
        openRow = "";
        refresh();
        scroll.scrollTo(0, 0);
    }

    // ------------------------------------------------------------------ kreslení

    private final Runnable redraw = this::refresh;

    /** Po půlnoci se Agenda posune o den. */
    public void tick() {
        if (!LocalDate.now().equals(drawn)) refresh();
    }

    public void refreshSoon() {
        root.removeCallbacks(redraw);
        root.postDelayed(redraw, 120);
    }

    public void refresh() {
        drawn = LocalDate.now();
        projects = store.projects();
        boolean there = space.isEmpty();
        for (TaskStore.Project p : projects) there |= p.space.equals(space);
        if (!there) space = "";
        tabs.removeAllViews();
        tab(a.getString(R.string.task_agenda), space.isEmpty(), () -> open(""), null);
        TaskStore.Project shown = shownProject();
        if (shown != null) tab(shown.name, !space.isEmpty(), () -> open(shown.space), () -> projectMenu(shown));
        if (projects.size() < 2) tabs.addView(Ui.iconButton(a, R.drawable.ic_add, a.getString(R.string.task_project_new), Ui.GREEN_DARK, 44, v -> newProject(null)));

        int y = scroll.getScrollY();
        list.removeAllViews();
        if (space.isEmpty()) drawAgenda();
        else drawProject();
        scroll.post(() -> scroll.scrollTo(0, y));
        drawTools();
        chrome.run();
    }

    /** Projekt v pilulce vedle Agendy: otevřený, v Agendě naposledy otevřený. */
    private TaskStore.Project shownProject() {
        String want = space.isEmpty() ? app.prefs.tasksLastProject() : space;
        for (TaskStore.Project p : projects) if (p.space.equals(want)) return p;
        return projects.isEmpty() ? null : projects.get(0);
    }

    /** Okno se seznamem projektů, poslední řádek založí nový. */
    private void chooseProject() {
        List<TaskStore.Project> all = projects;
        TaskStore.Project shown = shownProject();
        String[] names = new String[all.size()];
        for (int i = 0; i < names.length; i++) names[i] = all.get(i).name;
        new Dialogs.Builder(a).setTitle(R.string.task_projects).setSingleChoiceItems(names, all.indexOf(shown), (d, i) -> {
            d.dismiss();
            open(all.get(i).space);
        }).setNeutralButton(R.string.task_project_new, (d, w) -> newProject(null)).setNegativeButton(R.string.cancel, null).show();
    }

    /** hold != null = pilulka projektu; je-li projektů víc, má vpravo šipku pro výběr jiného. */
    private void tab(String name, boolean on, Runnable run, Runnable hold) {
        boolean more = hold != null && projects.size() > 1;
        TextView t = Ui.text(a, name, 16, on ? Ui.WHITE : Ui.TEXT, on);
        t.setSingleLine(true);
        t.setMaxWidth(Ui.dp(a, 220));
        t.setEllipsize(android.text.TextUtils.TruncateAt.END);
        t.setGravity(Gravity.CENTER_VERTICAL);
        t.setMinHeight(Ui.dp(a, 40));
        t.setPadding(Ui.dp(a, 14), 0, Ui.dp(a, more ? 4 : 14), 0);
        t.setOnClickListener(v -> {
            if (more && on) chooseProject();
            else run.run();
        });
        if (hold != null) t.setOnLongClickListener(v -> {
            hold.run();
            return true;
        });
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        lp.rightMargin = Ui.dp(a, 6);
        lp.gravity = Gravity.CENTER_VERTICAL;
        LinearLayout pill = Ui.linear(a, LinearLayout.HORIZONTAL);
        pill.setGravity(Gravity.CENTER_VERTICAL);
        pill.setBackground(Ui.round(on ? Ui.GREEN : Ui.INPUT_BG, Ui.dp(a, 20)));
        pill.addView(t);
        if (more) pill.addView(Ui.iconButton(a, R.drawable.ic_expand, a.getString(R.string.task_project_choose), on ? Ui.WHITE : Ui.TEXT, 40, v -> chooseProject()));
        tabs.addView(pill, lp);
    }

    private void drawAgenda() {
        tree = null;
        List<Task> all = new ArrayList<>();
        Map<Task, TaskStore.Project> from = new HashMap<>();
        Map<Task, String> titles = new HashMap<>();
        for (TaskStore.Project p : projects) {
            TaskTree t = store.tree(p.space);
            for (TaskTree.Row r : t.rows(Collections.emptySet())) {
                all.add(r.task);
                from.put(r.task, p);
                titles.put(r.task, t.shownTitle(r.task));
            }
        }
        if (projects.isEmpty()) {
            empty(R.string.task_empty);
            return;
        }
        int n = 0;
        for (Agenda.Row r : Agenda.of(all, LocalDate.now(), Agenda.DAYS)) {
            if (r.task == null) {
                TextView h = Ui.text(a, r.day == null ? a.getString(R.string.task_late) : TaskTimeDialog.day(r.day), 16, r.day == null ? Ui.DANGER : Ui.TEXT, true);
                h.setBackgroundColor(Ui.CARD);
                h.setPadding(Ui.dp(a, 16), Ui.dp(a, 12), Ui.dp(a, 16), Ui.dp(a, 12));
                LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
                lp.topMargin = Ui.dp(a, 4);
                list.addView(h, lp);
                continue;
            }
            TaskStore.Project p = from.get(r.task);
            // Zpoždění svítí červeně jen „Po termínu“ a dnes, v dalších dnech už ne (uživatel 18. 12.).
            noLate = r.day != null && r.day.isAfter(LocalDate.now());
            row(new Item(p.space, r.task, 0, false, "a" + n++), titles.get(r.task), p.name, r.remind);
            noLate = false;
        }
    }

    private void drawProject() {
        tree = store.tree(space);
        selected.removeIf(id -> tree.get(id) == null);
        List<TaskTree.Row> rows = tree.rows(folded);
        if (rows.isEmpty()) empty(R.string.task_project_empty);
        for (TaskTree.Row r : rows) row(new Item(space, r.task, r.level, r.parent, r.task.id), tree.shownTitle(r.task), null, false);
    }

    private void empty(int text) {
        TextView t = Ui.text(a, a.getString(text), 16, Ui.TEXT2, false);
        t.setGravity(Gravity.CENTER);
        t.setPadding(Ui.dp(a, 32), Ui.dp(a, 48), Ui.dp(a, 32), 0);
        list.addView(t);
    }

    /** project != null = řádek Agendy: jen čas, kvůli kterému tu je, a název projektu. */
    private void row(Item it, String shown, String project, boolean remind) {
        Task t = it.task;
        boolean dim = t.done() || t.tags.contains("ARCHIVE"), fold = project == null && (it.parent || !t.text.isEmpty()), closed = folded.contains(t.id);
        SwipeRow row = new SwipeRow(it, project != null);
        row.setTag(it.key);
        if (selected.contains(t.id)) row.setBackgroundColor(Ui.GREEN_LIGHT);
        LinearLayout line = Ui.linear(a, LinearLayout.HORIZONTAL);
        line.setPadding(project == null ? indent(it.level) : Ui.dp(a, 16), 0, Ui.dp(a, 4), 0);
        line.setBackground(Ui.selectableRow(a));
        if (project == null) {
            TextView dot = Ui.text(a, closed && fold ? "◉" : "●", 12, dim ? Ui.TEXT2 : Ui.TEXT, false);
            dot.setGravity(Gravity.CENTER_HORIZONTAL);
            dot.setPadding(0, Ui.dp(a, 11), 0, 0);
            dot.setOnClickListener(v -> tapped(it));
            line.addView(dot, new LinearLayout.LayoutParams(Ui.dp(a, 22), ViewGroup.LayoutParams.MATCH_PARENT));
        }
        LinearLayout col = Ui.linear(a, LinearLayout.VERTICAL);
        col.setPadding(0, Ui.dp(a, 8), 0, Ui.dp(a, 8));
        TextView title = Ui.text(a, title(t, shown), 16, Ui.TEXT, false);
        col.addView(title);
        if (project != null) meta(col, R.drawable.ic_folder, project, Ui.TEXT2);
        if (t.due != null && (project == null || !remind)) meta(col, R.drawable.ic_calendar, TaskTimeDialog.format(t.due), late(t, t.due));
        if (t.remind != null && (project == null || remind)) meta(col, R.drawable.ic_alarm, TaskTimeDialog.format(t.remind), late(t, t.remind));
        if (t.closed != null) meta(col, R.drawable.ic_check, TaskTimeDialog.format(t.closed), Ui.TEXT2);
        if (!t.text.isEmpty() && !(closed && project == null) && project == null) {
            TextView text = Ui.text(a, t.text, 15, Ui.TEXT, false);
            text.setPadding(0, Ui.dp(a, 3), 0, 0);
            Ui.linkify(text, false);
            col.addView(text);
        }
        if (dim) col.setAlpha(0.5f);
        line.addView(col, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        if (fold) {
            TextView f = Ui.text(a, closed ? "+" : "−", 20, Ui.TEXT2, true);
            f.setGravity(Gravity.CENTER);
            f.setContentDescription(a.getString(closed ? R.string.task_unfold : R.string.task_fold));
            f.setBackground(Ui.selectable(a));
            f.setOnClickListener(v -> {
                if (!folded.remove(t.id)) folded.add(t.id);
                saveFolds();
            });
            f.setOnLongClickListener(v -> {
                for (Task s : tree.subtree(t.id)) folded.remove(s.id);
                saveFolds();
                return true;
            });
            line.addView(f, new LinearLayout.LayoutParams(Ui.dp(a, 48), Ui.dp(a, 42)));
        }
        line.setOnClickListener(v -> tapped(it));
        if (project == null) line.setOnLongClickListener(v -> {
            openRow = "";
            if (!selected.remove(t.id)) selected.add(t.id);
            refresh();
            return true;
        });
        LinearLayout box = Ui.linear(a, LinearLayout.VERTICAL);
        box.addView(line);
        // Ikony pod řádkem, aby nezakryly název.
        if (openRow.equals(it.key)) {
            // Ikony na straně, kam se přejíždí: doprava = vpravo, doleva = vlevo (uživatel 27. 12.).
            LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
            box.addView(actions(it, project != null, project == null ? indent(it.level) : Ui.dp(a, 10)), lp);
        }
        row.addView(box);
        list.addView(row);
    }

    private int indent(int level) { return Ui.dp(a, 10 + Math.min(level, 12) * 22); }

    /** Kreslí se řádek Agendy pro den po dnešku: bez červené. */
    private boolean noLate;

    private int late(Task t, TaskTime time) {
        return !noLate && !t.done() && (time.time == null ? time.date.isBefore(LocalDate.now()) : time.start().isBefore(LocalDateTime.now())) ? Ui.DANGER : Ui.TEXT2;
    }

    private CharSequence title(Task t, String shown) {
        SpannableStringBuilder b = new SpannableStringBuilder();
        if (!t.state.isEmpty()) {
            b.append(t.state);
            b.setSpan(new ForegroundColorSpan(t.done() ? Ui.GREEN_DARK : t.state.equals(Task.NEXT) ? Ui.WARN : Ui.DANGER), 0, b.length(), Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
            b.setSpan(new StyleSpan(Typeface.BOLD), 0, b.length(), Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
            b.append("  ");
        }
        if (!t.priority.isEmpty()) b.append("#").append(t.priority).append("  ");
        int s = b.length();
        b.append(shown);
        b.setSpan(new StyleSpan(Typeface.BOLD), s, b.length(), Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
        if (!t.tags.isEmpty()) {
            s = b.length();
            b.append("  ").append(String.join(" ", t.tags));
            b.setSpan(new ForegroundColorSpan(Ui.TEXT2), s, b.length(), Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
            b.setSpan(new RelativeSizeSpan(0.9f), s, b.length(), Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
        }
        return b;
    }

    private void meta(LinearLayout col, int icon, String text, int color) {
        LinearLayout r = Ui.linear(a, LinearLayout.HORIZONTAL);
        r.setGravity(Gravity.CENTER_VERTICAL);
        r.setPadding(0, Ui.dp(a, 2), 0, 0);
        ImageView i = new ImageView(a);
        i.setImageResource(icon);
        i.setColorFilter(color);
        r.addView(i, new LinearLayout.LayoutParams(Ui.dp(a, 16), Ui.dp(a, 16)));
        TextView t = Ui.text(a, text, 14, color, false);
        t.setPadding(Ui.dp(a, 6), 0, 0, 0);
        r.addView(t);
        col.addView(r);
    }

    private void tapped(Item it) {
        if (!openRow.isEmpty()) {
            openRow = "";
            refresh();
        } else if (!selected.isEmpty()) {
            if (!selected.remove(it.task.id)) selected.add(it.task.id);
            refresh();
        } else {
            edit(it.space, it.task, null);
        }
    }

    // ------------------------------------------------------------------ gesta a akce

    /** indent = odsazení ikon vlevo; když se nevejdou, nejdřív se zmenší a pak ikony pokračují na dalším řádku. */
    private View actions(Item it, boolean inAgenda, int indent) {
        List<TaskSwipe.Action> all = TaskSwipe.chosen(a, inAgenda, openLeft);
        int side = Ui.dp(a, 6), one = Ui.dp(a, 46) + 2 * Ui.dp(a, 4);
        int width = (list.getWidth() > 0 ? list.getWidth() - list.getPaddingLeft() - list.getPaddingRight() : a.getResources().getDisplayMetrics().widthPixels) - 2 * side;
        int perRow = Math.max(1, width / one);
        int left = openLeft ? Math.max(0, Math.min(indent, width - Math.min(all.size(), perRow) * one)) : 0;
        LinearLayout box = Ui.linear(a, LinearLayout.VERTICAL);
        box.setPadding(side + left, 0, side, 0);
        LinearLayout r = null;
        for (int i = 0; i < all.size(); i++) {
            if (i % perRow == 0) {
                r = Ui.linear(a, LinearLayout.HORIZONTAL);
                r.setGravity(openLeft ? Gravity.START : Gravity.END);
                box.addView(r, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));
            }
            TaskSwipe.Action x = all.get(i);
            round(r, x.icon, x.glyph, x.label, () -> run(it, x.id));
        }
        return box;
    }

    /** Akce z tlačítek po přejetí (TaskSwipe). */
    private void run(Item it, String action) {
        List<String> one = Collections.singletonList(it.task.id);
        switch (action) {
            case "done": toggle(it.space, one); break;
            case "due": time(it.space, one, false); break;
            case "remind": time(it.space, one, true); break;
            case "postpone": postpone(it); break;
            case "edit": edit(it.space, it.task, null); break;
            case "show": reveal(it.space, it.task.id); break;
            case "new-above": add(it.task, tree.parentOf(it.task.id), it.task.id, false); break;
            case "new-under": add(it.task, it.task.id, null, true); break;
            case "new-below": add(it.task, tree.parentOf(it.task.id), it.task.id, true); break;
            case "move-up": moveOne(it, TaskTree.Move.UP); break;
            case "move-down": moveOne(it, TaskTree.Move.DOWN); break;
            case "move-left": moveOne(it, TaskTree.Move.LEFT); break;
            case "move-right": moveOne(it, TaskTree.Move.RIGHT); break;
            case "delete": delete(it.space, one); break;
            default: break;
        }
    }

    private void moveOne(Item it, TaskTree.Move how) {
        TaskTree t = store.tree(it.space);
        List<Task> changed = t.move(Collections.singletonList(it.task.id), how);
        for (Task x : changed) if (x.id.equals(it.task.id)) folded.remove(x.parent);
        store.save(it.space, changed);
        saveFolds();
        refresh();
    }

    /** Odložit: upozornění i termín o stejný čas (Task.postponed), nebo vlastní čas upozornění. */
    private void postpone(Item it) {
        String in = it.space, id = it.task.id;
        long[] minutes = {15, 60, 180, 0, 0};
        int[] days = {0, 0, 0, 1, 7};
        String[] names = {a.getString(R.string.task_postpone_15m), a.getString(R.string.task_postpone_1h), a.getString(R.string.task_postpone_3h),
                a.getString(R.string.task_postpone_1d), a.getString(R.string.task_postpone_7d), a.getString(R.string.task_postpone_custom)};
        new Dialogs.Builder(a).setTitle(it.task.title).setItems(names, (d, w) -> {
            if (w == names.length - 1) {
                time(in, Collections.singletonList(id), true);
                return;
            }
            Task x = store.task(in, id);
            if (x == null) return;
            store.save(in, Collections.singletonList(x.postponed(minutes[w], days[w], LocalDateTime.now())));
            refresh();
        }).setNegativeButton(R.string.cancel, null).show();
    }

    /** Nastavení Úkolů (⋮ v liště i Nastavení → Úkoly). */
    public void settings() {
        TaskSwipe.settings(a, this::refresh);
    }

    private void round(LinearLayout to, int icon, String text, int desc, Runnable run) {
        View b;
        if (text == null) {
            b = Ui.iconButton(a, icon, a.getString(desc), Ui.WHITE, 46, null);
        } else {
            TextView t = Ui.text(a, text, 17, Ui.WHITE, true);
            t.setGravity(Gravity.CENTER);
            t.setContentDescription(a.getString(desc));
            b = t;
        }
        b.setBackground(Ui.round(Ui.NAVY, Ui.dp(a, 23)));
        b.setElevation(Ui.dp(a, 3));
        b.setOnClickListener(v -> {
            openRow = "";
            run.run();
            refresh();
        });
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(Ui.dp(a, 46), Ui.dp(a, 46));
        int m = Ui.dp(a, 4);
        lp.setMargins(m, m, m, m);
        to.addView(b, lp);
    }

    /** Dolní lišta vybraných úkolů: posuny, splnění, časy a smazání. */
    private void drawTools() {
        tools.removeAllViews();
        tools.setVisibility(selected.isEmpty() ? View.GONE : View.VISIBLE);
        if (selected.isEmpty()) return;
        tool(R.drawable.ic_arrow_left, R.string.task_left, () -> move(TaskTree.Move.LEFT));
        tool(R.drawable.ic_arrow_up, R.string.task_up, () -> move(TaskTree.Move.UP));
        tool(R.drawable.ic_arrow_down, R.string.task_down, () -> move(TaskTree.Move.DOWN));
        tool(R.drawable.ic_arrow_right, R.string.task_right, () -> move(TaskTree.Move.RIGHT));
        tool(R.drawable.ic_check, R.string.task_done, () -> toggle(space, new ArrayList<>(selected)));
        tool(R.drawable.ic_calendar, R.string.task_due, () -> time(space, new ArrayList<>(selected), false));
        tool(R.drawable.ic_trash, R.string.delete, () -> delete(space, new ArrayList<>(selected)));
        tool(R.drawable.ic_close, R.string.cancel, this::back);
    }

    private void tool(int icon, int desc, Runnable run) {
        tools.addView(Ui.iconButton(a, icon, a.getString(desc), Ui.WHITE, 48, v -> run.run()),
                new LinearLayout.LayoutParams(0, Ui.dp(a, 54), 1f));
    }

    private void move(TaskTree.Move how) {
        List<Task> changed = tree.move(selected, how);
        // Nový rodič se rozbalí, aby přesunutý úkol nezmizel.
        for (Task t : changed) if (selected.contains(t.id)) folded.remove(t.parent);
        store.save(space, changed);
        saveFolds();
    }

    private void toggle(String in, Collection<String> ids) {
        store.save(in, store.tree(in).toggle(ids, LocalDateTime.now()));
        refresh();
    }

    private void time(String in, List<String> ids, boolean remind) {
        Task first = store.task(in, ids.get(0));
        if (first == null) return;
        TaskTimeDialog.show(a, remind, remind ? first.remind : first.due, t -> {
            List<Task> out = new ArrayList<>();
            for (String id : ids) {
                Task x = store.task(in, id);
                if (x != null) out.add(remind ? x.times(x.due, t) : x.times(t, x.remind));
            }
            store.save(in, out);
            refresh();
        });
    }

    private void delete(String in, List<String> ids) {
        TaskTree tr = in.equals(space) ? tree : store.tree(in);
        List<Task> all = new ArrayList<>();
        for (Task t : tr.top(ids)) all.addAll(tr.subtree(t.id));
        if (all.isEmpty()) return;
        Dialogs.confirm(a, a.getString(R.string.task_delete), all.size() == 1 ? a.getString(R.string.task_delete_one, all.get(0).title)
                : a.getString(R.string.task_delete_many, all.size()), a.getString(R.string.delete), () -> {
            store.delete(in, all);
            selected.clear();
            refresh();
        });
    }

    private void saveFolds() {
        app.prefs.setTasksFolded(folded);
        refresh();
    }

    /** Vše sbalit, nebo vše rozbalit, je-li už něco sbalené. */
    public void foldAll() {
        boolean any = false;
        List<String> can = new ArrayList<>();
        for (TaskTree.Row r : tree.rows(Collections.emptySet())) {
            if (!r.parent && r.task.text.isEmpty()) continue;
            can.add(r.task.id);
            any |= folded.contains(r.task.id);
        }
        if (any) folded.removeAll(can);
        else folded.addAll(can);
        saveFolds();
    }

    // ------------------------------------------------------------------ zápis úkolu

    /** Tlačítko +: v projektu na konec, v Agendě na dnešek do zvoleného projektu. */
    public void addNew() {
        if (!space.isEmpty()) {
            add(null, "", null, true);
        } else if (projects.isEmpty()) {
            newProject(this::addNew);
        } else if (projects.size() == 1) {
            addToday(projects.get(0).space);
        } else {
            String[] names = new String[projects.size()];
            for (int i = 0; i < names.length; i++) names[i] = projects.get(i).name;
            new Dialogs.Builder(a).setTitle(R.string.task_choose_project)
                    .setItems(names, (d, i) -> addToday(projects.get(i).space)).setNegativeButton(R.string.cancel, null).show();
        }
    }

    private void addToday(String in) {
        Task t = blank(TaskTime.parse(LocalDate.now().toString()));
        edit(in, t, n -> store.save(in, store.tree(in).place(Collections.singletonList(n), "", null, true)));
    }

    private static Task blank(TaskTime due) {
        return new Task(TaskStore.newId(), "", "", "", "", "", "", Collections.emptyList(), due, null, null);
    }

    private void add(Task near, String parent, String next, boolean after) {
        String in = space;
        // Výchozí termín Dnes (od 0.9.28, uživatel 18. 12.); v dialogu Termín ho jde změnit nebo zrušit.
        edit(in, blank(TaskTime.parse(LocalDate.now().toString())), n -> {
            if (near != null) folded.remove(parent);
            store.save(in, store.tree(in).place(Collections.singletonList(n), parent, next, after));
        });
    }

    private interface Save { void save(Task t); }

    /** Jedno pole jako v Org: první řádek je stav a název, další řádky text. create = nový úkol. */
    private void edit(String in, Task t, Save create) {
        LinearLayout v = Ui.linear(a, LinearLayout.VERTICAL);
        int pad = Ui.dp(a, 20);
        v.setPadding(pad, Ui.dp(a, 4), pad, 0);
        EditText e = Ui.input(a, a.getString(R.string.task_hint), android.text.InputType.TYPE_CLASS_TEXT
                | android.text.InputType.TYPE_TEXT_FLAG_MULTI_LINE | android.text.InputType.TYPE_TEXT_FLAG_CAP_SENTENCES);
        e.setSingleLine(false);
        e.setMinLines(3);
        e.setMaxLines(10);
        // Záznam doplňku smí mít 180 kB, text s rezervou na UTF-8.
        e.setFilters(new android.text.InputFilter[]{new android.text.InputFilter.LengthFilter(40_000)});
        e.setGravity(Gravity.TOP);
        e.setText(t.source());
        e.setSelection(e.getText().length());
        v.addView(e, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));
        // Nový úkol (od 0.9.25): bez voleb stavu, pod textem jen Termín a Upozornění.
        TaskTime[] times = {t.due, t.remind};
        LinearLayout states = Ui.linear(a, LinearLayout.HORIZONTAL);
        if (create != null) {
            for (int k = 0; k < 2; k++) {
                boolean remind = k == 1;
                TextView c = Ui.text(a, "", 14, Ui.GREEN_DARK, true);
                Runnable label = () -> c.setText(a.getString(remind ? R.string.task_remind : R.string.task_due)
                        + (times[remind ? 1 : 0] == null ? "" : ": " + TaskTimeDialog.format(times[remind ? 1 : 0])));
                label.run();
                c.setGravity(Gravity.CENTER);
                c.setMinHeight(Ui.dp(a, 42));
                c.setPadding(Ui.dp(a, 6), 0, Ui.dp(a, 6), 0);
                c.setBackground(Ui.round(Ui.GREEN_LIGHT, Ui.dp(a, 10)));
                c.setOnClickListener(x -> TaskTimeDialog.show(a, remind, times[remind ? 1 : 0], tt -> {
                    times[remind ? 1 : 0] = tt;
                    label.run();
                }));
                LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
                lp.setMargins(Ui.dp(a, 2), Ui.dp(a, 10), Ui.dp(a, 2), 0);
                states.addView(c, lp);
            }
        }
        for (String s : create != null ? Collections.<String>emptyList() : Arrays.asList("", Task.TODO, Task.NEXT, Task.DONE)) {
            TextView c = Ui.text(a, s.isEmpty() ? a.getString(R.string.task_no_state) : s, 14, Ui.GREEN_DARK, true);
            c.setGravity(Gravity.CENTER);
            c.setMinHeight(Ui.dp(a, 42));
            c.setBackground(Ui.round(Ui.GREEN_LIGHT, Ui.dp(a, 10)));
            c.setOnClickListener(x -> {
                String now = e.getText().toString().replaceFirst("^(TODO|NEXT|DONE)(?:[ \\t]+|(?=\\n)|$)", "");
                e.setText(s.isEmpty() ? now : s + " " + now);
                e.setSelection(Math.min(e.getText().length(), e.getText().toString().indexOf('\n') < 0 ? e.getText().length() : e.getText().toString().indexOf('\n')));
            });
            LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
            lp.setMargins(Ui.dp(a, 2), Ui.dp(a, 10), Ui.dp(a, 2), 0);
            states.addView(c, lp);
        }
        v.addView(states);
        v.addView(Ui.text(a, a.getString(R.string.task_syntax), 13, Ui.TEXT2, false));
        Dialogs.Box box = new Dialogs.Builder(a).setTitle(create == null ? R.string.task_edit : R.string.task_new).setView(v)
                .setPositiveButton(R.string.save, (d, w) -> {
                    // Mezitím mohla přijít změna z jiného zařízení: upravuje se aktuální záznam.
                    Task now = create == null ? store.task(in, t.id) : t;
                    if (now == null) now = t;
                    Task n = now.withSource(e.getText().toString(), LocalDateTime.now());
                    if (create != null) n = n.times(times[0], times[1]);
                    if (n.title.isEmpty()) {
                        Ui.toast(a, a.getString(R.string.task_no_title));
                        return;
                    }
                    if (create != null) create.save(n);
                    else if (!n.toJson().equals(now.toJson())) store.save(in, Collections.singletonList(n));
                    refresh();
                })
                .setNegativeButton(R.string.cancel, null).show();
        e.requestFocus();
        if (create != null && box.getWindow() != null) {
            box.getWindow().setSoftInputMode(android.view.WindowManager.LayoutParams.SOFT_INPUT_STATE_VISIBLE
                    | android.view.WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE);
        }
    }

    // ------------------------------------------------------------------ projekty

    private void newProject(Runnable then) {
        Dialogs.prompt(a, a.getString(R.string.task_project_new), a.getString(R.string.task_project_hint), "", false, false, name -> {
            if (name.isEmpty()) {
                Ui.toast(a, a.getString(R.string.task_no_title));
                return;
            }
            open(store.create(cut(name)));
            if (then != null) then.run();
        });
    }

    private static String cut(String name) {
        int max = com.otutom.notes.core.Protocol.MAX_GROUP_NAME;
        return name.length() > max ? name.substring(0, max) : name;
    }

    public void shareProject() {
        if (space.isEmpty()) return;
        if (app.db.getGroup(space) == null) {
            if (app.db.getContacts().isEmpty()) {
                Dialogs.info(a, title(), a.getString(R.string.no_contacts_for_group));
                return;
            }
            app.engine.sharePluginSpace(space, title(), null);
        }
        MembersDialog.show(a, space);
    }

    public void projectMenu() {
        for (TaskStore.Project p : projects) if (p.space.equals(space)) projectMenu(p);
    }

    private void projectMenu(TaskStore.Project p) {
        boolean shared = app.db.getGroup(p.space) != null;
        String remove = a.getString(shared ? R.string.task_project_leave : R.string.task_project_delete);
        new Dialogs.Builder(a).setTitle(p.name)
                .setItems(new String[]{a.getString(R.string.task_project_rename), a.getString(R.string.plugin_share), remove, a.getString(R.string.task_settings)}, (d, which) -> {
                    if (which == 3) {
                        settings();
                        return;
                    }
                    if (which == 0) {
                        Dialogs.prompt(a, a.getString(R.string.task_project_rename), a.getString(R.string.task_project_hint), p.name, false, false, name -> {
                            if (!name.isEmpty()) store.rename(p.space, cut(name));
                            refresh();
                        });
                    } else if (which == 1) {
                        open(p.space);
                        shareProject();
                    } else {
                        Dialogs.confirm(a, remove, a.getString(shared ? R.string.task_project_leave_q : R.string.task_project_delete_q, p.name),
                                a.getString(R.string.delete), () -> {
                                    app.engine.deletePluginSpace(p.space);
                                    open("");
                                });
                    }
                })
                .setNegativeButton(R.string.cancel, null).show();
    }

    /** Řádek s čarami úrovní, který pozná vodorovné přejetí. */
    private final class SwipeRow extends FrameLayout implements SideMenu.Swipeable {
        private final Item it;
        private final boolean agenda;
        private final Paint guide = new Paint();
        private final int slop = ViewConfiguration.get(a).getScaledTouchSlop();
        private float x0, y0;

        SwipeRow(Item it, boolean agenda) {
            super(a);
            this.it = it;
            this.agenda = agenda;
            guide.setColor(Ui.DIVIDER);
            guide.setStrokeWidth(Ui.dp(a, 1));
            setWillNotDraw(false);
        }

        @Override
        protected void onDraw(Canvas c) {
            for (int i = 0; i < Math.min(it.level, 12); i++) {
                float x = indent(i) + Ui.dp(a, 11);
                c.drawLine(x, 0, x, getHeight(), guide);
            }
        }

        private boolean swiping(MotionEvent e) {
            float dx = Math.abs(e.getX() - x0), dy = Math.abs(e.getY() - y0);
            return dx > slop * 1.5f && dx > dy * 1.5f;
        }

        @Override
        public boolean onInterceptTouchEvent(MotionEvent e) {
            if (e.getActionMasked() == MotionEvent.ACTION_DOWN) {
                x0 = e.getX();
                y0 = e.getY();
            } else if (e.getActionMasked() == MotionEvent.ACTION_MOVE && selected.isEmpty() && swiping(e)) {
                getParent().requestDisallowInterceptTouchEvent(true);
                return true;
            }
            return false;
        }

        @Override
        @SuppressLint("ClickableViewAccessibility")
        public boolean onTouchEvent(MotionEvent e) {
            if (e.getActionMasked() == MotionEvent.ACTION_UP && swiping(e)) {
                boolean left = e.getX() < x0;
                boolean closing = openRow.equals(it.key) && openLeft != left;
                List<TaskSwipe.Action> on = TaskSwipe.chosen(a, agenda, left);
                // Jediné tlačítko proběhne hned, bez ikon; žádné = přejetí nic nedělá.
                if (!closing && on.size() <= 1) {
                    openRow = "";
                    refresh();
                    if (on.size() == 1) run(it, on.get(0).id);
                    return true;
                }
                // Přejetí zpět otevřené ikony zavře.
                openRow = closing ? "" : it.key;
                openLeft = left;
                refresh();
            }
            return true;
        }
    }
}
