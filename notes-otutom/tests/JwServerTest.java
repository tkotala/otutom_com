package com.otutom.notes.plugin;

import com.otutom.notes.core.Json;

import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Paths;
import java.time.LocalDateTime;
import java.util.ArrayList;
import java.util.Collections;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.TreeMap;

/** JwServer: stejné případy windows/vectors/jwserver.json čte i C# JwServerTests. */
public final class JwServerTest {
    private static int num(Object o) { return o == null ? 0 : ((Number) o).intValue(); }

    private static byte[] hex(Object o) {
        String s = (String) o;
        byte[] b = new byte[s.length() / 2];
        for (int i = 0; i < b.length; i++) b[i] = (byte) Integer.parseInt(s.substring(2 * i, 2 * i + 2), 16);
        return b;
    }

    /** [číslo, název, otisk, den změny, nový] */
    private static JwServer.Article art(Object o) {
        List<?> r = (List<?>) o;
        JwServer.Article a = new JwServer.Article();
        a.id = ((Number) r.get(0)).longValue();
        a.title = (String) r.get(1);
        a.print = (String) r.get(2);
        if (r.size() > 3) { a.changed = (String) r.get(3); a.added = num(r.get(4)) == 1; }
        return a;
    }

    private static List<JwServer.Article> arts(Object l) {
        List<JwServer.Article> out = new ArrayList<>();
        for (Object o : (List<?>) l) out.add(art(o));
        return out;
    }

    private static JwServer.Publication pub(Object o) {
        List<?> r = (List<?>) o;
        JwServer.Publication p = JwServer.publication((String) r.get(0), num(r.get(1)), num(r.get(2)), (String) r.get(3), (String) r.get(4), (String) r.get(5), (String) r.get(6), num(r.get(7)));
        if (p != null && r.size() > 8) { p.articles = num(r.get(8)); p.changed = (String) r.get(9); }
        return p;
    }

    private static List<JwServer.Publication> pubs(Object l) {
        List<JwServer.Publication> out = new ArrayList<>();
        for (Object o : (List<?>) l) out.add(pub(o));
        return out;
    }

    private static Object records(Map<String, String> m) throws IOException {
        Map<String, Object> out = new LinkedHashMap<>();
        for (Map.Entry<String, String> e : m.entrySet()) out.put(e.getKey(), Json.parse(e.getValue()));
        return out;
    }

    private static Object run(String op, Object v, PluginPackage pkg) throws IOException {
        switch (op) {
            case "otisk": {
                JwServer.Prints p = new JwServer.Prints();
                try {
                    for (Object o : (List<?>) v) { List<?> r = (List<?>) o; p.word((String) r.get(0), hex(r.get(1)), hex(r.get(2)), hex(r.get(3))); }
                } catch (IllegalArgumentException e) { return null; }
                Map<String, Object> out = new LinkedHashMap<>();
                for (int i = 0; i < 1000; i++) if (p.of(i) != null) out.put("" + i, p.of(i));
                return out;
            }
            case "obsah": return JwServer.contentPrint(hex(v));
            case "sloucit": {
                Map<?, ?> m = (Map<?, ?>) v;
                List<JwServer.Article> now = arts(m.get("nove"));
                boolean any = JwServer.merge(arts(m.get("stare")), now, (Boolean) m.get("sledovat"), "2027-01-02");
                List<Object> l = new ArrayList<>();
                for (JwServer.Article a : now) l.add(java.util.Arrays.asList(a.changed, a.added ? 1.0 : 0.0));
                return java.util.Arrays.asList(any, l);
            }
            case "clanek": {
                List<?> r = (List<?>) v;
                JwServer.Article a = JwServer.article(num(r.get(0)), (String) r.get(1), (String) r.get(2), (String) r.get(3), (String) r.get(4), "x");
                return a == null ? null : java.util.Arrays.asList(a.title, a.above);
            }
            case "zaznamy": {
                Map<?, ?> m = (Map<?, ?>) v;
                Map<String, List<JwServer.Article>> p = new LinkedHashMap<>();
                for (Map.Entry<?, ?> e : ((Map<?, ?>) m.get("pub")).entrySet()) p.put((String) e.getKey(), arts(e.getValue()));
                return records(JwServer.articleRecords((String) m.get("soubor"), p));
            }
            case "rozsahy": {
                TreeMap<Long, String> t = new TreeMap<>();
                for (Map.Entry<?, ?> e : ((Map<?, ?>) v).entrySet()) t.put(Long.valueOf((String) e.getKey()), (String) e.getValue());
                return Json.parse(JwServer.ranges(t));
            }
            case "katalog": return records(JwServer.catalogRecords(pubs(v)));
            case "katalog-radek": return pub(v);
            case "poradi": {
                Map<?, ?> m = (Map<?, ?>) v;
                List<Object> out = new ArrayList<>();
                HashSet<String> reading = new HashSet<>();
                for (Object o : (List<?>) m.get("rozectene")) reading.add((String) o);
                for (JwServer.Publication p : JwServer.order(pubs(m.get("pub")), reading)) out.add(p.key());
                return out;
            }
            case "adresa-katalogu": return JwServer.catalogUrl((String) v);
            case "adresa-odkazu": return JwServer.linkUrl((String) ((List<?>) v).get(0), num(((List<?>) v).get(1)));
            case "adresa-souboru": return JwServer.fileUrl((String) v);
            case "nahrazen": return JwServer.replaced(JwServer.parse((String) ((List<?>) v).get(0)), (String) ((List<?>) v).get(1));
            case "pristi": {
                JwServer.Config c = new JwServer.Config();
                c.time = java.time.LocalTime.parse((String) ((List<?>) v).get(0));
                return c.nextAfter(LocalDateTime.parse((String) ((List<?>) v).get(1))).toString();
            }
            case "nastaveni": {
                List<?> l = (List<?>) v;
                try {
                    return Json.parse(JwServer.normalize(pkg, (String) l.get(0), JwServer.parse((String) l.get(1)), "n", 77).json());
                } catch (IOException e) { return null; }
            }
            case "uplny": return JwServer.complete(num(((List<?>) v).get(0)), num(((List<?>) v).get(1)));
            case "rozectena": return JwServer.reading((String) v);
            default: throw new AssertionError(op);
        }
    }

