package com.otutom.notes.plugin;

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

    private static final int TIMEOUT_MS = 10_000;
    private final Handler main = new Handler(Looper.getMainLooper());
    private final Callback callback;
    private WebView web;

    @SuppressLint({"SetJavaScriptEnabled", "AddJavascriptInterface"})
    public PluginRuntime(Context ctx, PluginStore.Installed p, Callback callback) {
        this.callback = callback;
        PluginHost host = new PluginHost(p.pkg, store(App.get(ctx), p));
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
                fail("Doplněk spadl");
                return true;
            }
        });
        web.loadDataWithBaseURL(null, "<!DOCTYPE html><meta charset=\"utf-8\"><meta http-equiv=\"Content-Security-Policy\" "
                + "content=\"default-src 'none'\">", "text/html", "utf-8", null);
    }

    private void start(Context ctx, PluginPackage pkg) {
        try {
            String code = PluginPackage.utf8(pkg.file(pkg.entry));
            // Chyba při načtení se vrátí jako běžná odpověď, ne jen do konzole.
            evaluate("(function(){try{window.__host=function(t){return __most.call(t)};\n" + asset(ctx)
                    + "\n(0,eval)(" + Json.quote(code).replace("\u2028", "\\u2028").replace("\u2029", "\\u2029")
                    + ");return __notes.render()}catch(e){return JSON.stringify({chyba:String(e&&e.message||e)})}})()");
        } catch (IOException e) {
            fail(e.getMessage());
        }
    }

    /** Překreslí (například po příchodu dat z jiného zařízení). */
    public void render() { evaluate("__notes.render()"); }

    /** Událost z obrazovky; id 0 = zpět, jsonValue = hodnota jako JSON. */
    public void event(int id, String jsonValue) {
        evaluate("__notes.event(" + id + "," + jsonValue.replace("\u2028", "\\u2028").replace("\u2029", "\\u2029") + ")");
    }

    public void close() {
        main.removeCallbacksAndMessages(null);
        if (web != null) web.destroy();
        web = null;
    }

    private void evaluate(String script) {
        if (web == null) return;
        Runnable timeout = () -> fail("Doplněk neodpovídá");
        main.postDelayed(timeout, TIMEOUT_MS);
        web.evaluateJavascript(script, value -> {
            main.removeCallbacks(timeout);
            if (web == null) return;
            try {
                callback.onResult((Map<?, ?>) Json.parse((String) Json.parse(value)));
            } catch (IOException | RuntimeException e) {
                fail("Doplněk vrátil neplatnou odpověď");
            }
        });
    }

    private void fail(String message) {
        if (web == null) return;
        close();
        callback.onFailed(message);
    }

    private static String asset(Context ctx) throws IOException {
        try (InputStream in = ctx.getAssets().open("plugin/runtime.js")) {
            ByteArrayOutputStream out = new ByteArrayOutputStream();
            byte[] buf = new byte[8192];
            int r;
            while ((r = in.read(buf)) > 0) out.write(buf, 0, r);
            return PluginPackage.utf8(out.toByteArray());
        }
    }

    private static PluginHost.Store store(App app, PluginStore.Installed p) {
        return new PluginHost.Store() {
            @Override
            public List<Object[]> all(String collection) {
                List<Object[]> out = new ArrayList<>();
                for (Db.PluginRow r : app.db.getPluginCollection(p.spaceId, p.pkg.id, collection)) {
                    out.add(new Object[]{r.record.key, r.record.json, r.record.updated, r.record.authorName});
                }
                return out;
            }

            @Override
            public String get(String collection, String key) {
                Db.PluginRow r = app.db.getPluginRecord(p.spaceId, p.pkg.id, collection + "/" + key);
                return r == null || r.record.deleted ? null : r.record.json;
            }

            @Override
            public void put(String collection, String key, String json) {
                app.engine.savePluginRecord(p.spaceId, p.pkg.id, collection, key, json, json == null);
            }

            @Override
            public String local(String key) { return app.plugins.getLocal(p.pkg.id, key); }

            @Override
            public void setLocal(String key, String json) throws IOException { app.plugins.setLocal(p.pkg.id, key, json); }
        };
    }

    private static final class Bridge {
        private final PluginHost host;

        Bridge(PluginHost host) { this.host = host; }

        @JavascriptInterface
        public String call(String request) { return host.call(request); }
    }
}
