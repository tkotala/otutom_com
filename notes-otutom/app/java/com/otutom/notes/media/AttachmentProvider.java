package com.otutom.notes.media;

import android.content.ContentProvider;
import android.content.ContentValues;
import android.content.Context;
import android.database.Cursor;
import android.database.MatrixCursor;
import android.net.Uri;
import android.os.ParcelFileDescriptor;
import android.provider.OpenableColumns;

import java.io.File;
import java.io.FileNotFoundException;

import com.otutom.notes.App;
import com.otutom.notes.data.Message;

/** Minimální ContentProvider pro přílohy a dočasné fotky z kamery (bez AndroidX). */
public final class AttachmentProvider extends ContentProvider {
    public static final String AUTHORITY = "com.otutom.notes.files";

    public static Uri uriFor(String attachmentId) {
        return Uri.parse("content://" + AUTHORITY + "/a/" + attachmentId);
    }

    /** Soubor z Vysílání; název nese adresa, protože položka může mezitím zmizet. */
    public static Uri castUri(com.otutom.notes.core.Cast.Item i) {
        return Uri.parse("content://" + AUTHORITY + "/cast/" + com.otutom.notes.core.Crypto.hex(i.sha256)
                + "/" + Uri.encode(AttachmentStore.sanitizeName(i.title)));
    }

    private static File castFile(Context ctx, String[] seg) {
        return seg.length == 3 && seg[1].matches("[0-9a-f]{64}") ? new File(new File(ctx.getCacheDir(), "cast"), seg[1]) : null;
    }

    /** Sdílení instalačního APK přes systémový „Sdílet“. */
    public static Uri apkUri(Context ctx) {
        File dir = apkShareDir(ctx);
        String name = "NotesOtuTom-" + App.versionName(ctx) + ".apk";
        return Uri.parse("content://" + AUTHORITY + "/apk/" + Uri.encode(name));
    }

    public static File apkShareDir(Context ctx) {
        File d = new File(ctx.getCacheDir(), "share");
        if (!d.exists()) d.mkdirs();
        return d;
    }

    public static Uri newCaptureUri(Context ctx) {
        File dir = captureDir(ctx);
        String name = "qr-" + System.currentTimeMillis() + ".jpg";
        new File(dir, name).delete();
        return Uri.parse("content://" + AUTHORITY + "/capture/" + name);
    }

    public static File captureDir(Context ctx) {
        File d = new File(ctx.getCacheDir(), "qr");
        if (!d.exists()) d.mkdirs();
        return d;
    }

    public static File captureFile(Context ctx, Uri uri) {
        String name = uri.getLastPathSegment();
        if (name == null) return null;
        File f = new File(captureDir(ctx), new File(name).getName());
        return f;
    }

    @Override
    public boolean onCreate() {
        return true;
    }

    @Override
    public Cursor query(Uri uri, String[] projection, String selection, String[] selectionArgs, String sortOrder) {
        String[] cols = projection == null ? new String[]{OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE}
                : projection;
        MatrixCursor c = new MatrixCursor(cols, 1);
        String[] seg = uri.getPathSegments().toArray(new String[0]);
        if (seg.length < 2) return c;
        Object[] row = new Object[cols.length];
        if ("a".equals(seg[0])) {
            Message m = App.get(getContext()).db.getMessageByAttachment(seg[1]);
            if (m == null) return c;
            for (int i = 0; i < cols.length; i++) {
                if (OpenableColumns.DISPLAY_NAME.equals(cols[i])) row[i] = m.attachmentName;
                else if (OpenableColumns.SIZE.equals(cols[i])) row[i] = m.attachmentSize;
            }
        } else if ("capture".equals(seg[0])) {
            File f = captureFile(getContext(), uri);
            for (int i = 0; i < cols.length; i++) {
                if (OpenableColumns.DISPLAY_NAME.equals(cols[i])) row[i] = seg[1];
                else if (OpenableColumns.SIZE.equals(cols[i])) row[i] = f == null ? 0 : f.length();
            }
        } else if ("cast".equals(seg[0])) {
            File f = castFile(getContext(), seg);
            if (f == null) return c;
            for (int i = 0; i < cols.length; i++) {
                if (OpenableColumns.DISPLAY_NAME.equals(cols[i])) row[i] = seg[2];
                else if (OpenableColumns.SIZE.equals(cols[i])) row[i] = f.length();
            }
        } else if ("apk".equals(seg[0])) {
            File f = new File(apkShareDir(getContext()), new File(seg[1]).getName());
            for (int i = 0; i < cols.length; i++) {
                if (OpenableColumns.DISPLAY_NAME.equals(cols[i])) row[i] = f.getName();
                else if (OpenableColumns.SIZE.equals(cols[i])) row[i] = f.length();
            }
        }
        c.addRow(row);
        return c;
    }

    @Override
    public String getType(Uri uri) {
        String[] seg = uri.getPathSegments().toArray(new String[0]);
        if (seg.length >= 2 && "a".equals(seg[0])) {
            Message m = App.get(getContext()).db.getMessageByAttachment(seg[1]);
            if (m != null && m.attachmentMime != null) return m.attachmentMime;
            return "application/octet-stream";
        }
        if (seg.length >= 2 && "capture".equals(seg[0])) return "image/jpeg";
        if (seg.length == 3 && "cast".equals(seg[0])) return AttachmentStore.mimeFromName(seg[2]);
        if (seg.length >= 2 && "apk".equals(seg[0])) {
            return "application/vnd.android.package-archive";
        }
        return null;
    }

    @Override
    public ParcelFileDescriptor openFile(Uri uri, String mode) throws FileNotFoundException {
        String[] seg = uri.getPathSegments().toArray(new String[0]);
        if (seg.length < 2) throw new FileNotFoundException("bad uri");
        File file;
        boolean writable = false;
        if ("a".equals(seg[0])) {
            if (!seg[1].matches("[0-9a-f]{32}")) throw new FileNotFoundException("bad id");
            file = AttachmentStore.fileFor(getContext(), seg[1]);
        } else if ("capture".equals(seg[0])) {
            writable = true;
            file = captureFile(getContext(), uri);
        } else if ("cast".equals(seg[0])) {
            file = castFile(getContext(), seg);
        } else if ("apk".equals(seg[0])) {
            file = new File(apkShareDir(getContext()), new File(seg[1]).getName());
        } else {
            throw new FileNotFoundException("bad path");
        }
        if (file == null) throw new FileNotFoundException("no file");
        if (!writable && !("r".equals(mode))) {
            // Přílohy jsou jen pro čtení.
            mode = "r";
        }
        int flags = ParcelFileDescriptor.parseMode(mode);
        return ParcelFileDescriptor.open(file, flags);
    }

    @Override
    public Uri insert(Uri uri, ContentValues values) {
        return null;
    }

    @Override
    public int delete(Uri uri, String selection, String[] selectionArgs) {
        String[] seg = uri.getPathSegments().toArray(new String[0]);
        if (seg.length >= 2 && "capture".equals(seg[0])) {
            File f = captureFile(getContext(), uri);
            return f != null && f.delete() ? 1 : 0;
        }
        return 0;
    }

    @Override
    public int update(Uri uri, ContentValues values, String selection, String[] selectionArgs) {
        return 0;
    }
}
