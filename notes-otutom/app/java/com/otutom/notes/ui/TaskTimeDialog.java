package com.otutom.notes.ui;

import com.otutom.notes.core.Lang;
import android.app.Activity;
import android.app.DatePickerDialog;
import android.app.TimePickerDialog;
import android.content.res.ColorStateList;
import android.text.InputType;
import android.view.Gravity;
import android.view.ViewGroup;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.EditText;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;

import java.time.LocalDate;
import java.time.LocalTime;
import java.util.function.Consumer;

import com.otutom.notes.R;
import com.otutom.notes.tasks.TaskTime;

/**
 * Nastavení termínu nebo upozornění: den, čas, opakovač; u upozornění předstih a opakované upozornění.
 * Od 0.9.25 bez času ukončení a zpoždění (posun řeší Odložit po přejetí) a opakovač jen v jednom režimu „++“:
 * po splnění se přičítá, dokud termín není v budoucnu. Dřívější čas ukončení a posun úkolu zůstanou, jak byly.
 */
public final class TaskTimeDialog {
    private static String[] days() { return new String[]{Lang.t("po"), Lang.t("út"), Lang.t("st"), Lang.t("čt"), Lang.t("pá"), Lang.t("so"), Lang.t("ne")}; }
    private static final char[] UNITS = {'h', 'd', 'w', 'm', 'y'};
    private static final char[] NAG_UNITS = {'s', 'm', 'h'};

    private final Activity a;
    private final boolean remind;
    private final Consumer<TaskTime> done;
    private LocalDate date;
    private LocalTime time, end;
    private String repeat;
    private int every, shift, nag;
    private char everyUnit, shiftUnit, nagUnit;
    private boolean hasTime, hasEnd, hasRepeat, hasShift, hasNag;
    private LinearLayout body;
    private Dialogs.Box box;

    private TaskTimeDialog(Activity a, boolean remind, TaskTime t, Consumer<TaskTime> done) {
        this.a = a;
        this.remind = remind;
        this.done = done;
        LocalTime now = LocalTime.now().withSecond(0).withNano(0);
        date = t == null ? LocalDate.now() : t.date;
        hasTime = t != null && t.time != null;
        time = hasTime ? t.time : now;
        hasEnd = t != null && t.end != null;
        end = hasEnd ? t.end : time;
        hasRepeat = t != null && t.repeat != null;
        repeat = "++";
        every = hasRepeat ? t.every : 1;
        everyUnit = hasRepeat ? t.everyUnit : 'w';
        hasShift = t != null && t.shift != 0;
        shift = hasShift ? t.shift : 1;
        shiftUnit = hasShift ? t.shiftUnit : 'd';
        hasNag = t != null && t.nag != 0;
        nag = hasNag ? t.nag : 5;
        nagUnit = hasNag ? t.nagUnit : 'm';
    }

    /** done dostane nový čas, nebo null při smazání. */
    public static void show(Activity a, boolean remind, TaskTime t, Consumer<TaskTime> done) {
        new TaskTimeDialog(a, remind, t, done).open(t != null);
    }

    /** „čt 17. 12. 19:39 .+1w“; rok jen u jiného než letošního. */
    public static String format(TaskTime t) {
        String s = t.toString();
        return day(t.date) + s.substring(10);
    }

    public static String day(LocalDate d) {
        return days()[d.getDayOfWeek().getValue() - 1] + " " + d.getDayOfMonth() + ". " + d.getMonthValue() + "."
                + (d.getYear() == LocalDate.now().getYear() ? "" : " " + d.getYear());
    }

    private TaskTime value() {
        return new TaskTime(date, hasTime ? time : null, hasTime && hasEnd ? end : null, hasRepeat ? repeat : null, every, everyUnit, hasShift ? shift : 0, shiftUnit,
                remind && hasNag ? nag : 0, nagUnit);
    }

    private void open(boolean existing) {
        body = Ui.linear(a, LinearLayout.VERTICAL);
        int pad = Ui.dp(a, 20);
        body.setPadding(pad, 0, pad, 0);
        render();
        ScrollView sv = new ScrollView(a);
        sv.addView(body);
        Dialogs.Builder b = new Dialogs.Builder(a).setTitle(remind ? R.string.task_remind : R.string.task_due).setView(sv)
                .setPositiveButton(R.string.task_set, (d, w) -> done.accept(value()))
                .setNegativeButton(R.string.cancel, null);
        if (existing) b.setNeutralButton(R.string.delete, (d, w) -> done.accept(null));
        box = b.show();
    }

