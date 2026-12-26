package com.otutom.notes.core;

import java.util.ArrayList;
import java.util.List;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

/** Adresy http(s) v běžném textu; shodně s C# Links.cs (windows/vectors/links.json). Tečka či závorka za adresou do ní nepatří. */
public final class Links {
    private static final Pattern URL = Pattern.compile("(?<![A-Za-z0-9])[Hh][Tt][Tt][Pp][Ss]?://[^\\s\\u00a0\\u2000-\\u200b\\u3000<>\"„“”«»]+");

    private Links() {
    }

    /** Dvojice {začátek, konec} v pořadí, jak jdou v textu. */
    public static List<int[]> find(String text) {
        List<int[]> out = new ArrayList<>();
        if (text == null || !text.contains("://")) return out;
        Matcher m = URL.matcher(text);
        while (m.find()) {
            int body = text.indexOf("://", m.start()) + 3, end = m.end(), open = 0;
            for (int i = body; i < end; i++) open += text.charAt(i) == '(' ? 1 : text.charAt(i) == ')' ? -1 : 0;
            for (; end > body; end--) {
                char c = text.charAt(end - 1);
                // Závorka patří k adrese, jen když v ní má svou druhou.
                if (c == '(') open--;
                else if (c == ')' && open < 0) open++;
                else if (".,;:!?'…]}".indexOf(c) < 0) break;
            }
            if (end > body) out.add(new int[]{m.start(), end});
        }
        return out;
    }
}
