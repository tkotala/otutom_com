package com.otutom.notes;

import android.app.Activity;
import android.content.Context;
import android.content.Intent;
import android.graphics.Bitmap;
import android.graphics.Matrix;
import android.graphics.RectF;
import android.os.Bundle;
import android.view.GestureDetector;
import android.view.Gravity;
import android.view.MotionEvent;
import android.view.ScaleGestureDetector;
import android.view.View;
import android.view.ViewGroup;
import android.widget.FrameLayout;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.TextView;

import java.util.ArrayList;
import java.util.List;

import com.otutom.notes.media.AttachmentStore;
import com.otutom.notes.ui.SideMenu;
import com.otutom.notes.ui.Ui;

/**
 * Prohlížeč obrázků z chatu nebo poznámky: přiblížení dvěma prsty a dvojitým
 * klepnutím, posun, přejetí / šipky na předchozí a další, Sdílet a Stáhnout.
 */
public final class ImageViewerActivity extends Activity {
    private SideMenu sideMenu;

    @Override
    public boolean dispatchTouchEvent(MotionEvent ev) {
        return sideMenu == null ? super.dispatchTouchEvent(ev) : sideMenu.touch(ev, super::dispatchTouchEvent);
    }

    @Override
    public boolean dispatchKeyEvent(android.view.KeyEvent e) {
        return sideMenu != null && sideMenu.key(e) || super.dispatchKeyEvent(e);
    }

    private static final String EXTRA_IDS = "ids";
    private static final String EXTRA_NAMES = "names";
    private static final String EXTRA_MIMES = "mimes";
    private static final String EXTRA_INDEX = "index";

    public static final class Item {
        public final String id, name, mime;

        public Item(String id, String name, String mime) {
            this.id = id;
            this.name = name;
            this.mime = mime;
        }
    }

    public static void open(Context ctx, List<Item> items, int index) {
        if (items == null || items.isEmpty()) return;
        ArrayList<String> ids = new ArrayList<>(), names = new ArrayList<>(), mimes = new ArrayList<>();
        for (Item it : items) {
            ids.add(it.id);
            names.add(it.name == null ? "" : it.name);
            mimes.add(it.mime == null ? "image/*" : it.mime);
        }
        ctx.startActivity(new Intent(ctx, ImageViewerActivity.class)
                .putStringArrayListExtra(EXTRA_IDS, ids)
                .putStringArrayListExtra(EXTRA_NAMES, names)
                .putStringArrayListExtra(EXTRA_MIMES, mimes)
                .putExtra(EXTRA_INDEX, Math.max(0, Math.min(index, items.size() - 1))));
    }

    private ArrayList<String> ids, names, mimes;
    private int index;
    private ZoomView image;
    private TextView counter;
    private View prev, next;

    @Override
    protected void attachBaseContext(Context base) { super.attachBaseContext(new LangContext(base)); }

    @Override
    public void onContentChanged() {
        super.onContentChanged();
        com.otutom.notes.ui.Ui.fitBars(getWindow());
    }

    @Override
    protected void onCreate(Bundle state) {
        super.onCreate(state);
        Intent it = getIntent();
        ids = it.getStringArrayListExtra(EXTRA_IDS);
        names = it.getStringArrayListExtra(EXTRA_NAMES);
        mimes = it.getStringArrayListExtra(EXTRA_MIMES);
        if (ids == null || ids.isEmpty()) {
            finish();
            return;
        }
        index = state != null ? state.getInt(EXTRA_INDEX) : it.getIntExtra(EXTRA_INDEX, 0);

        FrameLayout root = new FrameLayout(this);
        root.setBackgroundColor(0xFF000000);
        image = new ZoomView(this);
        root.addView(image, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));

        LinearLayout top = Ui.linear(this, LinearLayout.HORIZONTAL);
        top.setGravity(Gravity.CENTER_VERTICAL);
        top.setBackgroundColor(0x88000000);
        top.setPadding(Ui.dp(this, 4), Ui.statusBar(this) + Ui.dp(this, 4), Ui.dp(this, 4), Ui.dp(this, 4));
        top.addView(Ui.iconButton(this, R.drawable.ic_back, getString(R.string.back), Ui.WHITE, 48,
                v -> finish()));
        counter = Ui.text(this, "", 16, Ui.WHITE, true);
        top.addView(counter, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        top.addView(Ui.iconButton(this, R.drawable.ic_share, getString(R.string.share), Ui.WHITE, 48,
                v -> AttachmentStore.share(this, ids.get(index), names.get(index), mimes.get(index))));
        top.addView(Ui.iconButton(this, R.drawable.ic_download, getString(R.string.download), Ui.WHITE, 48,
                v -> AttachmentStore.saveToDownloads(this, ids.get(index), names.get(index), mimes.get(index))));
        root.addView(top, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT, Gravity.TOP));

