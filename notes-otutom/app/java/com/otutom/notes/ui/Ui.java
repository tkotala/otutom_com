package com.otutom.notes.ui;

import com.otutom.notes.core.Lang;
import android.app.Activity;
import android.content.ClipData;
import android.content.ClipboardManager;
import android.content.Context;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.Drawable;
import android.graphics.drawable.GradientDrawable;
import android.text.InputType;
import android.text.Layout;
import android.text.Spannable;
import android.text.method.LinkMovementMethod;
import android.text.style.ClickableSpan;
import android.text.util.Linkify;
import android.util.TypedValue;
import android.view.Gravity;
import android.view.MotionEvent;
import android.view.View;
import android.view.ViewGroup;
import android.widget.Button;
import android.widget.EditText;
import android.widget.ImageButton;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.TextView;
import android.widget.Toast;

import java.text.SimpleDateFormat;
import java.util.Calendar;
import java.util.Date;
import java.util.Locale;

import com.otutom.notes.R;

/** Drobné UI pomocníky – aplikace záměrně nepoužívá AndroidX ani XML layouty. */
public final class Ui {
    // Barevná paleta je měnitelná: BaseActivity před vytvořením views zavolá
    // applyTheme() podle volby Světlý / Tmavý / Podle systému.
    public static int NAVY = 0xFF243447;
    public static int NAVY_DARK = 0xFF1A2836;
    /** Výplň tlačítek a čipů s bílým textem (kontrast 4,9:1; dřív 7CB342 jen 2,5:1). */
    public static final int GREEN = 0xFF4E7D2A;
    public static int GREEN_DARK = 0xFF467021;
    public static int GREEN_LIGHT = 0xFFEDF6E3;
    public static int BG = 0xFFECEFF1;
    public static int CARD = 0xFFFFFFFF;
    public static int TEXT = 0xFF1E252B;
    public static int TEXT2 = 0xFF5F6B74;
    public static int DIVIDER = 0xFFE1E5E8;
    public static final int SENT = 0xFF1976D2;
    public static final int SENT_DARK = 0xFF1565C0;
    public static int DANGER = 0xFFC62828;
    public static final int WHITE = 0xFFFFFFFF;
    public static final int ONLINE = 0xFF8BC34A;

    /** Pozadí vstupů a příloh; v tmavém režimu jemně modrošedé. */
    public static int INPUT_BG = 0xFFF1F4F6;
    /** Podbarvení lišty „odpovídám na…“. */
    public static int REPLY_BG = 0xFFF4F7EA;
    /** Varovná oranžová (čekající pozvánky, fronta). */
    public static int WARN = 0xFF9A5B00;
    /** Barva odkazů v běžném (neodeslaném) textu. */
    public static int LINK = 0xFF1565C0;

    private static boolean darkTheme;

    private static final int[] AVATAR_COLORS = {
            0xFF607D8B, 0xFF795548, 0xFF9C27B0, 0xFF3F51B5, 0xFF009688,
            0xFFF4511E, 0xFF546E7A, 0xFF8E24AA, 0xFF3949AB, 0xFF00897B,
            0xFFD81B60, 0xFF6D4C41, 0xFF5E35B1, 0xFF43A047, 0xFF1E88E5
    };

    private Ui() {}

