package com.otutom.notes.plugin;

import com.otutom.notes.core.Lang;
import android.annotation.SuppressLint;
import android.content.Context;
import android.os.Handler;
import android.os.Looper;
import android.webkit.JavascriptInterface;
import android.webkit.RenderProcessGoneDetail;
import android.webkit.WebResourceRequest;
import android.webkit.WebSettings;
import android.webkit.WebView;
import android.webkit.WebViewClient;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;

import com.otutom.notes.App;
import com.otutom.notes.core.Json;
import com.otutom.notes.core.TagList;
import com.otutom.notes.data.Db;

/**
 * Běžící doplněk: neviditelný WebView bez sítě a souborů, jediný most je PluginHost.
 * Vše se volá z hlavního vlákna a odpovídá se na něm.
 */
public final class PluginRuntime {
    public interface Callback {
        /** Odpověď runtime.js: obrazovka, zpet, ucinky, chyba. */
        void onResult(Map<?, ?> result);
        /** Doplněk neběží a tento objekt už nelze použít. */
        void onFailed(String message);
    }

    /** Přehled Doplňky: součást aplikace, běží jako doplněk (assets/plugin/prehled.js). */
    public static final String OVERVIEW = "otutom.doplnky";
    private static final int TIMEOUT_MS = 10_000;
    private final Handler main = new Handler(Looper.getMainLooper());
    private final Callback callback;
    private WebView web;

    @SuppressLint({"SetJavaScriptEnabled", "AddJavascriptInterface"})
    public PluginRuntime(Context ctx, PluginStore.Installed p, Callback callback) {
        this.callback = callback;
        App app = App.get(ctx);
        PluginHost host = new PluginHost(p.pkg, store(app, p), p.pkg.id.equals(OVERVIEW) ? overview(app) : null);
        web = new WebView(ctx);
        WebSettings s = web.getSettings();
        s.setJavaScriptEnabled(true);
        s.setBlockNetworkLoads(true);
        s.setAllowFileAccess(false);
        s.setAllowContentAccess(false);
        s.setDomStorageEnabled(false);
        s.setGeolocationEnabled(false);
        web.addJavascriptInterface(new Bridge(host), "__most");
        web.setWebViewClient(new WebViewClient() {
            private boolean started;

            @Override
            public boolean shouldOverrideUrlLoading(WebView v, WebResourceRequest r) { return true; }

            @Override
            public void onPageFinished(WebView v, String url) {
                if (started || web == null) return;
                started = true;
                start(ctx, p.pkg);
            }

            @Override
            public boolean onRenderProcessGone(WebView v, RenderProcessGoneDetail d) {
                fail(Lang.t("Doplněk spadl"));
                return true;
            }
        });
        web.loadDataWithBaseURL(null, PluginHost.PAGE, "text/html", "utf-8", null);
    }

    private void start(Context ctx, PluginPackage pkg) {
        try {
            evaluate(PluginHost.startScript(PluginPackage.utf8(asset(ctx, "runtime.js")), PluginPackage.utf8(pkg.file(pkg.entry))));
        } catch (IOException e) {
            fail(e.getMessage());
        }
    }

    /** Překreslí (například po příchodu dat z jiného zařízení). */
    public void render() { evaluate("__notes.render()"); }

    /** Otevře obrazovku nastavení doplňku (notes.settings), pokud ji má. */
    public void settings() { evaluate("__notes.settings()"); }

    /** Ukáže jeden záznam (klepnutí v přehledu Doplňky). */
    public void record(String collection, String key) { evaluate("__notes.record(" + Json.quote(collection) + "," + Json.quote(key) + ")"); }

    /** Událost z obrazovky; id 0 = zpět, jsonValue = hodnota jako JSON. */
    public void event(int id, String jsonValue) {
        evaluate("__notes.event(" + id + "," + jsonValue.replace("\u2028", "\\u2028").replace("\u2029", "\\u2029") + ")");
    }

    /** Uloží rozepsanou buňku tabulky bez překreslení. */
    public void commit(int id, String jsonValue) {
        evaluate("__notes.commit(" + id + "," + jsonValue.replace("\u2028", "\\u2028").replace("\u2029", "\\u2029") + ")");
    }

    public void close() {
        main.removeCallbacksAndMessages(null);
        if (web != null) web.destroy();
        web = null;
    }

