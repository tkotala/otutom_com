package com.otutom.notes.ui;

import android.app.Activity;
import android.widget.LinearLayout;
import android.widget.ScrollView;

import java.util.ArrayList;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;

import com.otutom.notes.App;
import com.otutom.notes.R;
import com.otutom.notes.core.Protocol;
import com.otutom.notes.data.Contact;
import com.otutom.notes.data.Group;
import com.otutom.notes.data.Member;
import com.otutom.notes.net.Engine;

/**
 * „Přístupy“ zařízení: na jednom místě sady, ve kterých je, a všechny skupiny, sešity, doplňky a projekty se zaškrtávátky.
 * Zaškrtnout = pozvat, odškrtnout = odebrat. Co zařízení dostává ze sady, se mění jen se sadou.
 */
public final class AccessDialog {
    private AccessDialog() {}

    private static final class Item {
        final Group g;
        final boolean member, invited, left;
        final ShareItems.Row row;
        final String who;
        boolean fromSet, wasFromSet;

        Item(Group g, boolean member, boolean invited, ShareItems.Row row, String who, boolean left) {
            this.g = g;
            this.member = member;
            this.invited = invited;
            this.row = row;
            this.who = who;
            this.left = left;
        }
    }

    public static void show(Activity a, String peerId) {
        App app = App.get(a);
        Contact ct = app.db.getContact(peerId);
        if (ct == null) return;
        LinearLayout box = Ui.linear(a, LinearLayout.VERTICAL);
        int pad = Ui.dp(a, 24);
        box.setPadding(pad, Ui.dp(a, 4), pad, Ui.dp(a, 4));
        boolean canEdit = ct.accepted() && !ct.removed();

        List<Item> items = new ArrayList<>();
        Map<Engine.SetInfo, ShareItems.Row> sets = new LinkedHashMap<>();
        Runnable refresh = () -> refresh(a, peerId, sets, items, canEdit);
        box.addView(ShareItems.head(a, a.getString(R.string.sets), true));
        for (Engine.SetInfo s : app.engine.deviceSets()) {
            ShareItems.Row r = ShareItems.row(a, s.name, inSet(app, s, peerId), refresh);
            if (s.mine() && app.db.myDevice(peerId) == 1 && !app.db.markedByPeer(peerId)) r.sub(a.getString(R.string.my_device_wait), Ui.WARN);
            r.enable(canEdit);
            box.addView(r.view);
            sets.put(s, r);
        }
        // Co se se zařízením už sdílí, se podruhé nenabízí.
        for (Map.Entry<Integer, List<Group>> s : ShareItems.sections(a, id -> app.engine.pluginSharedWith(id, peerId), id -> {
            Member m = app.db.getMember(id, peerId);
            if (m != null && (m.status == Protocol.MEMBER_INVITED || m.status == Protocol.MEMBER_JOINED)) return true;
            for (Engine.SetInfo set : sets.keySet()) if (set.shares.contains(id)) return true;
            return false;
        }).entrySet()) {
            boolean left = s.getKey() == ShareItems.UNINSTALLED;
            box.addView(ShareItems.head(a, a.getString(s.getKey()), false));
            for (Group g : s.getValue()) {
                Member m = app.db.getMember(g.id, peerId);
                boolean invited = m != null && m.status == Protocol.MEMBER_INVITED;
                boolean member = invited || m != null && m.status == Protocol.MEMBER_JOINED;
                ShareItems.Row r = ShareItems.row(a, g.name, member, null);
                if (invited && canEdit) {
                    r.view.addView(Ui.iconButton(a, R.drawable.ic_send, a.getString(R.string.access_resend),
                            Ui.GREEN_DARK, 40, v -> app.engine.resendInvite(g.id, peerId)));
                }
                box.addView(r.view);
                items.add(new Item(g, member, invited, r, left ? a.getString(R.string.access_uninstalled_sub) : ShareItems.who(a, g, s.getValue()), left));
            }
        }
        refresh.run();
        ScrollView sv = new ScrollView(a);
        sv.addView(box);

        Dialogs.Builder b = new Dialogs.Builder(a).setTitle(a.getString(R.string.access_title, ct.name)).setView(sv);
        if (canEdit) {
            b.setPositiveButton(R.string.save, (d, w) -> {
                List<String> newPlugins = new ArrayList<>(), stopped = new ArrayList<>();
                for (Item it : items) {
                    boolean now = it.row.box.isChecked();
                    if (now && !it.member && ShareItems.plugin(app, it.g)) newPlugins.add(it.g.name);
                    if (it.left && it.member && !now) stopped.add(it.g.name);
                }
                Runnable save = () -> ShareItems.confirmPlugins(a, newPlugins, ct.name, () -> save(a, peerId, sets, items));
                if (stopped.isEmpty()) save.run();
                else new Dialogs.Builder(a).setTitle(R.string.access_stop_title).setDanger(true)
                        .setMessage(a.getString(R.string.access_stop_text, ShareItems.name(ct), ShareItems.names(stopped)))
                        .setPositiveButton(R.string.access_stop, (d2, w2) -> save.run())
                        .setNegativeButton(R.string.cancel, null).show();
            }).setNegativeButton(R.string.cancel, null);
        } else {
            b.setPositiveButton(R.string.close, null);
        }
        b.show();
    }