        prev = arrow(R.drawable.ic_back, v -> go(-1));
        next = arrow(R.drawable.ic_chevron, v -> go(1));
        root.addView(prev, new FrameLayout.LayoutParams(Ui.dp(this, 52), Ui.dp(this, 52),
                Gravity.START | Gravity.CENTER_VERTICAL));
        root.addView(next, new FrameLayout.LayoutParams(Ui.dp(this, 52), Ui.dp(this, 52),
                Gravity.END | Gravity.CENTER_VERTICAL));
        FrameLayout box = new FrameLayout(this);
        sideMenu = SideMenu.wrap(this, box, root, null, Runnable::run);
        sideMenu.allowRail(false);
        setContentView(box);
        show();
    }

    private View arrow(int icon, View.OnClickListener click) {
        View b = Ui.iconButton(this, icon, "", Ui.WHITE, 52, click);
        b.setBackground(Ui.round(0x66000000, Ui.dp(this, 26)));
        return b;
    }

    @Override
    protected void onSaveInstanceState(Bundle out) {
        super.onSaveInstanceState(out);
        out.putInt(EXTRA_INDEX, index);
    }

    private void go(int delta) {
        int n = index + delta;
        if (n < 0 || n >= ids.size()) return;
        index = n;
        show();
    }

    private void show() {
        Bitmap b = AttachmentStore.thumbnail(this, ids.get(index), 2048);
        image.setBitmap(b);
        counter.setText(ids.size() > 1 ? (index + 1) + " / " + ids.size()
                : (names.get(index) == null ? "" : names.get(index)));
        prev.setVisibility(index > 0 ? View.VISIBLE : View.GONE);
        next.setVisibility(index < ids.size() - 1 ? View.VISIBLE : View.GONE);
        if (b == null) Ui.toast(this, getString(R.string.attachment_missing));
    }

    /** Obrázek s přiblížením (1×–5×), posunem a přejetím na další/předchozí. */
    private final class ZoomView extends ImageView implements SideMenu.Swipeable {
        private final Matrix base = new Matrix();
        private final Matrix m = new Matrix();
        private float scale = 1f;
        private Bitmap bmp;
        private final ScaleGestureDetector scaler;
        private final GestureDetector gestures;

        ZoomView(Context c) {
            super(c);
            setScaleType(ScaleType.MATRIX);
            scaler = new ScaleGestureDetector(c, new ScaleGestureDetector.SimpleOnScaleGestureListener() {
                @Override
                public boolean onScale(ScaleGestureDetector d) {
                    zoomBy(d.getScaleFactor(), d.getFocusX(), d.getFocusY());
                    return true;
                }
            });
            gestures = new GestureDetector(c, new GestureDetector.SimpleOnGestureListener() {
                @Override
                public boolean onDoubleTap(MotionEvent e) {
                    if (scale > 1.05f) reset();
                    else zoomBy(2.5f, e.getX(), e.getY());
                    return true;
                }

                @Override
                public boolean onScroll(MotionEvent e1, MotionEvent e2, float dx, float dy) {
                    if (scale <= 1.01f) return false;
                    m.postTranslate(-dx, -dy);
                    clamp();
                    return true;
                }

                @Override
                public boolean onFling(MotionEvent e1, MotionEvent e2, float vx, float vy) {
                    if (scale > 1.01f || e1 == null) return false;
                    float dx = e2.getX() - e1.getX();
                    if (Math.abs(dx) > Ui.dp(getContext(), 60) && Math.abs(vx) > Math.abs(vy)) {
                        go(dx < 0 ? 1 : -1);
                        return true;
                    }
                    return false;
                }
            });
        }

        /** Přiblížený obrázek se tažením posouvá, menu jde vytáhnout jen od okraje. */
        @Override
        public boolean canScrollHorizontally(int direction) { return scale > 1.01f; }

        void setBitmap(Bitmap b) {
            bmp = b;
            setImageBitmap(b);
            post(this::reset);
        }

        void reset() {
            if (bmp == null || getWidth() == 0) return;
            float s = Math.min((float) getWidth() / bmp.getWidth(), (float) getHeight() / bmp.getHeight());
            base.reset();
            base.postScale(s, s);
            base.postTranslate((getWidth() - bmp.getWidth() * s) / 2f, (getHeight() - bmp.getHeight() * s) / 2f);
            m.set(base);
            scale = 1f;
            setImageMatrix(m);
        }

        void zoomBy(float f, float x, float y) {
            float ns = Math.max(1f, Math.min(5f, scale * f));
            f = ns / scale;
            scale = ns;
            m.postScale(f, f, x, y);
            clamp();
        }

        void clamp() {
            if (bmp == null) return;
            RectF r = new RectF(0, 0, bmp.getWidth(), bmp.getHeight());
            m.mapRect(r);
            float dx = 0, dy = 0;
            if (r.width() <= getWidth()) dx = (getWidth() - r.width()) / 2f - r.left;
            else if (r.left > 0) dx = -r.left;
            else if (r.right < getWidth()) dx = getWidth() - r.right;
            if (r.height() <= getHeight()) dy = (getHeight() - r.height()) / 2f - r.top;
            else if (r.top > 0) dy = -r.top;
            else if (r.bottom < getHeight()) dy = getHeight() - r.bottom;
            m.postTranslate(dx, dy);
            setImageMatrix(m);
        }

        @Override
        protected void onSizeChanged(int w, int h, int ow, int oh) {
            super.onSizeChanged(w, h, ow, oh);
            reset();
        }

        @Override
        public boolean onTouchEvent(MotionEvent e) {
            scaler.onTouchEvent(e);
            gestures.onTouchEvent(e);
            return true;
        }
    }
}
