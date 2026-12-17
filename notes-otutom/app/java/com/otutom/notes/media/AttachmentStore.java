package com.otutom.notes.media;

import android.content.Context;
import android.content.Intent;
import android.database.Cursor;
import android.graphics.Bitmap;
import android.graphics.BitmapFactory;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.ImageDecoder;
import android.graphics.Matrix;
import android.graphics.Paint;
import android.graphics.Rect;
import android.media.ExifInterface;
import android.net.Uri;
import android.provider.OpenableColumns;
import android.util.Log;
import android.util.LruCache;
import android.webkit.MimeTypeMap;

import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.InputStream;
import java.io.OutputStream;
import java.util.Locale;

import com.otutom.notes.core.Crypto;
import com.otutom.notes.core.Protocol;

/** Přílohy: nastavitelný strop (výchozí 1 MB), obrázky se zmenší do stropu pro obrázky. */
public final class AttachmentStore {
    private static final String TAG = "VatraAttachments";
    private static final LruCache<String, Bitmap> thumbs = new LruCache<String, Bitmap>(8 * 1024 * 1024) {
        @Override
        protected int sizeOf(String key, Bitmap value) {
            return value.getByteCount();
        }
    };

    public static final class TooLargeException extends Exception {
        /** Velikost souboru (nebo kolik se stihlo přečíst), 0 = neznámá. */
        public final long size;
        /** Limit z Nastavení, který soubor překročil; 0 = technický strop. */
        public final long limit;
        public TooLargeException() { this(0, 0); }
        public TooLargeException(long size, long limit) {
            super("too large");
            this.size = size;
            this.limit = limit;
        }
        /** Překročen jen limit z Nastavení – uživatel smí poslat i tak. */
        public boolean canOverride() { return limit > 0; }
    }

    public static final class UnsupportedImageException extends Exception {
        public UnsupportedImageException() { super("unsupported image"); }
    }

    private AttachmentStore() {}

    public static File attachmentsDir(Context ctx) {
        File d = new File(ctx.getFilesDir(), "attachments");
        if (!d.exists()) d.mkdirs();
        return d;
    }

    public static File fileFor(Context ctx, String attachmentId) {
        return new File(attachmentsDir(ctx), attachmentId);
    }

    public static boolean exists(Context ctx, String attachmentId) {
        return attachmentId != null && fileFor(ctx, attachmentId).isFile();
    }

    public static File moveIntoPlace(Context ctx, String attachmentId, File temp) throws Exception {
        File dst = fileFor(ctx, attachmentId);
        if (dst.exists()) dst.delete();
        if (!temp.renameTo(dst)) {
            copy(temp, dst);
            temp.delete();
        }
        return dst;
    }

    public static PreparedAttachment prepare(Context ctx, Uri uri) throws Exception {
        return prepare(ctx, uri, false);
    }

    /** force = uživatel potvrdil „Odeslat i tak?“: limit z Nastavení se pro soubor neuplatní. */
    public static PreparedAttachment prepare(Context ctx, Uri uri, boolean force) throws Exception {
        String name = queryName(ctx, uri);
        String mime = ctx.getContentResolver().getType(uri);
        if (mime == null || mime.isEmpty()) mime = mimeFromName(name);
        long declared = querySize(ctx, uri);
        boolean image = isImage(mime, name);
        com.otutom.notes.Prefs prefs = new com.otutom.notes.Prefs(ctx);
        long limit = image ? prefs.imageLimit() : prefs.fileLimit();
        boolean checkLimit = !image && !force;
        if (declared > limit && checkLimit) throw new TooLargeException(declared, limit);
        if (declared > Protocol.MAX_ATTACHMENT) throw new TooLargeException(declared, 0);

        File tmp = File.createTempFile("vatra-", ".tmp", ctx.getCacheDir());
        long copied = 0;
        try (InputStream in = ctx.getContentResolver().openInputStream(uri)) {
            if (in == null) throw new Exception("input stream");
            try (OutputStream out = new FileOutputStream(tmp)) {
                byte[] buf = new byte[32 * 1024];
                int n;
                while ((n = in.read(buf)) > 0) {
                    copied += n;
                    if (copied > Protocol.MAX_ATTACHMENT) throw new TooLargeException(copied, 0);
                    if (copied > limit && checkLimit) {
                        throw new TooLargeException(Math.max(declared, copied), limit);
                    }
                    out.write(buf, 0, n);
                }
            }
        } catch (TooLargeException e) {
            tmp.delete();
            throw e;
        } catch (Exception e) {
            tmp.delete();
            throw e;
        }
        if (copied == 0) {
            tmp.delete();
            throw new Exception("empty attachment");
        }
        if (copied <= limit || !image) {
            return new PreparedAttachment(tmp, sanitizeName(name), mime, copied);
        }
        try {
            PreparedAttachment p = compressImage(ctx, tmp, name, limit);
            tmp.delete();
            return p;
        } catch (Exception e) {
            tmp.delete();
            throw e;
        }
    }

