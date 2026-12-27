package com.otutom.notes.ui;

import android.app.Activity;
import android.widget.EditText;
import android.widget.LinearLayout;
import android.widget.ScrollView;

import java.util.ArrayList;
import java.util.HashMap;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;

import com.otutom.notes.App;
import com.otutom.notes.IdentityStore;
import com.otutom.notes.R;
import com.otutom.notes.core.DeviceSets;
import com.otutom.notes.data.Contact;
import com.otutom.notes.data.Group;
import com.otutom.notes.net.Engine;

/** Sada zařízení na jedné obrazovce: název, která zařízení v ní jsou a co se s nimi sdílí. Změny platí až po Uložit. */
public final class SetDialog {
    private SetDialog() {}

    public static void create(Activity a, Runnable done) {
        Dialogs.prompt(a, a.getString(R.string.set_new), a.getString(R.string.set_name), "", false, false, name -> {
            if (!name.isEmpty()) show(a, Engine.newDeviceSetId(), name, done);
        });
    }

    public static void show(Activity a, String setId, Runnable done) { show(a, setId, null, done); }

    /** newName = sada teprve vzniká. */
    private static void show(Activity a, String setId, String newName, Runnable done) {
        App app = App.get(a);
        Engine.SetInfo set = null;
        for (Engine.SetInfo s : app.engine.deviceSets()) if (s.id.equals(setId)) set = s;
        if (set == null && newName == null) return;
        boolean mine = setId.equals(DeviceSets.MINE);
        String selfId = IdentityStore.get(a).id;
        Set<String> inside = mine ? ShareItems.marked(app) : set == null ? new HashSet<>() : new HashSet<>(set.devices.keySet());
        if (set == null) inside.add(selfId);
        Set<String> shares = set == null ? new HashSet<>() : set.shares;

        LinearLayout box = Ui.linear(a, LinearLayout.VERTICAL);
        int pad = Ui.dp(a, 24);
        box.setPadding(pad, Ui.dp(a, 4), pad, Ui.dp(a, 4));
        EditText name = null;
        if (!mine) {
            name = Ui.singleLineInput(a, a.getString(R.string.set_name));
            name.setText(set == null ? newName : set.name);
            box.addView(name);
        }

        Map<String, ShareItems.Row> devices = new HashMap<>();
        box.addView(ShareItems.head(a, a.getString(R.string.contacts), mine));
        if (!mine) devices.put(selfId, add(box, ShareItems.row(a, app.prefs.name() + " (" + a.getString(R.string.set_this_device) + ")", inside.contains(selfId), null)));
        for (Contact c : app.db.getContacts()) {
            if (c.removed()) continue;
            ShareItems.Row r = add(box, ShareItems.row(a, ShareItems.name(c), inside.contains(c.id), null));
            if (mine && inside.contains(c.id) && !app.db.markedByPeer(c.id)) r.sub(a.getString(R.string.my_device_wait), Ui.WARN);
            devices.put(c.id, r);
        }
        // Zařízení, které zná jen jiné moje zařízení.
        if (set != null) {
            for (Map.Entry<String, String> e : set.devices.entrySet()) {
                if (!devices.containsKey(e.getKey())) devices.put(e.getKey(), add(box, ShareItems.row(a, e.getValue(), true, null)));
            }
        }

        Set<String> sharedPlugins = new HashSet<>();
        for (String g : shares) if (app.db.getGroup(g) != null) sharedPlugins.addAll(app.db.getPluginIds(g));
        Map<Group, ShareItems.Row> items = new java.util.LinkedHashMap<>();
        for (Map.Entry<Integer, List<Group>> s : ShareItems.sections(a, sharedPlugins::contains, shares::contains).entrySet()) {
            box.addView(ShareItems.head(a, a.getString(s.getKey()), false));
            for (Group g : s.getValue()) {
                ShareItems.Row r = add(box, ShareItems.row(a, g.name, shares.contains(g.id), null));
                r.sub(s.getKey() == ShareItems.UNINSTALLED ? a.getString(R.string.access_uninstalled_sub) : ShareItems.who(a, g, s.getValue()), Ui.TEXT2);
                items.put(g, r);
            }
        }
        ScrollView sv = new ScrollView(a);
        sv.addView(box);

        String title = set == null ? newName : set.name;
        EditText nameField = name;
        Dialogs.Builder b = new Dialogs.Builder(a).setTitle(title).setView(sv)
                .setPositiveButton(R.string.save, (d, w) -> {
                    Set<String> newDevices = new HashSet<>(), newShares = new HashSet<>(shares);
                    for (Map.Entry<String, ShareItems.Row> e : devices.entrySet()) if (e.getValue().box.isChecked()) newDevices.add(e.getKey());
                    List<Group> added = new ArrayList<>();
                    List<String> plugins = new ArrayList<>();
                    for (Map.Entry<Group, ShareItems.Row> e : items.entrySet()) {
                        Group g = e.getKey();
                        if (!e.getValue().box.isChecked()) newShares.remove(g.id);
                        else if (newShares.add(g.id)) {
                            added.add(g);
                            if (ShareItems.plugin(app, g)) plugins.add(g.name);
                        }
                    }
                    String text = nameField == null ? null : nameField.getText().toString();
                    ShareItems.confirmPlugins(a, plugins, title, () -> ShareItems.confirmLosses(a,
                            app.engine.deviceSetLosses(setId, newDevices, newShares, false), kick -> {
                                for (Group g : added) ShareItems.ensureShared(app, g);
                                app.engine.saveDeviceSet(setId, text == null || text.trim().isEmpty() ? newName : text, newDevices, newShares, kick, false);
                                Ui.toast(a, a.getString(R.string.set_saved));
                                done.run();
                            }, null));
                })
                .setNegativeButton(R.string.cancel, null);
        if (!mine && set != null) {
            b.setNeutralButton(R.string.set_delete, (d, w) -> Dialogs.confirm(a, a.getString(R.string.set_delete),
                    a.getString(R.string.set_delete_q, title), a.getString(R.string.delete),
                    () -> ShareItems.confirmLosses(a, app.engine.deviceSetLosses(setId, null, null, true), kick -> {
                        app.engine.saveDeviceSet(setId, null, null, null, kick, true);
                        done.run();
                    }, null)));
        }
        b.show();
    }

    private static ShareItems.Row add(LinearLayout box, ShareItems.Row r) {
        box.addView(r.view);
        return r;
    }
}
