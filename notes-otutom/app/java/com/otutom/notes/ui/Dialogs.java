package com.otutom.notes.ui;

import android.app.Activity;
import android.app.Dialog;
import android.content.Context;
import android.content.DialogInterface;
import android.content.res.ColorStateList;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.ColorDrawable;
import android.text.InputType;
import android.util.DisplayMetrics;
import android.util.TypedValue;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.view.Window;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.CompoundButton;
import android.widget.EditText;
import android.widget.FrameLayout;
import android.widget.LinearLayout;
import android.widget.ProgressBar;
import android.widget.RadioButton;
import android.widget.ScrollView;
import android.widget.TextView;

import com.otutom.notes.R;

import java.util.ArrayList;
import java.util.List;

/**
 * Jednotné dialogy ve stylu aplikace (karta se zaoblením, paleta Ui, zelené tlačítko).
 * {@link Builder} napodobuje rozhraní android.app.AlertDialog.Builder, aby se volání dala
 * převést beze změny logiky; {@link Box} je běžný Dialog (dismiss, posluchače, getButton).
 */
public final class Dialogs {
    public interface TextCallback {
        void onText(String text);
    }

    public interface ConfirmCallback {
        void onConfirm();
    }

    public static final int BUTTON_POSITIVE = DialogInterface.BUTTON_POSITIVE;
    public static final int BUTTON_NEGATIVE = DialogInterface.BUTTON_NEGATIVE;
    public static final int BUTTON_NEUTRAL = DialogInterface.BUTTON_NEUTRAL;

    private Dialogs() {}

    // ------------------------------------------------------------------ Box

    /** Tlačítka vedle sebe; když se nevejdou (dlouhý text, velké písmo), jdou pod sebe a žádné se neuřízne. */
    private static final class ButtonBar extends LinearLayout {
        ButtonBar(Context c) {
            super(c);
            setGravity(Gravity.CENTER_VERTICAL);
        }

        @Override protected void onMeasure(int width, int height) {
            int need = getPaddingLeft() + getPaddingRight(), any = MeasureSpec.makeMeasureSpec(0, MeasureSpec.UNSPECIFIED);
            for (int i = 0; i < getChildCount(); i++) {
                View v = getChildAt(i);
                if (!(v instanceof Button)) continue;
                v.measure(any, any);
                need += v.getMeasuredWidth() + ((LayoutParams) v.getLayoutParams()).leftMargin;
            }
            boolean column = MeasureSpec.getMode(width) != MeasureSpec.UNSPECIFIED && need > MeasureSpec.getSize(width);
            setOrientation(column ? VERTICAL : HORIZONTAL);
            setGravity(column ? Gravity.END : Gravity.CENTER_VERTICAL);
            for (int i = 0; i < getChildCount(); i++) if (!(getChildAt(i) instanceof Button)) getChildAt(i).setVisibility(column ? GONE : VISIBLE);
            super.onMeasure(width, height);
        }
    }

    /** Dialog aplikace. Vzniká přes {@link Builder}. */
    public static final class Box extends Dialog {
        private final Button[] buttons = new Button[3]; // pozitivní, negativní, neutrální

        Box(Context c) {
            super(c);
            requestWindowFeature(Window.FEATURE_NO_TITLE);
        }

        /** Stejně jako AlertDialog.getButton: BUTTON_POSITIVE / NEGATIVE / NEUTRAL. */
        public Button getButton(int which) {
            int i = slot(which);
            return i < 0 ? null : buttons[i];
        }

        static int slot(int which) {
            if (which == BUTTON_POSITIVE) return 0;
            if (which == BUTTON_NEGATIVE) return 1;
            if (which == BUTTON_NEUTRAL) return 2;
            return -1;
        }

