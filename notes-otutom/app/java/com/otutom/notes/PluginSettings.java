package com.otutom.notes;

import com.otutom.notes.core.Lang;
import android.app.Activity;
import android.content.Intent;
import android.net.Uri;
import android.view.View;
import android.widget.LinearLayout;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.util.ArrayList;
import java.util.List;

import com.otutom.notes.data.Group;
import com.otutom.notes.plugin.PluginImport;
import com.otutom.notes.plugin.PluginPackage;
import com.otutom.notes.plugin.PluginStore;
import com.otutom.notes.ui.Dialogs;
import com.otutom.notes.ui.MembersDialog;
import com.otutom.notes.ui.Ui;

/** Správa doplňků pro sekci Doplňky: instalace ze souboru, zapnutí, sdílení a odinstalace. */
final class PluginSettings {
    private interface Action { void run() throws Exception; }

    private static final int REQ_FILE = 52;
    private static final int REQ_DATA = 53;

    private PluginSettings() {}

    /** Vybraný soubor doplňku nebo dat; false = výsledek patří někomu jinému. */
    static boolean onFile(BaseActivity a, int request, int result, Intent data) {
        if (request != REQ_FILE && request != REQ_DATA) return false;
        Uri uri = result == Activity.RESULT_OK && data != null ? data.getData() : null;
        if (uri != null && request == REQ_FILE) install(a, uri);
        else if (uri != null) importData(a, a.pluginDataFor, uri);
        return true;
    }

    /** Přibalené doplňky dostane jen nová instalace, jednou. Kdo aplikaci už má, o svých doplňcích rozhodl sám. */
    static void bundled(App app) {
        android.content.SharedPreferences sp = app.prefs.raw();
        if (sp.contains("bundled_plugins")) return;
        try {
            android.content.pm.PackageInfo me = app.getPackageManager().getPackageInfo(app.getPackageName(), 0);
            if (me.firstInstallTime == me.lastUpdateTime) {
                String[] names = app.getAssets().list("doplnky");
                for (String n : names == null ? new String[0] : names) {
                    try (InputStream in = app.getAssets().open("doplnky/" + n)) {
                        ByteArrayOutputStream out = new ByteArrayOutputStream();
                        byte[] buf = new byte[8192];
                        for (int r; (r = in.read(buf)) > 0; ) out.write(buf, 0, r);
                        if (app.plugins.get(PluginPackage.read(out.toByteArray()).id) == null) app.plugins.install(out.toByteArray());
                    }
                }
            }
            sp.edit().putBoolean("bundled_plugins", true).apply();
        } catch (IOException | android.content.pm.PackageManager.NameNotFoundException | RuntimeException e) {
            LogStore.warn("Doplňky", "přibalené doplňky", e);
        }
    }

    static void pickPlugin(BaseActivity a) { pick(a, REQ_FILE); }

    static void menu(BaseActivity a, String pluginId) {
        PluginStore.Installed p = App.get(a).plugins.get(pluginId);
        if (p != null) menu(a, p);
    }

    /** Sekce Doplňky se příště otevře na záložce se seznamem doplňků. */
    static void startWithList(App app) {
        try {
            app.plugins.setLocal(com.otutom.notes.plugin.PluginRuntime.OVERVIEW, "stav", "{\"zalozka\":\"doplnky\"}");
        } catch (IOException e) {
            LogStore.warn("Doplňky", "záložka přehledu", e);
        }
    }

    /** Seznam doplňků mimo sekci Doplňky: výsledky hledání v Nastavení (open = otevře sekci) a náhrada, když sekce selže (open null). */
    static View card(BaseActivity a, Runnable open) {
        LinearLayout card = Ui.card(a);
        for (PluginStore.Installed p : App.get(a).plugins.list()) {
            String info = p.pkg.version + " · " + p.pkg.author
                    + (p.enabled ? "" : " · " + a.getString(R.string.plugin_off));
            LinearLayout row = a.valueRow(p.pkg.title(), info, open != null ? open : () -> menu(a, p));
            if (!p.pkg.byAuthor) {
                ((LinearLayout) row.getChildAt(0)).addView(
                        Ui.text(a, a.getString(R.string.plugin_foreign_note), 12, Ui.WARN, false));
            }
            card.addView(row);
            card.addView(Ui.divider(a, Ui.DIVIDER, 1));
        }
        card.addView(a.valueRow(a.getString(R.string.plugin_install), null, open != null ? open : () -> pickPlugin(a)));
        return card;
    }

