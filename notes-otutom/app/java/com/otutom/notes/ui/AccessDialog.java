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
import com.otutom.notes.plugin.PluginStore;

/**
 * „Přístupy“ zařízení: na jednom místě všechny skupiny, sešity a doplňky se zaškrtávátky.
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
        int[] heads = {R.string.groups, R.string.access_notebooks, R.string.settings_plugins, R.string.nav_tasks};
        java.util.Set<String> taskSpaces = new java.util.HashSet<>(app.db.getPluginSpaces(com.otutom.notes.tasks.Task.PLUGIN));
        for (int kind = 0; kind <= 3; kind++) {
            List<Group> groups = new ArrayList<>();
            for (Group g : app.db.getGroups(Math.min(kind, 2))) {
                if (kind >= 2 && (taskSpaces.contains(g.id) != (kind == 3) || app.db.pluginSpaceMerged(g.id))) continue;
                Member me = app.db.getMember(g.id, selfId);
                if (me != null && me.status == Protocol.MEMBER_JOINED) groups.add(g);
            }
            if (kind == 2) {
                // Doplněk, který se zatím s nikým nesdílí: skupina vznikne až zaškrtnutím.
                for (PluginStore.Installed p : app.plugins.list()) {
                    String space = app.db.pluginSpace(p.spaceId);
                    if (p.pkg.permissions.contains("data") && app.db.getGroup(space) == null) {
                        groups.add(new Group(space, p.pkg.name, null, selfId, "", 0, null, 0, 0, 0, 0, 2));
                    }
                }
            }
            if (kind == 3) {
                for (com.otutom.notes.tasks.TaskStore.Project p : new com.otutom.notes.tasks.TaskStore(a).projects()) {
                    if (app.db.getGroup(p.space) == null) groups.add(new Group(p.space, p.name, null, selfId, "", 0, null, 0, 0, 0, 0, 2));
                }
            }
            if (kind >= 2 && groups.isEmpty()) continue;
            TextView head = Ui.text(a, a.getString(heads[kind]), 14, Ui.GREEN_DARK, true);
            head.setPadding(0, Ui.dp(a, kind == 0 ? 4 : 16), 0, Ui.dp(a, 4));
            box.addView(head);
            for (Group g : groups) {
                Member m = app.db.getMember(g.id, peerId);
                boolean invited = m != null && m.status == Protocol.MEMBER_INVITED;
                boolean member = invited || m != null && m.status == Protocol.MEMBER_JOINED;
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
                if (member) {
                    col.addView(Ui.text(a, a.getString(invited ? R.string.member_invited_waiting
                            : R.string.access_accepted), 13, invited ? Ui.WARN : Ui.GREEN_DARK, false));
                }
                LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(0,
                        ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
                clp.leftMargin = Ui.dp(a, 6);
                row.addView(col, clp);
                if (invited && canEdit) {
                    row.addView(Ui.iconButton(a, R.drawable.ic_send, a.getString(R.string.access_resend),
                            Ui.GREEN_DARK, 40, v -> app.engine.resendInvite(g.id, peerId)));
                }
                if (canEdit) row.setOnClickListener(v -> cb.setChecked(!cb.isChecked()));
                box.addView(row);
                items.add(new Item(g, member, cb));
            }
            if (groups.isEmpty()) {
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
                List<String> newPlugins = new ArrayList<>();
                for (Item it : items) {
                    if (it.g.pluginSpace() && it.box.isChecked() && !it.was && !taskSpaces.contains(it.g.id)) newPlugins.add(it.g.name);
                }
                if (newPlugins.isEmpty()) save(a, peerId, items);
                else MembersDialog.confirmPluginShare(a, android.text.TextUtils.join(", ", newPlugins), ct.name,
                        () -> save(a, peerId, items));
            }).setNegativeButton(R.string.cancel, null);
        } else {
            b.setPositiveButton(R.string.close, null);
        }
        b.show();
    }

    private static void save(Activity a, String peerId, List<Item> items) {
        App app = App.get(a);
        int changed = 0;
        for (Item it : items) {
            boolean now = it.box.isChecked();
            if (now == it.was) continue;
            if (!now) app.engine.kickFromGroup(it.g.id, peerId);
            else {
                if (it.g.pluginSpace() && app.db.getGroup(it.g.id) == null) {
                    app.engine.sharePluginSpace(it.g.id, it.g.name, null);
                }
                app.engine.inviteToGroup(it.g.id, peerId);
            }
            changed++;
        }
        if (changed > 0) Ui.toast(a, a.getString(R.string.access_saved, changed));
    }
}