    /** Velký seznam se rozdělí a po spojení v něm nic nechybí. */
    private static void split() throws IOException {
        List<JwServer.Article> l = new ArrayList<>();
        for (int i = 1; i <= 6000; i++) { JwServer.Article a = new JwServer.Article(); a.id = i; a.title = "Článek s delším názvem číslo " + i; l.add(a); }
        Map<String, List<JwServer.Article>> p = new LinkedHashMap<>();
        p.put("it", l);
        p.put("zz", l.subList(0, 2));
        Map<String, String> r = JwServer.articleRecords("it", p);
        int n = 0;
        for (Map.Entry<String, String> e : r.entrySet()) {
            if (e.getValue().length() > JwServer.MAX_RECORD + 100) throw new AssertionError("dlouhý záznam " + e.getValue().length());
            Object part = ((Map<?, ?>) ((Map<?, ?>) Json.parse(e.getValue())).get("d")).get("it");
            if (part != null) for (Object x : (List<?>) part) if (num(((Map<?, ?>) x).get("i")) != ++n) throw new AssertionError("pořadí " + n);
        }
        if (n != 6000 || r.size() < 2 || num(((Map<?, ?>) Json.parse(r.get("c.it"))).get("dal")) != r.size() - 1) throw new AssertionError("dělení " + n + " " + r.keySet());
    }

    public static void main(String[] a) throws Exception {
        PluginPackage pkg = PluginPackage.builtIn(("{\"id\":\"otutom.a\",\"nazev\":\"A\",\"verze\":\"1\",\"autor\":\"A\",\"minAplikace\":\"0.9.10\",\"platformy\":[\"android\"],\"opravneni\":[\"data\",\"json\",\"jwpub\"],"
                + "\"vstup\":\"main.js\",\"kolekce\":[{\"id\":\"seznamy\",\"nazev\":\"S\"},{\"id\":\"stav\",\"nazev\":\"T\"}]}").getBytes(StandardCharsets.UTF_8), "main.js", new byte[0]);
        List<?> cases = (List<?>) Json.parse(new String(Files.readAllBytes(Paths.get(a[0])), StandardCharsets.UTF_8));
        int i = 0;
        for (Object o : cases) {
            Map<?, ?> m = (Map<?, ?>) o;
            Object got = run((String) m.get("op"), m.get("vstup"), pkg);
            if (!java.util.Objects.equals(got, m.get("vystup"))) throw new AssertionError("případ " + i + " " + m.get("op") + ": " + got + " místo " + m.get("vystup"));
            i++;
        }
        split();
        System.out.println("JwServer OK " + i);
    }
}