    /** Přepne statickou paletu; volá se před stavěním views v každé Activity. */
    public static void applyTheme(boolean dark) {
        darkTheme = dark;
        if (dark) {
            NAVY = 0xFF1E2B38;
            NAVY_DARK = 0xFF141F29;
            GREEN_DARK = 0xFF9CCC65;
            GREEN_LIGHT = 0xFF25351C;
            BG = 0xFF0F161C;
            CARD = 0xFF1A242D;
            TEXT = 0xFFE8EEF3;
            TEXT2 = 0xFF9AA8B4;
            DIVIDER = 0xFF2B3945;
            DANGER = 0xFFEF6B6B;
            INPUT_BG = 0xFF25313B;
            REPLY_BG = 0xFF243022;
            WARN = 0xFFE0A64B;
            LINK = 0xFF82C8FF;
        } else {
            NAVY = 0xFF243447;
            NAVY_DARK = 0xFF1A2836;
            GREEN_DARK = 0xFF467021;
            GREEN_LIGHT = 0xFFEDF6E3;
            BG = 0xFFECEFF1;
            CARD = 0xFFFFFFFF;
            TEXT = 0xFF1E252B;
            TEXT2 = 0xFF5F6B74;
            DIVIDER = 0xFFE1E5E8;
            DANGER = 0xFFC62828;
            INPUT_BG = 0xFFF1F4F6;
            REPLY_BG = 0xFFF4F7EA;
            WARN = 0xFF9A5B00;
            LINK = 0xFF1565C0;
        }
    }

    public static boolean isDark() { return darkTheme; }

