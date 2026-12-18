package com.otutom.notes.ui;

import android.graphics.Canvas;
import android.graphics.ColorFilter;
import android.graphics.Matrix;
import android.graphics.Paint;
import android.graphics.Path;
import android.graphics.PixelFormat;
import android.graphics.Rect;
import android.graphics.drawable.Drawable;

import com.otutom.notes.plugin.SvgIcon;

/** Vlastní ikona doplňku (SvgIcon) jako Drawable; barvu dává setColorFilter jako u vestavěných ikon. */
public final class SvgDrawable extends Drawable {
    private final SvgIcon icon;
    private final Path path = new Path(), scaled = new Path();
    private final Paint paint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Matrix matrix = new Matrix();

    private SvgDrawable(SvgIcon icon) {
        this.icon = icon;
        paint.setColor(0xFFFFFFFF);
        paint.setStyle(Paint.Style.FILL);
    }

    /** null = cestu nejde nakreslit, použije se obecná ikona. */
    public static SvgDrawable of(SvgIcon icon) {
        if (icon == null) return null;
        SvgDrawable d = new SvgDrawable(icon);
        try {
            for (String p : icon.paths) {
                Path one = new Path();
                SvgIcon.trace(p, new SvgIcon.Sink() {
                    public void moveTo(float x, float y) { one.moveTo(x, y); }
                    public void lineTo(float x, float y) { one.lineTo(x, y); }
                    public void cubicTo(float a, float b, float c, float e, float x, float y) { one.cubicTo(a, b, c, e, x, y); }
                    public void quadTo(float a, float b, float x, float y) { one.quadTo(a, b, x, y); }
                    public void close() { one.close(); }
                });
                d.path.addPath(one);
            }
        } catch (IllegalArgumentException e) {
            return null;
        }
        if (icon.evenOdd) d.path.setFillType(Path.FillType.EVEN_ODD);
        return d;
    }

    @Override
    protected void onBoundsChange(Rect b) {
        float s = Math.min(b.width() / icon.width, b.height() / icon.height);
        matrix.setTranslate(-icon.x, -icon.y);
        matrix.postScale(s, s);
        matrix.postTranslate(b.left + (b.width() - icon.width * s) / 2f, b.top + (b.height() - icon.height * s) / 2f);
        path.transform(matrix, scaled);
    }

    @Override
    public void draw(Canvas c) {
        c.drawPath(scaled, paint);
    }

    @Override
    public void setAlpha(int alpha) {
        paint.setAlpha(alpha);
        invalidateSelf();
    }

    @Override
    public void setColorFilter(ColorFilter cf) {
        paint.setColorFilter(cf);
        invalidateSelf();
    }

    @Override
    public int getOpacity() {
        return PixelFormat.TRANSLUCENT;
    }
}
