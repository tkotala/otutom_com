package com.otutom.notes.ui;

import android.app.Activity;
import android.view.View;
import android.view.ViewGroup;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.TextView;

import java.util.ArrayList;
import java.util.List;
import java.util.function.Predicate;

import com.otutom.notes.R;
import com.otutom.notes.net.Engine;
import com.otutom.notes.net.NetInfo;

/** Společné potvrzení sady na obrazovce: co je potřeba udělat tady, na koho se čeká a cizí sady. */
public final class RosterCard {
    private RosterCard() { }

    static int text(Engine.MemberStep step) {
        switch (step) {
            case CONFIRMED: return R.string.roster_m_confirmed;
            case DECLINED: return R.string.roster_m_declined;
            case NEEDS_UPDATE: return R.string.roster_m_old;
            default: return R.string.roster_m_waiting;
        }
    }

    private static String names(Engine.RosterInfo r, Predicate<Engine.RosterMember> which) {
        List<String> out = new ArrayList<>();
        for (Engine.RosterMember m : r.members) if (which.test(m)) out.add(m.name.isEmpty() ? NetInfo.shortId(m.id) : m.name);
        return ShareItems.names(out);
    }

    /** Sada teprve vzniká: všechna zařízení jsou nová, vypíšou se jen jednou. */
    private static boolean fresh(Engine.RosterInfo r) {
        for (Engine.RosterMember m : r.members) if (!m.added) return false;
        return true;
    }

    /** Stav sady slovy. */
    public static String text(Activity a, Engine.RosterInfo r) {
        if (r.step == Engine.SetStep.VALID) return a.getString(R.string.roster_valid, r.members.size());
        if (r.step == Engine.SetStep.LOST) return a.getString(R.string.roster_lost);
        List<String> lines = new ArrayList<>();
        String added = names(r, m -> m.added), no = names(r, m -> m.step == Engine.MemberStep.DECLINED),
                wait = names(r, m -> m.step == Engine.MemberStep.WAITING), old = names(r, m -> m.step == Engine.MemberStep.NEEDS_UPDATE);
        if (fresh(r)) lines.add(a.getString(R.string.roster_all, added));
        else if (!added.isEmpty()) lines.add(a.getString(R.string.roster_adds, added));
        if (!no.isEmpty()) lines.add(a.getString(R.string.roster_declined_by, no));
        if (r.step == Engine.SetStep.NEEDS_ME) lines.add(a.getString(R.string.roster_waits_here));
        else if (r.step == Engine.SetStep.WAITING && !wait.isEmpty()) lines.add(a.getString(R.string.roster_waits_for, wait));
        if (!old.isEmpty()) lines.add(a.getString(R.string.roster_old, old));
        return android.text.TextUtils.join("\n", lines);
    }

    /** Karta v Zařízeních: potvrdit tady, na koho se čeká, nebo co s odmítnutým návrhem. done null = jen text. */
    public static View step(Activity a, Engine engine, Engine.RosterInfo r, Runnable done) {
        LinearLayout card = Ui.card(a);
        if (r.step != Engine.SetStep.WAITING) card.setBackground(Ui.rounded(a, Ui.GREEN_LIGHT, 0, 14, 0));
        card.addView(Ui.text(a, a.getString(R.string.roster_head, r.name), 17, Ui.TEXT, true));
        card.addView(Ui.text(a, text(a, r), 16, Ui.TEXT, false));
        if (r.step == Engine.SetStep.NEEDS_ME) {
            if (!fresh(r)) card.addView(Ui.text(a, a.getString(R.string.roster_all, names(r, m -> true)), 14, Ui.TEXT2, false));
            if (!r.shares.isEmpty()) card.addView(Ui.text(a, a.getString(R.string.set_has, ShareItems.names(r.shares)), 14, Ui.TEXT2, false));
        }
        if (done == null) return card;
        LinearLayout row = Ui.linear(a, LinearLayout.HORIZONTAL);
        if (r.step == Engine.SetStep.NEEDS_ME) {
            button(a, row, R.string.roster_confirm, true, () -> engine.answerSet(r.set, true), done);
            button(a, row, R.string.decline, false, () -> engine.answerSet(r.set, false), done);
        } else if (r.own && (r.step == Engine.SetStep.DECLINED || r.step == Engine.SetStep.LOST)) {
            button(a, row, R.string.roster_again, true, () -> engine.proposeSetAgain(r.set), done);
            button(a, row, R.string.note_discard, false, () -> engine.dropProposal(r.set), done);
        }
        if (row.getChildCount() > 0) {
            row.setPadding(0, Ui.dp(a, 10), 0, 0);
            card.addView(row);
        }
        return card;
    }

    private static void button(Activity a, LinearLayout row, int label, boolean primary, Runnable run, Runnable done) {
        Button b = Ui.button(a, a.getString(label), primary);
        b.setOnClickListener(v -> {
            run.run();
            done.run();
        });
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
        if (row.getChildCount() > 0) lp.leftMargin = Ui.dp(a, 10);
        row.addView(b, lp);
    }

    /** Stav nahoře v detailu sady; u zařízení níž je vidět, kdo ještě nepotvrdil. */
    static View state(Activity a, Engine engine, Engine.RosterInfo r, Runnable done) {
        if (r.step != Engine.SetStep.VALID) {
            View card = step(a, engine, r, done);
            ((LinearLayout.LayoutParams) card.getLayoutParams()).topMargin = Ui.dp(a, 12);
            return card;
        }
        TextView t = Ui.text(a, text(a, r), 16, Ui.GREEN_DARK, false);
        t.setPadding(0, Ui.dp(a, 10), 0, 0);
        return t;
    }

    /** Sada, kterou spravuje někdo jiný: vidím ji a můžu ji opustit. */
    public static View foreign(Activity a, Engine engine, Engine.RosterInfo r) {
        LinearLayout card = Ui.card(a);
        card.addView(Ui.text(a, r.name, 17, Ui.TEXT, true));
        card.addView(Ui.text(a, names(r, m -> true), 14, Ui.TEXT2, false));
        if (!r.shares.isEmpty()) card.addView(Ui.text(a, a.getString(R.string.set_has, ShareItems.names(r.shares)), 16, Ui.TEXT, false));
        card.addView(Ui.text(a, a.getString(R.string.roster_foreign), 14, Ui.TEXT2, false));
        TextView leave = Ui.text(a, a.getString(R.string.roster_leave), 16, Ui.DANGER, false);
        leave.setPadding(0, Ui.dp(a, 12), Ui.dp(a, 12), Ui.dp(a, 4));
        leave.setBackground(Ui.selectable(a));
        leave.setOnClickListener(v -> new Dialogs.Builder(a).setTitle(R.string.roster_leave).setDanger(true)
                .setMessage(a.getString(R.string.roster_leave_q, r.name))
                .setPositiveButton(R.string.roster_leave_yes, (d, w) -> engine.leaveSet(r.set))
                .setNegativeButton(R.string.cancel, null).show());
        card.addView(leave);
        return card;
    }

    /** Vyřazení z Moje zařízení platí i na ostatních mých zařízeních. */
    static void confirmUnmark(Activity a, String names, Runnable go, Runnable cancel) {
        new Dialogs.Builder(a).setTitle(R.string.roster_unmark).setDanger(true).setMessage(a.getString(R.string.roster_unmark_q, names))
                .setPositiveButton(R.string.roster_unmark_yes, (d, w) -> go.run())
                .setNegativeButton(R.string.cancel, (d, w) -> cancel.run())
                .setOnCancelListener(d -> cancel.run()).show();
    }
}
