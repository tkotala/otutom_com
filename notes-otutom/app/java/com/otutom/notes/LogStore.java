package com.otutom.notes;

import android.app.Activity;
import android.content.ContentResolver;
import android.content.ContentUris;
import android.content.ContentValues;
import android.content.Context;
import android.content.Intent;
import android.database.Cursor;
import android.net.Uri;
import android.os.Build;
import android.os.Environment;
import android.provider.MediaStore;
import android.util.Log;

import com.otutom.notes.core.LogBook;
import com.otutom.notes.ui.Ui;

import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.OutputStream;
import java.time.ZoneId;
import java.util.ArrayList;
import java.util.List;

/**
 * Logy aplikace (od 0.9.42 jednotné ve všech aplikacích, pravidla v {@link LogBook}). Průběžně jen uvnitř aplikace (files/logy), do
 * Download/&lt;složka&gt;/Notes OtuTom se připisují nejvýš jednou za 30 minut přes MediaStore, na Androidu 9 a starším přímo.
 */
public final class LogStore {
    public static final String APP = "Notes OtuTom";
    private static final String TAG = "NotesOtuTomLog";
    private static final Object LOCK = new Object();
    private static final long SAVE_MS = 5000;

    private static Context app;
    private static LogBook book;
    private static volatile boolean enabled = true;

    private LogStore() {}

    public static void init(Context ctx) {
        synchronized (LOCK) {
            if (book != null) return;
            app = ctx.getApplicationContext();
            enabled = new Prefs(app).diagnosticsEnabled();
            book = new LogBook(new File(app.getFilesDir(), "logy"), ZoneId.systemDefault());
        }
        log("App", "start " + Build.MANUFACTURER + " " + Build.MODEL + ", Android " + Build.VERSION.RELEASE + " (SDK " + Build.VERSION.SDK_INT + ")");
        Thread t = new Thread(() -> {
            while (true) {
                tick();
                try {
                    Thread.sleep(SAVE_MS);
                } catch (InterruptedException e) {
                    return;
                }
            }
        }, "notesotutom-log");
        t.setDaemon(true);
        t.start();
    }

    private static void tick() {
        synchronized (LOCK) {
            if (!enabled) return;
            try {
                long now = System.currentTimeMillis();
                book.save(now);
                if (book.due(now)) publishLocked(now);
            } catch (Throwable t) {
                // Log nesmí shodit aplikaci, zůstane aspoň logcat.
                Log.e(TAG, "zápis logu", t);
            }
        }
    }

    private static String publishLocked(long now) throws Exception {
        String device = device();
        return book.publish(now, folder(), device, App.versionLabel(app) + " · " + device + " · " + Build.MANUFACTURER + " " + Build.MODEL
                + ", Android " + Build.VERSION.RELEASE, new Prefs(app).logDays());
    }

    public static void log(String tag, String message) {
        add('I', tag, message, null);
    }

    public static void warn(String tag, String message, Throwable error) {
        add('W', tag, message, error);
    }

    private static void add(char level, String tag, String message, Throwable error) {
        String t = tag == null || tag.isEmpty() ? "App" : tag.length() > 24 ? tag.substring(0, 24) : tag, m = message == null ? "" : message;
        try {
            if (level == 'I') Log.i("NotesOtuTom/" + t, m);
            else Log.w("NotesOtuTom/" + t, m, error);
        } catch (Throwable ignored) {
        }
        if (!enabled || book == null) return;
        String trace = error == null ? null : Log.getStackTraceString(error);
        synchronized (LOCK) {
            long now = System.currentTimeMillis();
            book.add(now, level, t, m, trace);
            if (error != null && !(error instanceof java.io.IOException) && !(error instanceof InterruptedException))
                book.error(now, t + '|' + error.getClass().getName());
        }
    }

    /** Zavolá se z odchytávače nezachycených výjimek; do složky se pád dostane při dalším startu. */
    public static void crash(Thread thread, Throwable error) {
        if (!enabled || book == null) return;
        try {
            synchronized (LOCK) {
                book.crash(System.currentTimeMillis(), "nezpracovaná výjimka ve vlákně " + (thread == null ? "?" : thread.getName()) + "\n" + Log.getStackTraceString(error));
            }
        } catch (Throwable ignored) {
        }
    }

    /** Minulý běh skončil pádem, který aplikace sama nezachytila (systém, zamrznutí): log do složky hned. */
    public static void crashed() {
        if (book != null) synchronized (LOCK) {
            book.error(System.currentTimeMillis(), "minulý pád");
        }
    }

    /** Složka s logy pro zobrazení v Nastavení. */
    public static String locationLabel(Context ctx) {
        return "Download/" + new Prefs(ctx).logRoot() + "/" + APP;
    }

    /** Zapíše log hned a otevře nabídku sdílení. Vypnuté logy nepřibývají, pošle se poslední uložený. */
    public static void share(Activity a) {
        new Thread(() -> {
            Intent i = new Intent(Intent.ACTION_SEND).setType("text/plain");
            boolean any = false;
            String error = null;
            synchronized (LOCK) {
                try {
                    if (enabled) publishLocked(System.currentTimeMillis());
                    Target to = folder();
                    List<String> own = LogBook.own(to, device());
                    if (!own.isEmpty()) {
                        any = true;
                        to.attach(i, own.get(0));
                    }
                } catch (Throwable t) {
                    Log.e(TAG, "poslání logu", t);
                    error = String.valueOf(t.getMessage());
                }
            }
            boolean ready = any;
            String e = error;
            a.runOnUiThread(() -> {
                if (a.isFinishing()) return;
                if (e != null) Ui.toast(a, a.getString(R.string.logs_failed, e));
                else if (!ready) Ui.toast(a, a.getString(R.string.share_logs_empty));
                else a.startActivity(Intent.createChooser(i, a.getString(R.string.share_logs)));
            });
        }, "notesotutom-log-share").start();
    }

