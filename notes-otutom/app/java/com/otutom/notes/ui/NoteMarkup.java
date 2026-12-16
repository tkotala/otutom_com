package com.otutom.notes.ui;

import android.content.Context;
import android.content.Intent;
import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.Paint;
import android.graphics.Rect;
import android.graphics.RectF;
import android.graphics.Typeface;
import android.graphics.drawable.Drawable;
import android.net.Uri;
import android.text.Editable;
import android.text.Layout;
import android.text.Spannable;
import android.text.SpannableStringBuilder;
import android.text.Spanned;
import android.text.TextPaint;
import android.text.TextUtils;
import android.text.style.AbsoluteSizeSpan;
import android.text.style.ImageSpan;
import android.text.style.LineHeightSpan;
import android.text.style.MetricAffectingSpan;
import android.text.style.ReplacementSpan;
import android.text.style.StrikethroughSpan;
import android.text.style.StyleSpan;
import android.text.style.URLSpan;
import android.util.Base64;

import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Collections;
import java.util.Comparator;
import java.util.List;

import com.otutom.notes.R;
import com.otutom.notes.media.AttachmentProvider;
import com.otutom.notes.media.AttachmentStore;

/**
 * Lehké značkování poznámek. Do textu se ukládají jen čitelné značky,
 * formátování se při otevření převede na rozsahy (Spannable).
 *
 * Nadpisy: # H1, ## H2, ### H3, #### H4 (H4 = stejná velikost jako text)
 * Tučné: **text**, kurzíva: _text_, přeškrtnuté: ~~text~~
 * Odkaz: [text](https://…)
 * Objekt: [[o|id|base64(název)|mime|velikost]]
 * Úkol: řádek začínající „[ ] “ (nesplněný) nebo „[x] “ (splněný); v editoru
 * je místo značky znak ☐ / ☑ vykreslený jako zaškrtávací políčko.
 */
public final class NoteMarkup {
    /** Značky úkolu v editoru (v uloženém textu „[ ] “ a „[x] “). */
    public static final char TASK_OPEN = '\u2610';
    public static final char TASK_DONE = '\u2611';
    private static final String OBJECT_PREFIX = "[[o|";
    private static final String OBJECT_SUFFIX = "]]";

    private NoteMarkup() {}

    public static final class Style {
        public final int fontSp;
        public final int headingStep;
        public final int headingSpace;
        public final int blockSpace;

        public Style(int fontSp, int headingStep, int headingSpace, int blockSpace) {
            this.fontSp = fontSp;
            this.headingStep = headingStep;
            this.headingSpace = headingSpace;
            this.blockSpace = blockSpace;
        }

        public int headingSp(int level) {
            int l = Math.max(1, Math.min(4, level));
            return fontSp + (4 - l) * headingStep;
        }
    }

    // ---------------------------------------------------------------- objekty

    public interface NoteObject {
        String attachmentId();
        String displayName();
        String mime();
        long size();
        boolean image();
        String token();
    }

    public static final class ObjectData {
        public final String id;
        public final String name;
        public final String mime;
        public final long size;

        public ObjectData(String id, String name, String mime, long size) {
            this.id = id;
            this.name = name;
            this.mime = mime;
            this.size = size;
        }

        public boolean image() {
            return AttachmentStore.isImage(mime, name);
        }

        public String token() {
            return OBJECT_PREFIX + id + "|" + encode(name) + "|" + encode(mime)
                    + "|" + size + OBJECT_SUFFIX;
        }
    }

    public static final class FileObjectSpan extends ReplacementSpan implements NoteObject {
        final ObjectData data;
        final int colorBg;
        final int colorText;
        final int colorIcon;

        FileObjectSpan(ObjectData data, int colorBg, int colorText, int colorIcon) {
            this.data = data;
            this.colorBg = colorBg;
            this.colorText = colorText;
            this.colorIcon = colorIcon;
        }

        @Override public String attachmentId() { return data.id; }
        @Override public String displayName() { return data.name; }
        @Override public String mime() { return data.mime; }
        @Override public long size() { return data.size; }
        @Override public boolean image() { return false; }
        @Override public String token() { return data.token(); }

        @Override
        public int getSize(Paint paint, CharSequence text, int start, int end,
                           Paint.FontMetricsInt fm) {
            if (fm != null) {
                Paint.FontMetricsInt f = paint.getFontMetricsInt();
                fm.ascent = Math.min(fm.ascent, f.ascent);
                fm.descent = Math.max(fm.descent, f.descent);
            }
            String label = label();
            return (int) Math.min(paint.measureText(label) + dp(paint, 46),
                    dp(paint, 280));
        }

        private String label() {
            String size = AttachmentStore.humanSize(data.size);
            return data.name + "  " + size;
        }

