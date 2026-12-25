package com.otutom.notes.ui;

import android.app.Activity;

import com.otutom.notes.App;
import com.otutom.notes.R;
import com.otutom.notes.data.Contact;

import java.util.ArrayList;
import java.util.HashSet;
import java.util.List;
import java.util.Set;

/**
 * Dotaz, která přidaná zařízení jsou moje (0.9.33): štítky se synchronizují jen mezi nimi. Ptá se po aktualizaci
 * a u každého nově přidaného; bez odpovědi znovu až po dalším spuštění. Změna později v okně Zařízení.
 */
public final class MyDevices {
    private static final Set<String> asked = new HashSet<>();

    private MyDevices() {}

    public static void ask(Activity a) {
        List<Contact> list = new ArrayList<>();
        for (Contact c : App.get(a).db.undecidedDevices()) if (!asked.contains(c.id)) list.add(c);
        if (list.isEmpty()) return;
        for (Contact c : list) asked.add(c.id);
        if (list.size() == 1) {
            one(a, list, 0);
            return;
        }
        StringBuilder names = new StringBuilder();
        for (Contact c : list) names.append("\n• ").append(c.name);
        new Dialogs.Builder(a).setTitle(R.string.my_devices_title)
                .setMessage(a.getString(R.string.my_devices_text) + "\n" + names)
                .setPositiveButton(R.string.my_devices_all, (d, w) -> {
                    for (Contact c : list) App.get(a).engine.setMyDevice(c.id, true);
                })
                .setNegativeButton(R.string.my_devices_each, (d, w) -> one(a, list, 0))
                .show();
    }

    private static void one(Activity a, List<Contact> list, int i) {
        if (i >= list.size() || a.isFinishing()) return;
        Contact c = list.get(i);
        new Dialogs.Builder(a).setTitle(a.getString(R.string.my_device_q, c.name)).setMessage(R.string.my_devices_text)
                .setPositiveButton(R.string.yes, (d, w) -> answer(a, list, i, true))
                .setNegativeButton(R.string.no, (d, w) -> answer(a, list, i, false))
                .show();
    }

    private static void answer(Activity a, List<Contact> list, int i, boolean mine) {
        App.get(a).engine.setMyDevice(list.get(i).id, mine);
        one(a, list, i + 1);
    }
}
