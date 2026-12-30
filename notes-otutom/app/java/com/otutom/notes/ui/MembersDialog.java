package com.otutom.notes.ui;

import android.app.Activity;
import android.view.Gravity;
import android.view.ViewGroup;
import android.widget.Button;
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
import com.otutom.notes.net.Engine;
import com.otutom.notes.net.NetInfo;

/** Členové skupiny, sešitu, doplňku nebo projektu: sady, se kterými se sdílí, zařízení (koš) a přidání dalšího. */
public final class MembersDialog {
    private MembersDialog() {}

    public static void show(Activity a, String groupId) {
        App app = App.get(a);
        Engine engine = app.engine;
        Group g = app.db.getGroup(groupId);
        if (g == null) return;
        String selfId = IdentityStore.get(a).id;

        LinearLayout box = Ui.linear(a, LinearLayout.VERTICAL);
        int pad = Ui.dp(a, 24);
        box.setPadding(pad, Ui.dp(a, 8), pad, Ui.dp(a, 4));
        final Dialogs.Box[] holder = new Dialogs.Box[1];
        box.addView(ShareItems.head(a, a.getString(R.string.sets), true));
        List<Engine.SetInfo> sets = engine.deviceSets();
        for (Engine.SetInfo s : sets) {
            boolean on = s.shares.contains(groupId);
            ShareItems.Row r = ShareItems.row(a, s.name, on, () -> {
                if (holder[0] != null) holder[0].dismiss();
                ShareItems.toggle(a, s, g, !on, () -> show(a, groupId));
            });
            List<String> names = new ArrayList<>();
            for (java.util.Map.Entry<String, String> e : s.devices.entrySet()) if (!e.getKey().equals(selfId)) names.add(e.getValue());
            r.sub(ShareItems.names(names), Ui.TEXT2);
            box.addView(r.view);
        }
        box.addView(ShareItems.head(a, a.getString(R.string.contacts), false));
        for (Member m : app.db.getActiveMembers(groupId)) {
            LinearLayout row = Ui.linear(a, LinearLayout.HORIZONTAL);
            row.setGravity(Gravity.CENTER_VERTICAL);
            row.setPadding(0, Ui.dp(a, 6), 0, Ui.dp(a, 6));
            String name = m.name == null || m.name.isEmpty() ? NetInfo.shortId(m.peerId) : m.name;
            row.addView(Ui.avatar(a, name, 38));
            LinearLayout col = Ui.linear(a, LinearLayout.VERTICAL);
            boolean self = m.peerId.equals(selfId);
            List<String> from = ShareItems.setsWith(sets, groupId, m.peerId);
            col.addView(Ui.text(a, self ? name + " (" + a.getString(R.string.group_you) + ")" : name,
                    16, Ui.TEXT, true));
            if (!self) {
                boolean invited = m.status == Protocol.MEMBER_INVITED;
                boolean online = engine.isOnline(m.peerId);
                col.addView(Ui.text(a, (invited ? a.getString(R.string.member_invited_waiting)
                                : online ? a.getString(R.string.member_online)
                                : a.getString(R.string.member_offline)) + " · "
                                + (from.isEmpty() ? a.getString(R.string.access_from_direct) : a.getString(R.string.set_from, ShareItems.names(from))), 13,
                        invited ? Ui.WARN : online ? Ui.GREEN_DARK : Ui.TEXT2, false));
            }
            LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(0,
                    ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
            clp.leftMargin = Ui.dp(a, 10);
            row.addView(col, clp);
            if (!self) {
                final String targetId = m.peerId;
                final String targetName = name;
                row.addView(Ui.iconButton(a, R.drawable.ic_trash, a.getString(R.string.kick_member),
                        Ui.DANGER, 40, v -> Dialogs.confirm(a, a.getString(R.string.kick_member),
                                from.isEmpty() ? a.getString(R.string.kick_member_q, targetName)
                                        : a.getString(R.string.set_kick_q, targetName, ShareItems.names(from)),
                                a.getString(R.string.kick_member), () -> {
                                    engine.kickFromGroup(groupId, targetId);
                                    if (holder[0] != null) holder[0].dismiss();
                                    show(a, groupId);
                                })));
            }
            box.addView(row);
        }
        List<Contact> candidates = candidates(app, groupId);
        if (!candidates.isEmpty()) {
            int addLabel = g.pluginSpace() ? R.string.plugin_add_device : R.string.add_member;
            Button add = Ui.button(a, a.getString(addLabel), false);
            LinearLayout.LayoutParams alp = new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
            alp.topMargin = Ui.dp(a, 10);
            box.addView(add, alp);
            add.setOnClickListener(v -> {
                if (holder[0] != null) holder[0].dismiss();
                String[] names = new String[candidates.size()];
                for (int i = 0; i < candidates.size(); i++) names[i] = candidates.get(i).name;
                new Dialogs.Builder(a)
                        .setTitle(addLabel)
                        .setItems(names, (d, which) -> {
                            Contact c = candidates.get(which);
                            Runnable invite = () -> {
                                engine.inviteToGroup(groupId, c.id);
                                show(a, groupId);
                            };
                            if (g.pluginSpace() && !app(a).db.getPluginIds(groupId).contains(com.otutom.notes.tasks.Task.PLUGIN)) confirmPluginShare(a, ShareItems.title(app(a), g), c.name, invite);
                            else invite.run();
                        })
                        .setNegativeButton(R.string.cancel, null)
                        .show();
            });
        }
        ScrollView scroll = new ScrollView(a);
        scroll.addView(box);
        holder[0] = new Dialogs.Builder(a)
                .setTitle(g.pluginSpace() ? R.string.plugin_devices
                        : g.notebook() ? R.string.notebook_members : R.string.group_members)
                .setView(scroll)
                .setPositiveButton(R.string.close, null)
                .show();
    }

    private static com.otutom.notes.App app(Activity a) { return com.otutom.notes.App.get(a); }

    /** Se sdílenými daty se podle potřeby pošle i doplněk. */
    static void confirmPluginShare(Activity a, String plugin, String device, Runnable yes) {
        Dialogs.confirm(a, a.getString(R.string.plugin_share_title, plugin, device),
                a.getString(R.string.plugin_share_msg, device), a.getString(R.string.plugin_share_yes), yes::run);
    }

    private static List<Contact> candidates(App app, String groupId) {
        List<Member> members = app.db.getActiveMembers(groupId);
        List<Contact> out = new ArrayList<>();
        for (Contact c : app.db.getContacts()) {
            boolean present = false;
            for (Member m : members) if (m.peerId.equals(c.id)) present = true;
            if (!present) out.add(c);
        }
        return out;
    }
}
