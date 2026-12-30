package com.otutom.notes.ui;

import com.otutom.notes.core.Lang;
import android.app.Activity;
import android.content.res.ColorStateList;
import android.view.Gravity;
import android.view.ViewGroup;
import android.widget.CheckBox;
import android.widget.LinearLayout;
import android.widget.TextView;

import java.util.ArrayList;
import java.util.Collection;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.TreeMap;
import java.util.function.Consumer;
import java.util.function.Predicate;

import com.otutom.notes.App;
import com.otutom.notes.IdentityStore;
import com.otutom.notes.R;
import com.otutom.notes.core.DeviceSets;
import com.otutom.notes.core.Protocol;
import com.otutom.notes.data.Contact;
import com.otutom.notes.data.Group;
import com.otutom.notes.data.Member;
import com.otutom.notes.net.Engine;
import com.otutom.notes.net.NetInfo;
import com.otutom.notes.plugin.PluginStore;
import com.otutom.notes.tasks.Task;
import com.otutom.notes.tasks.TaskStore;

/** Společné pro detail zařízení, detail sady a členy: co jde sdílet, řádek se zaškrtávátkem a dotazy před změnou. */
public final class ShareItems {
    private static final int[] HEADS = {R.string.groups, R.string.access_notebooks, R.string.settings_plugins, R.string.nav_tasks};
    static final int UNINSTALLED = R.string.access_uninstalled;

    /** Jednotné číslo druhu položky podle nadpisu oddílu. */
    static int kind(int head) {
        return head == R.string.groups ? R.string.kind_group : head == R.string.access_notebooks ? R.string.kind_notebook
                : head == R.string.nav_tasks ? R.string.kind_tasks : head == UNINSTALLED ? R.string.access_uninstalled_sub : R.string.kind_plugin;
    }

    /** Výběr víc položek po druzích; has = co už má („název\nodkud“), jen k přečtení. */
    static void pick(Activity a, String title, Map<Integer, List<Group>> offer, Collection<String> has, Consumer<List<Group>> done) {
        LinearLayout box = Ui.linear(a, LinearLayout.VERTICAL);
        int pad = Ui.dp(a, 24);
        box.setPadding(pad, 0, pad, Ui.dp(a, 4));
        Map<Group, Row> rows = new java.util.LinkedHashMap<>();
        boolean first = true;
        for (Map.Entry<Integer, List<Group>> s : offer.entrySet()) {
            box.addView(head(a, a.getString(s.getKey()), first));
            first = false;
            for (Group g : s.getValue()) {
                Row r = row(a, g.name, false, null);
                r.sub(who(a, g, s.getValue()), Ui.TEXT2);
                rows.put(g, r);
                box.addView(r.view);
            }
        }
        if (!has.isEmpty()) box.addView(head(a, a.getString(R.string.access_has), first));
        for (String h : has) {
            int nl = h.indexOf('\n');
            box.addView(Ui.text(a, h.substring(0, nl), 16, Ui.TEXT2, false));
            TextView from = Ui.text(a, h.substring(nl + 1), 14, Ui.GREEN_DARK, false);
            from.setPadding(0, 0, 0, Ui.dp(a, 8));
            box.addView(from);
        }
        android.widget.ScrollView scroll = new android.widget.ScrollView(a);
        scroll.addView(box);
        Dialogs.Builder b = new Dialogs.Builder(a).setTitle(title).setView(scroll).setNegativeButton(rows.isEmpty() ? R.string.close : R.string.cancel, null);
        if (!rows.isEmpty()) b.setPositiveButton(R.string.add, (d, w) -> {
            List<Group> picked = new ArrayList<>();
            for (Map.Entry<Group, Row> e : rows.entrySet()) if (e.getValue().box.isChecked()) picked.add(e.getKey());
            if (!picked.isEmpty()) done.accept(picked);
        });
        b.show();
    }

    static final class Row {
        final LinearLayout view;
        final CheckBox box;
        final TextView sub;

        Row(LinearLayout view, CheckBox box, TextView sub) {
            this.view = view;
            this.box = box;
            this.sub = sub;
        }

        void sub(String text, int color) {
            sub.setText(text);
            sub.setTextColor(color);
            sub.setVisibility(text.isEmpty() ? TextView.GONE : TextView.VISIBLE);
        }

        void enable(boolean on) {
            box.setEnabled(on);
            view.setClickable(on);
        }
    }

    private ShareItems() {}

