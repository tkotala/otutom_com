package com.otutom.notes.plugin;

import com.otutom.notes.core.Lang;
import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

/**
 * Vlastní ikona sekce doplňku (od 0.9.27, manifest sekce.svg): jednobarevné SVG s viewBox a prvky path d, aplikace ji obarví.
 * Ostatní obsah SVG se pomíjí. Shodně s SvgIcon.cs; kreslení (trace) jen pro Android, Windows má Geometry.Parse.
 */
public final class SvgIcon {
    public static final int MAX_BYTES = 32 * 1024, MAX_PATHS = 20;
    private static final Pattern VIEW_BOX = Pattern.compile("<svg\\b[^>]*?\\sviewBox\\s*=\\s*[\"']([^\"']*)[\"']");
    private static final Pattern PATH = Pattern.compile("<path\\b[^>]*?\\sd\\s*=\\s*[\"']([^\"']*)[\"']");
    private static final Pattern EVEN_ODD = Pattern.compile("fill-rule\\s*[=:]\\s*[\"']?evenodd");
    private static final Pattern DATA = Pattern.compile("[MmZzLlHhVvCcSsQqTtAaEe0-9.,+\\- \\t\\r\\n]+");

    public final float x, y, width, height;
    public final List<String> paths;
    /** fill-rule="evenodd" kdekoli v souboru = vyplňovat sudý–lichý (jinak nonzero jako SVG). */
    public final boolean evenOdd;

    private SvgIcon(float[] box, List<String> paths, boolean evenOdd) {
        this.evenOdd = evenOdd;
        x = box[0];
        y = box[1];
        width = box[2];
        height = box[3];
        this.paths = Collections.unmodifiableList(paths);
    }

    public static SvgIcon read(byte[] svg) throws IOException {
        if (svg == null) throw new IOException(Lang.t("V balíčku chybí ikona sekce"));
        if (svg.length > MAX_BYTES) throw new IOException(Lang.t("Ikona sekce je větší než 32 kB"));
        String s = new String(svg, StandardCharsets.UTF_8);
        Matcher v = VIEW_BOX.matcher(s);
        if (!v.find()) throw new IOException(Lang.t("Ikona sekce nemá viewBox"));
        String[] p = v.group(1).trim().split("[\\s,]+");
        float[] box = new float[4];
        try {
            if (p.length != 4) throw new NumberFormatException();
            for (int i = 0; i < 4; i++) box[i] = Float.parseFloat(p[i]);
        } catch (NumberFormatException e) {
            throw new IOException(Lang.t("Ikona sekce má neplatný viewBox"));
        }
        if (!(box[2] > 0 && box[3] > 0) || Float.isInfinite(box[2]) || Float.isInfinite(box[3])) throw new IOException(Lang.t("Ikona sekce má neplatný viewBox"));
        List<String> paths = new ArrayList<>();
        for (Matcher m = PATH.matcher(s); m.find(); ) {
            String d = m.group(1).trim();
            if (d.isEmpty() || !DATA.matcher(d).matches()) throw new IOException(Lang.t("Ikona sekce má neplatnou cestu"));
            paths.add(d);
        }
        if (paths.isEmpty() || paths.size() > MAX_PATHS) throw new IOException(Lang.t("Ikona sekce musí mít 1–20 cest"));
        return new SvgIcon(box, paths, EVEN_ODD.matcher(s).find());
    }

    /** Kam se kreslí: absolutní souřadnice, oblouky už převedené na Bézierovy křivky. */
    public interface Sink {
        void moveTo(float x, float y);
        void lineTo(float x, float y);
        void cubicTo(float x1, float y1, float x2, float y2, float x, float y);
        void quadTo(float x1, float y1, float x, float y);
        void close();
    }

