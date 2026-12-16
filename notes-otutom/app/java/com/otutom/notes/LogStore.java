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

import java.io.File;
import java.io.FileOutputStream;
import java.io.OutputStream;
import java.text.SimpleDateFormat;
import java.util.Date;
import java.util.Locale;

import com.otutom.notes.ui.Ui;


/**
 * Trvalé protokoly aplikace. Na Androidu 10+ se ukládají do
 * Download/<logDir>/notesotutom-RRRR-MM-DD.log přes MediaStore, takže je uživatel
 * najde i mimo aplikaci. Složku lze změnit v nastavení.
 */
public final class LogStore {
    private static final String TAG = "NotesOtuTomLog";
    private static final Object LOCK = new Object();
    private static final StringBuilder BUFFER = new StringBuilder();
    private static final SimpleDateFormat LINE_TIME =
            new SimpleDateFormat("yyyy-MM-dd HH:mm:ss.SSS", Locale.US);
    private static final SimpleDateFormat DAY =
            new SimpleDateFormat("yyyy-MM-dd", Locale.US);

    private static Context app;
    private static Thread flusher;
    private static boolean started;
    private static String currentDay;
    private static String currentDevice;
    private static String currentDir;
    private static Uri currentUri;
    private static File currentFile;
    private static long lastFlush;
    private static boolean fallbackFile;
    /** Trvalé logy lze v Nastavení vypnout; logcat zůstává. */
    private static volatile boolean enabled = true;

    private LogStore() {}

    public static void init(Context ctx) {
        if (ctx == null) return;
        synchronized (LOCK) {
            app = ctx.getApplicationContext();
            if (started) return;
            try {
                enabled = new Prefs(app).diagnosticsEnabled();
            } catch (Throwable ignored) {
            }
            started = true;
        }
        log("App", "start " + Build.MANUFACTURER + " " + Build.MODEL
                + ", Android " + Build.VERSION.RELEASE + " (SDK " + Build.VERSION.SDK_INT + ")");
        flusher = new Thread(() -> {
            while (true) {
                try {
                    Thread.sleep(3000);
                } catch (InterruptedException e) {
                    return;
                }
                flush();
            }
        }, "notesotutom-log-flush");
        flusher.setDaemon(true);
        flusher.start();
    }

    public static void log(String tag, String message) {
        if (message == null) message = "";
        try {
            Log.i("NotesOtuTom/" + safeTag(tag), message);
        } catch (Throwable ignored) {
        }
        if (!enabled) return;
        String line;
        synchronized (LOCK) {
            line = LINE_TIME.format(new Date()) + " I/" + safeTag(tag) + ": " + message + "\n";
            BUFFER.append(line);
        }
        maybeFlush(false);
    }

    public static void warn(String tag, String message, Throwable error) {
        if (message == null) message = "";
        try {
            Log.w("NotesOtuTom/" + safeTag(tag), message, error);
        } catch (Throwable ignored) {
        }
        if (!enabled) return;
        String trace = error == null ? null : Log.getStackTraceString(error);
        synchronized (LOCK) {
            // SimpleDateFormat není vláknově bezpečný – formátovat jen pod zámkem
            // (dřív souběžné varování z BLE a UI vlákna kazilo časy nebo padalo).
            BUFFER.append(LINE_TIME.format(new Date())).append(" W/").append(safeTag(tag))
                    .append(": ").append(message).append('\n');
            if (trace != null) BUFFER.append(trace).append('\n');
        }
        maybeFlush(false);
    }

    /** Zavolá se z odchytávače nezachycených výjimek. */
    public static void crash(Thread thread, Throwable error) {
        try {
            Log.e(TAG, "Uncaught exception", error);
        } catch (Throwable ignored) {
        }
        if (!enabled) return;
        try {
            String trace = Log.getStackTraceString(error);
            synchronized (LOCK) {
                BUFFER.append(LINE_TIME.format(new Date())).append(" E/Crash: nezpracovaná výjimka")
                        .append(" ve vlákně ").append(thread == null ? "?" : thread.getName())
                        .append('\n').append(trace).append('\n');
            }
        } catch (Throwable ignored) {
        }
        flush();
    }

    public static void maybeFlush(boolean force) {
        if (!enabled) return;
        boolean due;
        synchronized (LOCK) {
            // Běžně zapisuje vlákno notesotutom-log-flush (co 3 s); zápis přes
            // MediaStore drží zámek, takže na hlavním a BLE vlákně se
            // zapisuje jen při plném bufferu.
            due = force || BUFFER.length() >= 64 * 1024;
        }
        if (due) flush();
    }