    /** Nadpis oddílu → co se v něm dá sdílet. Doplněk, který se zatím s nikým nesdílí, vynechá shared (už sdílenou sadu dat má).
     *  Data odinstalovaného doplňku se nenabízejí; jsou zvlášť v UNINSTALLED, když o nich used řekne, že se sdílejí. */
    static Map<Integer, List<Group>> sections(Activity a, Predicate<String> shared, Predicate<String> used) {
        App app = App.get(a);
        String selfId = IdentityStore.get(a).id;
        Set<String> taskSpaces = new HashSet<>(app.db.getPluginSpaces(Task.PLUGIN));
        Map<Integer, List<Group>> out = new java.util.LinkedHashMap<>();
        List<Group> left = new ArrayList<>();
        for (int kind = 0; kind < HEADS.length; kind++) {
            List<Group> groups = new ArrayList<>();
            for (Group g : app.db.getGroups(Math.min(kind, 2))) {
                if (kind >= 2 && (taskSpaces.contains(g.id) != (kind == 3) || app.db.pluginSpaceMerged(g.id))) continue;
                Member me = app.db.getMember(g.id, selfId);
                if (me == null || me.status != Protocol.MEMBER_JOINED) continue;
                if (kind != 2) groups.add(g);
                else if (installed(app, g) != null) groups.add(local(g.id, title(app, g), selfId));
                else if (used.test(g.id)) left.add(local(g.id, title(app, g), selfId));
            }
            // Co se zatím nesdílí: skupina vznikne až uložením.
            if (kind == 2) {
                for (PluginStore.Installed p : app.plugins.list()) {
                    String space = app.db.pluginSpace(p.spaceId);
                    if (p.pkg.permissions.contains("data") && app.db.getGroup(space) == null && !shared.test(p.pkg.id)) groups.add(local(space, p.pkg.name, selfId));
                }
            }
            if (kind == 3) {
                for (TaskStore.Project p : new TaskStore(a).projects()) {
                    if (app.db.getGroup(p.space) == null) groups.add(local(p.space, p.name, selfId));
                }
            }
            if (!groups.isEmpty()) out.put(HEADS[kind], groups);
        }
        if (!left.isEmpty()) out.put(UNINSTALLED, left);
        return out;
    }

    /** Nainstalovaný doplněk, kterému prostor patří; null = odinstalovaný. Prázdný prostor (pozvánka bez dat) se pozná podle jména. */
    private static PluginStore.Installed installed(App app, Group g) {
        List<String> ids = app.db.getPluginIds(g.id);
        for (PluginStore.Installed p : app.plugins.list())
            if (ids.isEmpty() ? app.db.pluginSpace(p.spaceId).equals(g.id) || p.pkg.name.equals(g.name) : ids.contains(p.pkg.id)) return p;
        return null;
    }

    /** Dnešní jméno: skupina doplňku si drží to, které měl při nasdílení. */
    public static String title(App app, Group g) {
        if (!g.pluginSpace()) return g.name;
        List<String> ids = app.db.getPluginIds(g.id);
        if (ids.contains(Task.PLUGIN)) return g.name;
        PluginStore.Installed p = installed(app, g);
        return p != null ? p.pkg.title() : ids.contains("otutom.lide") ? Lang.t("Vděčnost") : g.name;
    }

    private static Group local(String space, String name, String selfId) { return new Group(space, name, null, selfId, "", 0, null, 0, 0, 0, 0, 2); }

    /** Kdo v ní je, když je stejně pojmenovaných víc (doplněk sdílený zvlášť s různými lidmi), jinak prázdné. */
    static String who(Activity a, Group g, List<Group> all) {
        int same = 0;
        for (Group x : all) if (x.name.equals(g.name)) same++;
        if (same < 2) return "";
        String selfId = IdentityStore.get(a).id;
        List<String> names = new ArrayList<>();
        for (Member m : App.get(a).db.getActiveMembers(g.id)) {
            if (m.peerId.equals(selfId)) continue;
            Contact c = App.get(a).db.getContact(m.peerId);
            names.add(c != null ? name(c) : m.name == null || m.name.isEmpty() ? NetInfo.shortId(m.peerId) : m.name);
        }
        return names.isEmpty() ? "" : a.getString(R.string.set_with, names(names));
    }

    /** Doplněk (ne projekt úkolů): před sdílením se ptá, protože se s daty posílá i on. */
    static boolean plugin(App app, Group g) {
        return g.pluginSpace() && !app.db.getPluginSpaces(Task.PLUGIN).contains(g.id) && !isLocalProject(app, g);
    }

    private static boolean isLocalProject(App app, Group g) {
        if (app.db.getGroup(g.id) != null) return false;
        for (PluginStore.Installed p : app.plugins.list()) if (app.db.pluginSpace(p.spaceId).equals(g.id)) return false;
        return true;
    }

    /** Prostor, který je zatím jen místní, se začne sdílet, aby do něj šlo zvát. */
    static void ensureShared(App app, Group g) {
        if (g.pluginSpace() && app.db.getGroup(g.id) == null) app.engine.sharePluginSpace(g.id, g.name, null);
    }

    static TextView head(Activity a, String text, boolean first) {
        TextView t = Ui.text(a, text, 14, Ui.GREEN_DARK, true);
        t.setPadding(0, Ui.dp(a, first ? 4 : 16), 0, Ui.dp(a, 4));
        return t;
    }