    /** Projde data cesty SVG (M L H V C S Q T A Z, malá písmena relativně). Chyba = IllegalArgumentException. */
    public static void trace(String d, Sink out) {
        Tokens t = new Tokens(d);
        float cx = 0, cy = 0, sx = 0, sy = 0, lx = 0, ly = 0;
        char prev = ' ', cmd = ' ';
        while (t.more()) {
            if (t.isCommand()) cmd = t.command();
            else if (cmd == ' ' || cmd == 'Z' || cmd == 'z') throw new IllegalArgumentException(Lang.t("chybí příkaz"));
            boolean rel = Character.isLowerCase(cmd);
            float ox = rel ? cx : 0, oy = rel ? cy : 0;
            switch (Character.toUpperCase(cmd)) {
                case 'M':
                    cx = ox + t.num(); cy = oy + t.num(); sx = cx; sy = cy;
                    out.moveTo(cx, cy);
                    cmd = rel ? 'l' : 'L';
                    prev = 'M';
                    continue;
                case 'L': cx = ox + t.num(); cy = oy + t.num(); out.lineTo(cx, cy); break;
                case 'H': cx = ox + t.num(); out.lineTo(cx, cy); break;
                case 'V': cy = oy + t.num(); out.lineTo(cx, cy); break;
                case 'C': {
                    float x1 = ox + t.num(), y1 = oy + t.num(), x2 = ox + t.num(), y2 = oy + t.num();
                    cx = ox + t.num(); cy = oy + t.num();
                    out.cubicTo(x1, y1, x2, y2, cx, cy);
                    lx = x2; ly = y2;
                    break;
                }
                case 'S': {
                    boolean c = "CcSs".indexOf(prev) >= 0;
                    float x1 = c ? 2 * cx - lx : cx, y1 = c ? 2 * cy - ly : cy, x2 = ox + t.num(), y2 = oy + t.num();
                    cx = ox + t.num(); cy = oy + t.num();
                    out.cubicTo(x1, y1, x2, y2, cx, cy);
                    lx = x2; ly = y2;
                    break;
                }
                case 'Q': {
                    float x1 = ox + t.num(), y1 = oy + t.num();
                    cx = ox + t.num(); cy = oy + t.num();
                    out.quadTo(x1, y1, cx, cy);
                    lx = x1; ly = y1;
                    break;
                }
                case 'T': {
                    boolean q = "QqTt".indexOf(prev) >= 0;
                    float x1 = q ? 2 * cx - lx : cx, y1 = q ? 2 * cy - ly : cy;
                    cx = ox + t.num(); cy = oy + t.num();
                    out.quadTo(x1, y1, cx, cy);
                    lx = x1; ly = y1;
                    break;
                }
                case 'A': {
                    float rx = Math.abs(t.num()), ry = Math.abs(t.num()), rot = t.num();
                    boolean large = t.flag(), sweep = t.flag();
                    float x = ox + t.num(), y = oy + t.num();
                    arc(out, cx, cy, x, y, rx, ry, rot, large, sweep);
                    cx = x; cy = y;
                    break;
                }
                case 'Z':
                    out.close();
                    cx = sx; cy = sy;
                    break;
                default: throw new IllegalArgumentException(Lang.t("neznámý příkaz {0}", cmd));
            }
            prev = cmd;
        }
    }

