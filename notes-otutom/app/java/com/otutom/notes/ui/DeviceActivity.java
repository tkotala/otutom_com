package com.otutom.notes.ui;

import android.app.Activity;
import android.content.Intent;
import android.view.Gravity;
import android.widget.LinearLayout;

import java.util.ArrayList;
import java.util.HashMap;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;

import com.otutom.notes.R;
import com.otutom.notes.core.DeviceAccess;
import com.otutom.notes.core.DeviceSets;
import com.otutom.notes.core.Protocol;
import com.otutom.notes.data.Contact;
import com.otutom.notes.data.Group;
import com.otutom.notes.data.Member;
import com.otutom.notes.net.Engine;

/**
 * Detail zařízení: ve kterých je sadách, co má z které sady a co přímo. Položku ze sady jde vypnout jen tady.
 * Adresy, přejmenování a odebrání jsou v ⋮.
 */
public final class DeviceActivity extends SaveActivity {
    private static final String PEER = "peer";
    private String peerId;
    private Contact contact;
    private boolean canEdit;
    private DeviceAccess access;
    private final Map<String, Engine.SetInfo> sets = new HashMap<>();
    /** Položka → skupina a druh; pořadí podle druhu. */
    private final Map<String, Group> groups = new LinkedHashMap<>();
    private final Map<String, Integer> kinds = new HashMap<>();
    private final Map<String, String> who = new HashMap<>();
    private final Set<String> invited = new HashSet<>();

    public static void open(Activity a, String peerId) { a.startActivity(new Intent(a, DeviceActivity.class).putExtra(PEER, peerId)); }

    @Override
    boolean load() {
        if (peerId == null) {
            peerId = getIntent().getStringExtra(PEER);
            bar.addAction(this, R.drawable.ic_more, getString(R.string.more), this::menu);
        }
        contact = app.db.getContact(peerId);
        if (contact == null) return false;
        canEdit = contact.accepted() && !contact.removed();
        if (!canEdit) readOnly();
        bar.setTitle(ShareItems.name(contact), null);
        sets.clear();
        List<DeviceAccess.SetRef> refs = new ArrayList<>();
        for (Engine.SetInfo s : app.engine.deviceSets()) {
            sets.put(s.id, s);
            refs.add(new DeviceAccess.SetRef(s.id, s.name, s.shares, s.mine() ? app.db.myDevice(peerId) == 1 : s.devices.containsKey(peerId),
                    !s.waiting.contains(peerId) && (!s.mine() || app.db.markedByPeer(peerId))));
        }
        access = new DeviceAccess(refs);
        groups.clear();
        kinds.clear();
        who.clear();
        invited.clear();
        Set<String> direct = app.engine.setMarks(peerId, DeviceSets.DIRECT), off = app.engine.setMarks(peerId, DeviceSets.EXCEPT);
        // Co se se zařízením už sdílí, se podruhé nenabízí.
        for (Map.Entry<Integer, List<Group>> s : ShareItems.sections(this, id -> app.engine.pluginSharedWith(id, peerId), id -> {
            Member m = app.db.getMember(id, peerId);
            if (m != null && (m.status == Protocol.MEMBER_INVITED || m.status == Protocol.MEMBER_JOINED)) return true;
            for (Engine.SetInfo set : sets.values()) if (set.shares.contains(id)) return true;
            return false;
        }).entrySet()) {
            for (Group g : s.getValue()) {
                Member m = app.db.getMember(g.id, peerId);
                if (m != null && m.status == Protocol.MEMBER_INVITED) invited.add(g.id);
                groups.put(g.id, g);
                kinds.put(g.id, s.getKey());
                who.put(g.id, ShareItems.who(this, g, s.getValue()));
                access.add(g.id, m != null && (m.status == Protocol.MEMBER_INVITED || m.status == Protocol.MEMBER_JOINED), direct.contains(g.id), off.contains(g.id));
            }
        }
        return true;
    }

    @Override
    boolean dirty() { return canEdit && access.dirty(); }