    private static double lum(int c) {
        double[] v = {(c >> 16) & 0xFF, (c >> 8) & 0xFF, c & 0xFF};
        for (int i = 0; i < 3; i++) {
            double x = v[i] / 255.0;
            v[i] = x <= 0.03928 ? x / 12.92 : Math.pow((x + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * v[0] + 0.7152 * v[1] + 0.0722 * v[2];
    }

    /** Kontrastní poměr podle WCAG 2.x. */
    public static double contrast(int a, int b) {
        double x = lum(a), y = lum(b);
        return (Math.max(x, y) + 0.05) / (Math.min(x, y) + 0.05);
    }

    /**
     * Barva textu čitelná na daném pozadí (WCAG AA 4,5:1): podle potřeby ji zesvětlí
     * (tmavé pozadí) nebo ztmaví (světlé), odstín zůstává.
     */
    public static int readableOn(int color, int bg) {
        int c = color | 0xFF000000;
        boolean lighten = lum(bg) < 0.25;
        for (int step = 0; step < 20 && contrast(c, bg) < 4.5; step++) {
            int r = (c >> 16) & 0xFF, g = (c >> 8) & 0xFF, b = c & 0xFF;
            if (lighten) {
                r += (255 - r) / 6 + 1; g += (255 - g) / 6 + 1; b += (255 - b) / 6 + 1;
            } else {
                r = r * 5 / 6; g = g * 5 / 6; b = b * 5 / 6;
            }
            c = 0xFF000000 | (Math.min(r, 255) << 16) | (Math.min(g, 255) << 8) | Math.min(b, 255);
        }
        return c;
    }

    public static int dp(Context c, float v) {
        return Math.round(v * c.getResources().getDisplayMetrics().density);
    }

    public static TextView text(Context c, CharSequence s, float sp, int color, boolean bold) {
        TextView t = new TextView(c);
        t.setText(s);
        t.setTextSize(TypedValue.COMPLEX_UNIT_SP, sp);
        t.setTextColor(color);
        t.setLinkTextColor(LINK);
        if (bold) t.setTypeface(Typeface.DEFAULT_BOLD);
        t.setIncludeFontPadding(false);
        return t;
    }

    public static LinearLayout linear(Context c, int orientation) {
        LinearLayout l = new LinearLayout(c);
        l.setOrientation(orientation);
        return l;
    }

    public static View space(Context c, int dp) {
        View v = new View(c);
        v.setLayoutParams(new LinearLayout.LayoutParams(1, dp(c, dp)));
        return v;
    }

    public static View hspace(Context c, int dp) {
        View v = new View(c);
        v.setLayoutParams(new LinearLayout.LayoutParams(dp(c, dp), 1));
        return v;
    }

    public static View divider(Context c, int color, int heightDp) {
        View v = new View(c);
        v.setBackgroundColor(color);
        v.setLayoutParams(new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, Math.max(1, dp(c, heightDp))));
        return v;
    }

    public static void hideKeyboard(android.app.Activity a) {
        View f = a.getCurrentFocus();
        android.view.inputmethod.InputMethodManager imm = (android.view.inputmethod.InputMethodManager) a.getSystemService(Context.INPUT_METHOD_SERVICE);
        if (f != null && imm != null) imm.hideSoftInputFromWindow(f.getWindowToken(), 0);
    }

    public static GradientDrawable round(int color, float radiusPx) {
        GradientDrawable d = new GradientDrawable();
        d.setColor(color);
        d.setCornerRadius(radiusPx);
        return d;
    }

    public static GradientDrawable rounded(Context c, int color, int strokeColor, float radiusDp, float strokeDp) {
        GradientDrawable d = new GradientDrawable();
        d.setColor(color);
        d.setCornerRadius(dp(c, radiusDp));
        if (strokeColor != 0) d.setStroke(Math.max(1, dp(c, strokeDp)), strokeColor);
        return d;
    }

    public static int color(Context c, int res) {
        return c.getColor(res);
    }

    public static Drawable selectable(Context c) {
        TypedValue tv = new TypedValue();
        c.getTheme().resolveAttribute(android.R.attr.selectableItemBackgroundBorderless, tv, true);
        return tv.resourceId != 0 ? c.getDrawable(tv.resourceId) : null;
    }

    public static Drawable selectableRow(Context c) {
        TypedValue tv = new TypedValue();
        c.getTheme().resolveAttribute(android.R.attr.selectableItemBackground, tv, true);
        return tv.resourceId != 0 ? c.getDrawable(tv.resourceId) : null;
    }

    public static ImageButton iconButton(Context c, int icon, String desc, int tint, int sizeDp,
                                         View.OnClickListener click) {
        ImageButton b = new ImageButton(c);
        b.setImageResource(icon);
        b.setContentDescription(desc);
        b.setColorFilter(tint);
        b.setBackground(selectable(c));
        int pad = dp(c, (sizeDp - 24) / 2f);
        b.setPadding(pad, pad, pad, pad);
        b.setScaleType(ImageView.ScaleType.FIT_CENTER);
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(dp(c, sizeDp), dp(c, sizeDp));
        b.setLayoutParams(lp);
        if (click != null) b.setOnClickListener(click);
        return b;
    }

    public static TextView avatar(Context c, String name, int sizeDp) {
        TextView t = new TextView(c);
        t.setText(initial(name));
        t.setTextColor(WHITE);
        t.setTextSize(TypedValue.COMPLEX_UNIT_SP, sizeDp * 0.4f);
        t.setTypeface(Typeface.DEFAULT_BOLD);
        t.setGravity(Gravity.CENTER);
        GradientDrawable d = new GradientDrawable();
        d.setShape(GradientDrawable.OVAL);
        d.setColor(avatarColor(name));
        t.setBackground(d);
        t.setLayoutParams(new LinearLayout.LayoutParams(dp(c, sizeDp), dp(c, sizeDp)));
        t.setIncludeFontPadding(false);
        return t;
    }

    public static String initial(String name) {
        if (name == null || name.trim().isEmpty()) return "?";
        String s = name.trim();
        int cp = s.codePointAt(0);
        return new String(Character.toChars(cp)).toUpperCase(Locale.getDefault());
    }

    public static int avatarColor(String key) {
        int h = key == null ? 0 : key.hashCode();
        return AVATAR_COLORS[Math.abs(h) % AVATAR_COLORS.length];
    }

    public static Button button(Context c, String label, boolean primary) {
        Button b = new Button(c);
        b.setText(label);
        b.setAllCaps(false);
        b.setTextSize(TypedValue.COMPLEX_UNIT_SP, 15);
        b.setTextColor(primary ? WHITE : GREEN_DARK);
        b.setTypeface(Typeface.DEFAULT_BOLD);
        b.setBackground(round(primary ? GREEN : GREEN_LIGHT, dp(c, 12)));
        b.setMinHeight(dp(c, 44));
        b.setPadding(dp(c, 20), dp(c, 10), dp(c, 20), dp(c, 10));
        b.setStateListAnimator(null);
        b.setOnClickListener(null);
        return b;
    }

    public static EditText input(Context c, String hint, int inputType) {
        EditText e = new EditText(c);
        e.setHint(hint);
        e.setHintTextColor(TEXT2);
        e.setTextColor(TEXT);
        e.setLinkTextColor(LINK);
        e.setTextSize(TypedValue.COMPLEX_UNIT_SP, 16);
        e.setInputType(inputType);
        e.setBackground(rounded(c, CARD, DIVIDER, 12, 1));
        e.setPadding(dp(c, 14), dp(c, 12), dp(c, 14), dp(c, 12));
        e.setMinHeight(dp(c, 48));
        return e;
    }

    public static EditText singleLineInput(Context c, String hint) {
        EditText e = input(c, hint, InputType.TYPE_CLASS_TEXT);
        e.setSingleLine(true);
        return e;
    }

    public static TextView chip(Context c, String label, boolean dark) {
        TextView t = new TextView(c);
        t.setText(label);
        t.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12);
        t.setPadding(dp(c, 9), dp(c, 4), dp(c, 9), dp(c, 4));
        if (dark) {
            t.setTextColor(WHITE);
            t.setBackground(round(0x33FFFFFF, dp(c, 20)));
        } else {
            t.setTextColor(GREEN_DARK);
            t.setBackground(round(GREEN_LIGHT, dp(c, 20)));
        }
        return t;
    }

    /** Štítek stavu spojení: zelený = spojeno, šedý = ne. */
    public static TextView statusPill(Context c, String label, boolean on) {
        TextView t = new TextView(c);
        t.setText(label);
        t.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12);
        t.setTypeface(Typeface.DEFAULT_BOLD);
        t.setIncludeFontPadding(false);
        t.setPadding(dp(c, 8), dp(c, 3), dp(c, 8), dp(c, 3));
        t.setTextColor(on ? WHITE : TEXT2);
        t.setBackground(round(on ? ONLINE : DIVIDER, dp(c, 10)));
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        lp.rightMargin = dp(c, 6);
        t.setLayoutParams(lp);
        return t;
    }

