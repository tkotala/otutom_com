package com.otutom.notes.ui;

import android.view.MotionEvent;
import android.view.View;
import android.widget.ScrollView;
import android.widget.TextView;

/** Text vysoký nejvýš daný počet řádků, delší se posouvá; posun si nevezme okolní obsah. */
public final class LinesView extends ScrollView {
    private final TextView text;
    private final int lines;

    public LinesView(TextView text, int lines) {
        super(text.getContext());
        this.text = text;
        this.lines = lines;
        setScrollbarFadingEnabled(false);
        addView(text, new LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT));
    }

    @Override protected void onMeasure(int w, int h) {
        super.onMeasure(w, View.MeasureSpec.makeMeasureSpec(0, View.MeasureSpec.UNSPECIFIED));
        if (text.getLayout() == null || text.getLineCount() <= lines) return;
        setMeasuredDimension(getMeasuredWidth(), text.getPaddingTop() + text.getLayout().getLineBottom(lines - 1));
    }

    @Override public boolean dispatchTouchEvent(MotionEvent e) {
        if (e.getActionMasked() == MotionEvent.ACTION_DOWN && text.getHeight() > getHeight()) getParent().requestDisallowInterceptTouchEvent(true);
        return super.dispatchTouchEvent(e);
    }
}
