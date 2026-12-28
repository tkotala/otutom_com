package com.otutom.notes.core;

import java.io.IOException;
import java.util.HashMap;
import java.util.Map;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

/**
 * Texty aplikace, stejně jako Lang.cs ve Windows. Zdrojem je čeština v kódu a ve strings.xml, jazykový balíček k ní dodá
 * překlad. Chybí-li, použije se angličtina, a když není ani ta, čeština. Do logů a porovnávání textů nepatří.
 */
public final class Lang {
    private static final Pattern FORMAT = Pattern.compile("%(\\d)\\$([sd])");
    private static final Pattern SLOT = Pattern.compile("\\{(\\d)\\}");

    private static volatile Map<String, String> map, fallback;
    private static volatile String plural = "cs", code = "cs";

    private Lang() {}

    public static String code() { return code; }

    public static boolean active() { return map != null; }

    /** Balíček: {"kod":"en","mnozne":"en","texty":{"český text":"překlad"}}; null = čeština. */
    public static void load(String pack, String fallbackPack) throws IOException {
        if (pack == null) {
            map = null;
            fallback = null;
            plural = code = "cs";
            return;
        }
        Map<?, ?> p = object(pack);
        Map<String, String> m = texts(p), f = fallbackPack == null ? null : texts(object(fallbackPack));
        String c = p.get("kod") instanceof String ? (String) p.get("kod") : "cs";
        fallback = f;
        plural = p.get("mnozne") instanceof String ? (String) p.get("mnozne") : c;
        code = c;
        map = m;
    }

    /** Ověří balíček a vrátí jeho kód. */
    public static String check(String pack) throws IOException {
        Map<?, ?> p = object(pack);
        texts(p);
        return p.get("kod") instanceof String ? (String) p.get("kod") : "";
    }

    private static Map<?, ?> object(String json) throws IOException {
        Object o = Json.parse(json);
        if (!(o instanceof Map)) throw new IOException("jazykový balíček");
        return (Map<?, ?>) o;
    }

    private static Map<String, String> texts(Map<?, ?> pack) throws IOException {
        Object t = pack.get("texty");
        if (!(t instanceof Map)) throw new IOException("jazykový balíček bez textů");
        Map<String, String> out = new HashMap<>();
        for (Map.Entry<?, ?> e : ((Map<?, ?>) t).entrySet())
            if (e.getValue() instanceof String && !((String) e.getValue()).isEmpty()) out.put((String) e.getKey(), (String) e.getValue());
        return out;
    }

    private static String find(String cs) {
        Map<String, String> m = map, f = fallback;
        if (m == null) return null;
        String s = m.get(cs);
        return s != null || f == null ? s : f.get(cs);
    }

    public static String t(String cs) {
        String s = find(cs);
        return s == null ? cs : s;
    }

    public static String t(String cs, Object... args) { return fill(t(cs), args); }

    /** Počet s podstatným jménem: „3 zprávy“. Klíč je „one|few|many“, překlad má tvary oddělené |. */
    public static String n(int n, String one, String few, String many) {
        String s = map == null ? null : find(one + "|" + few + "|" + many);
        if (s == null) return n + " " + (n == 1 ? one : n >= 2 && n <= 4 ? few : many);
        String[] forms = s.split("\\|");
        return n + " " + forms[Math.min(form(plural, n), forms.length - 1)];
    }

