package com.otutom.notes;

import android.Manifest;
import android.app.Activity;
import android.content.Context;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.graphics.ImageFormat;
import android.graphics.SurfaceTexture;
import android.graphics.drawable.GradientDrawable;
import android.hardware.camera2.CameraAccessException;
import android.hardware.camera2.CameraCaptureSession;
import android.hardware.camera2.CameraCharacteristics;
import android.hardware.camera2.CameraDevice;
import android.hardware.camera2.CameraManager;
import android.hardware.camera2.CaptureRequest;
import android.hardware.camera2.params.StreamConfigurationMap;
import android.media.Image;
import android.media.ImageReader;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.HandlerThread;
import android.os.VibrationEffect;
import android.os.Vibrator;
import android.util.DisplayMetrics;
import android.util.Size;
import android.view.Gravity;
import android.view.MotionEvent;
import android.view.Surface;
import android.view.TextureView;
import android.view.ViewGroup;
import android.widget.FrameLayout;
import android.widget.ImageButton;
import android.widget.TextView;

import com.google.zxing.BarcodeFormat;
import com.google.zxing.BinaryBitmap;
import com.google.zxing.DecodeHintType;
import com.google.zxing.MultiFormatReader;
import com.google.zxing.PlanarYUVLuminanceSource;
import com.google.zxing.Result;
import com.google.zxing.common.HybridBinarizer;
import com.otutom.notes.ui.SideMenu;
import com.otutom.notes.ui.Ui;

import java.nio.ByteBuffer;
import java.util.Arrays;
import java.util.Collections;
import java.util.EnumMap;
import java.util.Map;
import java.util.concurrent.atomic.AtomicBoolean;

/**
 * Živé skenování QR (od 0.9.3): náhled kamery (Camera2) se průběžně dekóduje přes ZXing,
 * bez fotky a potvrzování. Jakmile se kód přečte, krátce zavibruje a vrátí ho v EXTRA_QR.
 * Bez AndroidX a ML Kit – jen Camera2 + ImageReader (YUV) + zxing-core.
 */
public final class QrScanActivity extends Activity {
    private SideMenu sideMenu;

    @Override
    public boolean dispatchTouchEvent(MotionEvent ev) {
        return sideMenu == null ? super.dispatchTouchEvent(ev) : sideMenu.touch(ev, super::dispatchTouchEvent);
    }

    @Override
    public boolean dispatchKeyEvent(android.view.KeyEvent e) {
        return sideMenu != null && sideMenu.key(e) || super.dispatchKeyEvent(e);
    }

    public static final String EXTRA_QR = "qr";
    private static final int REQ_PERMISSION = 4101;

    private TextureView texture;
    private HandlerThread thread;
    private Handler bg;
    private CameraDevice camera;
    private CameraCaptureSession session;
    private ImageReader reader;
    private Size size;
    private final AtomicBoolean decoding = new AtomicBoolean(false);
    private volatile boolean done;
    private final MultiFormatReader zxing = new MultiFormatReader();

    @Override
    protected void attachBaseContext(Context base) { super.attachBaseContext(new LangContext(base)); }

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        Map<DecodeHintType, Object> hints = new EnumMap<>(DecodeHintType.class);
        hints.put(DecodeHintType.POSSIBLE_FORMATS, Collections.singletonList(BarcodeFormat.QR_CODE));
        zxing.setHints(hints);