    private static boolean inSet(App app, Engine.SetInfo s, String peerId) {
        return s.mine() ? app.db.myDevice(peerId) == 1 : s.devices.containsKey(peerId);
    }

    /** Položky ze zaškrtnutých sad jsou zaškrtnuté a zamčené; po odškrtnutí sady jde přístup nechat ručně. */
    private static void refresh(Activity a, String peerId, Map<Engine.SetInfo, ShareItems.Row> sets, List<Item> items, boolean canEdit) {
        App app = App.get(a);
        for (Item it : items) {
            List<String> from = new ArrayList<>();
            boolean added = false, original = false;
            for (Map.Entry<Engine.SetInfo, ShareItems.Row> s : sets.entrySet()) {
                if (!s.getKey().shares.contains(it.g.id)) continue;
                boolean was = inSet(app, s.getKey(), peerId);
                original |= was;
                if (!s.getValue().box.isChecked()) continue;
                from.add(s.getKey().name);
                added |= !was;
            }
            // Ručně odebrané zařízení v sadě zůstává bez přístupu, dokud se sada nezmění.
            it.fromSet = !from.isEmpty() && (it.member || added);
            if (it.fromSet) it.row.box.setChecked(true);
            else if (it.wasFromSet) it.row.box.setChecked(it.member && !original);
            it.wasFromSet = it.fromSet;
            it.row.enable(canEdit && !it.fromSet && (it.member || !it.left));
            String state = !it.member ? "" : a.getString(it.invited ? R.string.member_invited_waiting : R.string.access_accepted);
            if (it.fromSet) state += (state.isEmpty() ? "" : " · ") + a.getString(R.string.set_from, ShareItems.names(from));
            if (!it.who.isEmpty()) state += (state.isEmpty() ? "" : " · ") + it.who;
            it.row.sub(state, it.invited ? Ui.WARN : Ui.GREEN_DARK);
        }
    }

    private static void save(Activity a, String peerId, Map<Engine.SetInfo, ShareItems.Row> sets, List<Item> items) {
        App app = App.get(a);
        int changed = 0;
        for (Map.Entry<Engine.SetInfo, ShareItems.Row> e : sets.entrySet()) {
            Engine.SetInfo s = e.getKey();
            boolean now = e.getValue().box.isChecked();
            if (now == inSet(app, s, peerId)) continue;
            Set<String> devices = s.mine() ? ShareItems.marked(app) : new HashSet<>(s.devices.keySet());
            if (now) devices.add(peerId);
            else devices.remove(peerId);
            // Odebrání řeší zaškrtávátka položek níže.
            app.engine.saveDeviceSet(s.id, null, devices, null, false, false);
            changed++;
        }
        for (Item it : items) {
            boolean now = it.row.box.isChecked();
            if (it.fromSet || now == it.member) continue;
            if (!now) app.engine.kickFromGroup(it.g.id, peerId);
            else {
                ShareItems.ensureShared(app, it.g);
                app.engine.inviteToGroup(it.g.id, peerId);
            }
            changed++;
        }
        if (changed > 0) Ui.toast(a, a.getString(R.string.access_saved, changed));
    }
}
