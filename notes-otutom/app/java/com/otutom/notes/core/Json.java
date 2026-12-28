package com.otutom.notes.core;

import java.io.IOException;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;

/**
 * Přísné čtení JSON bez Androidu (org.json toleruje neplatný zápis, Windows ne).
 * Objekt = Map, pole = List, dále String, Double, Boolean a null.
 */
public final class Json {
    private static final int MAX_DEPTH = 64;
    private final String s;
    private int i;

    private Json(String s) { this.s = s; }

    public static Object parse(String text) throws IOException {
        Json p = new Json(text);
        Object v = p.value(0);
        p.space();
        if (p.i != text.length()) throw p.bad();
        return v;
    }

    public static String quote(String v) {
        StringBuilder b = new StringBuilder("\"");
        for (int k = 0; k < v.length(); k++) {
            char c = v.charAt(k);
            if (c == '"' || c == '\\') b.append('\\').append(c);
            else if (c < 0x20) b.append(String.format("\\u%04x", (int) c));
            else b.append(c);
        }
        return b.append('"').toString();
    }

    private IOException bad() { return new IOException(Lang.t("Neplatný JSON na pozici {0}", i)); }

    private void space() {
        while (i < s.length() && " \t\r\n".indexOf(s.charAt(i)) >= 0) i++;
    }

    private char next() throws IOException {
        if (i >= s.length()) throw bad();
        return s.charAt(i++);
    }

    private Object value(int depth) throws IOException {
        if (depth > MAX_DEPTH) throw bad();
        space();
        char c = next();
        switch (c) {
            case '{': {
                Map<String, Object> m = new LinkedHashMap<>();
                space();
                if (i < s.length() && s.charAt(i) == '}') { i++; return m; }
                while (true) {
                    space();
                    if (next() != '"') throw bad();
                    String k = string();
                    space();
                    if (next() != ':') throw bad();
                    m.put(k, value(depth + 1));
                    space();
                    char e = next();
                    if (e == '}') return m;
                    if (e != ',') throw bad();
                }
            }
            case '[': {
                List<Object> l = new ArrayList<>();
                space();
                if (i < s.length() && s.charAt(i) == ']') { i++; return l; }
                while (true) {
                    l.add(value(depth + 1));
                    space();
                    char e = next();
                    if (e == ']') return l;
                    if (e != ',') throw bad();
                }
            }
            case '"': return string();
            default:
                i--;
                if (word("true")) return Boolean.TRUE;
                if (word("false")) return Boolean.FALSE;
                if (word("null")) return null;
                return number();
        }
    }

    private boolean word(String w) {
        if (!s.startsWith(w, i)) return false;
        i += w.length();
        return true;
    }

    private Double number() throws IOException {
        int from = i;
        while (i < s.length() && "+-.eE0123456789".indexOf(s.charAt(i)) >= 0) i++;
        String n = s.substring(from, i);
        if (!n.matches("-?(0|[1-9][0-9]*)(\\.[0-9]+)?([eE][+-]?[0-9]+)?")) throw bad();
        return Double.valueOf(n);
    }

    private String string() throws IOException {
        StringBuilder b = new StringBuilder();
        while (true) {
            char c = next();
            if (c == '"') break;
            if (c < 0x20) throw bad();
            if (c != '\\') { b.append(c); continue; }
            c = next();
            switch (c) {
                case '"': case '\\': case '/': b.append(c); break;
                case 'b': b.append('\b'); break;
                case 'f': b.append('\f'); break;
                case 'n': b.append('\n'); break;
                case 'r': b.append('\r'); break;
                case 't': b.append('\t'); break;
                case 'u': {
                    if (i + 4 > s.length() || !s.substring(i, i + 4).matches("[0-9a-fA-F]{4}")) throw bad();
                    b.append((char) Integer.parseInt(s.substring(i, i + 4), 16));
                    i += 4;
                    break;
                }
                default: throw bad();
            }
        }
        // Osamocená polovina znaku by se jinak uložila na každé platformě jinak.
        for (int k = 0; k < b.length(); k++) {
            char c = b.charAt(k);
            if (Character.isHighSurrogate(c) && k + 1 < b.length()
                    && Character.isLowSurrogate(b.charAt(k + 1))) k++;
            else if (Character.isSurrogate(c)) throw bad();
        }
        return b.toString();
    }
}