        FrameLayout root = new FrameLayout(this);
        root.setBackgroundColor(0xFF000000);
        texture = new TextureView(this);
        root.addView(texture, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT, Gravity.CENTER));

        // Rámeček, kam namířit kód.
        android.view.View frame = new android.view.View(this);
        GradientDrawable g = new GradientDrawable();
        g.setStroke(Ui.dp(this, 3), 0xFFFFFFFF);
        g.setCornerRadius(Ui.dp(this, 18));
        frame.setBackground(g);
        int side = Ui.dp(this, 250);
        root.addView(frame, new FrameLayout.LayoutParams(side, side, Gravity.CENTER));

        TextView hint = new TextView(this);
        hint.setText(R.string.qr_scan_live_hint);
        hint.setTextColor(0xFFFFFFFF);
        hint.setTextSize(16);
        hint.setGravity(Gravity.CENTER);
        hint.setBackground(Ui.round(0x99000000, Ui.dp(this, 14)));
        hint.setPadding(Ui.dp(this, 16), Ui.dp(this, 10), Ui.dp(this, 16), Ui.dp(this, 10));
        FrameLayout.LayoutParams hlp = new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT,
                Gravity.BOTTOM | Gravity.CENTER_HORIZONTAL);
        hlp.bottomMargin = Ui.dp(this, 48);
        root.addView(hint, hlp);

        ImageButton close = new ImageButton(this);
        close.setImageResource(R.drawable.ic_back);
        close.setColorFilter(0xFFFFFFFF);
        close.setContentDescription(getString(R.string.cancel));
        close.setBackground(Ui.round(0x66000000, Ui.dp(this, 24)));
        close.setOnClickListener(v -> finish());
        FrameLayout.LayoutParams clp = new FrameLayout.LayoutParams(Ui.dp(this, 48), Ui.dp(this, 48),
                Gravity.TOP | Gravity.START);
        clp.topMargin = Ui.dp(this, 36);
        clp.leftMargin = Ui.dp(this, 12);
        root.addView(close, clp);
        FrameLayout box = new FrameLayout(this);
        sideMenu = SideMenu.wrap(this, box, root, null, Runnable::run);
        sideMenu.allowRail(false);
        setContentView(box);
    }

    @Override
    protected void onResume() {
        super.onResume();
        if (checkSelfPermission(Manifest.permission.CAMERA) != PackageManager.PERMISSION_GRANTED) {
            requestPermissions(new String[]{Manifest.permission.CAMERA}, REQ_PERMISSION);
            return;
        }
        start();
    }

    @Override
    protected void onPause() {
        stop();
        super.onPause();
    }

    @Override
    public void onRequestPermissionsResult(int requestCode, String[] permissions, int[] results) {
        super.onRequestPermissionsResult(requestCode, permissions, results);
        if (requestCode != REQ_PERMISSION) return;
        if (results.length == 0 || results[0] != PackageManager.PERMISSION_GRANTED) {
            Ui.toast(this, getString(R.string.camera_permission_needed));
            finish();
        }
        // Při udělení pokračuje onResume().
    }

    private void start() {
        if (thread != null) return;
        thread = new HandlerThread("notesotutom-qr");
        thread.start();
        bg = new Handler(thread.getLooper());
        if (texture.isAvailable()) {
            openCamera();
        } else {
            texture.setSurfaceTextureListener(new TextureView.SurfaceTextureListener() {
                @Override public void onSurfaceTextureAvailable(SurfaceTexture s, int w, int h) { openCamera(); }
                @Override public void onSurfaceTextureSizeChanged(SurfaceTexture s, int w, int h) {}
                @Override public boolean onSurfaceTextureDestroyed(SurfaceTexture s) { return true; }
                @Override public void onSurfaceTextureUpdated(SurfaceTexture s) {}
            });
        }
    }

    private void stop() {
        try {
            if (session != null) session.close();
        } catch (Throwable ignored) {
        }
        session = null;
        try {
            if (camera != null) camera.close();
        } catch (Throwable ignored) {
        }
        camera = null;
        try {
            if (reader != null) reader.close();
        } catch (Throwable ignored) {
        }
        reader = null;
        if (thread != null) thread.quitSafely();
        thread = null;
        bg = null;
    }

    private void openCamera() {
        if (thread == null || camera != null) return;
        CameraManager cm = (CameraManager) getSystemService(Context.CAMERA_SERVICE);
        try {
            String id = null;
            for (String c : cm.getCameraIdList()) {
                Integer facing = cm.getCameraCharacteristics(c).get(CameraCharacteristics.LENS_FACING);
                if (facing != null && facing == CameraCharacteristics.LENS_FACING_BACK) {
                    id = c;
                    break;
                }
                if (id == null) id = c;
            }
            if (id == null) {
                fail();
                return;
            }
            CameraCharacteristics ch = cm.getCameraCharacteristics(id);
            StreamConfigurationMap map = ch.get(CameraCharacteristics.SCALER_STREAM_CONFIGURATION_MAP);
            size = pickSize(map == null ? null : map.getOutputSizes(ImageFormat.YUV_420_888));
            fitPreview(ch);
            reader = ImageReader.newInstance(size.getWidth(), size.getHeight(), ImageFormat.YUV_420_888, 2);
            reader.setOnImageAvailableListener(this::onFrame, bg);
            if (checkSelfPermission(Manifest.permission.CAMERA) != PackageManager.PERMISSION_GRANTED) return;
            cm.openCamera(id, new CameraDevice.StateCallback() {
                @Override
                public void onOpened(CameraDevice c) {
                    camera = c;
                    startSession();
                }

                @Override
                public void onDisconnected(CameraDevice c) {
                    c.close();
                    camera = null;
                }

                @Override
                public void onError(CameraDevice c, int error) {
                    c.close();
                    camera = null;
                    runOnUiThread(QrScanActivity.this::fail);
                }
            }, bg);
        } catch (Throwable t) {
            LogStore.warn("QrScan", "kamera nejde otevřít", t);
            fail();
        }
    }

    /** Náhled ~1280×720 stačí na QR a dekóduje se rychle. */
    private static Size pickSize(Size[] sizes) {
        if (sizes == null || sizes.length == 0) return new Size(1280, 720);
        Size best = sizes[0];
        long target = 1280L * 720L;
        for (Size s : sizes) {
            if (s.getWidth() > 1920) continue;
            long d = Math.abs((long) s.getWidth() * s.getHeight() - target);
            long bd = Math.abs((long) best.getWidth() * best.getHeight() - target);
            if (best.getWidth() > 1920 || d < bd) best = s;
        }
        return best;
    }

    /** Náhled bez deformace: TextureView zvětšíme na poměr stran kamery (oříznutí na střed). */
    private void fitPreview(CameraCharacteristics ch) {
        runOnUiThread(() -> {
            DisplayMetrics dm = getResources().getDisplayMetrics();
            Integer sensor = ch.get(CameraCharacteristics.SENSOR_ORIENTATION);
            boolean swap = sensor != null && (sensor == 90 || sensor == 270)
                    && dm.heightPixels > dm.widthPixels;
            float pw = swap ? size.getHeight() : size.getWidth();
            float ph = swap ? size.getWidth() : size.getHeight();
            float scale = Math.max(dm.widthPixels / pw, dm.heightPixels / ph);
            FrameLayout.LayoutParams lp = new FrameLayout.LayoutParams(
                    Math.round(pw * scale), Math.round(ph * scale), Gravity.CENTER);
            texture.setLayoutParams(lp);
        });
    }

    private void startSession() {
        try {
            SurfaceTexture st = texture.getSurfaceTexture();
            if (st == null || camera == null || reader == null) return;
            st.setDefaultBufferSize(size.getWidth(), size.getHeight());
            Surface preview = new Surface(st);
            Surface frames = reader.getSurface();
            CaptureRequest.Builder rb = camera.createCaptureRequest(CameraDevice.TEMPLATE_PREVIEW);
            rb.addTarget(preview);
            rb.addTarget(frames);
            rb.set(CaptureRequest.CONTROL_AF_MODE, CaptureRequest.CONTROL_AF_MODE_CONTINUOUS_PICTURE);
            camera.createCaptureSession(Arrays.asList(preview, frames), new CameraCaptureSession.StateCallback() {
                @Override
                public void onConfigured(CameraCaptureSession s) {
                    session = s;
                    try {
                        s.setRepeatingRequest(rb.build(), null, bg);
                    } catch (CameraAccessException | IllegalStateException e) {
                        LogStore.warn("QrScan", "náhled nejde spustit", e);
                    }
                }

                @Override
                public void onConfigureFailed(CameraCaptureSession s) {
                    runOnUiThread(QrScanActivity.this::fail);
                }
            }, bg);
        } catch (Throwable t) {
            LogStore.warn("QrScan", "relace kamery", t);
            fail();
        }
    }

    /** Snímek z kamery: jas (rovina Y) → ZXing. Když se ještě dekóduje předchozí, snímek se zahodí. */
    private void onFrame(ImageReader r) {
        Image img = null;
        try {
            img = r.acquireLatestImage();
            if (img == null || done || !decoding.compareAndSet(false, true)) return;
            int w = img.getWidth(), h = img.getHeight();
            Image.Plane y = img.getPlanes()[0];
            ByteBuffer buf = y.getBuffer();
            int rowStride = y.getRowStride();
            byte[] data = new byte[w * h];
            if (rowStride == w) {
                buf.get(data, 0, Math.min(data.length, buf.remaining()));
            } else {
                for (int row = 0; row < h; row++) {
                    buf.position(row * rowStride);
                    buf.get(data, row * w, Math.min(w, buf.remaining()));
                }
            }
            img.close();
            img = null;
            String text = decode(data, w, h);
            if (text != null && !done) {
                done = true;
                runOnUiThread(() -> deliver(text));
            }
        } catch (Throwable ignored) {
        } finally {
            if (img != null) img.close();
            decoding.set(false);
        }
    }

    private String decode(byte[] data, int w, int h) {
        try {
            PlanarYUVLuminanceSource src = new PlanarYUVLuminanceSource(data, w, h, 0, 0, w, h, false);
            Result res = zxing.decodeWithState(new BinaryBitmap(new HybridBinarizer(src)));
            return res == null ? null : res.getText();
        } catch (Throwable notFound) {
            return null;
        } finally {
            zxing.reset();
        }
    }

    private void deliver(String text) {
        try {
            Vibrator v = (Vibrator) getSystemService(Context.VIBRATOR_SERVICE);
            if (v != null) {
                if (Build.VERSION.SDK_INT >= 26) v.vibrate(VibrationEffect.createOneShot(60, 120));
                else v.vibrate(60);
            }
        } catch (Throwable ignored) {
        }
        setResult(RESULT_OK, new Intent().putExtra(EXTRA_QR, text));
        finish();
    }

    private void fail() {
        if (isFinishing()) return;
        Ui.toast(this, getString(R.string.camera_unavailable));
        finish();
    }
}