    /** Oblouk podle SVG 1.1 F.6 (střed, úhly), po čtvrtinách na kubické křivky. */
    private static void arc(Sink out, float x1, float y1, float x2, float y2, float rx, float ry, float rotDeg, boolean large, boolean sweep) {
        if (x1 == x2 && y1 == y2) return;
        if (rx == 0 || ry == 0) { out.lineTo(x2, y2); return; }
        double phi = Math.toRadians(rotDeg), cos = Math.cos(phi), sin = Math.sin(phi);
        double dx = (x1 - x2) / 2.0, dy = (y1 - y2) / 2.0;
        double x1p = cos * dx + sin * dy, y1p = -sin * dx + cos * dy;
        double rxs = (double) rx * rx, rys = (double) ry * ry;
        double lambda = x1p * x1p / rxs + y1p * y1p / rys;
        if (lambda > 1) {
            double k = Math.sqrt(lambda);
            rx *= k; ry *= k;
            rxs = (double) rx * rx; rys = (double) ry * ry;
        }
        double num = rxs * rys - rxs * y1p * y1p - rys * x1p * x1p, den = rxs * y1p * y1p + rys * x1p * x1p;
        double coef = (large == sweep ? -1 : 1) * Math.sqrt(Math.max(0, num / den));
        double cxp = coef * rx * y1p / ry, cyp = -coef * ry * x1p / rx;
        double ccx = cos * cxp - sin * cyp + (x1 + x2) / 2.0, ccy = sin * cxp + cos * cyp + (y1 + y2) / 2.0;
        double t1 = Math.atan2((y1p - cyp) / ry, (x1p - cxp) / rx);
        double dt = Math.atan2((-y1p - cyp) / ry, (-x1p - cxp) / rx) - t1;
        if (sweep && dt < 0) dt += 2 * Math.PI;
        else if (!sweep && dt > 0) dt -= 2 * Math.PI;
        int n = (int) Math.ceil(Math.abs(dt) / (Math.PI / 2) - 1e-9);
        double step = dt / n, k = 4.0 / 3.0 * Math.tan(step / 4);
        double a = t1;
        for (int i = 0; i < n; i++) {
            double b = a + step;
            double ca = Math.cos(a), sa = Math.sin(a), cb = Math.cos(b), sb = Math.sin(b);
            double p1x = ca - k * sa, p1y = sa + k * ca, p2x = cb + k * sb, p2y = sb - k * cb;
            out.cubicTo(px(ccx, cos, sin, rx, ry, p1x, p1y), py(ccy, cos, sin, rx, ry, p1x, p1y),
                    px(ccx, cos, sin, rx, ry, p2x, p2y), py(ccy, cos, sin, rx, ry, p2x, p2y),
                    i == n - 1 ? x2 : px(ccx, cos, sin, rx, ry, cb, sb), i == n - 1 ? y2 : py(ccy, cos, sin, rx, ry, cb, sb));
            a = b;
        }
    }

    private static float px(double c, double cos, double sin, double rx, double ry, double ux, double uy) {
        return (float) (c + cos * rx * ux - sin * ry * uy);
    }

    private static float py(double c, double cos, double sin, double rx, double ry, double ux, double uy) {
        return (float) (c + sin * rx * ux + cos * ry * uy);
    }

    private static final class Tokens {
        private final String s;
        private int i;

        Tokens(String s) { this.s = s; }

        private void skip() {
            while (i < s.length() && (Character.isWhitespace(s.charAt(i)) || s.charAt(i) == ',')) i++;
        }

        boolean more() { skip(); return i < s.length(); }

        boolean isCommand() { skip(); return i < s.length() && Character.isLetter(s.charAt(i)) && s.charAt(i) != 'e' && s.charAt(i) != 'E'; }

        char command() { skip(); return s.charAt(i++); }

        boolean flag() {
            skip();
            if (i >= s.length() || (s.charAt(i) != '0' && s.charAt(i) != '1')) throw new IllegalArgumentException(Lang.t("chybí příznak oblouku"));
            return s.charAt(i++) == '1';
        }

        float num() {
            skip();
            int st = i;
            if (i < s.length() && (s.charAt(i) == '+' || s.charAt(i) == '-')) i++;
            boolean dot = false, digits = false;
            while (i < s.length()) {
                char c = s.charAt(i);
                if (c >= '0' && c <= '9') { digits = true; i++; }
                else if (c == '.' && !dot) { dot = true; i++; }
                else break;
            }
            if (digits && i < s.length() && (s.charAt(i) == 'e' || s.charAt(i) == 'E')) {
                int save = i++;
                if (i < s.length() && (s.charAt(i) == '+' || s.charAt(i) == '-')) i++;
                int ds = i;
                while (i < s.length() && Character.isDigit(s.charAt(i))) i++;
                if (i == ds) i = save;
            }
            if (!digits) throw new IllegalArgumentException(Lang.t("chybí číslo na pozici {0}", st));
            return Float.parseFloat(s.substring(st, i));
        }
    }
}