    public static void flush() {
        synchronized (LOCK) {
            if (!enabled) {
                BUFFER.setLength(0);
                return;
            }
            if (app == null || BUFFER.length() == 0) return;
            String text = BUFFER.toString();
            BUFFER.setLength(0);
            lastFlush = System.currentTimeMillis();
            try {
                if (ensureTargetLocked()) {
                    if (currentUri != null) {
                        try {
                            writeUriLocked(currentUri, text);
                        } catch (Throwable t) {
                            fallbackFile = true;
                            prepareFileLocked();
                            writeFileLocked(text);
                        }
                    } else {
                        writeFileLocked(text);
                    }
                } else {
                    // Poslední záchranná varianta: interní úložiště aplikace.
                    File f = new File(app.getFilesDir(), "Logy/" + fileNameLocked());
                    File parent = f.getParentFile();
                    if (parent != null) parent.mkdirs();
                    currentFile = f;
                    currentUri = null;
                    fallbackFile = true;
                    writeFileLocked(text);
                }
            } catch (Throwable t) {
                // Log nesmí shodit aplikaci. Necháme alespoň logcat.
                Log.e(TAG, "zápis protokolu", t);
            }
        }
    }

    /** Cílová složka ve tvaru Download/... pro zobrazení v nastavení. */
    public static String locationLabel(Context ctx) {
        String dir = ctx == null ? Prefs.DEFAULT_LOG_DIR : new Prefs(ctx).logDir();
        if (fallbackFile) {
            synchronized (LOCK) {
                if (currentFile != null) return currentFile.getAbsolutePath();
            }
        }
        return "Download/" + dir;
    }

    public static Uri latestUri() {
        flush();
        synchronized (LOCK) {
            return currentUri;
        }
    }

    public static File latestFile() {
        flush();
        synchronized (LOCK) {
            return currentFile;
        }
    }

    public static void share(Activity activity) {
        if (activity == null) return;
        flush();
        Uri uri = latestUri();
        File file = latestFile();
        try {
            Intent i = new Intent(Intent.ACTION_SEND);
            i.setType("text/plain");
            if (uri != null) {
                i.putExtra(Intent.EXTRA_STREAM, uri);
                i.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
            } else if (file != null && file.isFile()) {
                // Bez MediaStore (starší Android) pošleme text, ať se vyhneme file:// URI.
                i.putExtra(Intent.EXTRA_TEXT, readText(file));
            } else {
                i.putExtra(Intent.EXTRA_TEXT, "Notes OtuTom: žádný protokol zatím není.");
            }
            activity.startActivity(Intent.createChooser(i,
                    activity.getString(R.string.share_logs)));
        } catch (Throwable t) {
            try {
                Ui.toast(activity, activity.getString(R.string.share_logs_empty));
            } catch (Throwable ignored) {
            }
        }
    }

    /** Přečte začátek protokolu, aby se vešel do Intent extra. */
    private static String readText(File file) {
        StringBuilder sb = new StringBuilder();
        try (java.io.FileInputStream in = new java.io.FileInputStream(file)) {
            byte[] buf = new byte[8192];
            int n;
            while (sb.length() < 200_000 && (n = in.read(buf)) > 0) {
                sb.append(new String(buf, 0, n, "UTF-8"));
            }
        } catch (Throwable t) {
            return "Notes OtuTom: protokol nelze přečíst (" + t.getMessage() + ")";
        }
        if (file.length() > sb.length()) sb.append("\n… protokol je delší, celý je v ")
                .append(file.getAbsolutePath());
        return sb.toString();
    }

    /** Po změně složky v nastavení se příští zápis přepne na nový cíl. */
    public static void resetTarget() {
        synchronized (LOCK) {
            currentDay = null;
            currentDir = null;
            currentUri = null;
            currentFile = null;
            fallbackFile = false;
        }
    }

    /** Zapnutí/vypnutí trvalých diagnostických logů v Nastavení. */
    public static void onDiagnosticsChanged(boolean on) {
        enabled = on;
        synchronized (LOCK) {
            BUFFER.setLength(0);
            currentDay = null;
            currentDir = null;
            currentUri = null;
            currentFile = null;
            fallbackFile = false;
        }
        if (on) log("Settings", "diagnostika zapnuta");
    }

    // ------------------------------------------------------------------ interní

    private static boolean ensureTargetLocked() {
        if (app == null) return false;
        String dir = new Prefs(app).logDir();
        String day = DAY.format(new Date());
        String device = deviceTag(new Prefs(app).name());
        if (day.equals(currentDay) && dir.equals(currentDir) && device.equals(currentDevice)
                && (currentUri != null || currentFile != null)) return true;
        currentDay = day;
        currentDevice = device;
        currentDir = dir;
        currentUri = null;
        currentFile = null;
        fallbackFile = false;
        if (Build.VERSION.SDK_INT >= 29) {
            try {
                if (openMediaStoreLocked(dir, fileNameLocked())) return true;
            } catch (Throwable t) {
                Log.w(TAG, "MediaStore", t);
            }
        }
        prepareFileLocked();
        return true;
    }