    private void render() {
        body.removeAllViews();
        TextView sum = Ui.text(a, format(value()), 18, Ui.TEXT, true);
        sum.setGravity(Gravity.CENTER);
        sum.setPadding(0, 0, 0, Ui.dp(a, 8));
        body.addView(sum);
        label(body, a.getString(R.string.task_day));
        body.addView(pill(day(date), true, () -> new DatePickerDialog(a, (v, y, m, d) -> {
            date = LocalDate.of(y, m + 1, d);
            render();
        }, date.getYear(), date.getMonthValue() - 1, date.getDayOfMonth()).show()), fill());
        LinearLayout quick = Ui.linear(a, LinearLayout.HORIZONTAL);
        quick(quick, R.string.task_today, 0);
        quick(quick, R.string.task_tomorrow, 1);
        quick(quick, R.string.task_next_week, 7);
        // Mezera mezi řádky tlačítek (Den / Dnes, Zítra, Za týden) a mezi tlačítky v řádku.
        LinearLayout.LayoutParams qlp = fill();
        qlp.topMargin = Ui.dp(a, 8);
        qlp.bottomMargin = Ui.dp(a, 4);
        body.addView(quick, qlp);
        row(a.getString(R.string.task_time), hm(time), hasTime, true, () -> pick(time, t -> {
            time = t;
            hasTime = true;
        }), on -> hasTime = on);
        row(a.getString(R.string.task_repeat), "+" + every + everyUnit, hasRepeat, true, () -> interval(true), on -> hasRepeat = on);
        if (!remind) return;
        row(a.getString(R.string.task_early), "-" + shift + shiftUnit, hasShift, true, () -> interval(false), on -> hasShift = on);
        row(a.getString(R.string.task_nag), "~" + nag + (nagUnit == 'm' ? " min" : " " + nagUnit), hasNag, true, this::nag, on -> hasNag = on);
    }

    /** Opakované upozornění: po prvním upozornění znovu každých n s/min/h, dokud úkol není splněn. */
    private void nag() {
        char[] unit = {nagUnit};
        LinearLayout v = Ui.linear(a, LinearLayout.VERTICAL);
        int pad = Ui.dp(a, 20);
        v.setPadding(pad, 0, pad, 0);
        v.addView(Ui.text(a, a.getString(R.string.task_nag_hint), 14, Ui.TEXT2, false));
        EditText n = Ui.input(a, "5", InputType.TYPE_CLASS_NUMBER);
        n.setText(String.valueOf(nag));
        LinearLayout.LayoutParams lp = fill();
        lp.topMargin = Ui.dp(a, 10);
        v.addView(n, lp);
        choice(v, a.getResources().getStringArray(R.array.task_nag_units), new String(NAG_UNITS).indexOf(unit[0]), i -> unit[0] = NAG_UNITS[i]);
        new Dialogs.Builder(a).setTitle(R.string.task_nag).setView(v)
                .setPositiveButton(R.string.task_set, (d, w) -> {
                    String s = n.getText().toString();
                    nag = s.isEmpty() || s.length() > 3 ? 5 : Math.max(1, Integer.parseInt(s));
                    nagUnit = unit[0];
                    if (nagUnit == 's' && nag < 10) nag = 10;
                    hasNag = true;
                    render();
                })
                .setNegativeButton(R.string.cancel, null).show();
    }

    private static String hm(LocalTime t) { return String.format(java.util.Locale.ROOT, "%02d:%02d", t.getHour(), t.getMinute()); }

    private void pick(LocalTime from, Consumer<LocalTime> set) {
        new TimePickerDialog(a, (v, h, m) -> {
            set.accept(LocalTime.of(h, m));
            render();
        }, from.getHour(), from.getMinute(), true).show();
    }