    private static void pick(BaseActivity a, int request) {
        Intent i = new Intent(Intent.ACTION_GET_CONTENT).addCategory(Intent.CATEGORY_OPENABLE).setType("*/*");
        try {
            a.startActivityForResult(i, request);
        } catch (RuntimeException e) {
            Ui.toast(a, a.getString(R.string.no_app_for_file));
        }
    }

    static void install(BaseActivity a, Uri uri) {
        attempt(a, () -> {
            byte[] zip = read(a, uri, PluginPackage.MAX_PACKAGE);
            if (!language(a, zip)) confirmInstall(a, zip, a::refreshSettings);
        });
    }

    private static boolean language(Activity a, byte[] zip) throws IOException {
        PluginPackage p = PluginPackage.read(zip);
        if (p.language != null) LangSettings.install(a, p);
        return p.language != null;
    }

    /** Víc doplňků najednou (sdílení více souborů): jeden dotaz se seznamem, pak instalace všech. */
    static void installMany(BaseActivity a, List<Uri> uris) {
        if (uris.size() == 1) { install(a, uris.get(0)); return; }
        App app = App.get(a);
        List<byte[]> zips = new ArrayList<>();
        StringBuilder msg = new StringBuilder(), bad = new StringBuilder();
        for (Uri u : uris) {
            try {
                byte[] zip = read(a, u, PluginPackage.MAX_PACKAGE);
                PluginPackage p = app.plugins.inspect(zip);
                PluginStore.Installed old = app.plugins.get(p.id);
                if (old != null && old.pkg.version.equals(p.version)) {
                    msg.append("• ").append(p.name).append(' ').append(p.version).append(" – ").append(a.getString(R.string.plugin_many_same)).append('\n');
                    continue;
                }
                zips.add(zip);
                msg.append("• ").append(p.name).append(' ').append(p.version);
                if (!p.byAuthor) msg.append(" – ").append(a.getString(R.string.plugin_many_foreign, p.author));
                msg.append('\n');
            } catch (Exception e) {
                bad.append("• ").append(name(a, u)).append(" – ")
                        .append(e.getMessage() == null ? a.getString(R.string.error) : e.getMessage()).append('\n');
            }
        }
        if (bad.length() > 0) msg.append('\n').append(a.getString(R.string.plugin_many_bad)).append('\n').append(bad);
        String text = msg.toString().trim();
        if (zips.isEmpty()) { Dialogs.info(a, a.getString(R.string.settings_plugins), text); return; }
        Dialogs.confirm(a, a.getString(R.string.plugin_many_title, zips.size()), text, a.getString(R.string.plugin_install_yes), () -> {
            int ok = 0;
            StringBuilder fail = new StringBuilder();
            for (byte[] zip : zips) {
                try {
                    app.plugins.install(zip);
                    ok++;
                } catch (Exception e) {
                    fail.append(e.getMessage() == null ? a.getString(R.string.error) : e.getMessage()).append('\n');
                }
            }
            if (ok > 0) app.engine.announcePlugins();
            Ui.toast(a, a.getString(R.string.plugin_many_done, ok));
            if (fail.length() > 0) Dialogs.info(a, a.getString(R.string.settings_plugins), fail.toString().trim());
            a.refreshSettings();
        });
    }

    private static String name(Activity a, Uri u) {
        try (android.database.Cursor c = a.getContentResolver().query(u, new String[]{android.provider.OpenableColumns.DISPLAY_NAME}, null, null, null)) {
            if (c != null && c.moveToFirst() && c.getString(0) != null) return c.getString(0);
        } catch (RuntimeException ignored) {
            // Jméno je jen pro zprávu.
        }
        String last = u.getLastPathSegment();
        return last == null ? "?" : last;
    }