    private static PreparedAttachment compressImage(Context ctx, File src, String name,
                                                     long limit) throws Exception {
        BitmapFactory.Options bounds = new BitmapFactory.Options();
        bounds.inJustDecodeBounds = true;
        BitmapFactory.decodeFile(src.getAbsolutePath(), bounds);
        if (bounds.outWidth <= 0 || bounds.outHeight <= 0) {
            // Zkusit ImageDecoder (HEIC apod.) na API 28+.
            if (android.os.Build.VERSION.SDK_INT >= 28) {
                try {
                    ImageDecoder.Source source = ImageDecoder.createSource(src);
                    Bitmap full = ImageDecoder.decodeBitmap(source, (decoder, info, s) -> {
                        decoder.setAllocator(ImageDecoder.ALLOCATOR_SOFTWARE);
                        int w = info.getSize().getWidth();
                        int h = info.getSize().getHeight();
                        int max = maxDimension();
                        float scale = Math.min(1f, Math.min((float) max / w, (float) max / h));
                        decoder.setTargetSize(Math.max(1, Math.round(w * scale)),
                                Math.max(1, Math.round(h * scale)));
                    });
                    Bitmap oriented = orient(full, src);
                    return saveJpeg(ctx, oriented, name, limit);
                } catch (Throwable t) {
                    throw new UnsupportedImageException();
                }
            }
            throw new UnsupportedImageException();
        }
        int maxDim = maxDimension();
        int sample = 1;
        while (bounds.outWidth / sample > maxDim || bounds.outHeight / sample > maxDim) sample *= 2;
        BitmapFactory.Options opt = new BitmapFactory.Options();
        opt.inSampleSize = sample;
        opt.inPreferredConfig = Bitmap.Config.ARGB_8888;
        Bitmap bmp;
        try {
            bmp = BitmapFactory.decodeFile(src.getAbsolutePath(), opt);
        } catch (OutOfMemoryError e) {
            bmp = null;
        }
        if (bmp == null) throw new UnsupportedImageException();
        bmp = orient(bmp, src);
        return saveJpeg(ctx, bmp, name, limit);
    }

    private static int maxDimension() {
        long mem = Runtime.getRuntime().maxMemory();
        if (mem < 96L * 1024 * 1024) return 1800;
        if (mem < 192L * 1024 * 1024) return 2200;
        return 2600;
    }

    private static Bitmap orient(Bitmap bmp, File src) {
        int orientation = ExifInterface.ORIENTATION_NORMAL;
        try {
            ExifInterface exif = new ExifInterface(src.getAbsolutePath());
            orientation = exif.getAttributeInt(ExifInterface.TAG_ORIENTATION,
                    ExifInterface.ORIENTATION_NORMAL);
        } catch (Throwable ignored) {
        }
        Matrix m = new Matrix();
        switch (orientation) {
            case ExifInterface.ORIENTATION_ROTATE_90: m.postRotate(90); break;
            case ExifInterface.ORIENTATION_ROTATE_180: m.postRotate(180); break;
            case ExifInterface.ORIENTATION_ROTATE_270: m.postRotate(270); break;
            case ExifInterface.ORIENTATION_FLIP_HORIZONTAL: m.postScale(-1, 1); break;
            case ExifInterface.ORIENTATION_FLIP_VERTICAL: m.postScale(1, -1); break;
            case ExifInterface.ORIENTATION_TRANSPOSE: m.postRotate(90); m.postScale(-1, 1); break;
            case ExifInterface.ORIENTATION_TRANSVERSE: m.postRotate(270); m.postScale(-1, 1); break;
            default: return bmp;
        }
        try {
            Bitmap out = Bitmap.createBitmap(bmp, 0, 0, bmp.getWidth(), bmp.getHeight(), m, true);
            if (out != bmp) bmp.recycle();
            return out;
        } catch (Throwable t) {
            return bmp;
        }
    }