    /** Pořadí tvaru podle pravidel jazyka (stejně v Lang.cs). */
    public static int form(String rule, int n) {
        int d = n % 10, h = n % 100;
        switch (rule) {
            case "cs": return n == 1 ? 0 : n >= 2 && n <= 4 ? 1 : 2;
            case "pl": return n == 1 ? 0 : d >= 2 && d <= 4 && (h < 12 || h > 14) ? 1 : 2;
            case "ru": return d == 1 && h != 11 ? 0 : d >= 2 && d <= 4 && (h < 12 || h > 14) ? 1 : 2;
            case "lt": return d == 1 && (h < 11 || h > 19) ? 0 : d >= 2 && (h < 11 || h > 19) ? 1 : 2;
            case "lv": return d == 1 && h != 11 ? 0 : 1;
            case "ro": return n == 1 ? 0 : n == 0 || h >= 1 && h <= 19 ? 1 : 2;
            case "sl": return h == 1 ? 0 : h == 2 ? 1 : h == 3 || h == 4 ? 2 : 3;
            case "ar": return n == 0 ? 0 : n == 1 ? 1 : n == 2 ? 2 : h >= 3 && h <= 10 ? 3 : h >= 11 ? 4 : 5;
            case "fr": return n <= 1 ? 0 : 1;
            case "ja": return 0;
            default: return n == 1 ? 0 : 1;
        }
    }

    /** Text ze strings.xml: značky %1$s se pro hledání převedou na {0} a v překladu zase zpátky. */
    public static CharSequence resource(CharSequence cs) {
        if (map == null || cs == null) return cs;
        String raw = cs.toString();
        Matcher m = FORMAT.matcher(raw);
        if (!m.find()) {
            String s = find(raw);
            return s == null ? cs : s;
        }
        String[] spec = new String[10];
        StringBuffer key = new StringBuffer();
        do {
            int i = Integer.parseInt(m.group(1));
            spec[i] = m.group(2);
            m.appendReplacement(key, "{" + (i - 1) + "}");
        } while (m.find());
        m.appendTail(key);
        String s = find(key.toString().replace("%%", "%"));
        if (s == null) return cs;
        m = SLOT.matcher(s.replace("%", "%%"));
        StringBuffer out = new StringBuffer();
        while (m.find()) {
            int i = Integer.parseInt(m.group(1)) + 1;
            if (i > 9 || spec[i] == null) return cs;
            m.appendReplacement(out, Matcher.quoteReplacement("%" + i + "$" + spec[i]));
        }
        return m.appendTail(out).toString();
    }

    private static final Pattern JS = Pattern.compile("\\btr\\('((?:[^'\\\\]|\\\\.)*)'"), HTML = Pattern.compile(" data-t>([^<]*)<");

    /** Přeloží texty ve vlastním skriptu nebo stránce aplikace: tr('…') a prvky s data-t. */
    public static String asset(String name, String src) {
        if (map == null) return src;
        boolean html = name.endsWith(".html");
        if (!html && !name.endsWith(".js")) return src;
        if (html) src = src.replace("<html lang=\"cs\">", "<html lang=\"" + code + "\">");
        Matcher m = (html ? HTML : JS).matcher(src);
        StringBuffer out = new StringBuffer();
        while (m.find()) {
            String s = html ? " data-t>" + t(m.group(1)).replace("&", "&amp;").replace("<", "&lt;") + "<"
                    : "tr('" + t(m.group(1)).replace("\\", "\\\\").replace("'", "\\'").replace("\n", "\\n") + "'";
            m.appendReplacement(out, Matcher.quoteReplacement(s));
        }
        return m.appendTail(out).toString();
    }

    /** Doplní {0}, {1}… Neznámou značku nechá být; {{ a }} jsou závorky. */
    public static String fill(String s, Object... args) {
        StringBuilder b = new StringBuilder(s.length() + 16);
        for (int i = 0; i < s.length(); i++) {
            char c = s.charAt(i);
            if ((c == '{' || c == '}') && i + 1 < s.length() && s.charAt(i + 1) == c) {
                b.append(c);
                i++;
                continue;
            }
            if (c == '{') {
                int e = i + 1, n = 0;
                while (e < s.length() && s.charAt(e) >= '0' && s.charAt(e) <= '9' && e < i + 3) n = n * 10 + s.charAt(e++) - '0';
                if (e > i + 1 && e < s.length() && s.charAt(e) == '}' && n < args.length) {
                    b.append(args[n]);
                    i = e;
                    continue;
                }
            }
            b.append(c);
        }
        return b.toString();
    }
}
