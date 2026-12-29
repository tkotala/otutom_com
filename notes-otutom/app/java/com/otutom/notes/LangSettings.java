package com.otutom.notes;

import android.app.Activity;
import android.content.Context;
import android.content.Intent;
import android.content.res.Resources;
import android.net.Uri;

import com.otutom.notes.core.Lang;
import com.otutom.notes.plugin.LangStore;
import com.otutom.notes.plugin.PluginPackage;
import com.otutom.notes.ui.Dialogs;
import com.otutom.notes.ui.Ui;

import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.IOException;
import java.io.InputStream;
import java.util.ArrayList;
import java.util.List;

/** Jazyk aplikace: načtení při startu, volba v Nastavení, instalace balíčku a jednorázová nabídka podle systému. */
final class LangSettings {
    private LangSettings() {}

    static LangStore store(Context c) { return new LangStore(new File(c.getFilesDir(), "jazyky"), code -> asset(c, code)); }

    /** Volá se dřív než cokoli jiného, proto jen s kontextem od systému. */
    static void load(Context c) {
        try {
            LangStore s = store(c);
            s.apply(s.resolve(Prefs.lang(c), systemTag()), english(c));
        } catch (IOException | RuntimeException e) {
            android.util.Log.w("NotesOtuTom", "jazyk", e);
        }
    }

    private static String systemTag() { return Resources.getSystem().getConfiguration().getLocales().get(0).toLanguageTag(); }

    private static String english(Context c) throws IOException { return new String(asset(c, LangStore.EN), java.nio.charset.StandardCharsets.UTF_8); }

    private static byte[] asset(Context c, String code) throws IOException {
        try (InputStream in = c.getAssets().open("jazyk/" + code + ".json")) {
            ByteArrayOutputStream out = new ByteArrayOutputStream();
            byte[] buf = new byte[16384];
            int r;
            while ((r = in.read(buf)) > 0) out.write(buf, 0, r);
            return out.toByteArray();
        }
    }

    static String label(Context c) {
        String choice = Prefs.lang(c), name = LangStore.name(Lang.code());
        if (name == null) name = Lang.code();
        return choice.isEmpty() ? Lang.t("Podle systému ({0})", name) : name;
    }

    static void show(MainActivity a) {
        LangStore s = store(a);
        List<String> codes = new ArrayList<>();
        List<String> items = new ArrayList<>();
        codes.add(LangStore.SYSTEM);
        items.add(Lang.t("Podle systému"));
        for (String c : new String[]{LangStore.CS, LangStore.EN}) {
            codes.add(c);
            items.add(LangStore.name(c));
        }
        String app = App.versionName(a);
        for (String c : s.installed()) {
            codes.add(c);
            String v = s.version(c), n = LangStore.name(c) == null ? c : LangStore.name(c);
            items.add(n);
            if (v != null && PluginPackage.compareVersions(v, app) < 0) {
                codes.add("+" + c);
                items.add(Lang.t("{0} – stáhnout novější", n));
            }
        }
        for (String c : LangStore.onWeb()) {
            if (s.installed(c)) continue;
            codes.add("+" + c);
            items.add(Lang.t("{0} – stáhnout", LangStore.name(c)));
        }
        int selected = Math.max(0, codes.indexOf(Prefs.lang(a)));
        new Dialogs.Builder(a)
                .setTitle(Lang.t("Jazyk"))
                .setSingleChoiceItems(items.toArray(new String[0]), selected, (d, which) -> {
                    d.dismiss();
                    String c = codes.get(which);
                    if (c.startsWith("+")) download(a, c.substring(1));
                    else use(a, c);
                })
                .setNegativeButton(R.string.cancel, null)
                .show();
    }

    private static void download(Activity a, String code) {
        Dialogs.confirm(a, LangStore.name(code), Lang.t("Balíček se stáhne v prohlížeči z notes.otutom.com. Stažený soubor pak otevřete v Notes OtuTom a jazyk se přepne."),
                Lang.t("Stáhnout"), () -> {
                    try {
                        a.startActivity(new Intent(Intent.ACTION_VIEW, Uri.parse(LangStore.url(code))));
                    } catch (RuntimeException e) {
                        Ui.toast(a, a.getString(R.string.plugin_no_browser));
                    }
                });
    }

    private static void use(Activity a, String code) {
        Prefs.setLang(a, code);
        load(a);
        if (a instanceof MainActivity) ((MainActivity) a).langChanged();
        else a.recreate();
    }

    /** Jazykový balíček otevřený kteroukoli cestou, kterou se otevírají doplňky. */
    static void install(Activity a, PluginPackage p) {
        Dialogs.confirm(a, Lang.t("Nainstalovat jazyk {0}?", p.name), Lang.t("Aplikace se přepne do tohoto jazyka. Změnit ho můžete v Nastavení → Vzhled a menu."),
                Lang.t("Nainstalovat"), () -> {
                    try {
                        use(a, store(a).install(p, App.versionName(a)));
                    } catch (IOException | RuntimeException e) {
                        Dialogs.info(a, p.name, e.getMessage() == null ? a.getString(R.string.error) : e.getMessage());
                    }
                });
    }

    /** Jednou nabídne balíček v jazyce systému, když na webu je a uživatel si jazyk sám nevybral. */
    static void offer(Activity a) {
        String s = LangStore.system(systemTag());
        if (!Prefs.lang(a).isEmpty() || !LangStore.onWeb().contains(s) || store(a).installed(s) || !Prefs.offerLang(a, s)) return;
        download(a, s);
    }
}