    private static PreparedAttachment saveJpeg(Context ctx, Bitmap src, String name, long limit) throws Exception {
        byte[] best = null;
        float bestScale = 0f;
        // Binární hledání největšího měřítka, které se vejde do nastaveného stropu při kvalitě 88.
        float lo = 0.02f, hi = 1.0f;
        for (int i = 0; i < 10; i++) {
            float mid = (lo + hi) / 2f;
            byte[] data = encodeScaled(src, mid, 88);
            if (data != null && data.length <= limit) {
                if (best == null || mid > bestScale) {
                    best = data;
                    bestScale = mid;
                }
                lo = mid;
            } else {
                hi = mid;
            }
        }
        if (best == null) {
            // Velmi velký šum; zkusit menší.
            for (float s = 0.05f; s > 0.005f; s *= 0.5f) {
                byte[] data = encodeScaled(src, s, 80);
                if (data != null && data.length <= limit) {
                    best = data;
                    bestScale = s;
                    break;
                }
            }
        }
        if (best == null) {
            src.recycle();
            throw new UnsupportedImageException();
        }
        // Zkusit vyšší kvalitu při stejném rozměru.
        int[] qualities = {95, 92, 90, 88};
        for (int q : qualities) {
            byte[] data = encodeScaled(src, bestScale, q);
            if (data != null && data.length <= limit) {
                best = data;
                break;
            }
        }
        src.recycle();
        File out = File.createTempFile("vatra-img-", ".jpg", ctx.getCacheDir());
        try (FileOutputStream fos = new FileOutputStream(out)) {
            fos.write(best);
        }
        String base = name == null ? "foto" : name;
        int dot = base.lastIndexOf('.');
        if (dot > 0) base = base.substring(0, dot);
        base = sanitizeName(base);
        if (base.isEmpty()) base = "foto";
        return new PreparedAttachment(out, base + ".jpg", "image/jpeg", best.length);
    }

    private static byte[] encodeScaled(Bitmap src, float scale, int quality) {
        int w = Math.max(1, Math.round(src.getWidth() * scale));
        int h = Math.max(1, Math.round(src.getHeight() * scale));
        if ((long) w * h > 12_000_000L) return null;
        Bitmap out = null;
        try {
            out = Bitmap.createBitmap(w, h, Bitmap.Config.ARGB_8888);
            Canvas c = new Canvas(out);
            c.drawColor(Color.WHITE);
            Paint p = new Paint(Paint.FILTER_BITMAP_FLAG | Paint.DITHER_FLAG);
            c.drawBitmap(src, null, new Rect(0, 0, w, h), p);
            ByteArrayOutputStream bos = new ByteArrayOutputStream(Math.max(8192, w * h / 4));
            if (!out.compress(Bitmap.CompressFormat.JPEG, quality, bos)) return null;
            return bos.toByteArray();
        } catch (Throwable t) {
            return null;
        } finally {
            if (out != null) out.recycle();
        }
    }

    public static Bitmap thumbnail(Context ctx, String attachmentId, int maxPx) {
        if (attachmentId == null) return null;
        String key = attachmentId + ":" + maxPx;
        Bitmap cached = thumbs.get(key);
        if (cached != null && !cached.isRecycled()) return cached;
        File f = fileFor(ctx, attachmentId);
        if (!f.isFile()) return null;
        BitmapFactory.Options o = new BitmapFactory.Options();
        o.inJustDecodeBounds = true;
        BitmapFactory.decodeFile(f.getAbsolutePath(), o);
        if (o.outWidth <= 0 || o.outHeight <= 0) return null;
        int sample = 1;
        while (o.outWidth / (sample * 2) >= maxPx && o.outHeight / (sample * 2) >= maxPx) sample *= 2;
        BitmapFactory.Options d = new BitmapFactory.Options();
        d.inSampleSize = sample;
        Bitmap b = BitmapFactory.decodeFile(f.getAbsolutePath(), d);
        if (b == null) return null;
        b = orient(b, f);
        float scale = Math.min(1f, (float) maxPx / Math.max(b.getWidth(), b.getHeight()));
        if (scale < 1f) {
            Bitmap scaled = Bitmap.createScaledBitmap(b, Math.max(1, Math.round(b.getWidth() * scale)),
                    Math.max(1, Math.round(b.getHeight() * scale)), true);
            if (scaled != b) b.recycle();
            b = scaled;
        }
        thumbs.put(key, b);
        return b;
    }

