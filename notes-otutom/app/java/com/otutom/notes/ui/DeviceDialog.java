package com.otutom.notes.ui;

import android.app.Activity;
import android.os.Handler;
import android.os.Looper;
import android.text.TextUtils;
import android.view.Gravity;
import android.view.ViewGroup;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;

import java.util.ArrayList;
import java.util.List;

import com.otutom.notes.App;
import com.otutom.notes.R;
import com.otutom.notes.core.Crypto;
import com.otutom.notes.data.Contact;
import com.otutom.notes.net.Engine;
import com.otutom.notes.net.NetInfo;

/**
 * Detail zařízení: stav spojení, adresy zadané uživatelem (přidat / smazat,
 * u každé stav) a otisk klíče pod ⓘ.
 */
public final class DeviceDialog {
    private DeviceDialog() {}

    public static void show(Activity a, String peerId) {
        App app = App.get(a);
        Engine engine = app.engine;
        Contact first = app.db.getContact(peerId);
        if (first == null) return;

        LinearLayout content = Ui.linear(a, LinearLayout.VERTICAL);
        int pad = Ui.dp(a, 24);
        content.setPadding(pad, Ui.dp(a, 8), pad, Ui.dp(a, 4));
        LinearLayout pills = Ui.linear(a, LinearLayout.HORIZONTAL);
        content.addView(pills);

        android.widget.CheckBox mine = new android.widget.CheckBox(a);
        mine.setText(R.string.my_device);
        mine.setTextSize(16);
        mine.setTextColor(Ui.TEXT);
        mine.setButtonTintList(android.content.res.ColorStateList.valueOf(Ui.GREEN));
        mine.setChecked(app.db.myDevice(peerId) == 1);
        LinearLayout.LayoutParams mlp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        mlp.topMargin = Ui.dp(a, 10);
        content.addView(mine, mlp);
        TextView mineState = Ui.text(a, "", 14, Ui.TEXT2, false);
        content.addView(mineState);
        Runnable showMine = () -> mineState.setText(app.db.myDevice(peerId) != 1 ? R.string.my_device_off
                : app.db.markedByPeer(peerId) ? R.string.my_device_on : R.string.my_device_wait);
        showMine.run();
        mine.setOnClickListener(v -> {
            if (mine.isChecked()) {
                engine.setMyDevice(peerId, true);
                showMine.run();
                return;
            }
            // Přestane být moje: co dostávalo ze sady Moje zařízení, jde rovnou odebrat.
            java.util.Set<String> rest = ShareItems.marked(app);
            rest.remove(peerId);
            ShareItems.confirmLosses(a, engine.deviceSetLosses(com.otutom.notes.core.DeviceSets.MINE, rest, null, false), kick -> {
                engine.saveDeviceSet(com.otutom.notes.core.DeviceSets.MINE, null, rest, null, kick, false);
                showMine.run();
            }, () -> mine.setChecked(true));
        });

        TextView sec = Ui.text(a, a.getString(R.string.device_addresses), 14, Ui.TEXT2, true);
        sec.setPadding(0, Ui.dp(a, 16), 0, Ui.dp(a, 2));
        content.addView(sec);
        LinearLayout list = Ui.linear(a, LinearLayout.VERTICAL);
        content.addView(list);
        Button add = Ui.button(a, a.getString(R.string.address_add), false);
        LinearLayout.LayoutParams alp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        alp.topMargin = Ui.dp(a, 8);
        content.addView(add, alp);

        TextView more = Ui.text(a, "ⓘ  " + a.getString(R.string.device_info_more), 14,
                Ui.TEXT2, false);
        more.setPadding(0, Ui.dp(a, 14), 0, Ui.dp(a, 6));
        more.setBackground(Ui.selectable(a));
        content.addView(more);
        TextView details = Ui.text(a, "", 13, Ui.TEXT2, false);
        details.setTextIsSelectable(true);
        details.setVisibility(android.view.View.GONE);
        content.addView(details);

        ScrollView scroll = new ScrollView(a);
        scroll.addView(content);

        Dialogs.Box dialog = new Dialogs.Builder(a)
                .setTitle(first.name)
                .setView(scroll)
                .setPositiveButton(R.string.close, null)
                .create();

        Handler h = new Handler(Looper.getMainLooper());
        final String[] lastRev = {null};
        Runnable render = new Runnable() {
            @Override
            public void run() {
                Contact c = app.db.getContact(peerId);
                if (c == null) {
                    dialog.dismiss();
                    return;
                }
                showMine.run();
                StringBuilder rev = new StringBuilder();
                String ip = engine.ipTransport(peerId);
                boolean bt = engine.hasBleConnection(peerId);
                rev.append(ip).append(bt);
                for (String addr : c.saved) rev.append(addr).append(engine.addressState(peerId, addr));
                if (!rev.toString().equals(lastRev[0])) {
                    lastRev[0] = rev.toString();
                    pills.removeAllViews();
                    pills.addView(Ui.statusPill(a, ip == null ? "IP" : ip, ip != null));
                    pills.addView(Ui.statusPill(a, "BT", bt));
                    list.removeAllViews();
                    for (String addr : c.saved) list.addView(addressRow(a, engine, c, addr));
                }
                if (dialog.isShowing()) h.postDelayed(this, 1000);
            }
        };
        more.setOnClickListener(v -> {
            Contact c = app.db.getContact(peerId);
            if (c == null) return;
            if (details.getVisibility() == android.view.View.VISIBLE) {
                details.setVisibility(android.view.View.GONE);
                return;
            }
            StringBuilder sb = new StringBuilder();
            sb.append(Crypto.fingerprint(c.pub)).append("\n\n");
            sb.append(a.getString(R.string.identity_id)).append(": ").append(c.id);
            List<String> learned = new ArrayList<>();
            for (String x : c.addresses) if (!c.saved.contains(x)) learned.add(x);
            if (!learned.isEmpty()) sb.append("\n\n").append(TextUtils.join("\n", learned));
            if (c.btAddress != null && !c.btAddress.isEmpty()) {
                sb.append("\nBT ").append(c.btAddress);
            }
            sb.append("\n\n").append(a.getString(R.string.fingerprint_hint));
            details.setText(sb.toString());
            details.setVisibility(android.view.View.VISIBLE);
        });
        add.setOnClickListener(v -> pickAddresses(a, engine, peerId, () -> lastRev[0] = null));
        dialog.setOnDismissListener(d -> h.removeCallbacksAndMessages(null));
        dialog.show();
        render.run();
    }