        @Override
        public void draw(Canvas canvas, CharSequence text, int start, int end,
                         float x, int top, int y, int bottom, Paint paint) {
            Paint.FontMetricsInt fm = paint.getFontMetricsInt();
            float h = bottom - top;
            float pad = dp(paint, 3);
            RectF r = new RectF(x, top + pad, x + getSize(paint, text, start, end, null),
                    bottom - pad);
            Paint p = new Paint(Paint.ANTI_ALIAS_FLAG);
            p.setColor(colorBg);
            canvas.drawRoundRect(r, dp(paint, 8), dp(paint, 8), p);
            // Ikona souboru jako malý obdélník s ohnutým rohem.
            float ix = r.left + dp(paint, 9);
            float iy = r.centerY() - dp(paint, 8);
            p.setColor(colorIcon);
            RectF icon = new RectF(ix, iy, ix + dp(paint, 12), iy + dp(paint, 16));
            canvas.drawRoundRect(icon, dp(paint, 2), dp(paint, 2), p);
            p.setColor(colorBg);
            canvas.drawRect(icon.right - dp(paint, 5), icon.top,
                    icon.right, icon.top + dp(paint, 5), p);
            // Text s ellipsí.
            p.setColor(colorText);
            p.setTextSize(paint.getTextSize());
            p.setTypeface(paint.getTypeface());
            float tx = icon.right + dp(paint, 8);
            float max = r.right - dp(paint, 8) - tx;
            String label = TextUtils.ellipsize(label(), new TextPaint(p), max,
                    TextUtils.TruncateAt.END).toString();
            canvas.drawText(label, tx, y + (fm.descent - fm.ascent) * 0.06f, p);
        }

        private static float dp(Paint paint, float dp) {
            return dp * (paint.getTextSize() / 16f);
        }
    }

    public static final class ImageObjectSpan extends ImageSpan implements NoteObject {
        final ObjectData data;

        ImageObjectSpan(Context ctx, ObjectData data, Drawable drawable) {
            super(drawable, ImageSpan.ALIGN_BOTTOM);
            this.data = data;
        }

        @Override public String attachmentId() { return data.id; }
        @Override public String displayName() { return data.name; }
        @Override public String mime() { return data.mime; }
        @Override public long size() { return data.size; }
        @Override public boolean image() { return true; }
        @Override public String token() { return data.token(); }
    }

    /** Vytvoří rozsah pro nově vložený objekt do editoru. */
    public static NoteObject newObjectSpan(Context ctx, ObjectData data) {
        if (data.image()) {
            Drawable d = drawableFor(ctx, data);
            if (d != null) return new ImageObjectSpan(ctx, data, d);
        }
        return new FileObjectSpan(data, Ui.INPUT_BG, Ui.TEXT, Ui.TEXT2);
    }

    /** Čistý text bez značek – pro náhled v seznamu poznámek. */
    public static String plain(String markup) {
        if (markup == null) return "";
        String s = markup;
        s = s.replaceAll("(?m)^#{1,4} ", "");
        s = s.replaceAll("(?m)^\\[ \\] ", TASK_OPEN + " ").replaceAll("(?m)^\\[[xX]\\] ", TASK_DONE + " ");
        s = s.replace("**", "").replace("~~", "");
        s = s.replaceAll("(?<!\\w)_(.*?)_(?!\\w)", "$1");
        s = s.replaceAll("\\[(.*?)\\]\\((.*?)\\)", "$1");
        for (ObjectData d : objectsIn(markup)) {
            s = s.replace(d.token(), d.name);
        }
        s = s.replace("\n", " ").replace('￼', ' ');
        return s.trim();
    }

    public static final class HeadingSpan extends MetricAffectingSpan implements LineHeightSpan {
        public final int level;
        final int sizeSp;
        final int spaceAbove;
        final int spaceBelow;

        public HeadingSpan(int level, int sizeSp, int spaceAbove, int spaceBelow) {
            this.level = level;
            this.sizeSp = sizeSp;
            this.spaceAbove = spaceAbove;
            this.spaceBelow = spaceBelow;
        }

        @Override
        public void updateDrawState(TextPaint tp) {
            tp.setTextSize(sizeSp * tp.density);
            tp.setTypeface(Typeface.create(tp.getTypeface(), Typeface.BOLD));
        }

        @Override
        public void updateMeasureState(TextPaint tp) {
            tp.setTextSize(sizeSp * tp.density);
            tp.setTypeface(Typeface.create(tp.getTypeface(), Typeface.BOLD));
        }

        @Override
        public void chooseHeight(CharSequence text, int start, int end, int spanstartv,
                                 int v, Paint.FontMetricsInt fm) {
            int s = -1, e = -1;
            if (text instanceof Spanned) {
                Spanned sp = (Spanned) text;
                s = sp.getSpanStart(this);
                e = sp.getSpanEnd(this);
            }
            if (s >= 0 && start <= s && s < end) {
                fm.ascent -= spaceAbove;
                fm.top -= spaceAbove;
            }
            if (e >= 0 && start < e && e <= end) {
                fm.descent += spaceBelow;
                fm.bottom += spaceBelow;
            }
        }
    }