    /** Doplněk z přílohy v chatu. */
    static void installFromChat(Activity a, java.io.File file) {
        attempt(a, () -> {
            if (file.length() > PluginPackage.MAX_PACKAGE) throw new IOException(Lang.t("Balíček doplňku je příliš velký"));
            byte[] zip = java.nio.file.Files.readAllBytes(file.toPath());
            if (language(a, zip)) return;
            PluginPackage p = App.get(a).plugins.inspect(zip);
            PluginStore.Installed old = App.get(a).plugins.get(p.id);
            if (old != null && old.pkg.version.equals(p.version)) {
                Dialogs.info(a, p.name, a.getString(R.string.plugin_already, p.version));
                return;
            }
            confirmInstall(a, zip, () -> {});
        });
    }

    private static void confirmInstall(Activity a, byte[] zip, Runnable done) throws IOException {
        PluginPackage p = App.get(a).plugins.inspect(zip);
        Dialogs.confirm(a,
                a.getString(p.byAuthor ? R.string.plugin_install_title : R.string.plugin_trust_title, p.name),
                p.byAuthor ? a.getString(R.string.plugin_install_msg, p.version)
                        : a.getString(R.string.plugin_trust_msg, p.author, p.version),
                a.getString(p.byAuthor ? R.string.plugin_install_yes : R.string.plugin_trust_yes),
                () -> attempt(a, () -> {
                    App.get(a).plugins.install(zip);
                    App.get(a).engine.announcePlugins();
                    Ui.toast(a, a.getString(R.string.plugin_installed, p.name));
                    done.run();
                }));
    }

    private static byte[] read(BaseActivity a, Uri uri, int max) throws IOException {
        try (InputStream in = a.getContentResolver().openInputStream(uri)) {
            if (in == null) throw new IOException(a.getString(R.string.error));
            ByteArrayOutputStream out = new ByteArrayOutputStream();
            byte[] buf = new byte[8192];
            int r;
            // O kousek víc než limit stačí, aby soubor odmítlo ověření.
            while (out.size() <= max && (r = in.read(buf)) > 0) out.write(buf, 0, r);
            return out.toByteArray();
        }
    }

    /** Čtení i ukládání běží mimo hlavní vlákno: každý záznam se podepisuje. */
    static void importData(BaseActivity a, String pluginId, Uri uri) {
        App app = App.get(a);
        background(a, () -> {
            PluginStore.Installed p = app.plugins.get(pluginId);
            if (p == null) throw new IOException(a.getString(R.string.error));
            List<PluginImport.Row> rows = PluginImport.read(read(a, uri, PluginImport.MAX_FILE), p.pkg);
            String msg = a.getString(R.string.plugin_import_msg, rows.size());
            if (app.db.getGroup(app.db.pluginSpace(p.spaceId)) != null) msg += "\n\n" + a.getString(R.string.plugin_import_shared);
            String text = msg;
            onUi(a, () -> Dialogs.confirm(a, a.getString(R.string.plugin_import_title, p.pkg.title()), text,
                    a.getString(R.string.plugin_import_yes), () -> background(a, () -> {
                        int n = app.engine.importPluginRecords(p.spaceId, p.pkg.id, rows);
                        onUi(a, () -> Ui.toast(a, a.getString(R.string.plugin_imported, n, rows.size() - n)));
                    })));
        });
    }

    private static void background(BaseActivity a, Action r) {
        new Thread(() -> {
            try {
                r.run();
            } catch (Exception e) {
                onUi(a, () -> error(a, e));
            }
        }, "notesotutom-plugin-import").start();
    }

    private static void onUi(BaseActivity a, Runnable r) {
        a.runOnUiThread(() -> {
            if (!a.isFinishing() && !a.isDestroyed()) r.run();
        });
    }