    @Override
    void render() {
        box.removeAllViews();
        LinearLayout pills = Ui.linear(this, LinearLayout.HORIZONTAL);
        pills.setGravity(Gravity.CENTER_VERTICAL);
        if (contact.removed()) pills.addView(Ui.statusPill(this, getString(R.string.device_removed_pill), false));
        else {
            String ip = app.engine.ipTransport(peerId);
            pills.addView(Ui.statusPill(this, ip == null ? "IP" : ip, ip != null));
            pills.addView(Ui.statusPill(this, "BT", app.engine.hasBleConnection(peerId)));
        }
        box.addView(pills);

        LinearLayout card = card(box, getString(R.string.sets));
        for (DeviceAccess.SetRef s : access.sets) {
            ShareItems.Row r = ShareItems.row(this, s.name, s.on, () -> {
                access.toggle(s);
                show();
            });
            boolean wait = s.on && !s.gives;
            List<String> names = new ArrayList<>();
            for (Group g : groups.values()) if (s.shares.contains(g.id)) names.add(g.name);
            r.sub(wait ? getString(s.id.equals(DeviceSets.MINE) && !app.db.markedByPeer(peerId) ? R.string.my_device_wait : R.string.roster_waiting) : ShareItems.names(names), wait ? Ui.WARN : Ui.TEXT2);
            if (s.on && s.changed() && !wait) r.sub(getString(R.string.roster_will_ask), Ui.WARN);
            r.enable(canEdit);
            r.view.addView(Ui.iconButton(this, R.drawable.ic_arrow_right, s.name, Ui.TEXT2, 44, v -> leave(() -> {
                if (dirty()) reload();
                SetActivity.open(this, s.id);
            })));
            card.addView(r.view);
        }

        List<DeviceAccess.Item> rest = new ArrayList<>();
        Map<DeviceAccess.SetRef, List<DeviceAccess.Item>> from = new LinkedHashMap<>();
        for (DeviceAccess.Item i : access.items.values()) {
            List<DeviceAccess.SetRef> in = access.from(i);
            if (!in.isEmpty()) from.computeIfAbsent(in.get(0), k -> new ArrayList<>()).add(i);
            else if (i.member || i.want || i.changed()) rest.add(i);
        }
        for (DeviceAccess.SetRef s : access.sets) {
            if (!from.containsKey(s)) continue;
            card = card(box, getString(R.string.access_set_head, s.name));
            for (DeviceAccess.Item i : from.get(s)) card.addView(item(i, access.from(i)));
        }
        if (!rest.isEmpty()) {
            card = card(box, getString(R.string.access_direct));
            for (DeviceAccess.Item i : rest) card.addView(item(i, new ArrayList<>()));
        }
        if (canEdit) button(box, "+ " + getString(R.string.access_add), this::add);
    }

    private LinearLayout item(DeviceAccess.Item i, List<DeviceAccess.SetRef> from) {
        Group g = groups.get(i.id);
        boolean left = kinds.get(i.id) == ShareItems.UNINSTALLED, wait = invited.contains(i.id);
        ShareItems.Row r = ShareItems.row(this, g.name, i.want, () -> {
            i.want = !i.want;
            show();
        });
        r.enable(canEdit && (i.member || !left || i.want));
        List<String> state = new ArrayList<>();
        state.add(getString(ShareItems.kind(kinds.get(i.id))));
        List<String> also = new ArrayList<>();
        for (int n = 1; n < from.size(); n++) also.add(from.get(n).name);
        if (!also.isEmpty()) state.add(getString(R.string.access_also_set, ShareItems.names(also)));
        if (!from.isEmpty() && i.direct && i.want) state.add(getString(R.string.access_also_direct));
        if (!who.get(i.id).isEmpty()) state.add(who.get(i.id));
        boolean off = !i.want && !i.changed() && !from.isEmpty();
        boolean asks = !from.isEmpty();
        for (DeviceAccess.SetRef s : from) if (!s.changed()) asks = false;
        if (i.changed()) state.add(getString(i.want ? asks ? R.string.roster_will_get : R.string.access_will_get : R.string.access_will_lose));
        else if (off) state.add(getString(R.string.access_off_here));
        else if (i.want && (wait || !i.member)) state.add(getString(R.string.member_invited_waiting));
        r.sub(android.text.TextUtils.join(" · ", state), i.changed() || off || wait ? Ui.WARN : Ui.TEXT2);
        if (wait && canEdit && i.want) {
            r.view.addView(Ui.iconButton(this, R.drawable.ic_send, getString(R.string.access_resend), Ui.GREEN_DARK, 44,
                    v -> app.engine.resendInvite(i.id, peerId)));
        }
        return r.view;
    }

