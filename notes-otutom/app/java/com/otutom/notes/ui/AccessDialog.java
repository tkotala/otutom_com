package com.otutom.notes.ui;

import android.app.Activity;
import android.content.res.ColorStateList;
import android.view.Gravity;
import android.view.ViewGroup;
import android.widget.CheckBox;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;

import java.util.ArrayList;
import java.util.List;

import com.otutom.notes.App;
import com.otutom.notes.IdentityStore;
import com.otutom.notes.R;
import com.otutom.notes.core.Protocol;
import com.otutom.notes.data.Contact;
import com.otutom.notes.data.Group;
import com.otutom.notes.data.Member;

/**
 * „Přístupy“ zařízení: na jednom místě všechny skupiny a sešity se zaškrtávátky.
 * Zaškrtnout = pozvat, odškrtnout = odebrat. Stejné akce jako ve správě členů jednotlivých skupin.
 */
public final class AccessDialog {
    private AccessDialog() {}

    private static final class Item {
        final Group g;
        final boolean was;
        final CheckBox box;
        Item(Group g, boolean was, CheckBox box) { this.g = g; this.was = was; this.box = box; }
    }

    public static void show(Activity a, String peerId) {
        App app = App.get(a);
        Contact ct = app.db.getContact(peerId);
        if (ct == null) return;
        String selfId = IdentityStore.get(a).id;

        LinearLayout box = Ui.linear(a, LinearLayout.VERTICAL);
        int pad = Ui.dp(a, 24);
        box.setPadding(pad, Ui.dp(a, 4), pad, Ui.dp(a, 4));
        List<Item> items = new ArrayList<>();
        ColorStateList tint = new ColorStateList(
                new int[][]{{android.R.attr.state_checked}, {}}, new int[]{Ui.GREEN, Ui.TEXT2});
        boolean canEdit = ct.accepted() && !ct.removed();
        for (int kind = 0; kind <= 1; kind++) {
            TextView head = Ui.text(a, a.getString(kind == 0 ? R.string.groups : R.string.access_notebooks),
                    14, Ui.GREEN_DARK, true);
            head.setPadding(0, Ui.dp(a, kind == 0 ? 4 : 16), 0, Ui.dp(a, 4));
            box.addView(head);
            int count = 0;
            for (Group g : app.db.getGroups(kind)) {
                Member me = app.db.getMember(g.id, selfId);
                if (me == null || me.status != Protocol.MEMBER_JOINED) continue;
                Member m = app.db.getMember(g.id, peerId);
                boolean member = m != null && (m.status == Protocol.MEMBER_JOINED
                        || m.status == Protocol.MEMBER_INVITED);
                LinearLayout row = Ui.linear(a, LinearLayout.HORIZONTAL);
                row.setGravity(Gravity.CENTER_VERTICAL);
                row.setMinimumHeight(Ui.dp(a, 44));
                row.setBackground(Ui.selectableRow(a));
                CheckBox cb = new CheckBox(a);
                cb.setChecked(member);
                cb.setButtonTintList(tint);
                cb.setClickable(false);
                cb.setFocusable(false);
                cb.setEnabled(canEdit);
                row.addView(cb);
                LinearLayout col = Ui.linear(a, LinearLayout.VERTICAL);
                col.addView(Ui.text(a, g.name, 16, Ui.TEXT, false));
                if (m != null && m.status == Protocol.MEMBER_INVITED) {
                    col.addView(Ui.text(a, a.getString(R.string.member_invited_waiting), 13, Ui.WARN, false));
                }
                LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(0,
                        ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
                clp.leftMargin = Ui.dp(a, 6);
                row.addView(col, clp);
                if (canEdit) row.setOnClickListener(v -> cb.setChecked(!cb.isChecked()));
                box.addView(row);
                items.add(new Item(g, member, cb));
                count++;
            }
            if (count == 0) {
                box.addView(Ui.text(a, a.getString(kind == 0 ? R.string.access_no_groups
                        : R.string.access_no_notebooks), 14, Ui.TEXT2, false));
            }
        }
        ScrollView sv = new ScrollView(a);
        sv.addView(box);

        Dialogs.Builder b = new Dialogs.Builder(a)
                .setTitle(a.getString(R.string.access_title, ct.name))
                .setView(sv);
        if (canEdit) {
            b.setPositiveButton(R.string.save, (d, w) -> {
                int changed = 0;
                for (Item it : items) {
                    boolean now = it.box.isChecked();
                    if (now == it.was) continue;
                    if (now) app.engine.inviteToGroup(it.g.id, peerId);
                    else app.engine.kickFromGroup(it.g.id, peerId);
                    changed++;
                }
                if (changed > 0) Ui.toast(a, a.getString(R.string.access_saved, changed));
            }).setNegativeButton(R.string.cancel, null);
        } else {
            b.setPositiveButton(R.string.close, null);
        }
        b.show();
    }
}
