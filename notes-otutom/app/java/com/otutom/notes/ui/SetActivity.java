package com.otutom.notes.ui;

import android.app.Activity;
import android.content.Intent;
import android.text.Editable;
import android.text.TextWatcher;
import android.widget.EditText;
import android.widget.LinearLayout;
import android.widget.TextView;

import java.util.ArrayList;
import java.util.HashMap;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;

import com.otutom.notes.IdentityStore;
import com.otutom.notes.R;
import com.otutom.notes.core.DeviceSets;
import com.otutom.notes.core.Protocol;
import com.otutom.notes.data.Contact;
import com.otutom.notes.data.Group;
import com.otutom.notes.data.Member;
import com.otutom.notes.net.Engine;

/** Detail sady: která zařízení v ní jsou a co všechna mají. */
public final class SetActivity extends SaveActivity {
    private static final String SET = "set", NEW = "new";
    private String setId, newName, selfId, savedName = "";
    private boolean mine;
    private EditText name;
    private LinearLayout list;
    /** Zařízení → jméno, položka → skupina. */
    private final Map<String, String> devices = new LinkedHashMap<>();
    private final Map<String, Group> items = new LinkedHashMap<>();
    private final Map<String, Integer> kinds = new HashMap<>();
    private final Map<String, String> who = new HashMap<>();
    private Engine.RosterInfo roster;
    private Set<String> waiting = new HashSet<>();
    private Set<String> inside = new HashSet<>(), shares = new HashSet<>();
    private final Set<String> newDevices = new HashSet<>(), newShares = new HashSet<>();
    /** Zařízení → položky vypnuté jen jemu / které se mu po uložení vrátí. */
    private final Map<String, Set<String>> off = new HashMap<>(), restore = new HashMap<>();

    public static void open(Activity a, String setId) { a.startActivity(new Intent(a, SetActivity.class).putExtra(SET, setId)); }

    public static void create(Activity a) {
        Dialogs.prompt(a, a.getString(R.string.set_new), a.getString(R.string.set_name), "", false, false, name -> {
            if (!name.isEmpty()) a.startActivity(new Intent(a, SetActivity.class).putExtra(SET, Engine.newDeviceSetId()).putExtra(NEW, name));
        });
    }

    @Override
    boolean load() {
        if (setId == null) {
            setId = getIntent().getStringExtra(SET);
            newName = getIntent().getStringExtra(NEW);
            selfId = IdentityStore.get(this).id;
            mine = setId.equals(DeviceSets.MINE);
        }
        Engine.SetInfo set = null;
        for (Engine.SetInfo s : app.engine.deviceSets()) if (s.id.equals(setId)) set = s;
        if (set != null) newName = null;
        else if (newName == null) return false;
        savedName = set == null ? newName : set.name;
        inside = mine ? ShareItems.marked(app) : set == null ? new HashSet<>() : new HashSet<>(set.devices.keySet());
        roster = set == null ? null : set.roster;
        waiting = set == null ? new HashSet<>() : set.waiting;
        shares = set == null ? new HashSet<>() : new HashSet<>(set.shares);
        newDevices.clear();
        newDevices.addAll(inside);
        if (set == null) newDevices.add(selfId);
        newShares.clear();
        newShares.addAll(shares);
        restore.clear();
        off.clear();

        devices.clear();
        if (!mine) devices.put(selfId, app.prefs.name() + " (" + getString(R.string.set_this_device) + ")");
        for (Contact c : app.db.getContacts()) if (!c.removed()) devices.put(c.id, ShareItems.name(c));
        // Zařízení, které zná jen jiné moje zařízení.
        if (set != null) for (Map.Entry<String, String> e : set.devices.entrySet()) devices.putIfAbsent(e.getKey(), e.getValue());
        for (String d : inside) if (!d.equals(selfId)) off.put(d, app.engine.setMarks(d, DeviceSets.EXCEPT));

        Set<String> sharedPlugins = new HashSet<>();
        for (String g : shares) if (app.db.getGroup(g) != null) sharedPlugins.addAll(app.db.getPluginIds(g));
        items.clear();
        kinds.clear();
        who.clear();
        for (Map.Entry<Integer, List<Group>> s : ShareItems.sections(this, sharedPlugins::contains, shares::contains).entrySet()) {
            for (Group g : s.getValue()) {
                items.put(g.id, g);
                kinds.put(g.id, s.getKey());
                who.put(g.id, ShareItems.who(this, g, s.getValue()));
            }
        }
        bar.setTitle(savedName, null);
        if (list == null) {
            if (!mine) {
                name = Ui.singleLineInput(this, getString(R.string.set_name));
                name.addTextChangedListener(new TextWatcher() {
                    @Override public void beforeTextChanged(CharSequence s, int a, int b, int c) { }
                    @Override public void onTextChanged(CharSequence s, int a, int b, int c) { }
                    @Override public void afterTextChanged(Editable s) { showState(); }
                });
                box.addView(name);
            }
            list = Ui.linear(this, LinearLayout.VERTICAL);
            box.addView(list);
        }
        if (name != null && !name.getText().toString().equals(savedName)) name.setText(savedName);
        return true;
    }