    private void quick(LinearLayout row, int label, int plus) {
        LocalDate d = LocalDate.now().plusDays(plus);
        Button b = pill(a.getString(label), d.equals(date), () -> {
            date = d;
            render();
        });
        // Úzké okraje: delší slovo (Tomorrow) se jinak rozdělí na dva řádky.
        b.setPadding(Ui.dp(a, 4), b.getPaddingTop(), Ui.dp(a, 4), b.getPaddingBottom());
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.MATCH_PARENT, 1f);
        if (row.getChildCount() > 0) lp.leftMargin = Ui.dp(a, 8);
        row.addView(b, lp);
    }

    private LinearLayout.LayoutParams fill() {
        return new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
    }

    private void label(LinearLayout to, String s) {
        TextView t = Ui.text(a, s, 14, Ui.TEXT2, true);
        t.setPadding(Ui.dp(a, 4), Ui.dp(a, 10), 0, Ui.dp(a, 2));
        to.addView(t);
    }

    private Button pill(String s, boolean on, Runnable run) {
        Button b = Ui.button(a, s, on);
        b.setOnClickListener(v -> run.run());
        return b;
    }

    private void row(String label, String value, boolean on, boolean enabled, Runnable edit, Consumer<Boolean> set) {
        LinearLayout r = Ui.linear(a, LinearLayout.HORIZONTAL);
        r.setGravity(Gravity.CENTER_VERTICAL);
        r.setPadding(0, Ui.dp(a, 6), 0, 0);
        CheckBox c = new CheckBox(a);
        c.setText(label);
        c.setTextSize(16);
        c.setTextColor(Ui.TEXT);
        c.setButtonTintList(new ColorStateList(new int[][]{{android.R.attr.state_checked}, {}}, new int[]{Ui.GREEN, Ui.TEXT2}));
        c.setChecked(on);
        c.setMinimumHeight(Ui.dp(a, 48));
        c.setOnCheckedChangeListener((v, now) -> {
            set.accept(now);
            render();
        });
        r.addView(c, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        Button b = pill(value, on, edit);
        b.setMinWidth(Ui.dp(a, 104));
        r.addView(b);
        c.setEnabled(enabled);
        b.setEnabled(enabled);
        r.setAlpha(enabled ? 1f : 0.45f);
        body.addView(r);
    }

    /** Opakovač (druh, počet, jednotka) nebo posun (počet, jednotka). */
    private void interval(boolean repeater) {
        char[] unit = {repeater ? everyUnit : shiftUnit};
        LinearLayout v = Ui.linear(a, LinearLayout.VERTICAL);
        int pad = Ui.dp(a, 20);
        v.setPadding(pad, 0, pad, 0);
        v.addView(Ui.text(a, a.getString(repeater ? R.string.task_repeat_hint : R.string.task_early_hint), 14, Ui.TEXT2, false));
        EditText n = Ui.input(a, "1", InputType.TYPE_CLASS_NUMBER);
        n.setText(String.valueOf(repeater ? every : shift));
        LinearLayout.LayoutParams lp = fill();
        lp.topMargin = Ui.dp(a, 10);
        v.addView(n, lp);
        choice(v, a.getResources().getStringArray(R.array.task_units), new String(UNITS).indexOf(unit[0]), i -> unit[0] = UNITS[i]);
        new Dialogs.Builder(a).setTitle(repeater ? R.string.task_repeat : R.string.task_early).setView(v)
                .setPositiveButton(R.string.task_set, (d, w) -> {
                    String s = n.getText().toString();
                    int count = s.isEmpty() || s.length() > 3 ? 1 : Math.max(1, Integer.parseInt(s));
                    if (repeater) {
                        every = count;
                        everyUnit = unit[0];
                        hasRepeat = true;
                    } else {
                        shift = count;
                        shiftUnit = unit[0];
                        hasShift = true;
                    }
                    render();
                })
                .setNegativeButton(R.string.cancel, null).show();
    }

    private void choice(LinearLayout to, String[] labels, int at, Consumer<Integer> set) {
        LinearLayout r = Ui.linear(a, LinearLayout.HORIZONTAL);
        TextView[] all = new TextView[labels.length];
        Consumer<Integer> pick = i -> {
            set.accept(i);
            for (int k = 0; k < all.length; k++) {
                all[k].setTextColor(k == i ? Ui.WHITE : Ui.TEXT);
                all[k].setBackground(Ui.rounded(a, k == i ? Ui.GREEN : Ui.INPUT_BG, Ui.DIVIDER, 10, 1));
            }
        };
        for (int i = 0; i < labels.length; i++) {
            int k = i;
            all[i] = Ui.text(a, labels[i], 15, Ui.TEXT, false);
            all[i].setGravity(Gravity.CENTER);
            all[i].setMinHeight(Ui.dp(a, 44));
            all[i].setOnClickListener(v -> pick.accept(k));
            LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
            lp.setMargins(Ui.dp(a, 2), Ui.dp(a, 8), Ui.dp(a, 2), Ui.dp(a, 4));
            r.addView(all[i], lp);
        }
        pick.accept(at);
        to.addView(r, fill());
    }
}
