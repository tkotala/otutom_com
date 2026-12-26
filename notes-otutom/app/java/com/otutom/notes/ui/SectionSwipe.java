package com.otutom.notes.ui;

import android.content.Context;
import android.view.MotionEvent;
import android.view.VelocityTracker;
import android.view.View;
import android.view.ViewConfiguration;
import android.view.ViewGroup;
import android.widget.LinearLayout;

/**
 * Obsah doplňku se záložkami nahoře (0.9.42): přejetí doleva otevře další sekci, doprava předchozí, bez smyčky.
 * Na první sekci patří přejetí doprava bočnímu menu; vodorovně posuvný prvek pod prstem má přednost.
 */
public final class SectionSwipe extends LinearLayout {
    public interface Sections {
        /** Jde v daném směru (1 = další, -1 = předchozí) přejít? */
        boolean has(int direction);

        void go(int direction);
    }

    private final Sections sections;
    private VelocityTracker velocity;
    private float startX, startY;
    private boolean candidate;
    /** Směr rozpoznaného gesta, 0 = gesto neběží. */
    private int direction;

    public SectionSwipe(Context c, Sections sections) {
        super(c);
        this.sections = sections;
        setOrientation(VERTICAL);
    }

    boolean hasPrevious() { return sections.has(-1); }

    @Override
    public boolean dispatchTouchEvent(MotionEvent e) {
        switch (e.getActionMasked()) {
            case MotionEvent.ACTION_DOWN:
                direction = 0;
                candidate = true;
                startX = e.getX();
                startY = e.getY();
                recycle();
                velocity = VelocityTracker.obtain();
                velocity.addMovement(e);
                break;
            case MotionEvent.ACTION_MOVE: {
                if (velocity != null) velocity.addMovement(e);
                if (direction != 0) return true;
                if (!candidate) break;
                float dx = e.getX() - startX, dy = e.getY() - startY;
                int slop = ViewConfiguration.get(getContext()).getScaledTouchSlop();
                // Podržení prstu označuje text, svislý pohyb posouvá obsah.
                boolean held = e.getEventTime() - e.getDownTime() > ViewConfiguration.getLongPressTimeout();
                boolean horizontal = Math.abs(dx) > slop * 1.5f && Math.abs(dx) > Math.abs(dy) * 1.5f;
                if (horizontal && !held) {
                    int d = dx < 0 ? 1 : -1;
                    candidate = false;
                    // Na kraji se nic nestane, ale řádek pod prstem to nesmí vzít jako klepnutí.
                    if (!sections.has(d) && !sections.has(-d) || scrolls(this, e.getRawX(), e.getRawY(), d)) break;
                    direction = d;
                    MotionEvent cancel = MotionEvent.obtain(e);
                    cancel.setAction(MotionEvent.ACTION_CANCEL);
                    super.dispatchTouchEvent(cancel);
                    cancel.recycle();
                    return true;
                }
                if (held || Math.abs(dy) > slop) candidate = false;
                break;
            }
            case MotionEvent.ACTION_UP:
            case MotionEvent.ACTION_CANCEL: {
                int d = direction;
                float vx = 0f;
                if (d != 0 && velocity != null) {
                    velocity.addMovement(e);
                    velocity.computeCurrentVelocity(1000);
                    vx = velocity.getXVelocity();
                }
                float way = (startX - e.getX()) * d;
                direction = 0;
                candidate = false;
                recycle();
                if (d == 0) break;
                float fling = ViewConfiguration.get(getContext()).getScaledMinimumFlingVelocity() * 4f;
                // Vrácení prstu zpět gesto zruší.
                if (e.getActionMasked() == MotionEvent.ACTION_UP && way > 0 && -vx * d > -fling
                        && (way > Ui.dp(getContext(), 56) || -vx * d > fling) && sections.has(d)) sections.go(d);
                return true;
            }
            default:
                candidate = false;
                if (direction != 0) return true;
        }
        return super.dispatchTouchEvent(e);
    }

    @Override
    protected void onDetachedFromWindow() {
        recycle();
        super.onDetachedFromWindow();
    }

    private void recycle() {
        if (velocity != null) velocity.recycle();
        velocity = null;
    }

    /** Je pod prstem prvek, který se tím směrem sám posouvá (široká tabulka, řada štítků)? */
    private static boolean scrolls(View v, float x, float y, int direction) {
        if (v.getVisibility() != VISIBLE) return false;
        int[] at = new int[2];
        v.getLocationOnScreen(at);
        if (x < at[0] || y < at[1] || x >= at[0] + v.getWidth() || y >= at[1] + v.getHeight()) return false;
        if (v.canScrollHorizontally(direction)) return true;
        if (v instanceof ViewGroup) {
            ViewGroup g = (ViewGroup) v;
            for (int i = 0; i < g.getChildCount(); i++) if (scrolls(g.getChildAt(i), x, y, direction)) return true;
        }
        return false;
    }
}