    private void evaluate(String script) {
        if (web == null) return;
        Runnable timeout = () -> fail(Lang.t("Doplněk neodpovídá"));
        main.postDelayed(timeout, TIMEOUT_MS);
        web.evaluateJavascript(script, value -> {
            main.removeCallbacks(timeout);
            if (web == null) return;
            try {
                callback.onResult((Map<?, ?>) Json.parse((String) Json.parse(value)));
            } catch (IOException | RuntimeException e) {
                fail(Lang.t("Doplněk vrátil neplatnou odpověď"));
            }
        });
    }

    private void fail(String message) {
        if (web == null) return;
        close();
        callback.onFailed(message);
    }

    private static byte[] asset(Context ctx, String name) throws IOException {
        try (InputStream in = ctx.getAssets().open("plugin/" + name)) {
            ByteArrayOutputStream out = new ByteArrayOutputStream();
            byte[] buf = new byte[8192];
            int r;
            while ((r = in.read(buf)) > 0) out.write(buf, 0, r);
            return out.toByteArray();
        }
    }

    /** Přehled Doplňky jako nainstalovaný doplněk; vlastní data nemá. */
    public static PluginStore.Installed overviewPlugin(Context ctx) {
        try {
            return new PluginStore.Installed(PluginPackage.builtIn(asset(ctx, "prehled.json"), "prehled.js",
                    com.otutom.notes.core.Crypto.utf8(com.otutom.notes.core.Lang.asset("prehled.js", PluginPackage.utf8(asset(ctx, "prehled.js"))))), true, "");
        } catch (IOException e) {
            throw new IllegalStateException(e);
        }
    }

    private static PluginHost.Overview overview(App app) {
        return new PluginHost.Overview() {
            @Override
            public List<PluginStore.Installed> plugins() { return app.plugins.list(); }

            @Override
            public PluginHost.Store store(PluginStore.Installed p) { return PluginRuntime.store(app, p); }

            @Override
            public String revision() { return app.db.pluginRevision(); }
        };
    }

    private static PluginHost.Store store(App app, PluginStore.Installed p) {
        return new PluginHost.Store() {
            /** Po sloučení ten společný, i když obrazovka zůstala otevřená. */
            private String space() { return app.db.pluginSpace(p.spaceId); }

            @Override
            public List<Object[]> all(String collection) {
                List<Object[]> out = new ArrayList<>();
                for (Db.PluginRow r : app.db.getPluginCollection(space(), p.pkg.id, collection)) {
                    out.add(new Object[]{r.record.key, r.record.json, r.record.updated, r.record.authorName});
                }
                return out;
            }

            @Override
            public String get(String collection, String key) {
                Db.PluginRow r = app.db.getPluginRecord(space(), p.pkg.id, collection + "/" + key);
                return r == null || r.record.deleted ? null : r.record.json;
            }

            @Override
            public void put(String collection, String key, String json) {
                app.engine.savePluginRecord(p.spaceId, p.pkg.id, collection, key, json, json == null);
            }

            private String scope(String collection) { return Db.pluginTagScope(space(), p.pkg.id, collection); }

            @Override
            public Map<String, List<String>> tags(String collection) { return app.db.getPluginTags(scope(collection)); }

            @Override
            public List<TagList.Entry> tagList(String collection) { return app.db.tagEntries(scope(collection)); }

            @Override
            public boolean setTag(String collection, List<String> keys, String tag, boolean on) {
                return app.db.setTag(scope(collection), keys, tag, on);
            }

            @Override
            public void renameTag(String from, String to) { app.db.replaceTag(from, to); }

            @Override
            public void adoptTags(String collection, Map<String, List<String>> tags, List<String> names) {
                app.db.adoptPluginTags(scope(collection), tags, names);
            }

            @Override
            public String local(String key) { return app.plugins.getLocal(p.pkg.id, key); }

            @Override
            public void setLocal(String key, String json) throws IOException {
                app.plugins.setLocal(p.pkg.id, key, json);
                if (PluginReminder.LOCAL_KEY.equals(key)) com.otutom.notes.service.TaskReminders.changed(app);
                if (JwServer.LOCAL_KEY.equals(key)) com.otutom.notes.service.JwServerJob.changed(app);
            }

            @Override
            public String device() { return app.prefs.name(); }
        };
    }

    private static final class Bridge {
        private final PluginHost host;

        Bridge(PluginHost host) { this.host = host; }

        @JavascriptInterface
        public String call(String request) { return host.call(request); }
    }
}