    public static LinearLayout card(Context c) {
        LinearLayout l = linear(c, LinearLayout.VERTICAL);
        l.setBackground(rounded(c, CARD, DIVIDER, 14, 1));
        l.setPadding(dp(c, 16), dp(c, 14), dp(c, 16), dp(c, 14));
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        lp.bottomMargin = dp(c, 12);
        l.setLayoutParams(lp);
        return l;
    }

    public static TextView section(Context c, String label) {
        TextView t = text(c, label.toUpperCase(Locale.getDefault()), 12, TEXT2, true);
        t.setLetterSpacing(0.08f);
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        lp.leftMargin = dp(c, 6);
        lp.topMargin = dp(c, 12);
        lp.bottomMargin = dp(c, 6);
        t.setLayoutParams(lp);
        return t;
    }

    public static AppBar appBar(Context c, int navIcon, Runnable nav, String title, String subtitle) {
        AppBar bar = new AppBar(c, navIcon, nav, title, subtitle);
        return bar;
    }

    public static final class AppBar {
        public final LinearLayout root;
        public final LinearLayout titleBox;
        public final TextView title;
        public final TextView subtitle;
        public final LinearLayout actions;
        private final ImageButton navButton;
        private final int navIcon;
        private boolean navVisible = true;
        private Runnable back;

