package com.otutom.notes.plugin;

import java.awt.geom.Path2D;
import java.awt.geom.Rectangle2D;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.Paths;

/**
 * SvgIcon: čtení ikon doplňků a průchod cestou (oblouky). java SvgIconTest [ikona.svg … [--png složka]]
 * Bez argumentů zkontroluje vestavěné případy; s --png nakreslí ikony do PNG 96×96 (náhled pro autora).
 */
public final class SvgIconTest {
    static int fails;

    static void check(boolean ok, String what) {
        if (!ok) { fails++; System.out.println("CHYBA: " + what); }
    }

    static Path2D path(SvgIcon icon) {
        Path2D.Double p = new Path2D.Double(icon.evenOdd ? Path2D.WIND_EVEN_ODD : Path2D.WIND_NON_ZERO);
        for (String d : icon.paths) {
            SvgIcon.trace(d, new SvgIcon.Sink() {
                public void moveTo(float x, float y) { p.moveTo(x, y); }
                public void lineTo(float x, float y) { p.lineTo(x, y); }
                public void cubicTo(float a, float b, float c, float e, float x, float y) { p.curveTo(a, b, c, e, x, y); }
                public void quadTo(float a, float b, float x, float y) { p.quadTo(a, b, x, y); }
                public void close() { p.closePath(); }
            });
        }
        return p;
    }

    static SvgIcon svg(String body) throws Exception {
        return SvgIcon.read(body.getBytes("UTF-8"));
    }

    static boolean fails(String body) {
        try { svg(body); return false; } catch (Exception e) { return true; }
    }

    public static void main(String[] a) throws Exception {
        // Půlkruh: sweep 1 jde přes (10, -10) (osa y dolů), sweep 0 přes (10, 10); rozměr 20 × 10.
        Rectangle2D up = path(svg("<svg viewBox='0 0 20 20'><path d='M0 0A10 10 0 0 1 20 0'/></svg>")).getBounds2D();
        check(Math.abs(up.getMinY() + 10) < 0.05 && Math.abs(up.getMaxY()) < 0.05 && Math.abs(up.getWidth() - 20) < 0.05, "oblouk sweep 1: " + up);
        Rectangle2D down = path(svg("<svg viewBox='0 0 20 20'><path d='m0 0a10 10 0 0 0 20 0z'/></svg>")).getBounds2D();
        check(Math.abs(down.getMaxY() - 10) < 0.05, "oblouk sweep 0: " + down);
        // Malý poloměr se zvětší (SVG F.6.6), slepené příznaky „0 1 0“ jako „010“ a čísla „-.5.5“.
        Rectangle2D big = path(svg("<svg viewBox='0 0 9 9'><path d='M0 0A1 1 0 0120 0'/></svg>")).getBounds2D();
        check(Math.abs(big.getMinY() + 10) < 0.05, "zvětšený poloměr: " + big);
        Rectangle2D packed = path(svg("<svg viewBox='0 0 9 9'><path d='M1-.5.5.5h2v-1z'/></svg>")).getBounds2D();
        check(Math.abs(packed.getMinX() - 0.5) < 1e-6 && Math.abs(packed.getMaxX() - 2.5) < 1e-6 && Math.abs(packed.getMinY() + 0.5) < 1e-6, "slepená čísla: " + packed);
        // Hladké křivky S a T zrcadlí řídicí bod.
        Rectangle2D s = path(svg("<svg viewBox='0 0 9 9'><path d='M0 0C0 10 10 10 10 0S20-10 20 0'/></svg>")).getBounds2D();
        check(s.getMinY() < -7 && s.getMaxY() > 7, "S: " + s);
        Rectangle2D t = path(svg("<svg viewBox='0 0 9 9'><path d='M0 0Q5 10 10 0T20 0'/></svg>")).getBounds2D();
        check(t.getMinY() < -4 && t.getMaxY() > 4, "T: " + t);
        check(svg("<svg viewBox='0 0 9 9'><path fill-rule=\"evenodd\" d='M0 0h1'/></svg>").evenOdd && svg("<svg viewBox='0 0 9 9' style='fill-rule: evenodd'><path d='M0 0h1'/></svg>").evenOdd
                && !svg("<svg viewBox='0 0 9 9'><path d='M0 0h1'/></svg>").evenOdd, "fill-rule");
        // Neplatné ikony balíček odmítne.
        check(fails("<svg><path d='M0 0h1'/></svg>"), "bez viewBox");
        check(fails("<svg viewBox='0 0 0 9'><path d='M0 0h1'/></svg>"), "nulová šířka");
        check(fails("<svg viewBox='0 0 9 9'></svg>"), "bez cesty");
        check(fails("<svg viewBox='0 0 9 9'><path d='M0 0 url(x)'/></svg>"), "cizí znaky");
        check(fails("<svg viewBox='0 0 9 9'><path d='" + "M0 0".repeat(9000) + "'/></svg>"), "velikost");
        try {
            path(svg("<svg viewBox='0 0 9 9'><path d='10 10'/></svg>"));
            check(false, "cesta bez příkazu");
        } catch (IllegalArgumentException e) {
            check(true, "");
        }
        // Soubory: celá ikona leží ve viewBox; volitelně náhled PNG.
        Path png = null;
        for (int i = 0; i < a.length; i++) {
            if (a[i].equals("--png")) { png = Paths.get(a[++i]); continue; }
            SvgIcon icon = SvgIcon.read(Files.readAllBytes(Paths.get(a[i])));
            Path2D p = path(icon);
            Rectangle2D b = p.getBounds2D();
            check(b.getMinX() >= icon.x - 1 && b.getMinY() >= icon.y - 1 && b.getMaxX() <= icon.x + icon.width + 1 && b.getMaxY() <= icon.y + icon.height + 1
                    && b.getWidth() > icon.width / 3, a[i] + ": mimo viewBox " + b);
            if (png != null) {
                java.awt.image.BufferedImage img = new java.awt.image.BufferedImage(96, 96, java.awt.image.BufferedImage.TYPE_INT_RGB);
                java.awt.Graphics2D g = img.createGraphics();
                g.setColor(java.awt.Color.WHITE);
                g.fillRect(0, 0, 96, 96);
                g.setRenderingHint(java.awt.RenderingHints.KEY_ANTIALIASING, java.awt.RenderingHints.VALUE_ANTIALIAS_ON);
                g.scale(96 / icon.width, 96 / icon.height);
                g.translate(-icon.x, -icon.y);
                g.setColor(java.awt.Color.BLACK);
                g.fill(p);
                javax.imageio.ImageIO.write(img, "png", png.resolve(Paths.get(a[i]).getParent().getFileName() + ".png").toFile());
            }
        }
        if (fails > 0) throw new AssertionError(fails + " chyb");
        System.out.println("Ikony SVG: OK");
    }
}