    /** Smaže logy tohoto zařízení v nastavené složce i uvnitř aplikace. Vrací počet smazaných souborů, -1 = chyba. */
    public static int clear() {
        synchronized (LOCK) {
            try {
                return book.clear(folder(), device());
            } catch (Throwable t) {
                Log.e(TAG, "mazání logů", t);
                return -1;
            }
        }
    }

    /** Ukládat logy zapnuto/vypnuto; vypnutí nic nemaže. */
    public static void onDiagnosticsChanged(boolean on) {
        synchronized (LOCK) {
            enabled = on;
            if (!on) book.drop();
        }
        if (on) log("Nastavení", "ukládání logů zapnuto");
    }

    // ------------------------------------------------------------------ interní

    private static String device() {
        String n = LogBook.device(new Prefs(app).name());
        if (n.isEmpty()) n = LogBook.device(Build.MODEL);
        return n.isEmpty() ? "Android" : n;
    }

    private static Target folder() {
        String dir = new Prefs(app).logRoot() + "/" + APP;
        return Build.VERSION.SDK_INT >= 29 ? new Media(dir) : new Files(dir);
    }

    private interface Target extends LogBook.Folder {
        void attach(Intent i, String name) throws Exception;
    }

    /** Download přes MediaStore: aplikace vidí jen soubory, které sama založila. */
    private static final class Media implements Target {
        private final Uri all = MediaStore.Downloads.EXTERNAL_CONTENT_URI;
        private final ContentResolver resolver = app.getContentResolver();
        private final String path;

        Media(String dir) { path = Environment.DIRECTORY_DOWNLOADS + "/" + dir; }

        @Override
        public List<String> names() {
            List<String> l = new ArrayList<>();
            // Někteří výrobci ukládají cestu bez koncového lomítka.
            try (Cursor c = resolver.query(all, new String[]{MediaStore.MediaColumns.DISPLAY_NAME}, MediaStore.MediaColumns.RELATIVE_PATH + " IN (?,?)",
                    new String[]{path + "/", path}, null)) {
                if (c == null) throw new IllegalStateException("MediaStore neodpovídá");
                while (c.moveToNext()) l.add(c.getString(0));
            }
            return l;
        }

        private Uri find(String name) {
            try (Cursor c = resolver.query(all, new String[]{MediaStore.MediaColumns._ID}, MediaStore.MediaColumns.DISPLAY_NAME + "=? AND "
                    + MediaStore.MediaColumns.RELATIVE_PATH + " IN (?,?)", new String[]{name, path + "/", path}, null)) {
                return c != null && c.moveToFirst() ? ContentUris.withAppendedId(all, c.getLong(0)) : null;
            }
        }

        @Override
        public void append(String name, byte[] data) throws Exception {
            Uri u = find(name);
            if (u == null) {
                ContentValues v = new ContentValues();
                v.put(MediaStore.MediaColumns.DISPLAY_NAME, name);
                v.put(MediaStore.MediaColumns.MIME_TYPE, "text/plain");
                v.put(MediaStore.MediaColumns.RELATIVE_PATH, path);
                u = resolver.insert(all, v);
            }
            if (u == null) throw new java.io.IOException("soubor nejde založit");
            try (OutputStream out = resolver.openOutputStream(u, "wa")) {
                if (out == null) throw new java.io.IOException("soubor nejde otevřít");
                out.write(data);
            }
        }

        @Override
        public void delete(String name) {
            Uri u = find(name);
            if (u != null) resolver.delete(u, null, null);
        }

        @Override
        public void attach(Intent i, String name) {
            i.putExtra(Intent.EXTRA_STREAM, find(name)).addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
        }
    }

    /** Android 9 a starší: přímo do Download, bez oprávnění do složky aplikace. */
    private static final class Files implements Target {
        private final File dir;

        Files(String path) {
            File d = new File(Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS), path);
            if (!d.isDirectory() && !d.mkdirs() || !d.canWrite()) d = new File(app.getExternalFilesDir(null), path);
            dir = d;
        }

        @Override
        public List<String> names() {
            String[] n = dir.list();
            return n == null ? new ArrayList<>() : java.util.Arrays.asList(n);
        }

        @Override
        public void append(String name, byte[] data) throws Exception {
            dir.mkdirs();
            try (FileOutputStream out = new FileOutputStream(new File(dir, name), true)) {
                out.write(data);
            }
        }

        @Override
        public void delete(String name) { new File(dir, name).delete(); }

        /** file:// se posílat nesmí, proto text; dlouhý log jen konec. */
        @Override
        public void attach(Intent i, String name) throws Exception {
            File f = new File(dir, name);
            byte[] b = new byte[(int) Math.min(f.length(), 200_000)];
            try (FileInputStream in = new FileInputStream(f)) {
                in.getChannel().position(f.length() - b.length);
                new java.io.DataInputStream(in).readFully(b);
            }
            i.putExtra(Intent.EXTRA_TEXT, new String(b, "UTF-8"));
        }
    }
}