    public static void open(Context ctx, com.otutom.notes.data.Message m) {
        if (m == null || !m.hasAttachment()) return;
        File f = fileFor(ctx, m.attachmentId);
        if (!f.isFile()) {
            com.otutom.notes.Bus.toast(ctx.getString(com.otutom.notes.R.string.attachment_missing));
            return;
        }
        Uri uri = AttachmentProvider.uriFor(m.attachmentId);
        Intent i = new Intent(Intent.ACTION_VIEW);
        i.setDataAndType(uri, m.attachmentMime == null ? "*/*" : m.attachmentMime);
        i.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION | Intent.FLAG_ACTIVITY_NEW_TASK);
        try {
            ctx.startActivity(i);
        } catch (Throwable t) {
            com.otutom.notes.Bus.toast(ctx.getString(com.otutom.notes.R.string.no_app_for_file));
        }
    }

    /** Sdílet přílohu do jiné aplikace. */
    public static void share(Context ctx, String attachmentId, String name, String mime) {
        if (!exists(ctx, attachmentId)) {
            com.otutom.notes.Bus.toast(ctx.getString(com.otutom.notes.R.string.attachment_missing));
            return;
        }
        Intent i = new Intent(Intent.ACTION_SEND);
        i.setType(mime == null || mime.isEmpty() ? "*/*" : mime);
        i.putExtra(Intent.EXTRA_STREAM, AttachmentProvider.uriFor(attachmentId));
        i.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
        Intent chooser = Intent.createChooser(i, ctx.getString(com.otutom.notes.R.string.share));
        chooser.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
        try {
            ctx.startActivity(chooser);
        } catch (Throwable t) {
            com.otutom.notes.Bus.toast(ctx.getString(com.otutom.notes.R.string.no_app_for_file));
        }
    }

    /** Stáhnout: kopie do Stažené/NotesOtuTom (obrázky do Obrázky/NotesOtuTom). */
    public static void saveToDownloads(Context ctx, String attachmentId, String name, String mime) {
        saveToDownloads(ctx, fileFor(ctx, attachmentId), name, mime);
    }

    public static void saveToDownloads(Context ctx, File f, String name, String mime) {
        if (!f.isFile()) {
            com.otutom.notes.Bus.toast(ctx.getString(com.otutom.notes.R.string.attachment_missing));
            return;
        }
        String file = sanitizeName(name == null || name.isEmpty() ? f.getName() : name);
        String type = mime == null || mime.isEmpty() ? mimeFromName(file) : mime;
        boolean image = isImage(type, file);
        try {
            if (android.os.Build.VERSION.SDK_INT >= 29) {
                android.content.ContentValues v = new android.content.ContentValues();
                v.put(android.provider.MediaStore.MediaColumns.DISPLAY_NAME, file);
                v.put(android.provider.MediaStore.MediaColumns.MIME_TYPE, type);
                v.put(android.provider.MediaStore.MediaColumns.RELATIVE_PATH,
                        (image ? android.os.Environment.DIRECTORY_PICTURES
                                : android.os.Environment.DIRECTORY_DOWNLOADS) + "/Notes OtuTom");
                Uri coll = image ? android.provider.MediaStore.Images.Media.getContentUri("external_primary")
                        : android.provider.MediaStore.Downloads.getContentUri("external_primary");
                Uri out = ctx.getContentResolver().insert(coll, v);
                if (out == null) throw new IllegalStateException("insert");
                try (java.io.InputStream in = new java.io.FileInputStream(f);
                     java.io.OutputStream os = ctx.getContentResolver().openOutputStream(out)) {
                    if (os == null) throw new IllegalStateException("stream");
                    byte[] buf = new byte[64 * 1024];
                    int n;
                    while ((n = in.read(buf)) > 0) os.write(buf, 0, n);
                }
            } else {
                File dir = new File(android.os.Environment.getExternalStoragePublicDirectory(
                        image ? android.os.Environment.DIRECTORY_PICTURES
                                : android.os.Environment.DIRECTORY_DOWNLOADS), "Notes OtuTom");
                if (!dir.isDirectory() && !dir.mkdirs()) throw new IllegalStateException("dir");
                File dst = new File(dir, file);
                try (java.io.InputStream in = new java.io.FileInputStream(f);
                     java.io.OutputStream os = new java.io.FileOutputStream(dst)) {
                    byte[] buf = new byte[64 * 1024];
                    int n;
                    while ((n = in.read(buf)) > 0) os.write(buf, 0, n);
                }
            }
            com.otutom.notes.Bus.toast(ctx.getString(image ? com.otutom.notes.R.string.saved_to_pictures
                    : com.otutom.notes.R.string.saved_to_downloads));
        } catch (Throwable t) {
            com.otutom.notes.Bus.toast(ctx.getString(com.otutom.notes.R.string.save_failed));
        }
    }

    public static String queryName(Context ctx, Uri uri) {
        String name = null;
        try (Cursor c = ctx.getContentResolver().query(uri, null, null, null, null)) {
            if (c != null && c.moveToFirst()) {
                int idx = c.getColumnIndex(OpenableColumns.DISPLAY_NAME);
                if (idx >= 0) name = c.getString(idx);
            }
        } catch (Throwable ignored) {
        }
        if (name == null || name.trim().isEmpty()) {
            String last = uri.getLastPathSegment();
            name = last == null ? "soubor" : last;
        }
        return sanitizeName(name);
    }

    public static long querySize(Context ctx, Uri uri) {
        try (Cursor c = ctx.getContentResolver().query(uri, null, null, null, null)) {
            if (c != null && c.moveToFirst()) {
                int idx = c.getColumnIndex(OpenableColumns.SIZE);
                if (idx >= 0 && !c.isNull(idx)) return c.getLong(idx);
            }
        } catch (Throwable ignored) {
        }
        return -1;
    }

    public static String mimeFromName(String name) {
        if (name == null) return "application/octet-stream";
        int dot = name.lastIndexOf('.');
        if (dot < 0) return "application/octet-stream";
        String ext = name.substring(dot + 1).toLowerCase(Locale.ROOT);
        String m = MimeTypeMap.getSingleton().getMimeTypeFromExtension(ext);
        return m == null ? "application/octet-stream" : m;
    }

    public static boolean isImage(String mime, String name) {
        if (mime != null && mime.toLowerCase(Locale.ROOT).startsWith("image/")) return true;
        if (name == null) return false;
        String n = name.toLowerCase(Locale.ROOT);
        return n.endsWith(".jpg") || n.endsWith(".jpeg") || n.endsWith(".png") || n.endsWith(".gif")
                || n.endsWith(".webp") || n.endsWith(".bmp") || n.endsWith(".heic")
                || n.endsWith(".heif") || n.endsWith(".avif");
    }

    public static String sanitizeName(String name) {
        if (name == null) return "soubor";
        name = name.replace('/', '_').replace('\\', '_').replace('\n', ' ').replace('\r', ' ');
        name = name.trim();
        if (name.isEmpty()) name = "soubor";
        if (name.length() > 200) {
            String ext = "";
            int dot = name.lastIndexOf('.');
            if (dot > 0 && name.length() - dot < 12) ext = name.substring(dot);
            name = name.substring(0, Math.min(190, name.length())) + ext;
        }
        return name;
    }

    public static String humanSize(long bytes) {
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024 * 1024) return String.format(Locale.ROOT, "%.1f kB", bytes / 1024.0);
        return String.format(Locale.ROOT, "%.1f MB", bytes / (1024.0 * 1024.0));
    }

    public static long dirSize(File dir) {
        if (dir == null || !dir.exists()) return 0;
        if (dir.isFile()) return dir.length();
        long total = 0;
        File[] files = dir.listFiles();
        if (files != null) for (File f : files) total += dirSize(f);
        return total;
    }

    private static void copy(File src, File dst) throws Exception {
        try (FileInputStream in = new FileInputStream(src); FileOutputStream out = new FileOutputStream(dst)) {
            byte[] b = new byte[32 * 1024];
            int n;
            while ((n = in.read(b)) > 0) out.write(b, 0, n);
        }
    }
}