        AppBar(Context c, int navIcon, Runnable nav, String titleText, String subtitleText) {
            this.navIcon = navIcon;
            root = new LinearLayout(c);
            root.setOrientation(LinearLayout.HORIZONTAL);
            root.setGravity(Gravity.CENTER_VERTICAL);
            root.setBackgroundColor(NAVY);
            root.setElevation(dp(c, 4));
            root.setMinimumHeight(dp(c, 56));
            // Výška roste s velikostí písma, aby se titulek při 200 % neořízl.
            root.setLayoutParams(new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));
            navButton = iconButton(c, navIcon, c.getString(R.string.menu_open), WHITE, 52, v -> {
                if (back != null) back.run();
                else if (nav != null) nav.run();
            });
            navButton.setLayoutParams(new LinearLayout.LayoutParams(dp(c, 52), dp(c, 56)));
            root.addView(navButton);

            titleBox = new LinearLayout(c);
            titleBox.setOrientation(LinearLayout.VERTICAL);
            titleBox.setGravity(Gravity.CENTER_VERTICAL);
            titleBox.setPadding(0, 0, dp(c, 4), 0);
            title = text(c, titleText, 19, WHITE, true);
            title.setSingleLine(true);
            title.setEllipsize(android.text.TextUtils.TruncateAt.END);
            subtitle = text(c, subtitleText == null ? "" : subtitleText, 12, 0xFFB8C4CF, false);
            subtitle.setSingleLine(true);
            subtitle.setVisibility(subtitleText == null || subtitleText.isEmpty() ? View.GONE : View.VISIBLE);
            titleBox.addView(title);
            titleBox.addView(subtitle);
            LinearLayout.LayoutParams tlp = new LinearLayout.LayoutParams(0,
                    ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
            root.addView(titleBox, tlp);

            actions = new LinearLayout(c);
            actions.setOrientation(LinearLayout.HORIZONTAL);
            actions.setGravity(Gravity.CENTER_VERTICAL);
            root.addView(actions);
        }

        /** Široký displej: menu je trvale vlevo, tlačítko ☰ se skryje a titulek dostane okraj. */
        public void setNavVisible(Context c, boolean visible) {
            navVisible = visible;
            boolean show = visible || back != null;
            navButton.setVisibility(show ? View.VISIBLE : View.GONE);
            titleBox.setPadding(show ? 0 : dp(c, 20), 0, dp(c, 4), 0);
        }

        /** Místo ☰ šipka zpět (podstránka), i na širokém displeji; null = zase ☰. */
        public void setBack(Context c, Runnable r) {
            back = r;
            navButton.setImageResource(r == null ? navIcon : R.drawable.ic_back);
            navButton.setContentDescription(c.getString(r == null ? R.string.menu_open : R.string.back));
            setNavVisible(c, navVisible);
        }

        public ImageButton addAction(Context c, int icon, String desc, Runnable r) {
            ImageButton b = iconButton(c, icon, desc, WHITE, 48, v -> {
                if (r != null) r.run();
            });
            b.setMinimumHeight(dp(c, 56));
            b.setLayoutParams(new LinearLayout.LayoutParams(dp(c, 48),
                    ViewGroup.LayoutParams.WRAP_CONTENT));
            actions.addView(b);
            return b;
        }

        /** Textový odkaz v liště (např. Fronta) – na rozdíl od ikony ušetří místo. */
        public TextView addTextAction(Context c, String label, Runnable r) {
            TextView t = text(c, label, 13, 0xFFB3E5FC, true);
            t.setGravity(Gravity.CENTER);
            t.setSingleLine(true);
            t.setPadding(dp(c, 9), 0, dp(c, 9), 0);
            t.setBackground(selectable(c));
            t.setMinimumHeight(dp(c, 56));
            t.setLayoutParams(new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT));
            t.setOnClickListener(v -> {
                if (r != null) r.run();
            });
            actions.addView(t);
            return t;
        }