    /** Nabídne všechny známé IP zařízení (zaškrtávátka) + ruční zadání. */
    private static void pickAddresses(Activity a, Engine engine, String peerId, Runnable done) {
        App app = App.get(a);
        Contact c = app.db.getContact(peerId);
        if (c == null) return;
        List<String> offer = new ArrayList<>();
        for (String x : engine.knownAddresses(peerId)) if (!c.saved.contains(x)) offer.add(x);
        if (offer.isEmpty()) {
            manualAddress(a, engine, peerId, done);
            return;
        }
        String[] labels = new String[offer.size()];
        boolean[] checked = new boolean[offer.size()];
        for (int i = 0; i < offer.size(); i++) {
            com.otutom.notes.net.HostPort hp = NetInfo.parseHostPort(offer.get(i), NetInfo.DEFAULT_PORT);
            boolean ts = hp != null && NetInfo.isTailscaleIp(hp.host);
            labels[i] = offer.get(i) + (ts ? "  · Tailscale" : "");
        }
        new Dialogs.Builder(a)
                .setTitle(R.string.address_add)
                .setMultiChoiceItems(labels, checked, (d, w, on) -> checked[w] = on)
                .setPositiveButton(R.string.save, (d, w) -> {
                    Contact cur = app.db.getContact(peerId);
                    if (cur == null) return;
                    List<String> saved = new ArrayList<>(cur.saved);
                    for (int i = 0; i < offer.size(); i++) {
                        if (checked[i] && !saved.contains(offer.get(i))) saved.add(offer.get(i));
                    }
                    engine.setSavedAddresses(peerId, saved);
                    done.run();
                })
                .setNeutralButton(R.string.address_other, (d, w) -> manualAddress(a, engine, peerId, done))
                .setNegativeButton(R.string.cancel, null)
                .show();
    }

    private static void manualAddress(Activity a, Engine engine, String peerId, Runnable done) {
        App app = App.get(a);
        Dialogs.prompt(a, a.getString(R.string.address_add),
                a.getString(R.string.address_add_hint), "", false, false, text -> {
                    String value = text == null ? "" : text.trim();
                    if (value.isEmpty()) return;
                    if (NetInfo.parseHostPort(value, NetInfo.DEFAULT_PORT) == null) {
                        Ui.toast(a, a.getString(R.string.custom_addresses_invalid));
                        return;
                    }
                    Contact c = app.db.getContact(peerId);
                    if (c == null) return;
                    List<String> saved = new ArrayList<>(c.saved);
                    if (saved.contains(value)) {
                        Ui.toast(a, a.getString(R.string.custom_addresses_exists));
                        return;
                    }
                    saved.add(value);
                    engine.setSavedAddresses(peerId, saved);
                    done.run();
                });
    }

    private static LinearLayout addressRow(Activity a, Engine engine, Contact c, String addr) {
        LinearLayout row = Ui.linear(a, LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.setPadding(0, Ui.dp(a, 4), 0, Ui.dp(a, 4));
        LinearLayout col = Ui.linear(a, LinearLayout.VERTICAL);
        com.otutom.notes.net.HostPort hp = NetInfo.parseHostPort(addr, NetInfo.DEFAULT_PORT);
        String label = addr + (hp != null && NetInfo.isTailscaleIp(hp.host) ? "  · Tailscale" : "");
        TextView v = Ui.text(a, label, 16, Ui.TEXT, false);
        v.setSingleLine(true);
        v.setEllipsize(TextUtils.TruncateAt.MIDDLE);
        col.addView(v);
        int st = engine.addressState(c.id, addr);
        String s = st == Engine.ADDR_CONNECTED ? a.getString(R.string.addr_connected)
                : st == Engine.ADDR_FAILED ? a.getString(R.string.addr_failed)
                : a.getString(R.string.addr_trying);
        int color = st == Engine.ADDR_CONNECTED ? Ui.GREEN_DARK
                : st == Engine.ADDR_FAILED ? Ui.DANGER : Ui.TEXT2;
        col.addView(Ui.text(a, s, 13, color, false));
        row.addView(col, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        row.addView(Ui.iconButton(a, R.drawable.ic_trash, a.getString(R.string.delete),
                Ui.DANGER, 40, x -> {
                    Contact cur = App.get(a).db.getContact(c.id);
                    if (cur == null) return;
                    List<String> saved = new ArrayList<>(cur.saved);
                    saved.remove(addr);
                    engine.setSavedAddresses(c.id, saved);
                    ViewGroup parent = (ViewGroup) row.getParent();
                    if (parent != null) parent.removeView(row);
                }));
        return row;
    }
}