    /** Mezera nad/pod odstavcem – mění výšku řádku bez vkládání prázdných znaků. */
    public static final class SpaceSpan implements LineHeightSpan {
        final int above;
        final int below;

        SpaceSpan(int above, int below) {
            this.above = above;
            this.below = below;
        }

        @Override
        public void chooseHeight(CharSequence text, int start, int end, int spanstartv,
                                 int v, Paint.FontMetricsInt fm) {
            int s = -1, e = -1;
            if (text instanceof Spanned) {
                Spanned sp = (Spanned) text;
                s = sp.getSpanStart(this);
                e = sp.getSpanEnd(this);
            }
            if (s >= 0 && start <= s && s < end) {
                fm.ascent -= above;
                fm.top -= above;
            }
            if (e >= 0 && start < e && e <= end) {
                fm.descent += below;
                fm.bottom += below;
            }
        }
    }

    // ---------------------------------------------------------------- parsování

    public static SpannableStringBuilder parse(Context ctx, String markup, Style style) {
        SpannableStringBuilder out = new SpannableStringBuilder();
        String src = markup == null ? "" : markup.replace("\r\n", "\n").replace('\r', '\n');
        int pos = 0;
        while (pos <= src.length()) {
            int nl = src.indexOf('\n', pos);
            int end = nl < 0 ? src.length() : nl;
            parseLine(ctx, src, pos, end, out, style);
            if (nl < 0) break;
            out.append('\n');
            pos = nl + 1;
        }
        refreshTasks(ctx, out, style);
        return out;
    }

