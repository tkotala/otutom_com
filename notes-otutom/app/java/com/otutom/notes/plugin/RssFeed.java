package com.otutom.notes.plugin;

import com.otutom.notes.core.Lang;
import java.io.ByteArrayInputStream;
import java.time.LocalDateTime;
import java.time.OffsetDateTime;
import java.time.ZoneOffset;
import java.util.Locale;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

import javax.xml.XMLConstants;
import javax.xml.parsers.DocumentBuilder;
import javax.xml.parsers.DocumentBuilderFactory;

import org.w3c.dom.Document;
import org.w3c.dom.Element;
import org.w3c.dom.Node;
import org.w3c.dom.NodeList;

import com.otutom.notes.core.Json;

/**
 * Rozbor kanálu RSS 2.0 / Atom pro doplňky s oprávněním „rss“ (od 0.9.26, notes.rss.fetch).
 * Výsledek je JSON {ok, nazev, polozky: [{guid, titulek, odkaz, souhrn, autor, obrazek, publikovano}]} nebo {ok: false, chyba}.
 * Souhrn je text bez HTML (nejvýš 600 znaků), obrázek z enclosure/media nebo prvního &lt;img&gt;, publikovano v ms (0 = neznámé).
 * Windows: Core/Plugins/RssFeed.cs, společné případy windows/vectors/rss/*.xml + rss.json.
 */
public final class RssFeed {
    public static final int MAX_BYTES = 5 * 1024 * 1024, MAX_ITEMS = 300, MAX_SUMMARY = 600;
    private static final String[] MONTHS = {"jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"};
    private static final Pattern RFC822 = Pattern.compile(
            "(?:[A-Za-z]{3},\\s*)?(\\d{1,2})\\s+([A-Za-z]{3})[A-Za-z]*\\s+(\\d{2,4})\\s+(\\d{1,2}):(\\d{2})(?::(\\d{2}))?\\s*([+-]\\d{4}|[A-Za-z]{1,5})?");
    private static final Pattern IMG = Pattern.compile("<img[^>]*?\\ssrc\\s*=\\s*[\"']([^\"']+)[\"']", Pattern.CASE_INSENSITIVE);

    private RssFeed() {}

    public static String error(String message) { return "{\"ok\":false,\"chyba\":" + Json.quote(message) + "}"; }

    public static String parse(byte[] xml) {
        Document d;
        try {
            DocumentBuilderFactory f = DocumentBuilderFactory.newInstance();
            f.setNamespaceAware(true);
            // Žádné DTD ani vnější entity.
            try { f.setFeature("http://apache.org/xml/features/disallow-doctype-decl", true); } catch (Exception ignored) { }
            try { f.setFeature(XMLConstants.FEATURE_SECURE_PROCESSING, true); } catch (Exception ignored) { }
            f.setExpandEntityReferences(false);
            DocumentBuilder b = f.newDocumentBuilder();
            b.setErrorHandler(new org.xml.sax.helpers.DefaultHandler());
            d = b.parse(new ByteArrayInputStream(xml));
        } catch (Exception e) {
            return error(Lang.t("Kanál není platné RSS ani Atom."));
        }
        Element root = d.getDocumentElement();
        String kind = root.getLocalName() == null ? root.getNodeName() : root.getLocalName();
        boolean atom = "feed".equals(kind);
        Element channel = atom ? root : child(root, "channel");
        if (!atom && !"rss".equals(kind) && !"RDF".equals(kind)) return error(Lang.t("Kanál není platné RSS ani Atom."));
        if (channel == null) return error(Lang.t("Kanál nemá channel."));
        StringBuilder out = new StringBuilder("{\"ok\":true,\"nazev\":").append(Json.quote(text(child(channel, "title")))).append(",\"polozky\":[");
        NodeList all = (atom ? root : "RDF".equals(kind) ? root : channel).getChildNodes();
        int n = 0;
        for (int i = 0; i < all.getLength() && n < MAX_ITEMS; i++) {
            if (!(all.item(i) instanceof Element)) continue;
            Element it = (Element) all.item(i);
            if (!name(it).equals(atom ? "entry" : "item")) continue;
            String link = atom ? atomLink(it) : text(child(it, "link"));
            String guid = text(child(it, atom ? "id" : "guid"));
            if (guid.isEmpty()) guid = link;
            String title = clean(text(child(it, "title")), 500);
            if (guid.isEmpty()) guid = title;
            if (guid.isEmpty()) continue;
            String html = atom ? first(text(child(it, "summary")), text(child(it, "content"))) : first(text(child(it, "description")), text(child(it, "encoded")));
            String author = atom ? text(child(child(it, "author"), "name")) : first(text(child(it, "creator")), text(child(it, "author")));
            String date = atom ? first(text(child(it, "published")), text(child(it, "updated"))) : first(text(child(it, "pubDate")), text(child(it, "date")));
            out.append(n++ == 0 ? "" : ",").append("{\"guid\":").append(Json.quote(cut(guid, 500)))
                    .append(",\"titulek\":").append(Json.quote(title))
                    .append(",\"odkaz\":").append(Json.quote(link.startsWith("https://") || link.startsWith("http://") ? cut(link, 2000) : ""))
                    .append(",\"souhrn\":").append(Json.quote(clean(html, MAX_SUMMARY)))
                    .append(",\"autor\":").append(Json.quote(clean(author, 200)))
                    .append(",\"obrazek\":").append(Json.quote(image(it, html)))
                    .append(",\"publikovano\":").append(time(date)).append('}');
        }
        return out.append("]}").toString();
    }

