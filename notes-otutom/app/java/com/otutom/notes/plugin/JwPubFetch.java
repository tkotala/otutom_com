package com.otutom.notes.plugin;

import android.content.Context;
import android.net.ConnectivityManager;

import com.otutom.notes.core.Lang;
import com.otutom.notes.LogStore;

import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.nio.charset.StandardCharsets;

/**
 * notes.jwpub.articles (od 0.9.61): články jedné publikace hned na vyžádání, přímo z jw.org a na kterémkoli zařízení.
 * Soubor je v zařízení jen po dobu čtení. Stejný postup: JwServerWork.Articles v JwServerWork.cs.
 */
public final class JwPubFetch {
    /** Větší soubor se přes placené připojení stáhne, až to uživatel potvrdí. */
    private static final long METERED_MAX = 5_000_000L, MAX_FILE = 500_000_000L;

    private JwPubFetch() {}

    public static String articles(Context ctx, PluginPackage pkg, String symbol, int issue, boolean metered) {
        try {
            JwServer.allowed(pkg);
        } catch (IOException e) {
            return RssFeed.error(e.getMessage());
        }
        if (!JwServer.symbol(symbol) || issue < 0) return RssFeed.error(Lang.t("Soubor nelze přečíst."));
        File f = null;
        try {
            String response;
            HttpURLConnection c = JwServerWork.get(ctx, JwServer.linkUrl(symbol, issue));
            try (InputStream in = c.getInputStream()) { response = new String(JwServerWork.bytes(in, 2_000_000), StandardCharsets.UTF_8); } finally { c.disconnect(); }
            String url = JwServer.fileUrl(response);
            if (url == null) return missing();
            long size = JwServer.fileSize(response);
            if (!metered && size > METERED_MAX && paid(ctx)) return "{\"ok\":false,\"mobilni\":true,\"velikost\":" + size + "}";
            if (ctx.getCacheDir().getUsableSpace() < size * 3) return RssFeed.error(Lang.t("{0} se nepodařilo stáhnout.", Lang.t("Soubor")));
            f = File.createTempFile("jwpub-", ".jwpub", ctx.getCacheDir());
            c = JwServerWork.get(ctx, url);
            try (InputStream in = c.getInputStream(); OutputStream out = new FileOutputStream(f)) {
                byte[] b = new byte[65536];
                long sum = 0;
                for (int n; (n = in.read(b)) > 0; out.write(b, 0, n)) if ((sum += n) > MAX_FILE) throw new IOException("soubor je moc velký");
            } finally {
                c.disconnect();
            }
            try (InputStream in = new FileInputStream(f)) { return JwPubArticles.read(in, ctx.getCacheDir()); }
        } catch (IOException | RuntimeException e) {
            int code = e instanceof JwServerWork.Status ? ((JwServerWork.Status) e).code : 0;
            if (code == 404 || code == 400) return missing(); // 400 = zkratku jw.org nezná
            LogStore.log("Doplněk", pkg.id + ": články " + symbol + " " + issue + " " + e);
            return RssFeed.error(Lang.t("{0} se nepodařilo stáhnout.", Lang.t("Soubor")));
        } finally {
            if (f != null) f.delete();
        }
    }

    /** jw.org k publikaci žádný soubor nemá. */
    private static String missing() { return "{\"ok\":false,\"neni\":true}"; }

    private static boolean paid(Context ctx) {
        ConnectivityManager cm = (ConnectivityManager) ctx.getSystemService(Context.CONNECTIVITY_SERVICE);
        return cm != null && cm.isActiveNetworkMetered();
    }
}