    private static void menu(BaseActivity a, PluginStore.Installed p) {
        App app = App.get(a);
        List<String> labels = new ArrayList<>();
        List<Action> actions = new ArrayList<>();
        labels.add(a.getString(p.enabled ? R.string.plugin_turn_off : R.string.plugin_turn_on));
        actions.add(() -> {
            app.plugins.setEnabled(p.pkg.id, !p.enabled);
            com.otutom.notes.service.JwServerJob.ensure(app);
            a.refreshSettings();
        });
        if (p.enabled && app.prefs.pluginHasSettings(p.pkg.id)) {
            labels.add(a.getString(R.string.plugin_settings));
            actions.add(() -> a.startActivity(new Intent(a, PluginActivity.class)
                    .putExtra(PluginActivity.EXTRA_PLUGIN, p.pkg.id).putExtra(PluginActivity.EXTRA_SETTINGS, true)));
        }
        sharing(a, p, a::refreshSettings, labels, actions);
        if (p.pkg.permissions.contains("data")) {
            labels.add(a.getString(R.string.plugin_import));
            actions.add(() -> {
                a.pluginDataFor = p.pkg.id;
                pick(a, REQ_DATA);
            });
        }
        labels.add(a.getString(R.string.plugin_uninstall));
        actions.add(() -> new Dialogs.Builder(a)
                .setTitle(a.getString(R.string.plugin_uninstall) + " „" + p.pkg.title() + "“")
                .setMessage(R.string.plugin_uninstall_msg)
                .setDanger(true)
                .setPositiveButton(R.string.plugin_delete_data, (d, w) -> uninstall(a, p, true))
                .setNeutralButton(R.string.plugin_keep_data, (d, w) -> uninstall(a, p, false))
                .setNegativeButton(R.string.cancel, null)
                .show());
        new Dialogs.Builder(a)
                .setTitle(p.pkg.title())
                .setItems(labels.toArray(new String[0]), (d, which) -> attempt(a, actions.get(which)))
                .setNegativeButton(R.string.cancel, null)
                .show();
    }

    /** Sdílení přímo ze sekce doplňku; changed = doplněk přešel na jiná data. */
    static void share(Activity a, PluginStore.Installed p, Runnable changed) {
        List<String> labels = new ArrayList<>();
        List<Action> actions = new ArrayList<>();
        sharing(a, p, changed, labels, actions);
        if (actions.size() == 1) {
            attempt(a, actions.get(0));
            return;
        }
        new Dialogs.Builder(a)
                .setTitle(p.pkg.title())
                .setItems(labels.toArray(new String[0]), (d, which) -> attempt(a, actions.get(which)))
                .setNegativeButton(R.string.cancel, null)
                .show();
    }

    private static void sharing(Activity a, PluginStore.Installed p, Runnable changed, List<String> labels, List<Action> actions) {
        App app = App.get(a);
        String space = app.db.pluginSpace(p.spaceId);
        labels.add(a.getString(R.string.plugin_share));
        actions.add(() -> {
            if (app.db.getGroup(space) == null) {
                if (app.db.getContacts().isEmpty()) {
                    Dialogs.info(a, p.pkg.title(), a.getString(R.string.no_contacts_for_group));
                    return;
                }
                app.engine.sharePluginSpace(space, p.pkg.name, null);
            }
            MembersDialog.show(a, space);
        });
        // Moje zařízení se slučují sama, tohle zbývá pro data sdílená s někým jiným.
        Group g = app.engine.otherPluginSpace(space, p.pkg.id);
        if (g != null) {
            String label = a.getString(R.string.plugin_use_shared, g.name);
            labels.add(label);
            actions.add(() -> Dialogs.confirm(a, label, a.getString(R.string.plugin_use_shared_msg),
                    a.getString(R.string.plugin_use), () -> join(a, p, g.id, changed)));
        }
    }

    /** Sloučí data doplňku se sdílenými; na pozadí, záznamů mohou být tisíce. */
    static void join(Activity a, PluginStore.Installed p, String spaceId, Runnable changed) {
        App app = App.get(a);
        new Thread(() -> {
            Exception failed = null;
            try {
                app.engine.joinPluginSpace(p.pkg.id, spaceId);
            } catch (IOException | RuntimeException e) {
                failed = e;
            }
            Exception f = failed;
            a.runOnUiThread(() -> {
                if (a.isFinishing() || a.isDestroyed()) return;
                if (f == null) changed.run();
                else error(a, f);
            });
        }, "notesotutom-plugin-join").start();
    }

    private static void uninstall(BaseActivity a, PluginStore.Installed p, boolean data) {
        attempt(a, () -> {
            App app = App.get(a);
            app.plugins.uninstall(p.pkg.id, data);
            if (data) app.engine.deletePluginSpace(p.spaceId);
            a.refreshSettings();
        });
    }

    private static void attempt(Activity a, Action r) {
        try {
            r.run();
        } catch (Exception e) {
            error(a, e);
        }
    }

    private static void error(Activity a, Exception e) {
        Dialogs.info(a, a.getString(R.string.settings_plugins),
                e.getMessage() == null ? a.getString(R.string.error) : e.getMessage());
    }
}