    /** Výběr dalšího přímého přístupu; co už zařízení má, je pod ním i s tím odkud. */
    private void add() {
        Map<Integer, List<Group>> offer = new LinkedHashMap<>();
        Map<String, String> has = new LinkedHashMap<>();
        for (DeviceAccess.Item i : access.items.values()) {
            List<DeviceAccess.SetRef> from = access.from(i);
            Group g = groups.get(i.id);
            if (i.want) {
                List<String> names = new ArrayList<>();
                for (DeviceAccess.SetRef s : from) names.add(s.name);
                has.put(g.id, g.name + "\n" + (names.isEmpty() ? getString(R.string.access_from_direct) : getString(R.string.set_from, ShareItems.names(names))));
            } else if (kinds.get(i.id) != ShareItems.UNINSTALLED) offer.computeIfAbsent(kinds.get(i.id), k -> new ArrayList<>()).add(g);
        }
        ShareItems.pick(this, getString(R.string.access_add_to, ShareItems.name(contact)), offer, has.values(), picked -> {
            for (Group g : picked) access.items.get(g.id).want = true;
            show();
        });
    }

    @Override
    void save() {
        List<String> plugins = new ArrayList<>(), stopped = new ArrayList<>();
        for (DeviceAccess.Item i : access.items.values()) {
            Group g = groups.get(i.id);
            if (i.want && !i.member && i.changed() && ShareItems.plugin(app, g)) plugins.add(g.name);
            if (!i.want && i.member && kinds.get(i.id) == ShareItems.UNINSTALLED) stopped.add(g.name);
        }
        Runnable go = () -> ShareItems.confirmPlugins(this, plugins, ShareItems.name(contact), this::write, this::saveCanceled);
        boolean unmark = false;
        for (DeviceAccess.SetRef s : access.sets) if (s.id.equals(DeviceSets.MINE) && s.changed() && !s.on) unmark = true;
        Runnable ask = go;
        if (unmark) go = () -> RosterCard.confirmUnmark(this, ShareItems.name(contact), ask, this::saveCanceled);
        Runnable next = go;
        if (stopped.isEmpty()) next.run();
        else new Dialogs.Builder(this).setTitle(R.string.access_stop_title).setDanger(true)
                .setMessage(getString(R.string.access_stop_text, ShareItems.name(contact), ShareItems.names(stopped)))
                .setPositiveButton(R.string.access_stop, (d, w) -> next.run())
                .setNegativeButton(R.string.cancel, (d, w) -> saveCanceled())
                .setOnCancelListener(d -> saveCanceled()).show();
    }

    private void write() {
        saving();
        List<String> on = access.turnOn(), off = access.turnOff();
        for (String g : on) ShareItems.ensureShared(app, groups.get(g));
        for (DeviceAccess.SetRef s : access.sets) {
            if (!s.changed()) continue;
            Set<String> devices = s.id.equals(DeviceSets.MINE) ? ShareItems.marked(app) : new HashSet<>(sets.get(s.id).devices.keySet());
            if (s.on) devices.add(peerId);
            else devices.remove(peerId);
            // O jednotlivé přístupy se postará setAccess.
            app.engine.saveDeviceSet(s.id, null, devices, null, false, false);
        }
        app.engine.setAccess(peerId, on, off, this::saved);
    }

    private void menu() {
        String[] items = {getString(R.string.device_addresses), getString(R.string.rename_contact), getString(R.string.delete_contact)};
        new Dialogs.Builder(this).setTitle(ShareItems.name(contact)).setItems(items, (d, which) -> {
            if (which == 0) DeviceDialog.show(this, peerId);
            else if (which == 1) DeviceDialog.rename(this, contact, () -> {
                contact = app.db.getContact(peerId);
                bar.setTitle(ShareItems.name(contact), null);
            });
            else DeviceDialog.remove(this, contact, this::finish);
        }).show();
    }
}