    private static String name(Node e) { return e.getLocalName() == null ? e.getNodeName() : e.getLocalName(); }

    private static Element child(Element e, String local) {
        if (e == null) return null;
        for (Node c = e.getFirstChild(); c != null; c = c.getNextSibling()) if (c instanceof Element && name(c).equals(local)) return (Element) c;
        return null;
    }

    private static String text(Element e) { return e == null ? "" : e.getTextContent().trim(); }

    private static String first(String a, String b) { return a.isEmpty() ? b : a; }

    private static String cut(String s, int max) { return s.length() <= max ? s : s.substring(0, max); }

    private static String atomLink(Element it) {
        String any = "";
        for (Node c = it.getFirstChild(); c != null; c = c.getNextSibling()) {
            if (!(c instanceof Element) || !name(c).equals("link")) continue;
            Element l = (Element) c;
            String rel = l.getAttribute("rel"), href = l.getAttribute("href").trim();
            if (rel.isEmpty() || rel.equals("alternate")) return href;
            if (any.isEmpty()) any = href;
        }
        return any;
    }

    private static String image(Element it, String html) {
        for (Node c = it.getFirstChild(); c != null; c = c.getNextSibling()) {
            if (!(c instanceof Element)) continue;
            Element e = (Element) c;
            String n = name(e), url = e.getAttribute("url").trim();
            if ((n.equals("enclosure") && e.getAttribute("type").startsWith("image/") || n.equals("thumbnail") || n.equals("content") && e.hasAttribute("url"))
                    && url.startsWith("https://")) return cut(url, 2000);
        }
        Matcher m = IMG.matcher(html);
        return m.find() && m.group(1).startsWith("https://") ? cut(m.group(1), 2000) : "";
    }

    /** Text bez značek HTML, se základními entitami a jednou mezerou mezi slovy. */
    static String clean(String html, int max) {
        String s = html.replaceAll("(?is)<(script|style)[^>]*>.*?</\\1>", " ").replaceAll("<[^>]*>", " ")
                .replace("&nbsp;", " ").replace("&lt;", "<").replace("&gt;", ">").replace("&quot;", "\"").replace("&#39;", "'")
                .replace("&apos;", "'").replace("&amp;", "&").replaceAll("[ \\t\\n\\u000B\\f\\r]+", " ").replaceAll(" ([.,;:!?])", "$1").trim();
        if (s.length() <= max) return s;
        int cut = s.lastIndexOf(' ', max - 1);
        return s.substring(0, cut > max / 2 ? cut : max - 1) + "…";
    }

    /** RFC 822 (RSS) nebo ISO 8601 (Atom) → ms od 1970, 0 = nelze přečíst. */
    static long time(String s) {
        s = s.trim();
        if (s.isEmpty()) return 0;
        try {
            return OffsetDateTime.parse(s).toInstant().toEpochMilli();
        } catch (Exception ignored) { }
        Matcher m = RFC822.matcher(s);
        if (!m.lookingAt()) return 0;
        int mon = -1;
        for (int i = 0; i < 12; i++) if (MONTHS[i].equals(m.group(2).toLowerCase(Locale.ROOT))) mon = i + 1;
        if (mon < 0) return 0;
        try {
            int y = Integer.parseInt(m.group(3));
            if (y < 100) y += y < 70 ? 2000 : 1900;
            LocalDateTime t = LocalDateTime.of(y, mon, Integer.parseInt(m.group(1)), Integer.parseInt(m.group(4)), Integer.parseInt(m.group(5)),
                    m.group(6) == null ? 0 : Integer.parseInt(m.group(6)));
            String z = m.group(7) == null ? "" : m.group(7).toUpperCase(Locale.ROOT);
            int off = 0;
            if (z.startsWith("+") || z.startsWith("-")) {
                off = (Integer.parseInt(z.substring(1, 3)) * 60 + Integer.parseInt(z.substring(3, 5))) * (z.startsWith("-") ? -1 : 1);
            } else if (z.length() == 3 && z.charAt(0) != 'G' && z.charAt(0) != 'U') {
                // EST, EDT, CST, CDT, MST, MDT, PST, PDT
                int base = "ECMP".indexOf(z.charAt(0));
                if (base >= 0) off = (-5 - base + (z.charAt(1) == 'D' ? 1 : 0)) * 60;
            }
            return t.toInstant(ZoneOffset.ofTotalSeconds(off * 60)).toEpochMilli();
        } catch (Exception e) {
            return 0;
        }
    }
}