    private String nameNow() {
        String t = name == null ? "" : name.getText().toString().trim();
        return t.isEmpty() ? savedName : t;
    }

    @Override
    boolean dirty() {
        return newName != null || !nameNow().equals(savedName) || !newDevices.equals(inside) || !newShares.equals(shares) || !restore.isEmpty();
    }

    private boolean member(String group, String peer) {
        Member m = app.db.getMember(group, peer);
        return m != null && (m.status == Protocol.MEMBER_JOINED || m.status == Protocol.MEMBER_INVITED);
    }

    @Override
    void render() {
        list.removeAllViews();
        // S neuloženými změnami jen text, tlačítka by je zahodila.
        if (roster != null) list.addView(RosterCard.state(this, app.engine, roster, dirty() ? null : () -> { if (!dirty()) reload(); }));
        Map<String, List<String>> loses = new HashMap<>();
        for (DeviceSets.Pair p : app.engine.deviceSetLosses(setId, newDevices, newShares, false)) {
            Group g = app.db.getGroup(p.group);
            if (g != null) loses.computeIfAbsent(p.peer, k -> new ArrayList<>()).add(ShareItems.title(app, g));
        }
        LinearLayout card = card(list, getString(R.string.set_devices));
        for (Map.Entry<String, String> d : devices.entrySet()) card.addView(device(d.getKey(), d.getValue(), loses.get(d.getKey())));

        List<Group> shown = new ArrayList<>();
        for (Group g : items.values()) if (shares.contains(g.id) || newShares.contains(g.id)) shown.add(g);
        if (!shown.isEmpty()) {
            card = card(list, getString(R.string.set_shares));
            for (Group g : shown) card.addView(share(g));
        }
        button(list, "+ " + getString(R.string.access_add), this::add);
        if (!mine && newName == null) {
            TextView delete = Ui.text(this, getString(R.string.set_delete), 16, Ui.DANGER, false);
            delete.setGravity(android.view.Gravity.CENTER);
            delete.setPadding(0, Ui.dp(this, 18), 0, Ui.dp(this, 14));
            delete.setBackground(Ui.selectable(this));
            delete.setOnClickListener(v -> delete());
            list.addView(delete);
        }
    }

    private LinearLayout device(String id, String label, List<String> loses) {
        boolean on = newDevices.contains(id), was = inside.contains(id);
        ShareItems.Row r = ShareItems.row(this, label, on, () -> {
            if (!newDevices.remove(id)) newDevices.add(id);
            restore.remove(id);
            show();
        });
        if (id.equals(selfId)) return r.view;
        List<String> lines = new ArrayList<>();
        // Dokud nepotvrdí všichni, zařízení ze sady nic nemá.
        boolean marks = mine && on && !app.db.markedByPeer(id), waits = marks || on && waiting.contains(id);
        if (marks) lines.add(getString(R.string.my_device_wait));
        else if (on && !was) lines.add(getString(R.string.roster_will_ask));
        if (on && was && !marks && roster != null && roster.step != Engine.SetStep.VALID) {
            for (Engine.RosterMember m : roster.members) if (m.id.equals(id)) lines.add(getString(RosterCard.text(m.step)));
        }
        List<String> gets = new ArrayList<>();
        Set<String> lacks = new HashSet<>(), back = restore.getOrDefault(id, new HashSet<>());
        List<String> lackNames = new ArrayList<>();
        if (on && !waits) {
            for (Group g : items.values()) {
                if (!newShares.contains(g.id) || member(g.id, id)) continue;
                if (!was || !shares.contains(g.id) || back.contains(g.id)) gets.add(g.name);
                else if (off.containsKey(id) && off.get(id).contains(g.id)) {
                    lacks.add(g.id);
                    lackNames.add(g.name);
                }
            }
        }
        if (!gets.isEmpty()) lines.add(getString(was ? R.string.set_device_gets : R.string.roster_device_gets, ShareItems.names(gets)));
        if (loses != null) lines.add(getString(R.string.set_device_loses, ShareItems.names(loses)));
        if (!lacks.isEmpty()) lines.add(getString(R.string.set_device_lacks, ShareItems.names(lackNames)));
        boolean confirmed = lines.size() == 1 && lines.get(0).equals(getString(R.string.roster_m_confirmed));
        r.sub(android.text.TextUtils.join("\n", lines), confirmed ? Ui.TEXT2 : Ui.WARN);
        if (!lacks.isEmpty()) {
            TextView b = Ui.text(this, getString(R.string.set_device_restore), 16, Ui.GREEN_DARK, true);
            b.setPadding(Ui.dp(this, 12), Ui.dp(this, 12), Ui.dp(this, 8), Ui.dp(this, 12));
            b.setBackground(Ui.selectable(this));
            b.setOnClickListener(v -> {
                restore.computeIfAbsent(id, k -> new HashSet<>()).addAll(lacks);
                show();
            });
            r.view.addView(b);
        }
        return r.view;
    }