    private static void parseLine(Context ctx, String src, int start, int end,
                                  SpannableStringBuilder out, Style style) {
        int contentStart = start;
        int level = 0;
        int hashes = 0;
        while (contentStart + hashes < end && src.charAt(contentStart + hashes) == '#'
                && hashes < 4) {
            hashes++;
        }
        if (hashes > 0 && contentStart + hashes < end
                && src.charAt(contentStart + hashes) == ' ') {
            level = hashes;
            contentStart += hashes + 1;
        }
        int outStart = out.length();
        if (end - contentStart >= 4 && src.charAt(contentStart) == '['
                && src.charAt(contentStart + 2) == ']' && src.charAt(contentStart + 3) == ' ') {
            char mark = src.charAt(contentStart + 1);
            if (mark == ' ' || mark == 'x' || mark == 'X') {
                out.append(mark == ' ' ? TASK_OPEN : TASK_DONE).append(' ');
                contentStart += 4;
            }
        } else if (end - contentStart == 3 && src.startsWith("[ ]", contentStart)) {
            out.append(TASK_OPEN).append(' ');
            contentStart = end;
        }
        parseInline(ctx, src, contentStart, end, out, style);
        int outEnd = out.length();
        if (outEnd > outStart) {
            if (level > 0) {
                out.setSpan(new HeadingSpan(level, style.headingSp(level),
                                style.headingSpace, style.blockSpace),
                        outStart, outEnd, Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
            } else if (style.blockSpace > 0) {
                out.setSpan(new SpaceSpan(0, style.blockSpace),
                        outStart, outEnd, Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
            }
        }
    }

    private static void parseInline(Context ctx, String s, int from, int to,
                                    SpannableStringBuilder out, Style style) {
        int i = from;
        while (i < to) {
            if (s.startsWith("**", i)) {
                int close = s.indexOf("**", i + 2);
                if (close >= 0 && close < to) {
                    int st = out.length();
                    parseInline(ctx, s, i + 2, close, out, style);
                    out.setSpan(new StyleSpan(Typeface.BOLD), st, out.length(),
                            Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
                    i = close + 2;
                    continue;
                }
            }
            if (s.startsWith("~~", i)) {
                int close = s.indexOf("~~", i + 2);
                if (close >= 0 && close < to) {
                    int st = out.length();
                    parseInline(ctx, s, i + 2, close, out, style);
                    out.setSpan(new StrikethroughSpan(), st, out.length(),
                            Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
                    i = close + 2;
                    continue;
                }
            }
            if (s.charAt(i) == '_' && (i == from || !Character.isLetterOrDigit(s.charAt(i - 1)))) {
                int close = s.indexOf('_', i + 1);
                if (close > i + 1 && close < to) {
                    int st = out.length();
                    parseInline(ctx, s, i + 1, close, out, style);
                    out.setSpan(new StyleSpan(Typeface.ITALIC), st, out.length(),
                            Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
                    i = close + 1;
                    continue;
                }
            }
            if (s.charAt(i) == '[') {
                int rb = s.indexOf("](", i + 1);
                int rp = rb >= 0 ? s.indexOf(')', rb + 2) : -1;
                if (rb > 0 && rp > rb && rp < to) {
                    String url = s.substring(rb + 2, rp);
                    int st = out.length();
                    parseInline(ctx, s, i + 1, rb, out, style);
                    int en = out.length();
                    if (en == st) out.append(url);
                    out.setSpan(new URLSpan(url), st, out.length(),
                            Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
                    i = rp + 1;
                    continue;
                }
            }
            if (s.startsWith(OBJECT_PREFIX, i)) {
                int close = s.indexOf(OBJECT_SUFFIX, i + OBJECT_PREFIX.length());
                if (close > 0 && close < to) {
                    ObjectData data = parseObject(s.substring(i + OBJECT_PREFIX.length(), close));
                    if (data != null) {
                        int st = out.length();
                        out.append('\uFFFC');
                        Drawable d = drawableFor(ctx, data);
                        NoteObjectSpanHolder holder = new NoteObjectSpanHolder();
                        NoteObject span;
                        if (data.image() && d != null) {
                            span = new ImageObjectSpan(ctx, data, d);
                        } else {
                            span = new FileObjectSpan(data,
                                    Ui.INPUT_BG, Ui.TEXT, Ui.TEXT2);
                        }
                        out.setSpan(span, st, st + 1, Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
                        i = close + OBJECT_SUFFIX.length();
                        continue;
                    }
                }
            }
            out.append(s.charAt(i));
            i++;
        }
    }

    /** Pomocná třída jen kvůli potlačení varování o nevyužitém držáku. */
    private static final class NoteObjectSpanHolder {}

    private static ObjectData parseObject(String body) {
        String[] parts = body.split("\\|", -1);
        if (parts.length < 4) return null;
        String id = parts[0];
        if (!id.matches("[0-9a-f]{32}")) return null;
        String name = decode(parts[1]);
        String mime = decode(parts[2]);
        long size = 0;
        try {
            size = Long.parseLong(parts[3]);
        } catch (Throwable ignored) {
        }
        return new ObjectData(id, name, mime, size);
    }

    public static ObjectData objectFromToken(String token) {
        if (token == null) return null;
        if (token.startsWith(OBJECT_PREFIX) && token.endsWith(OBJECT_SUFFIX)) {
            return parseObject(token.substring(OBJECT_PREFIX.length(),
                    token.length() - OBJECT_SUFFIX.length()));
        }
        return null;
    }

    /** Všechny objekty v uloženém textu (pro seznam příloh a obrázků). */
    public static List<ObjectData> objectsIn(String markup) {
        List<ObjectData> out = new ArrayList<>();
        if (markup == null) return out;
        int i = 0;
        while (true) {
            int start = markup.indexOf(OBJECT_PREFIX, i);
            if (start < 0) break;
            int end = markup.indexOf(OBJECT_SUFFIX, start + OBJECT_PREFIX.length());
            if (end < 0) break;
            ObjectData d = parseObject(markup.substring(start + OBJECT_PREFIX.length(), end));
            if (d != null) out.add(d);
            i = end + OBJECT_SUFFIX.length();
        }
        return out;
    }

    private static Drawable drawableFor(Context ctx, ObjectData data) {
        int maxPx = Math.min(900, ctx.getResources().getDisplayMetrics().widthPixels - Ui.dp(ctx, 48));
        if (data.image()) {
            Bitmap b = AttachmentStore.thumbnail(ctx, data.id, maxPx);
            if (b != null) {
                android.graphics.drawable.BitmapDrawable d =
                        new android.graphics.drawable.BitmapDrawable(ctx.getResources(), b);
                int w = b.getWidth();
                int h = b.getHeight();
                int maxH = Ui.dp(ctx, 260);
                if (h > maxH) {
                    w = Math.max(1, w * maxH / h);
                    h = maxH;
                }
                d.setBounds(0, 0, w, h);
                return d;
            }
        }
        Drawable d = ctx.getDrawable(R.drawable.ic_file);
        if (d != null) d.setBounds(0, 0, Ui.dp(ctx, 16), Ui.dp(ctx, 16));
        return d;
    }

    // ---------------------------------------------------------------- serializace

    public static String serialize(CharSequence text) {
        if (text == null) return "";
        StringBuilder out = new StringBuilder(text.length() + 32);
        int n = text.length();
        int lineStart = 0;
        while (lineStart <= n) {
            int nl = TextUtils.indexOf(text, '\n', lineStart);
            int lineEnd = nl < 0 ? n : nl;
            HeadingSpan heading = headingAt(text, lineStart, lineEnd);
            if (heading != null) {
                for (int i = 0; i < heading.level; i++) out.append('#');
                out.append(' ');
            }
            int contentStart = lineStart;
            if (isTaskStart(text, lineStart)) {
                out.append(text.charAt(lineStart) == TASK_DONE ? "[x] " : "[ ] ");
                contentStart = lineStart + 2;
            }
            emitRange(out, text, contentStart, lineEnd, inlineSpans(text, contentStart, lineEnd),
                    new java.util.HashSet<>());
            if (nl < 0) break;
            out.append('\n');
            lineStart = nl + 1;
        }
        return out.toString();
    }

    private static HeadingSpan headingAt(CharSequence text, int start, int end) {
        if (!(text instanceof Spanned)) return null;
        Spanned sp = (Spanned) text;
        HeadingSpan[] hs = sp.getSpans(start, Math.max(start, end), HeadingSpan.class);
        for (HeadingSpan h : hs) {
            int s = sp.getSpanStart(h);
            if (s >= start && s < end + 1) return h;
        }
        return null;
    }

    private static List<Object> inlineSpans(CharSequence text, int start, int end) {
        List<Object> out = new ArrayList<>();
        if (!(text instanceof Spanned) || end <= start) return out;
        Spanned sp = (Spanned) text;
        for (StyleSpan s : sp.getSpans(start, end, StyleSpan.class)) addIfInside(out, sp, s, start, end);
        for (StrikethroughSpan s : sp.getSpans(start, end, StrikethroughSpan.class)) addIfInside(out, sp, s, start, end);
        for (URLSpan s : sp.getSpans(start, end, URLSpan.class)) addIfInside(out, sp, s, start, end);
        for (ImageObjectSpan s : sp.getSpans(start, end, ImageObjectSpan.class)) addIfInside(out, sp, s, start, end);
        for (FileObjectSpan s : sp.getSpans(start, end, FileObjectSpan.class)) addIfInside(out, sp, s, start, end);
        Collections.sort(out, new Comparator<Object>() {
            @Override
            public int compare(Object a, Object b) {
                int sa = sp.getSpanStart(a), sb2 = sp.getSpanStart(b);
                if (sa != sb2) return Integer.compare(sa, sb2);
                return Integer.compare(sp.getSpanEnd(b), sp.getSpanEnd(a));
            }
        });
        return out;
    }

    private static void addIfInside(List<Object> out, Spanned sp, Object span, int start, int end) {
        int s = sp.getSpanStart(span);
        int e = sp.getSpanEnd(span);
        if (s >= start && e <= end && e > s) out.add(span);
    }

    private static boolean serializable(Object span) {
        return span instanceof StyleSpan || span instanceof StrikethroughSpan
                || span instanceof URLSpan || span instanceof NoteObject;
    }

    private static void emitRange(StringBuilder out, CharSequence text, int from, int to,
                                  List<Object> spans, java.util.Set<Object> ancestors) {
        int cursor = from;
        Spanned sp = text instanceof Spanned ? (Spanned) text : null;
        if (sp == null) {
            out.append(text, from, to);
            return;
        }
        for (Object span : spans) {
            int s = sp.getSpanStart(span);
            int e = sp.getSpanEnd(span);
            if (s < cursor || s < from || e > to || e <= s) continue;
            if (s > cursor) out.append(text, cursor, s);
            if (span instanceof NoteObject) {
                out.append(((NoteObject) span).token());
            } else {
                String open = "", close = "";
                if (span instanceof StyleSpan) {
                    int style = ((StyleSpan) span).getStyle();
                    boolean bold = (style & Typeface.BOLD) != 0;
                    boolean italic = (style & Typeface.ITALIC) != 0;
                    if (bold) open += "**";
                    if (italic) open += "_";
                    if (italic) close = "_";
                    if (bold) close += "**";
                } else if (span instanceof StrikethroughSpan) {
                    open = "~~";
                    close = "~~";
                } else if (span instanceof URLSpan) {
                    open = "[";
                    close = "](" + ((URLSpan) span).getURL() + ")";
                }
                out.append(open);
                ancestors.add(span);
                emitRange(out, text, s, e, spansInside(sp, s, e, ancestors), ancestors);
                ancestors.remove(span);
                out.append(close);
            }
            cursor = e;
        }
        if (cursor < to) out.append(text, cursor, to);
    }

    /**
     * Ukládané rozsahy uvnitř právě zpracovaného rozsahu, bez něj a jeho
     * nadřazených (stejně dlouhé rozsahy by se jinak vnořovaly donekonečna).
     */
    private static List<Object> spansInside(Spanned sp, int start, int end, java.util.Set<Object> ancestors) {
        List<Object> out = new ArrayList<>();
        for (Object span : sp.getSpans(start, end, Object.class)) {
            if (!serializable(span) || ancestors.contains(span)) continue;
            int s = sp.getSpanStart(span);
            int e = sp.getSpanEnd(span);
            if (s >= start && e <= end && e > s) out.add(span);
        }
        Collections.sort(out, new Comparator<Object>() {
            @Override
            public int compare(Object a, Object b) {
                int sa = sp.getSpanStart(a), sb2 = sp.getSpanStart(b);
                if (sa != sb2) return Integer.compare(sa, sb2);
                return Integer.compare(sp.getSpanEnd(b), sp.getSpanEnd(a));
            }
        });
        return out;
    }

    /** Nastaví nebo odebere nadpis na všech řádcích výběru. */
    public static void toggleHeading(Editable text, int level, int selStart, int selEnd,
                                     Style style) {
        int from = Math.max(0, Math.min(selStart, selEnd));
        int to = Math.max(0, Math.min(text.length(), Math.max(selStart, selEnd)));
        int lineStart = from;
        while (lineStart > 0 && text.charAt(lineStart - 1) != '\n') lineStart--;
        int lineEnd = to;
        while (lineEnd < text.length() && text.charAt(lineEnd) != '\n') lineEnd++;
        // Odeber staré nadpisy na dotčených řádcích.
        for (HeadingSpan h : text.getSpans(lineStart, lineEnd, HeadingSpan.class)) {
            int hs = text.getSpanStart(h);
            int he = text.getSpanEnd(h);
            if (hs <= lineEnd && he >= lineStart) text.removeSpan(h);
        }
        if (level <= 0) return;
        int pos = lineStart;
        while (pos <= lineEnd) {
            int nl = text.toString().indexOf('\n', pos);
            int end = nl < 0 || nl > lineEnd ? lineEnd : nl;
            if (end > pos) {
                text.setSpan(new HeadingSpan(level, style.headingSp(level),
                                style.headingSpace, style.blockSpace),
                        pos, end, Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
            }
            if (nl < 0 || nl >= lineEnd) break;
            pos = nl + 1;
        }
    }

    public static Style style(int fontSp, int headingStep, int headingSpace, int blockSpace) {
        return new Style(fontSp, headingStep, headingSpace, blockSpace);
    }

    // ---------------------------------------------------------------- objekty v editoru

    public static NoteObject findObject(Spanned text, int pos) {
        if (text == null || text.length() == 0) return null;
        int at = Math.max(0, Math.min(text.length() - 1, pos));
        NoteObject exact = objectAt(text, at, at + 1);
        if (exact != null) return exact;
        if (at > 0) return objectAt(text, at - 1, at);
        return null;
    }

    private static NoteObject objectAt(Spanned text, int start, int end) {
        if (start >= end) return null;
        FileObjectSpan[] files = text.getSpans(start, end, FileObjectSpan.class);
        if (files.length > 0) return files[0];
        ImageObjectSpan[] images = text.getSpans(start, end, ImageObjectSpan.class);
        if (images.length > 0) return images[0];
        return null;
    }

    public static void removeObject(Editable text, NoteObject obj) {
        deleteObject(text, obj);
    }

    /** Odstraní objekt i s okolními značkami přímo v textu (Spannable). */
    /** Najde vložený objekt podle ID přílohy (pro seznam příloh). */
    public static NoteObject findObjectByAttachment(Spanned text, String attachmentId) {
        if (text == null || attachmentId == null) return null;
        for (FileObjectSpan f : text.getSpans(0, text.length(), FileObjectSpan.class)) {
            if (attachmentId.equals(f.attachmentId())) return f;
        }
        for (ImageObjectSpan i : text.getSpans(0, text.length(), ImageObjectSpan.class)) {
            if (attachmentId.equals(i.attachmentId())) return i;
        }
        return null;
    }

    public static void deleteObject(Editable text, NoteObject obj) {
        if (text == null) return;
        int s = text.getSpanStart(obj);
        int e = text.getSpanEnd(obj);
        if (s >= 0 && e > s) text.delete(s, e);
    }

    /** Obrázek otevře v prohlížeči se všemi obrázky poznámky (předchozí / další). */
    public static void openObject(Context ctx, NoteObject obj, String notebookId, Spanned all) {
        if (obj != null && obj.image() && all != null && AttachmentStore.exists(ctx, obj.attachmentId())) {
            java.util.List<com.otutom.notes.ImageViewerActivity.Item> items = new java.util.ArrayList<>();
            int index = 0;
            NoteObject[] objs = all.getSpans(0, all.length(), NoteObject.class);
            java.util.Arrays.sort(objs, (a, b) -> all.getSpanStart(a) - all.getSpanStart(b));
            for (NoteObject o : objs) {
                if (!o.image() || !AttachmentStore.exists(ctx, o.attachmentId())) continue;
                if (o.attachmentId().equals(obj.attachmentId())) index = items.size();
                items.add(new com.otutom.notes.ImageViewerActivity.Item(o.attachmentId(),
                        o.displayName(), o.mime()));
            }
            if (!items.isEmpty()) {
                com.otutom.notes.ImageViewerActivity.open(ctx, items, index);
                return;
            }
        }
        openObject(ctx, obj, notebookId);
    }

    public static void openObject(Context ctx, NoteObject obj, String notebookId) {
        if (obj == null) return;
        if (!AttachmentStore.exists(ctx, obj.attachmentId())) {
            com.otutom.notes.App app = com.otutom.notes.App.get(ctx);
            if (app != null) {
                app.engine.requestNoteAttachment(obj.attachmentId(), notebookId);
            }
            Ui.toast(ctx, ctx.getString(R.string.attachment_downloading));
            return;
        }
        Uri uri = AttachmentProvider.uriFor(obj.attachmentId());
        Intent i = new Intent(Intent.ACTION_VIEW);
        i.setDataAndType(uri, obj.mime() == null || obj.mime().isEmpty()
                ? "*/*" : obj.mime());
        i.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION | Intent.FLAG_ACTIVITY_NEW_TASK);
        try {
            ctx.startActivity(i);
        } catch (Throwable t) {
            Ui.toast(ctx, ctx.getString(R.string.no_app_for_file));
        }
    }

    public static int headingLevelAt(CharSequence text, int pos) {
        if (!(text instanceof Spanned)) return 0;
        Spanned sp = (Spanned) text;
        HeadingSpan[] hs = sp.getSpans(Math.max(0, pos), Math.min(text.length(), pos + 1),
                HeadingSpan.class);
        return hs.length == 0 ? 0 : hs[0].level;
    }

    /** Dorovná mezery pod odstavci i po psaní v editoru. */
    public static void refreshBlockSpacing(Spannable text, Style style) {
        if (text == null || style == null) return;
        for (SpaceSpan old : text.getSpans(0, text.length(), SpaceSpan.class)) {
            text.removeSpan(old);
        }
        if (style.blockSpace <= 0) return;
        String src = text.toString();
        int lineStart = 0;
        while (lineStart <= src.length()) {
            int nl = src.indexOf('\n', lineStart);
            int lineEnd = nl < 0 ? src.length() : nl;
            if (lineEnd > lineStart) {
                HeadingSpan[] hs = text.getSpans(lineStart, lineEnd, HeadingSpan.class);
                boolean heading = false;
                for (HeadingSpan h : hs) {
                    int s = text.getSpanStart(h);
                    int e = text.getSpanEnd(h);
                    if (s < lineEnd && e > lineStart) {
                        heading = true;
                        break;
                    }
                }
                if (!heading) {
                    text.setSpan(new SpaceSpan(0, style.blockSpace), lineStart, lineEnd,
                            Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
                }
            }
            if (nl < 0) break;
            lineStart = nl + 1;
        }
    }

    // ---------------------------------------------------------------- úkoly

    /** Řádek začíná značkou úkolu „☐ “ nebo „☑ “. */
    public static boolean isTaskStart(CharSequence text, int i) {
        if (text == null || i < 0 || i + 1 >= text.length()) return false;
        if (i > 0 && text.charAt(i - 1) != '\n') return false;
        char c = text.charAt(i);
        return (c == TASK_OPEN || c == TASK_DONE) && text.charAt(i + 1) == ' ';
    }

    /** Zaškrtávací políčko místo značky úkolu (velikost podle písma řádku). */
    public static final class TaskBoxSpan extends ReplacementSpan {
        public final boolean done;

        TaskBoxSpan(boolean done) {
            this.done = done;
        }

        static float box(Paint p) {
            return p.getTextSize() * 0.95f;
        }

        @Override
        public int getSize(Paint paint, CharSequence text, int start, int end,
                           Paint.FontMetricsInt fm) {
            if (fm != null) {
                Paint.FontMetricsInt m = paint.getFontMetricsInt();
                fm.ascent = m.ascent;
                fm.descent = m.descent;
                fm.top = m.top;
                fm.bottom = m.bottom;
            }
            return Math.round(box(paint) * 1.3f);
        }

        @Override
        public void draw(Canvas canvas, CharSequence text, int start, int end, float x,
                         int top, int y, int bottom, Paint paint) {
            float s = box(paint);
            Paint.FontMetrics m = paint.getFontMetrics();
            float cy = y + (m.ascent + m.descent) / 2f;
            float l = x + s * 0.08f;
            RectF r = new RectF(l, cy - s / 2f, l + s, cy + s / 2f);
            float rad = s * 0.2f;
            Paint p = new Paint(Paint.ANTI_ALIAS_FLAG);
            if (done) {
                p.setStyle(Paint.Style.FILL);
                p.setColor(Ui.GREEN);
                canvas.drawRoundRect(r, rad, rad, p);
                p.setStyle(Paint.Style.STROKE);
                p.setColor(Color.WHITE);
                p.setStrokeWidth(Math.max(2f, s * 0.12f));
                p.setStrokeCap(Paint.Cap.ROUND);
                p.setStrokeJoin(Paint.Join.ROUND);
                android.graphics.Path path = new android.graphics.Path();
                path.moveTo(r.left + s * 0.22f, cy + s * 0.02f);
                path.lineTo(r.left + s * 0.42f, cy + s * 0.22f);
                path.lineTo(r.left + s * 0.78f, cy - s * 0.2f);
                canvas.drawPath(path, p);
            } else {
                p.setStyle(Paint.Style.STROKE);
                p.setColor(Ui.TEXT2);
                float w = Math.max(2f, s * 0.1f);
                p.setStrokeWidth(w);
                r.inset(w / 2f, w / 2f);
                canvas.drawRoundRect(r, rad, rad, p);
            }
        }
    }

    /** Splněný úkol: přeškrtnutý, ale dál čitelný (tlumená barva). */
    public static final class TaskDoneSpan extends android.text.style.CharacterStyle
            implements android.text.style.UpdateAppearance {
        @Override
        public void updateDrawState(TextPaint tp) {
            tp.setStrikeThruText(true);
            tp.setColor(Ui.TEXT2);
        }
    }

    /** Víceřádkový úkol: zalomené řádky začínají pod textem, ne pod políčkem. */
    public static final class TaskIndentSpan implements android.text.style.LeadingMarginSpan {
        final int rest;

        TaskIndentSpan(int rest) {
            this.rest = rest;
        }

        @Override
        public int getLeadingMargin(boolean first) {
            return first ? 0 : rest;
        }

        @Override
        public void drawLeadingMargin(Canvas c, Paint p, int x, int dir, int top, int baseline,
                                      int bottom, CharSequence text, int start, int end,
                                      boolean first, Layout layout) {
        }
    }

    private static int lineEndAt(String s, int pos) {
        int nl = s.indexOf('\n', pos);
        return nl < 0 ? s.length() : nl;
    }

    private static boolean hasSpan(Spannable text, Class<?> cls, int start, int end) {
        for (Object o : text.getSpans(start, end, cls)) {
            if (text.getSpanStart(o) == start && text.getSpanEnd(o) == end) return true;
        }
        return false;
    }

    /**
     * Dorovná vzhled úkolů (políčko, přeškrtnutí, odsazení) podle textu.
     * Volá se po každé změně; mění jen řádky, kde vzhled nesedí.
     */
    public static void refreshTasks(Context ctx, Spannable text, Style style) {
        if (text == null) return;
        String s = text.toString();
        int n = s.length();
        for (TaskBoxSpan b : text.getSpans(0, n, TaskBoxSpan.class)) {
            int st = text.getSpanStart(b), en = text.getSpanEnd(b);
            if (en != st + 1 || !isTaskStart(s, st) || (s.charAt(st) == TASK_DONE) != b.done) {
                text.removeSpan(b);
            }
        }
        for (TaskDoneSpan d : text.getSpans(0, n, TaskDoneSpan.class)) {
            int st = text.getSpanStart(d), en = text.getSpanEnd(d);
            int ls = st - 2;
            if (ls < 0 || !isTaskStart(s, ls) || s.charAt(ls) != TASK_DONE || en != lineEndAt(s, st)) {
                text.removeSpan(d);
            }
        }
        for (TaskIndentSpan d : text.getSpans(0, n, TaskIndentSpan.class)) {
            int st = text.getSpanStart(d), en = text.getSpanEnd(d);
            if (!isTaskStart(s, st) || en != lineEndAt(s, st)) text.removeSpan(d);
        }
        int indent = -1;
        int pos = 0;
        while (pos < n) {
            int end = lineEndAt(s, pos);
            if (isTaskStart(s, pos)) {
                boolean done = s.charAt(pos) == TASK_DONE;
                if (!hasSpan(text, TaskBoxSpan.class, pos, pos + 1)) {
                    text.setSpan(new TaskBoxSpan(done), pos, pos + 1, Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
                }
                if (!hasSpan(text, TaskIndentSpan.class, pos, end)) {
                    if (indent < 0) {
                        TextPaint tp = new TextPaint();
                        float px = (style == null ? 16 : style.fontSp)
                                * ctx.getResources().getDisplayMetrics().scaledDensity;
                        tp.setTextSize(px);
                        indent = Math.round(px * 0.95f * 1.3f + tp.measureText(" "));
                    }
                    text.setSpan(new TaskIndentSpan(indent), pos, end, Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
                }
                if (done && end > pos + 2 && !hasSpan(text, TaskDoneSpan.class, pos + 2, end)) {
                    text.setSpan(new TaskDoneSpan(), pos + 2, end, Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
                }
            }
            pos = end + 1;
        }
    }

    /** Po doručení souboru vymění zástupnou ikonu obrázku za skutečný náhled. */
    public static void refreshObjectDrawables(Context ctx, Spannable text) {
        if (ctx == null || text == null) return;
        for (ImageObjectSpan old : text.getSpans(0, text.length(), ImageObjectSpan.class)) {
            if (!AttachmentStore.exists(ctx, old.attachmentId())) continue;
            ObjectData data = new ObjectData(old.attachmentId(), old.displayName(),
                    old.mime(), old.size());
            Drawable d = drawableFor(ctx, data);
            if (d == null) continue;
            int start = text.getSpanStart(old);
            int end = text.getSpanEnd(old);
            if (start < 0 || end <= start) continue;
            text.removeSpan(old);
            text.setSpan(new ImageObjectSpan(ctx, data, d), start, end,
                    Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
        }
    }

    // ---------------------------------------------------------------- pomocné

    private static String encode(String s) {
        if (s == null) s = "";
        return Base64.encodeToString(s.getBytes(StandardCharsets.UTF_8),
                Base64.URL_SAFE | Base64.NO_WRAP | Base64.NO_PADDING);
    }

    private static String decode(String s) {
        try {
            byte[] b = Base64.decode(s, Base64.URL_SAFE | Base64.NO_WRAP | Base64.NO_PADDING);
            return new String(b, StandardCharsets.UTF_8);
        } catch (Throwable t) {
            return "";
        }
    }
}