    static Row row(Activity a, String name, boolean checked, Runnable changed) {
        LinearLayout row = Ui.linear(a, LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.setMinimumHeight(Ui.dp(a, 44));
        row.setBackground(Ui.selectableRow(a));
        CheckBox cb = new CheckBox(a);
        cb.setChecked(checked);
        cb.setButtonTintList(new ColorStateList(new int[][]{{-android.R.attr.state_enabled}, {android.R.attr.state_checked}, {}},
                new int[]{Ui.TEXT2, Ui.GREEN, Ui.TEXT2}));
        cb.setClickable(false);
        cb.setFocusable(false);
        row.addView(cb);
        LinearLayout col = Ui.linear(a, LinearLayout.VERTICAL);
        col.addView(Ui.text(a, name, 16, Ui.TEXT, false));
        TextView sub = Ui.text(a, "", 13, Ui.TEXT2, false);
        sub.setVisibility(TextView.GONE);
        col.addView(sub);
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
        lp.leftMargin = Ui.dp(a, 6);
        row.addView(col, lp);
        row.setOnClickListener(v -> {
            cb.setChecked(!cb.isChecked());
            if (changed != null) changed.run();
        });
        return new Row(row, cb, sub);
    }

    static String name(Contact c) { return c.name == null || c.name.isEmpty() ? NetInfo.shortId(c.id) : c.name; }

    static String names(Collection<String> names) { return android.text.TextUtils.join(", ", names); }

    /** Zařízení, která jsem označil za své (i ta, která ještě neodpověděla). */
    static Set<String> marked(App app) {
        Set<String> out = new HashSet<>();
        for (Contact c : app.db.getContacts()) if (app.db.myDevice(c.id) == 1) out.add(c.id);
        return out;
    }

    /** Přijde-li někdo změnou o přístup, zeptá se: true = odebrat hned, false = přístup nechat. Jinak pokračuje rovnou. */
    static void confirmLosses(Activity a, List<DeviceSets.Pair> losses, Consumer<Boolean> save, Runnable cancel) {
        if (losses.isEmpty()) {
            save.accept(false);
            return;
        }
        App app = App.get(a);
        Map<String, List<String>> byDevice = new TreeMap<>();
        for (DeviceSets.Pair p : losses) {
            Contact c = app.db.getContact(p.peer);
            Member m = app.db.getMember(p.group, p.peer);
            Group g = app.db.getGroup(p.group);
            String who = c != null ? name(c) : m != null && m.name != null && !m.name.isEmpty() ? m.name : NetInfo.shortId(p.peer);
            byDevice.computeIfAbsent(who, k -> new ArrayList<>()).add(g == null ? "" : title(app, g));
        }
        StringBuilder text = new StringBuilder(a.getString(R.string.set_loss_text));
        for (Map.Entry<String, List<String>> e : byDevice.entrySet()) text.append("\n• ").append(e.getKey()).append(": ").append(names(e.getValue()));
        new Dialogs.Builder(a).setTitle(R.string.set_loss_title).setMessage(text).setDanger(true)
                .setPositiveButton(R.string.set_loss_remove, (d, w) -> save.accept(true))
                .setNeutralButton(R.string.set_loss_keep, (d, w) -> save.accept(false))
                .setNegativeButton(R.string.cancel, (d, w) -> { if (cancel != null) cancel.run(); })
                .setOnCancelListener(d -> { if (cancel != null) cancel.run(); })
                .show();
    }

    static void confirmPlugins(Activity a, List<String> plugins, String with, Runnable yes, Runnable cancel) {
        if (plugins.isEmpty()) yes.run();
        else new Dialogs.Builder(a).setTitle(a.getString(R.string.plugin_share_title, names(plugins), with))
                .setMessage(a.getString(R.string.plugin_share_msg, with))
                .setPositiveButton(R.string.plugin_share_yes, (d, w) -> yes.run())
                .setNegativeButton(R.string.cancel, (d, w) -> { if (cancel != null) cancel.run(); })
                .setOnCancelListener(d -> { if (cancel != null) cancel.run(); }).show();
    }

    /** Sady s touto položkou navíc nebo bez ní; po dotazech uloží a zavolá done. */
    static void toggle(Activity a, Engine.SetInfo set, Group g, boolean on, Runnable done) {
        App app = App.get(a);
        Set<String> shares = new HashSet<>(set.shares);
        if (on) shares.add(g.id);
        else shares.remove(g.id);
        List<String> plugins = new ArrayList<>();
        if (on && plugin(app, g)) plugins.add(title(app, g));
        confirmPlugins(a, plugins, set.name, () -> confirmLosses(a, app.engine.deviceSetLosses(set.id, null, shares, false), kick -> {
            ensureShared(app, g);
            app.engine.saveDeviceSet(set.id, null, null, shares, kick, false);
            done.run();
        }, done), done);
    }

    /** Sady, ze kterých zařízení položku dostává. */
    static List<String> setsWith(List<Engine.SetInfo> sets, String groupId, String peerId) {
        List<String> out = new ArrayList<>();
        for (Engine.SetInfo s : sets) if (s.shares.contains(groupId) && s.devices.containsKey(peerId) && !s.waiting.contains(peerId)) out.add(s.name);
        return out;
    }
}