        @Override
        protected void onStart() {
            super.onStart();
            Window w = getWindow();
            if (w == null) return;
            DisplayMetrics dm = getContext().getResources().getDisplayMetrics();
            int max = Ui.dp(getContext(), 440);
            int width = Math.min(dm.widthPixels - Ui.dp(getContext(), 32), max);
            w.setLayout(width, ViewGroup.LayoutParams.WRAP_CONTENT);
        }
    }

    /** Kořen karty – výšku omezí na 85 % obrazovky, obsah (seznam/text) se pak posouvá. */
    private static final class Card extends LinearLayout {
        Card(Context c) {
            super(c);
            setOrientation(VERTICAL);
        }

        @Override
        protected void onMeasure(int widthSpec, int heightSpec) {
            int maxH = (int) (getResources().getDisplayMetrics().heightPixels * 0.85f);
            int size = MeasureSpec.getSize(heightSpec);
            if (MeasureSpec.getMode(heightSpec) == MeasureSpec.UNSPECIFIED || size > maxH) {
                heightSpec = MeasureSpec.makeMeasureSpec(maxH, MeasureSpec.AT_MOST);
            }
            super.onMeasure(widthSpec, heightSpec);
        }
    }

    // -------------------------------------------------------------- Builder

    /** Náhrada za AlertDialog.Builder se stejnými názvy metod. */
    public static final class Builder {
        private final Context c;
        private CharSequence title;
        private View customTitle;
        private CharSequence message;
        private View view;
        private CharSequence[] items;
        private DialogInterface.OnClickListener itemsListener;
        private int choiceMode; // 0 nic, 1 jeden, 2 více
        private int checkedItem = -1;
        private boolean[] checkedItems;
        private DialogInterface.OnMultiChoiceClickListener multiListener;
        private final CharSequence[] btnText = new CharSequence[3];
        private final DialogInterface.OnClickListener[] btnListener = new DialogInterface.OnClickListener[3];
        private boolean cancelable = true;
        private boolean danger;
        private DialogInterface.OnDismissListener dismissListener;
        private DialogInterface.OnCancelListener cancelListener;

        public Builder(Context c) {
            this.c = c;
        }

        public Context getContext() { return c; }

        public Builder setTitle(CharSequence t) { title = t; return this; }
        public Builder setTitle(int res) { return setTitle(c.getString(res)); }
        public Builder setCustomTitle(View v) { customTitle = v; return this; }
        public Builder setMessage(CharSequence m) { message = m; return this; }
        public Builder setMessage(int res) { return setMessage(c.getString(res)); }
        public Builder setView(View v) { view = v; return this; }
        public Builder setCancelable(boolean b) { cancelable = b; return this; }
        /** Hlavní tlačítko červeně – pro smazání, odebrání a jiné nevratné akce. */
        public Builder setDanger(boolean b) { danger = b; return this; }
        public Builder setOnDismissListener(DialogInterface.OnDismissListener l) { dismissListener = l; return this; }
        public Builder setOnCancelListener(DialogInterface.OnCancelListener l) { cancelListener = l; return this; }

        public Builder setItems(CharSequence[] list, DialogInterface.OnClickListener l) {
            items = list; itemsListener = l; choiceMode = 0; return this;
        }
        public Builder setItems(int arrayRes, DialogInterface.OnClickListener l) {
            return setItems(c.getResources().getTextArray(arrayRes), l);
        }
        public Builder setSingleChoiceItems(CharSequence[] list, int checked, DialogInterface.OnClickListener l) {
            items = list; checkedItem = checked; itemsListener = l; choiceMode = 1; return this;
        }
        public Builder setMultiChoiceItems(CharSequence[] list, boolean[] checked,
                                           DialogInterface.OnMultiChoiceClickListener l) {
            items = list; checkedItems = checked; multiListener = l; choiceMode = 2; return this;
        }