    private LinearLayout share(Group g) {
        boolean on = newShares.contains(g.id), was = shares.contains(g.id);
        ShareItems.Row r = ShareItems.row(this, g.name, on, () -> {
            if (!newShares.remove(g.id)) newShares.add(g.id);
            show();
        });
        List<String> state = new ArrayList<>();
        state.add(getString(ShareItems.kind(kinds.get(g.id))));
        if (!who.get(g.id).isEmpty()) state.add(who.get(g.id));
        if (on && !was) {
            List<String> has = new ArrayList<>();
            for (String d : newDevices) if (!d.equals(selfId) && devices.containsKey(d) && member(g.id, d)) has.add(devices.get(d));
            if (!has.isEmpty()) state.add(getString(R.string.set_device_has, ShareItems.names(has)));
        }
        r.sub(android.text.TextUtils.join(" · ", state), Ui.TEXT2);
        return r.view;
    }

    private void add() {
        Map<Integer, List<Group>> offer = new LinkedHashMap<>();
        for (Group g : items.values()) {
            if (!newShares.contains(g.id) && !shares.contains(g.id) && kinds.get(g.id) != ShareItems.UNINSTALLED) offer.computeIfAbsent(kinds.get(g.id), k -> new ArrayList<>()).add(g);
        }
        ShareItems.pick(this, getString(R.string.access_add_to, nameNow()), offer, new ArrayList<>(), picked -> {
            for (Group g : picked) newShares.add(g.id);
            show();
        });
    }

    @Override
    void save() {
        List<Group> added = new ArrayList<>();
        List<String> plugins = new ArrayList<>();
        for (Group g : items.values()) {
            if (!newShares.contains(g.id) || shares.contains(g.id)) continue;
            added.add(g);
            if (ShareItems.plugin(app, g)) plugins.add(g.name);
        }
        List<String> gone = new ArrayList<>();
        if (mine) for (String d : inside) if (!newDevices.contains(d)) gone.add(devices.getOrDefault(d, ""));
        Runnable go = () -> ShareItems.confirmPlugins(this, plugins, nameNow(), () -> ShareItems.confirmLosses(this,
                app.engine.deviceSetLosses(setId, newDevices, newShares, false), kick -> {
                    saving();
                    for (Group g : added) ShareItems.ensureShared(app, g);
                    app.engine.saveDeviceSet(setId, nameNow(), new HashSet<>(newDevices), new HashSet<>(newShares), kick, false);
                    newName = null;
                    for (Map.Entry<String, Set<String>> e : restore.entrySet()) {
                        if (newDevices.contains(e.getKey())) app.engine.setAccess(e.getKey(), new ArrayList<>(e.getValue()), new ArrayList<>(), null);
                    }
                    saved();
                }, this::saveCanceled), this::saveCanceled);
        if (gone.isEmpty()) go.run();
        else RosterCard.confirmUnmark(this, ShareItems.names(gone), go, this::saveCanceled);
    }

    private void delete() {
        Dialogs.confirm(this, getString(R.string.set_delete), getString(R.string.set_delete_q, savedName), getString(R.string.delete),
                () -> ShareItems.confirmLosses(this, app.engine.deviceSetLosses(setId, null, null, true), kick -> {
                    app.engine.saveDeviceSet(setId, null, null, null, kick, true);
                    finish();
                }, null));
    }
}
