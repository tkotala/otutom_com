package com.otutom.notes.ui;

import android.content.Context;
import android.text.Layout;
import android.text.Spanned;
import android.view.HapticFeedbackConstants;
import android.view.MotionEvent;
import android.view.ViewConfiguration;
import android.widget.EditText;

/**
 * EditText, který pozná dlouhý stisk na vloženém obrázku nebo souboru
 * a klepnutí na zaškrtávací políčko úkolu.
 */
public final class NoteEditText extends EditText {
    public interface ObjectListener {
        void onObject(NoteMarkup.NoteObject object);
    }

    public interface TaskListener {
        /** @param offset pozice značky úkolu v textu */
        void onTaskToggle(int offset);
    }

    private ObjectListener listener;
    private TaskListener taskListener;
    private int downTask = -1;
    private float downX;
    private float downY;

    public NoteEditText(Context context) {
        super(context);
        // Bez toho EditText bere odkaz z motivu (ve tmavém vzhledu tmavě modrý, špatně čitelný).
        setLinkTextColor(Ui.LINK);
        setHighlightColor(0x5582C8FF);
    }

    public void setObjectListener(ObjectListener l) {
        listener = l;
    }

    public void setTaskListener(TaskListener l) {
        taskListener = l;
    }

    /** Pozice značky úkolu, jehož políčko je pod prstem, jinak -1. */
    private int taskAt(float x, float y) {
        Layout layout = getLayout();
        CharSequence text = getText();
        if (layout == null || text == null || text.length() == 0) return -1;
        int vy = (int) (y - getTotalPaddingTop() + getScrollY());
        int line = layout.getLineForVertical(vy);
        if (vy < layout.getLineTop(line) || vy > layout.getLineBottom(line)) return -1;
        int start = layout.getLineStart(line);
        if (!NoteMarkup.isTaskStart(text, start)) return -1;
        float left = layout.getPrimaryHorizontal(start) + getTotalPaddingLeft() - getScrollX();
        float width = getTextSize() * 1.3f;
        float slack = getResources().getDisplayMetrics().density * 12;
        if (x < left - slack || x > left + width + slack) return -1;
        return start;
    }

    @Override
    public boolean performLongClick() {
        CharSequence text = getText();
        if (text instanceof Spanned) {
            int offset = getOffsetForPosition(downX, downY);
            NoteMarkup.NoteObject obj = NoteMarkup.findObject((Spanned) text, offset);
            if (obj != null) {
                performHapticFeedback(HapticFeedbackConstants.LONG_PRESS);
                if (listener != null) listener.onObject(obj);
                return true;
            }
        }
        return super.performLongClick();
    }

    @Override
    public boolean onTouchEvent(MotionEvent event) {
        int action = event.getActionMasked();
        if (action == MotionEvent.ACTION_DOWN) {
            downX = event.getX();
            downY = event.getY();
            downTask = taskListener == null ? -1 : taskAt(downX, downY);
            // Klepnutí na políčko jen přepne úkol – kurzor ani klávesnice se nehnou.
            if (downTask >= 0) return true;
        } else if (downTask >= 0) {
            if (action == MotionEvent.ACTION_UP) {
                int pos = downTask;
                downTask = -1;
                if (taskAt(event.getX(), event.getY()) == pos) {
                    performHapticFeedback(HapticFeedbackConstants.VIRTUAL_KEY);
                    taskListener.onTaskToggle(pos);
                }
                return true;
            }
            if (action == MotionEvent.ACTION_CANCEL) {
                downTask = -1;
                return true;
            }
            int slop = ViewConfiguration.get(getContext()).getScaledTouchSlop();
            if (Math.abs(event.getX() - downX) > slop || Math.abs(event.getY() - downY) > slop) {
                downTask = -2; // pohyb mimo políčko: zbytek gesta jen spolknout
            }
            return true;
        } else if (downTask == -2) {
            if (action == MotionEvent.ACTION_UP || action == MotionEvent.ACTION_CANCEL) downTask = -1;
            return true;
        }
        return super.onTouchEvent(event);
    }
}