        public Builder setPositiveButton(CharSequence t, DialogInterface.OnClickListener l) { return button(0, t, l); }
        public Builder setPositiveButton(int res, DialogInterface.OnClickListener l) { return button(0, c.getString(res), l); }
        public Builder setNegativeButton(CharSequence t, DialogInterface.OnClickListener l) { return button(1, t, l); }
        public Builder setNegativeButton(int res, DialogInterface.OnClickListener l) { return button(1, c.getString(res), l); }
        public Builder setNeutralButton(CharSequence t, DialogInterface.OnClickListener l) { return button(2, t, l); }
        public Builder setNeutralButton(int res, DialogInterface.OnClickListener l) { return button(2, c.getString(res), l); }

        private Builder button(int i, CharSequence t, DialogInterface.OnClickListener l) {
            btnText[i] = t; btnListener[i] = l; return this;
        }

        public Box show() {
            Box b = create();
            b.show();
            return b;
        }

        public Box create() {
            final Box d = new Box(c);
            Window w = d.getWindow();
            if (w != null) w.setBackgroundDrawable(new ColorDrawable(Color.TRANSPARENT));

            Card card = new Card(c);
            card.setBackground(Ui.round(Ui.CARD, Ui.dp(c, 22)));
            card.setClipToOutline(true);

            // Nadpis
            if (customTitle != null) {
                detach(customTitle);
                card.addView(customTitle, new LinearLayout.LayoutParams(
                        ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));
            } else if (title != null && title.length() > 0) {
                TextView t = Ui.text(c, title, 19, Ui.TEXT, true);
                t.setPadding(Ui.dp(c, 24), Ui.dp(c, 22), Ui.dp(c, 24), Ui.dp(c, 6));
                card.addView(t);
            }
            boolean hasHead = card.getChildCount() > 0;

            // Tělo: zpráva + seznam (posouvá se), nebo vlastní view
            LinearLayout.LayoutParams bodyLp = new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
            if (message != null || items != null) {
                ScrollView sv = new ScrollView(c);
                LinearLayout inner = Ui.linear(c, LinearLayout.VERTICAL);
                inner.setPadding(0, hasHead ? 0 : Ui.dp(c, 12), 0, Ui.dp(c, 4));
                if (message != null) {
                    TextView m = Ui.text(c, message, 16, Ui.TEXT, false);
                    m.setLineSpacing(Ui.dp(c, 3), 1f);
                    m.setPadding(Ui.dp(c, 24), Ui.dp(c, hasHead ? 6 : 10), Ui.dp(c, 24), Ui.dp(c, 10));
                    inner.addView(m);
                }
                if (items != null) addItems(d, inner);
                sv.addView(inner);
                card.addView(sv, bodyLp);
            }
            if (view != null) {
                detach(view);
                FrameLayout holder = new FrameLayout(c);
                holder.setPadding(0, hasHead ? 0 : Ui.dp(c, 12), 0, 0);
                holder.addView(view, new FrameLayout.LayoutParams(
                        ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));
                card.addView(holder, message != null || items != null
                        ? new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT,
                        ViewGroup.LayoutParams.WRAP_CONTENT) : bodyLp);
            }

            // Tlačítka: neutrální vlevo, zrušit a potvrdit vpravo (jako v Androidu)
            if (btnText[0] != null || btnText[1] != null || btnText[2] != null) {
                LinearLayout bar = new ButtonBar(c);
                bar.setPadding(Ui.dp(c, 16), Ui.dp(c, 10), Ui.dp(c, 16), Ui.dp(c, 16));
                if (btnText[2] != null) bar.addView(makeButton(d, 2));
                bar.addView(new View(c), new LinearLayout.LayoutParams(0, 1, 1f));
                if (btnText[1] != null) bar.addView(makeButton(d, 1));
                if (btnText[0] != null) {
                    Button p = makeButton(d, 0);
                    if (btnText[1] != null) {
                        ((LinearLayout.LayoutParams) p.getLayoutParams()).leftMargin = Ui.dp(c, 8);
                    }
                    bar.addView(p);
                }
                card.addView(bar);
            } else {
                card.addView(Ui.space(c, items != null && choiceMode == 0 ? 8 : 16));
            }