        public void setTitle(String t, String sub) {
            title.setText(t);
            if (sub == null || sub.isEmpty()) {
                subtitle.setVisibility(View.GONE);
            } else {
                subtitle.setVisibility(View.VISIBLE);
                subtitle.setText(sub);
            }
        }
    }

    public static String time(long ts) {
        if (ts <= 0) return "";
        Calendar now = Calendar.getInstance();
        Calendar then = Calendar.getInstance();
        then.setTimeInMillis(ts);
        boolean sameDay = now.get(Calendar.YEAR) == then.get(Calendar.YEAR)
                && now.get(Calendar.DAY_OF_YEAR) == then.get(Calendar.DAY_OF_YEAR);
        if (sameDay) return new SimpleDateFormat("HH:mm", Locale.getDefault()).format(new Date(ts));
        Calendar y = Calendar.getInstance();
        y.add(Calendar.DAY_OF_YEAR, -1);
        if (y.get(Calendar.YEAR) == then.get(Calendar.YEAR)
                && y.get(Calendar.DAY_OF_YEAR) == then.get(Calendar.DAY_OF_YEAR)) {
            return Lang.t("Včera");
        }
        return new SimpleDateFormat("dd.MM.", Locale.getDefault()).format(new Date(ts));
    }

    public static String listTime(long ts) {
        if (ts <= 0) return "";
        Calendar now = Calendar.getInstance();
        Calendar then = Calendar.getInstance();
        then.setTimeInMillis(ts);
        long diff = System.currentTimeMillis() - ts;
        if (diff >= 0 && diff < 60_000) return Lang.t("nyní");
        boolean sameDay = now.get(Calendar.YEAR) == then.get(Calendar.YEAR)
                && now.get(Calendar.DAY_OF_YEAR) == then.get(Calendar.DAY_OF_YEAR);
        if (sameDay && diff < 6 * 3600_000L) {
            long min = diff / 60_000;
            if (min < 60) return Lang.t("{0} min", min);
            return new SimpleDateFormat("HH:mm", Locale.getDefault()).format(new Date(ts));
        }
        return time(ts);
    }

    public static String dateTime(long ts) {
        return new SimpleDateFormat("d. M. yyyy HH:mm", Locale.getDefault()).format(new Date(ts));
    }

    /** Krátké oznámení: v otevřené obrazovce vlastní pilulka ve stylu aplikace, jinak systémový Toast. */
    public static void toast(Context c, String s) {
        if (c == null || s == null) return;
        if (c instanceof Activity) {
            Activity a = (Activity) c;
            if (!a.isFinishing() && !a.isDestroyed()) {
                a.runOnUiThread(() -> showPill(a, s));
                return;
            }
        }
        Toast.makeText(c.getApplicationContext(), s, Toast.LENGTH_SHORT).show();
    }

    private static final String PILL_TAG = "ui-toast";

    private static void showPill(Activity a, String s) {
        View content = a.findViewById(android.R.id.content);
        if (!(content instanceof android.widget.FrameLayout) || a.isFinishing()) {
            Toast.makeText(a.getApplicationContext(), s, Toast.LENGTH_SHORT).show();
            return;
        }
        android.widget.FrameLayout root = (android.widget.FrameLayout) content;
        View old = root.findViewWithTag(PILL_TAG);
        if (old != null) root.removeView(old);
        TextView t = text(a, s, 15, WHITE, false);
        t.setTag(PILL_TAG);
        t.setGravity(Gravity.CENTER);
        t.setMaxLines(4);
        t.setPadding(dp(a, 18), dp(a, 11), dp(a, 18), dp(a, 11));
        t.setBackground(round(isDark() ? 0xF0324454 : 0xF0243447, dp(a, 22)));
        t.setElevation(dp(a, 6));
        android.widget.FrameLayout.LayoutParams lp = new android.widget.FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT,
                Gravity.BOTTOM | Gravity.CENTER_HORIZONTAL);
        lp.bottomMargin = dp(a, 96);
        lp.leftMargin = dp(a, 24);
        lp.rightMargin = dp(a, 24);
        t.setAlpha(0f);
        t.setTranslationY(dp(a, 12));
        root.addView(t, lp);
        t.animate().alpha(1f).translationY(0).setDuration(160).start();
        long stay = Math.min(4500, 1800 + s.length() * 25L);
        t.postDelayed(() -> t.animate().alpha(0f).setDuration(220)
                .withEndAction(() -> root.removeView(t)).start(), stay);
    }

    public static void copy(Context c, String label, String text) {
        try {
            ClipboardManager cm = (ClipboardManager) c.getSystemService(Context.CLIPBOARD_SERVICE);
            if (cm != null) cm.setPrimaryClip(ClipData.newPlainText(label, text == null ? "" : text));
            toast(c, c.getString(R.string.copied));
        } catch (Throwable ignored) {
        }
    }

    /** Zpřístupní odkazy ve zprávě (web, e-mail, telefon). */
    public static void linkify(TextView t, boolean onDark) {
        if (t == null) return;
        try {
            Linkify.addLinks(t, Linkify.WEB_URLS | Linkify.EMAIL_ADDRESSES
                    | Linkify.PHONE_NUMBERS);
            t.setMovementMethod(PassThroughLinkMovementMethod.INSTANCE);
            t.setLinksClickable(true);
            t.setLinkTextColor(onDark ? WHITE : LINK);
        } catch (Throwable ignored) {
        }
    }

    private static long linkOpened;

    /** Adresy http(s) v textu doplňku; klepnutí jinam zůstává prvku nebo kartě. Volat před nastavením obsluhy klepnutí. */
    public static void webLinks(TextView t) {
        String s = t.getText().toString();
        java.util.List<int[]> found = com.otutom.notes.core.Links.find(s);
        if (found.isEmpty()) return;
        android.text.SpannableString sp = new android.text.SpannableString(t.getText());
        for (int[] f : found) sp.setSpan(new android.text.style.URLSpan(s.substring(f[0], f[1])), f[0], f[1], Spannable.SPAN_EXCLUSIVE_EXCLUSIVE);
        t.setText(sp);
        t.setLinkTextColor(LINK);
        t.setMovementMethod(PassThroughLinkMovementMethod.INSTANCE);
        t.setClickable(false);
        t.setLongClickable(false);
        t.setFocusable(false);
    }

    /** Klepnutí na odkaz dostane i obsluha celého prvku; tou se hned po otevření odkazu nic neprovede. */
    public static boolean linkJustOpened() {
        return android.os.SystemClock.uptimeMillis() - linkOpened < 300;
    }

    /**
     * LinkMovementMethod, který pohlcuje dotyk jen na skutečném odkazu.
     * Klepnutí mimo odkaz tak propadne na řádek seznamu (např. ve výsledcích
     * hledání otevře původní zprávu v chatu).
     */
    private static final class PassThroughLinkMovementMethod extends LinkMovementMethod {
        static final PassThroughLinkMovementMethod INSTANCE = new PassThroughLinkMovementMethod();

        @Override
        public boolean onTouchEvent(TextView widget, Spannable buffer, MotionEvent event) {
            if (event.getActionMasked() == MotionEvent.ACTION_DOWN) {
                Layout layout = widget.getLayout();
                if (layout == null) return false;
                int x = (int) event.getX() - widget.getTotalPaddingLeft() + widget.getScrollX();
                int y = (int) event.getY() - widget.getTotalPaddingTop() + widget.getScrollY();
                int line = layout.getLineForVertical(y);
                if (line < 0 || line >= layout.getLineCount()) return false;
                int off = layout.getOffsetForHorizontal(line, x);
                ClickableSpan[] links = buffer.getSpans(off, off, ClickableSpan.class);
                if (links == null || links.length == 0) return false;
            } else if (event.getActionMasked() == MotionEvent.ACTION_UP) {
                // Podržení otevírá nabídku, odkaz se po něm neotevře.
                if (event.getEventTime() - event.getDownTime() >= android.view.ViewConfiguration.getLongPressTimeout()) {
                    android.text.Selection.removeSelection(buffer);
                    return true;
                }
                linkOpened = android.os.SystemClock.uptimeMillis();
            }
            return super.onTouchEvent(widget, buffer, event);
        }
    }

    public static String clipboard(Context c) {
        try {
            ClipboardManager cm = (ClipboardManager) c.getSystemService(Context.CLIPBOARD_SERVICE);
            if (cm != null && cm.hasPrimaryClip() && cm.getPrimaryClip() != null
                    && cm.getPrimaryClip().getItemCount() > 0) {
                CharSequence cs = cm.getPrimaryClip().getItemAt(0).coerceToText(c);
                return cs == null ? "" : cs.toString();
            }
        } catch (Throwable ignored) {
        }
        return "";
    }

    public static TextView badge(Context c, int count) {
        TextView t = text(c, count > 99 ? "99+" : String.valueOf(count), 11, WHITE, true);
        t.setGravity(Gravity.CENTER);
        GradientDrawable d = new GradientDrawable();
        d.setShape(GradientDrawable.OVAL);
        d.setColor(GREEN);
        t.setBackground(d);
        int size = dp(c, 20);
        t.setLayoutParams(new LinearLayout.LayoutParams(size, size));
        return t;
    }

    public static int statusBar(Context c) {
        int id = c.getResources().getIdentifier("status_bar_height", "dimen", "android");
        return id > 0 ? c.getResources().getDimensionPixelSize(id) : dp(c, 24);
    }

    public static void pad(View v, Context c, int l, int t, int r, int b) {
        v.setPadding(dp(c, l), dp(c, t), dp(c, r), dp(c, b));
    }

    public static LinearLayout.LayoutParams lpm(int w, int h) {
        return new LinearLayout.LayoutParams(w, h);
    }

    public static LinearLayout.LayoutParams lpm(Context c, int wDp, int hDp, float weight) {
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                wDp < 0 ? wDp : dp(c, wDp), hDp < 0 ? hDp : dp(c, hDp), weight);
        return lp;
    }

    public static void setMargins(View v, Context c, int l, int t, int r, int b) {
        if (!(v.getLayoutParams() instanceof ViewGroup.MarginLayoutParams)) return;
        ViewGroup.MarginLayoutParams lp = (ViewGroup.MarginLayoutParams) v.getLayoutParams();
        lp.setMargins(dp(c, l), dp(c, t), dp(c, r), dp(c, b));
        v.setLayoutParams(lp);
    }

    public static int initialsColor(String name) {
        return avatarColor(name);
    }

    public static void examine(Activity a) {
        // pomocná metoda pro ladění; záměrně prázdná
    }

    /** Android 15+ kreslí aplikaci (cíl 35+) i pod lišty: obsah se odsadí o lišty, výřez a klávesnici, pod nimi zůstane barva záhlaví. */
    public static void fitBars(android.view.Window w) {
        if (w == null || android.os.Build.VERSION.SDK_INT < 35 || w.getContext().getApplicationInfo().targetSdkVersion < 35) return;
        View c = w.findViewById(android.R.id.content);
        if (c == null) return;
        c.setBackgroundColor(w.getContext().getColor(isDark() ? R.color.navy_darkest : R.color.navy_dark));
        c.setOnApplyWindowInsetsListener((v, i) -> {
            android.graphics.Insets s = i.getInsets(android.view.WindowInsets.Type.systemBars()
                    | android.view.WindowInsets.Type.displayCutout() | android.view.WindowInsets.Type.ime());
            v.setPadding(s.left, s.top, s.right, s.bottom);
            return android.view.WindowInsets.CONSUMED;
        });
        c.requestApplyInsets();
    }
}