    private static boolean openMediaStoreLocked(String dir, String name) {
        ContentResolver resolver = app.getContentResolver();
        Uri collection = MediaStore.Downloads.EXTERNAL_CONTENT_URI;
        String relative = Environment.DIRECTORY_DOWNLOADS + "/" + dir;
        Uri existing = null;
        String[] projection = new String[]{MediaStore.MediaColumns._ID};
        String selection = MediaStore.MediaColumns.DISPLAY_NAME + "=? AND "
                + MediaStore.MediaColumns.RELATIVE_PATH + "=?";
        String[] args = new String[]{name, relative + "/"};
        try (Cursor c = resolver.query(collection, projection, selection, args, null)) {
            if (c != null && c.moveToFirst()) {
                existing = ContentUris.withAppendedId(collection, c.getLong(0));
            }
        } catch (Throwable ignored) {
        }
        if (existing == null) {
            // Někteří výrobci ukládají RELATIVE_PATH bez koncového lomítka.
            try (Cursor c = resolver.query(collection, projection, selection,
                    new String[]{name, relative}, null)) {
                if (c != null && c.moveToFirst()) {
                    existing = ContentUris.withAppendedId(collection, c.getLong(0));
                }
            } catch (Throwable ignored) {
            }
        }
        if (existing == null) {
            ContentValues v = new ContentValues();
            v.put(MediaStore.MediaColumns.DISPLAY_NAME, name);
            v.put(MediaStore.MediaColumns.MIME_TYPE, "text/plain");
            v.put(MediaStore.MediaColumns.RELATIVE_PATH, relative);
            existing = resolver.insert(collection, v);
        }
        if (existing == null) return false;
        currentUri = existing;
        currentFile = null;
        return true;
    }

    private static void prepareFileLocked() {
        currentUri = null;
        File base;
        if (Build.VERSION.SDK_INT >= 29) {
            base = app.getExternalFilesDir(null);
        } else {
            base = Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS);
            if (base == null || (!base.exists() && !base.mkdirs())) {
                base = app.getExternalFilesDir(null);
            }
        }
        if (base == null) base = app.getFilesDir();
        currentFile = new File(base, currentDir + "/" + fileNameLocked());
        File parent = currentFile.getParentFile();
        if (parent != null && !parent.exists() && !parent.mkdirs()) {
            currentFile = new File(app.getFilesDir(), "Logy/" + fileNameLocked());
            if (currentFile.getParentFile() != null) currentFile.getParentFile().mkdirs();
        }
    }

    /**
     * Název souboru nese název zařízení (logy z více zařízení se v Quick Share nepřepisují)
     * a končí rovnou „.log.txt“: MediaStore u text/plain jinak „.txt“ připojí sám a soubor
     * pak při dalším spuštění nenajde (vznikaly kopie „(1)“).
     */
    private static String fileNameLocked() {
        String dev = currentDevice == null || currentDevice.isEmpty() ? "" : currentDevice + "-";
        return "notesotutom-" + dev + (currentDay == null ? "log" : currentDay) + ".log.txt";
    }

    /** Bezpečná podoba názvu zařízení pro název souboru (písmena, číslice, - a _). */
    static String deviceTag(String name) {
        String n = name == null ? "" : name.trim();
        if (n.isEmpty()) n = Build.MODEL == null ? "" : Build.MODEL;
        n = n.replaceAll("[^\\p{L}\\p{N}_-]+", "-").replaceAll("-{2,}", "-").replaceAll("^-|-$", "");
        if (n.length() > 40) n = n.substring(0, 40);
        return n;
    }

    private static void writeUriLocked(Uri uri, String text) throws Exception {
        ContentResolver resolver = app.getContentResolver();
        OutputStream out = resolver.openOutputStream(uri, "wa");
        if (out == null) out = resolver.openOutputStream(uri, "a");
        if (out == null) throw new IllegalStateException("output stream");
        try {
            out.write(text.getBytes("UTF-8"));
            out.flush();
        } finally {
            try { out.close(); } catch (Throwable ignored) {}
        }
    }

    private static void writeFileLocked(String text) throws Exception {
        if (currentFile == null) return;
        File parent = currentFile.getParentFile();
        if (parent != null) parent.mkdirs();
        try (FileOutputStream out = new FileOutputStream(currentFile, true)) {
            out.write(text.getBytes("UTF-8"));
            out.flush();
        }
    }

    private static String safeTag(String tag) {
        if (tag == null || tag.isEmpty()) return "App";
        return tag.length() > 24 ? tag.substring(0, 24) : tag;
    }
}