            d.setContentView(card);
            d.setCancelable(cancelable);
            if (dismissListener != null) d.setOnDismissListener(dismissListener);
            if (cancelListener != null) d.setOnCancelListener(cancelListener);
            return d;
        }

        private Button makeButton(Box d, int i) {
            boolean primary = i == 0;
            Button b = new Button(c);
            b.setText(btnText[i]);
            b.setAllCaps(false);
            b.setTextSize(TypedValue.COMPLEX_UNIT_SP, 16);
            b.setTypeface(Typeface.DEFAULT_BOLD);
            b.setStateListAnimator(null);
            b.setMinWidth(0);
            b.setMinimumWidth(0);
            b.setMinHeight(Ui.dp(c, 42));
            b.setMinimumHeight(Ui.dp(c, 42));
            b.setPadding(Ui.dp(c, 18), 0, Ui.dp(c, 18), 0);
            if (primary) {
                b.setTextColor(Ui.WHITE);
                b.setBackground(Ui.round(danger ? Ui.DANGER : Ui.GREEN, Ui.dp(c, 21)));
            } else {
                b.setTextColor(Ui.GREEN_DARK);
                b.setBackground(Ui.round(Color.TRANSPARENT, Ui.dp(c, 21)));
                b.setForeground(Ui.selectableRow(c));
            }
            final int which = i == 0 ? BUTTON_POSITIVE : i == 1 ? BUTTON_NEGATIVE : BUTTON_NEUTRAL;
            final DialogInterface.OnClickListener l = btnListener[i];
            b.setOnClickListener(v -> {
                if (l != null) l.onClick(d, which);
                d.dismiss();
            });
            b.setLayoutParams(new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.WRAP_CONTENT, Ui.dp(c, 42)));
            d.buttons[i] = b;
            return b;
        }

        private void addItems(Box d, LinearLayout inner) {
            final List<CompoundButton> marks = new ArrayList<>();
            ColorStateList tint = new ColorStateList(
                    new int[][]{{android.R.attr.state_checked}, {}},
                    new int[]{Ui.GREEN, Ui.TEXT2});
            for (int i = 0; i < items.length; i++) {
                final int idx = i;
                LinearLayout row = Ui.linear(c, LinearLayout.HORIZONTAL);
                row.setGravity(Gravity.CENTER_VERTICAL);
                row.setMinimumHeight(Ui.dp(c, 48));
                row.setPadding(Ui.dp(c, choiceMode == 0 ? 24 : 16), Ui.dp(c, 4),
                        Ui.dp(c, 24), Ui.dp(c, 4));
                row.setBackground(Ui.selectableRow(c));
                CompoundButton mark = null;
                if (choiceMode == 1) {
                    mark = new RadioButton(c);
                    mark.setChecked(idx == checkedItem);
                } else if (choiceMode == 2) {
                    mark = new CheckBox(c);
                    mark.setChecked(checkedItems != null && idx < checkedItems.length && checkedItems[idx]);
                }
                if (mark != null) {
                    mark.setButtonTintList(tint);
                    mark.setClickable(false);
                    mark.setFocusable(false);
                    mark.setBackground(null);
                    row.addView(mark, new LinearLayout.LayoutParams(
                            ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT));
                    marks.add(mark);
                }
                TextView t = Ui.text(c, items[i], 16, Ui.TEXT, false);
                t.setPadding(mark != null ? Ui.dp(c, 8) : 0, Ui.dp(c, 6), 0, Ui.dp(c, 6));
                row.addView(t, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
                final CompoundButton m = mark;
                row.setOnClickListener(v -> {
                    if (choiceMode == 0) {
                        if (itemsListener != null) itemsListener.onClick(d, idx);
                        d.dismiss();
                    } else if (choiceMode == 1) {
                        for (CompoundButton other : marks) other.setChecked(other == m);
                        if (itemsListener != null) itemsListener.onClick(d, idx);
                    } else {
                        boolean on = !m.isChecked();
                        m.setChecked(on);
                        if (checkedItems != null && idx < checkedItems.length) checkedItems[idx] = on;
                        if (multiListener != null) multiListener.onClick(d, idx, on);
                    }
                });
                inner.addView(row);
            }
        }

        private static void detach(View v) {
            if (v.getParent() instanceof ViewGroup) ((ViewGroup) v.getParent()).removeView(v);
        }
    }

    // ------------------------------------------------------ hotové dialogy

    /** Nezrušitelný dialog „pracuji…“ se zeleným kolečkem; zavřít přes dismiss(). */
    public static Box progress(Activity a, String message) {
        LinearLayout row = Ui.linear(a, LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.setPadding(Ui.dp(a, 24), Ui.dp(a, 12), Ui.dp(a, 24), Ui.dp(a, 4));
        ProgressBar pb = new ProgressBar(a);
        pb.setIndeterminateTintList(ColorStateList.valueOf(Ui.GREEN));
        row.addView(pb, new LinearLayout.LayoutParams(Ui.dp(a, 36), Ui.dp(a, 36)));
        TextView t = Ui.text(a, message, 16, Ui.TEXT, false);
        t.setPadding(Ui.dp(a, 16), 0, 0, 0);
        row.addView(t);
        return new Builder(a).setView(row).setCancelable(false).show();
    }

    public static void prompt(Activity a, String title, String hint, String initial,
                              boolean multiline, boolean number, TextCallback cb) {
        EditText e = Ui.input(a, hint, number ? InputType.TYPE_CLASS_NUMBER
                : (multiline ? InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_FLAG_MULTI_LINE
                : InputType.TYPE_CLASS_TEXT));
        if (initial != null) {
            e.setText(initial);
            e.setSelection(e.getText().length());
        }
        if (multiline) {
            e.setMinLines(2);
            e.setMaxLines(5);
            e.setSingleLine(false);
        }
        FrameLayout wrap = new FrameLayout(a);
        int pad = Ui.dp(a, 24);
        wrap.setPadding(pad, Ui.dp(a, 8), pad, 0);
        wrap.addView(e, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT,
                ViewGroup.LayoutParams.WRAP_CONTENT));
        new Builder(a)
                .setTitle(title)
                .setView(wrap)
                .setPositiveButton(R.string.ok, (d, w) -> {
                    String s = e.getText().toString();
                    if (cb != null) cb.onText(multiline ? s : s.trim());
                })
                .setNegativeButton(R.string.cancel, null)
                .show();
    }

    public static void confirm(Activity a, String title, String message, String positive,
                               ConfirmCallback cb) {
        new Builder(a)
                .setTitle(title)
                .setMessage(message)
                .setDanger(isDanger(a, positive))
                .setPositiveButton(positive, (d, w) -> {
                    if (cb != null) cb.onConfirm();
                })
                .setNegativeButton(R.string.cancel, null)
                .show();
    }

    /** Nevratné akce (smazat, opustit, odebrat, vymazat) mají hlavní tlačítko červené. */
    private static final int[] DANGER_LABELS = {R.string.delete, R.string.delete_everywhere,
            R.string.leave_group, R.string.leave_notebook, R.string.kick_member, R.string.clear_chat};

    static boolean isDanger(Context c, String label) {
        if (label == null) return false;
        for (int id : DANGER_LABELS) if (label.equals(c.getString(id))) return true;
        return false;
    }

    public static void info(Activity a, String title, String message) {
        new Builder(a)
                .setTitle(title)
                .setMessage(message)
                .setPositiveButton(R.string.ok, null)
                .show();
    }

    public static void scrollInfo(Activity a, String title, String message) {
        new Builder(a)
                .setTitle(title)
                .setMessage(message)
                .setPositiveButton(R.string.close, null)
                .show();
    }
}
