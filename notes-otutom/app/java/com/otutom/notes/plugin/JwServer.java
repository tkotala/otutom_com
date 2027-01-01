package com.otutom.notes.plugin;

import com.otutom.notes.core.Json;
import com.otutom.notes.core.Lang;

import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.security.NoSuchAlgorithmException;
import java.time.LocalDateTime;
import java.time.LocalTime;
import java.util.ArrayList;
import java.util.Collection;
import java.util.Collections;
import java.util.HashMap;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.TreeMap;
import java.util.TreeSet;

/**
 * Server publikací (od 0.9.60, notes.jwpub.server): jedno zařízení si samo stáhne veřejný katalog a po jednom soubory .jwpub,
 * vezme z nich názvy a čísla článků a otisk textu a výsledek uloží do kolekce doplňku, odkud se synchronizuje ostatním.
 * Tady je jen výpočet bez sítě a databáze. Text se nikam neukládá a obsah se nedešifruje: otisk je z vyhledávacího rejstříku.
 * Totéž JwServer.cs, společné případy windows/vectors/jwserver.json.
 */
public final class JwServer {
    /** Místní hodnoty doplňku; „#“ doplněk v notes.local použít nesmí. */
    public static final String LOCAL_KEY = "#server", STATE_KEY = "#server-stav";
    /** Klíče záznamů v kolekci. Články jsou pod "c." + soubor. */
    public static final String KEY_SERVER = "server", KEY_CATALOG = "katalog", KEY_RANGES = "rozsahy";
    public static final String MANIFEST_URL = "https://app.jw-cdn.org/catalogs/publications/v4/manifest.json";
    public static final int LANGUAGE = 53, MIN_PUBLICATIONS = 1500, MAX_LOST = 20, BIBLE = 1;
    /** Způsob výpočtu otisku; po změně se otisky přepočtou bez hlášení změn. */
    public static final int PRINT_VERSION = 1;
    /** Nejvíc znaků jednoho záznamu, s rezervou pod Protocol.MAX_PLUGIN_JSON. */
    public static final int MAX_RECORD = 150_000;

    private static final Object[][] CATEGORIES = {{1, "Bible"}, {2, "Knihy"}, {4, "Brožury"}, {10, "Letáky a pozvánky"}, {22, "Série článků"},
            {14, "Strážná věž"}, {13, "Probuďte se!"}, {30, "Pracovní sešity"}, {7, "Služba Království"}, {31, "Programy"},
            {6, "Studijní nástroje"}, {17, "Manuály a pokyny"}};

    private JwServer() {}

    // ---------------------------------------------------------------- nastavení

    public static final class Config {
        public LocalTime time = LocalTime.of(3, 0);
        public boolean wifi = true, charging = true;
        /** Kolekce pro výsledek a kolekce se stavem čtení (klíč publikace → stav), prázdná = bez přednosti. */
        public String collection = "", states = "";
        /** Náhodné označení tohoto serveru a kdy byl zapnutý. */
        public String id = "";
        public long since;

        public String json() {
            return "{\"cas\":" + Json.quote(String.format(Locale.ROOT, "%02d:%02d", time.getHour(), time.getMinute())) + ",\"wifi\":" + wifi
                    + ",\"nabijecka\":" + charging + ",\"kolekce\":" + Json.quote(collection) + ",\"stavy\":" + Json.quote(states)
                    + ",\"id\":" + Json.quote(id) + ",\"od\":" + since + "}";
        }

        /** Nejbližší denní kontrola ostře po t. */
        public LocalDateTime nextAfter(LocalDateTime t) {
            LocalDateTime d = t.toLocalDate().atTime(time);
            return d.isAfter(t) ? d : d.plusDays(1);
        }
    }

    /** Uložené nastavení; null = vypnuto nebo nečitelné. */
    public static Config parse(String json) {
        if (json == null) return null;
        try {
            Config c = from(Json.parse(json));
            return c.id.isEmpty() || c.since <= 0 ? null : c;
        } catch (IOException | RuntimeException e) {
            return null;
        }
    }

    /** Ověří zadání doplňku. Dřívější server v tomto zařízení (old) si nechá označení i datum zapnutí. */
    public static Config normalize(PluginPackage pkg, String json, Config old, String newId, long now) throws IOException {
        allowed(pkg);
        Config c = from(Json.parse(json));
        if (!PluginHost.hasCollection(pkg, c.collection)) throw new IOException(Lang.t("Doplněk nemá kolekci {0}", c.collection));
        if (!c.states.isEmpty() && !PluginHost.hasCollection(pkg, c.states)) throw new IOException(Lang.t("Doplněk nemá kolekci {0}", c.states));
        boolean same = old != null && old.collection.equals(c.collection);
        c.id = same ? old.id : newId;
        c.since = same ? old.since : now;
        return c;
    }

    public static void allowed(PluginPackage pkg) throws IOException {
        if (!pkg.permissions.contains("jwpub") || !pkg.permissions.contains("json") || !pkg.permissions.contains("data")) {
            throw new IOException(Lang.t("Doplněk nemá oprávnění ke zpracování publikací"));
        }
    }

    private static Config from(Object o) throws IOException {
        if (!(o instanceof Map)) throw new IOException(Lang.t("Nastavení serveru musí být objekt"));
        Map<?, ?> m = (Map<?, ?>) o;
        Config c = new Config();
        Object t = m.get("cas");
        if (t != null) {
            if (!(t instanceof String) || !((String) t).matches("([01]?\\d|2[0-3]):[0-5]\\d")) throw new IOException(Lang.t("Čas kontroly musí být HH:MM"));
            String[] hm = ((String) t).split(":");
            c.time = LocalTime.of(Integer.parseInt(hm[0]), Integer.parseInt(hm[1]));
        }
        c.wifi = !Boolean.FALSE.equals(m.get("wifi"));
        c.charging = !Boolean.FALSE.equals(m.get("nabijecka"));
        c.collection = string(m.get("kolekce"));
        c.states = string(m.get("stavy"));
        c.id = string(m.get("id"));
        c.since = number(m.get("od"));
        return c;
    }

    /** Převzalo zpracování jiné zařízení? record = synchronizovaný záznam KEY_SERVER, platí novější zapnutí. */
    public static boolean replaced(Config mine, String record) {
        Config other = parse(record);
        if (other == null || other.id.equals(mine.id)) return false;
        return other.since > mine.since || other.since == mine.since && other.id.compareTo(mine.id) > 0;
    }

    /** Synchronizovaný záznam KEY_SERVER: nastavení, jméno zařízení a jak daleko je. */
    public static String record(Config c, String device, int done, int total, String state, long when) {
        String j = c.json();
        return j.substring(0, j.length() - 1) + ",\"zarizeni\":" + Json.quote(device) + "," + progress(done, total, state, when) + "}";
    }

    /** Místní STATE_KEY; state: bezi, ceka, hotovo, chyba; what = co právě dělá, problem = misto, sit, katalog nebo prázdné. */
    public static String state(int done, int total, String state, String what, String problem, long when) {
        return "{" + progress(done, total, state, when) + ",\"co\":" + Json.quote(what) + ",\"potiz\":" + Json.quote(problem) + "}";
    }

    private static String progress(int done, int total, String state, long when) {
        return "\"hotovo\":" + done + ",\"celkem\":" + total + ",\"stav\":" + Json.quote(state) + ",\"kdy\":" + when;
    }

    /** Za jak dlouho zkusit publikaci znovu po n-tém neúspěchu: 1 h, 6 h, pak po týdnu. */
    public static long retry(int n) { return n <= 1 ? 3_600_000L : n == 2 ? 6 * 3_600_000L : 7 * 86_400_000L; }

    // ---------------------------------------------------------------- otisk textu

    /** Otisk článků z vyhledávacího rejstříku: součet přes (slovo, pozice), takže nezáleží na pořadí řádků ani číslování slov. */
    public static final class Prints {
        private final Map<Integer, long[]> sums = new HashMap<>();

        /** Jeden řádek SearchIndexDocument: přírůstky čísel článků, počty výskytů v nich a pozice za sebou. */
        public void word(String word, byte[] units, byte[] counts, byte[] positions) {
            long w = 0xcbf29ce484222325L;
            for (byte b : word.getBytes(StandardCharsets.UTF_8)) w = (w ^ (b & 0xff)) * 0x100000001b3L;
            int[] u = numbers(units), n = numbers(counts), p = numbers(positions);
            if (u.length != n.length) throw new IllegalArgumentException("rejstřík");
            int unit = 0, k = 0;
            for (int i = 0; i < u.length; i++) {
                unit += u[i];
                long[] s = sums.get(unit);
                if (s == null) sums.put(unit, s = new long[2]);
                if (n[i] > p.length - k) throw new IllegalArgumentException("rejstřík");
                for (int j = 0; j < n[i]; j++) {
                    s[0] += mix(w + p[k++] * 0x9e3779b97f4a7c15L);
                    s[1]++;
                }
            }
            if (k != p.length) throw new IllegalArgumentException("rejstřík");
        }

        /** null = článek v rejstříku není. */
        public String of(int unit) {
            long[] s = sums.get(unit);
            return s == null ? null : String.format(Locale.ROOT, "r%016x%x", s[0], s[1]);
        }
    }

    private static long mix(long z) {
        z = (z ^ (z >>> 30)) * 0xbf58476d1ce4e5b9L;
        z = (z ^ (z >>> 27)) * 0x94d049bb133111ebL;
        return z ^ (z >>> 31);
    }

    /** Čísla po 7 bitech od nejnižších, poslední bajt čísla má nejvyšší bit. */
    static int[] numbers(byte[] b) {
        if (b == null) return new int[0];
        int n = 0, x = 0, shift = 0;
        for (byte c : b) if (c < 0) n++;
        int[] out = new int[n];
        n = 0;
        for (byte c : b) {
            if (shift > 28) throw new IllegalArgumentException("rejstřík");
            x |= (c & 127) << shift;
            shift += 7;
            if (c < 0) { out[n++] = x; x = 0; shift = 0; }
        }
        if (shift != 0) throw new IllegalArgumentException("rejstřík");
        return out;
    }

    /** Náhradní otisk ze zašifrovaného obsahu, když soubor nemá rejstřík. */
    public static String contentPrint(byte[] content) {
        try {
            byte[] h = MessageDigest.getInstance("SHA-256").digest(content == null ? new byte[0] : content);
            StringBuilder b = new StringBuilder("o");
            for (int i = 0; i < 8; i++) b.append(String.format(Locale.ROOT, "%02x", h[i] & 0xff));
            return b.toString();
        } catch (NoSuchAlgorithmException e) {
            throw new IllegalStateException(e);
        }
    }

    // ---------------------------------------------------------------- články

    public static final class Article {
        public long id;
        public String title = "", above = "", print = "", changed = "";
        public boolean added;
    }

    /** null = obálka, tiráž, obsah nebo řádek bez názvu. */
    public static Article article(long id, String title, String toc, String context, String cls, String print) {
        if (cls != null && (cls.equals("39") || cls.equals("18") || cls.equals("68"))) return null;
        Article a = new Article();
        a.id = id;
        a.title = JwPub.clean(toc, 300);
        if (a.title.isEmpty()) a.title = JwPub.clean(title, 300);
        a.above = JwPub.clean(context, 200);
        a.print = print;
        return id <= 0 || id >= 1_000_000_000_000L || a.title.isEmpty() ? null : a;
    }

    /**
     * Doplní do nových článků den změny a příznak nového článku podle dřívějších. track = publikace už byla zpracovaná stejným
     * způsobem, jinak se nic nehlásí. Vrací, zda se publikace změnila.
     */
    public static boolean merge(Collection<Article> old, List<Article> now, boolean track, String day) {
        Map<Long, Article> was = new HashMap<>();
        for (Article a : old) was.put(a.id, a);
        boolean any = false;
        for (Article a : now) {
            Article o = was.remove(a.id);
            if (o != null) { a.changed = o.changed; a.added = o.added; }
            if (track && (o == null || !o.print.equals(a.print))) {
                a.changed = day;
                a.added = o == null;
                any = true;
            }
        }
        return any || track && !was.isEmpty();
    }

    /** Soubor záznamů: časopisy po ročnících, ostatní každá publikace zvlášť. */
    public static String file(String symbol, int issue) { return issue > 0 ? symbol + "-" + issue / 10000 : symbol; }

    public static String pubKey(String symbol, int issue) { return issue > 0 ? symbol + "_" + issue : symbol; }

    public static boolean validSymbol(String s) { return s != null && s.matches("[A-Za-z0-9-]{1,40}"); }

    /**
     * Záznamy jednoho souboru: {d: {klíč publikace: [články]}, dal: počet pokračování}. Jediný článek = publikace sama, vynechá se.
     * Prázdný výsledek = soubor žádný seznam nemá.
     */
    public static Map<String, String> articleRecords(String file, Map<String, List<Article>> pubs) {
        List<String> parts = new ArrayList<>();
        StringBuilder b = new StringBuilder();
        for (Map.Entry<String, List<Article>> e : new TreeMap<>(pubs).entrySet()) {
            if (e.getValue().size() < 2) continue;
            boolean open = false;
            for (Article a : e.getValue()) {
                String x = json(a);
                if (b.length() > 0 && b.length() + x.length() > MAX_RECORD) {
                    parts.add(open ? b.append(']').toString() : b.toString());
                    b.setLength(0);
                    open = false;
                }
                if (!open) b.append(b.length() > 0 ? "," : "").append(Json.quote(e.getKey())).append(":[").append(x);
                else b.append(',').append(x);
                open = true;
            }
            b.append(']');
        }
        if (b.length() > 0) parts.add(b.toString());
        Map<String, String> out = new LinkedHashMap<>();
        for (int i = 0; i < parts.size(); i++) {
            String more = i == 0 && parts.size() > 1 ? ",\"dal\":" + (parts.size() - 1) : "";
            out.put("c." + file + (i == 0 ? "" : "." + i), "{\"d\":{" + parts.get(i) + "}" + more + "}");
        }
        return out;
    }

    private static String json(Article a) {
        return "{\"i\":" + a.id + ",\"n\":" + Json.quote(a.title) + (a.above.isEmpty() ? "" : ",\"d\":" + Json.quote(a.above))
                + (a.changed.isEmpty() ? "" : ",\"z\":" + Json.quote(a.changed)) + (a.added ? ",\"j\":1" : "") + "}";
    }

    /**
     * Číslo článku → soubor se seznamem, zkráceně po rozsazích: {s: "názvy oddělené mezerou", t: "přírůstek.pořadí názvu …"} v soustavě 36.
     * Hodnota „=klíč publikace“ znamená publikaci s jediným článkem, která seznam nemá.
     */
    public static String ranges(TreeMap<Long, String> where) {
        Set<String> used = new TreeSet<>(where.values());
        Map<String, Integer> index = new HashMap<>();
        for (String s : used) index.put(s, index.size());
        StringBuilder b = new StringBuilder();
        String last = null;
        long from = 0;
        for (Map.Entry<Long, String> e : where.entrySet()) {
            if (e.getValue().equals(last)) continue;
            last = e.getValue();
            b.append(b.length() > 0 ? " " : "").append(Long.toString(e.getKey() - from, 36)).append('.').append(Integer.toString(index.get(last), 36));
            from = e.getKey();
        }
        return "{\"s\":" + Json.quote(String.join(" ", used)) + ",\"t\":" + Json.quote(b.toString()) + "}";
    }

    // ---------------------------------------------------------------- katalog

    public static final class Publication {
        public String symbol = "", title = "", cover = "", series = "", signature = "", changed = "";
        public int issue, type, year, schema, articles;
        public long size;

        public String key() { return pubKey(symbol, issue); }
        public String file() { return JwServer.file(symbol, issue); }
        /** Otisky jsou srovnatelné jen mezi soubory stejného provedení. */
        public int version() { return PRINT_VERSION * 1000 + schema; }
    }

    /** Řádek tabulky Publication; null = nepoužitelný. */
    public static Publication publication(String symbol, int issue, int type, String title, String issueTitle, String coverTitle, String undated, int year) {
        if (!validSymbol(symbol) || issue < 0) return null;
        Publication p = new Publication();
        p.symbol = symbol;
        p.issue = issue;
        p.type = type;
        p.year = issue > 0 ? issue / 10000 : Math.max(0, year);
        p.title = issue > 0 ? JwPub.clean(issueTitle, 300) : "";
        if (p.title.isEmpty()) p.title = JwPub.clean(title, 300);
        if (issue > 0) {
            p.series = JwPub.clean(undated, 300);
            p.cover = JwPub.clean(coverTitle, 300);
            if (p.cover.equals(p.title)) p.cover = "";
        }
        return p.title.isEmpty() ? null : p;
    }

    /** Je nový katalog úplný? before = počet publikací v minulém, 0 = žádný. */
    public static boolean complete(int count, int before) { return count >= MIN_PUBLICATIONS && count >= before - MAX_LOST; }

    /** Seznam publikací po dílech (druh a desetiletí, aby se při změně posílal jen malý kus) a hlavní záznam KEY_CATALOG. */
    public static Map<String, String> catalogRecords(List<Publication> all) {
        List<Publication> l = new ArrayList<>(all);
        Collections.sort(l, (a, b) -> a.type != b.type ? Integer.compare(a.type, b.type)
                : !a.symbol.equals(b.symbol) ? a.symbol.compareTo(b.symbol) : Integer.compare(a.issue, b.issue));
        Map<Integer, String> names = new LinkedHashMap<>();
        for (Object[] c : CATEGORIES) names.put((Integer) c[0], (String) c[1]);
        Map<String, String> series = new LinkedHashMap<>();
        Map<String, List<StringBuilder>> parts = new LinkedHashMap<>();
        for (Publication p : l) {
            if (!names.containsKey(p.type)) names.put(p.type, "Ostatní (" + p.type + ")");
            if (p.issue > 0) series.put(p.symbol, "[" + p.type + "," + Json.quote(p.series) + "]");
            String k = "k." + p.type + (p.issue > 0 ? "." + p.year / 10 * 10 : ""), x = json(p);
            List<StringBuilder> b = parts.get(k);
            if (b == null) parts.put(k, b = new ArrayList<>(Collections.singletonList(new StringBuilder())));
            StringBuilder s = b.get(b.size() - 1);
            if (s.length() > 0 && s.length() + x.length() > MAX_RECORD) b.add(s = new StringBuilder());
            s.append(s.length() > 0 ? "," : "").append(x);
        }
        Map<String, String> out = new LinkedHashMap<>();
        StringBuilder keys = new StringBuilder(), cat = new StringBuilder(), ser = new StringBuilder();
        for (Map.Entry<String, List<StringBuilder>> e : parts.entrySet()) {
            for (int i = 0; i < e.getValue().size(); i++) {
                String k = e.getKey() + (i == 0 ? "" : "-" + i);
                keys.append(keys.length() > 0 ? "," : "").append(Json.quote(k));
                out.put(k, "{\"p\":[" + e.getValue().get(i) + "]}");
            }
        }
        for (Map.Entry<Integer, String> e : names.entrySet()) cat.append(cat.length() > 0 ? "," : "").append('[').append(e.getKey()).append(',').append(Json.quote(e.getValue())).append(']');
        for (Map.Entry<String, String> e : new TreeMap<>(series).entrySet()) ser.append(ser.length() > 0 ? "," : "").append(Json.quote(e.getKey())).append(':').append(e.getValue());
        out.put(KEY_CATALOG, "{\"dily\":[" + keys + "],\"kategorie\":[" + cat + "],\"rady\":{" + ser + "},\"pocet\":" + l.size() + "}");
        return out;
    }

    private static String json(Publication p) {
        return "{\"s\":" + Json.quote(p.symbol) + ",\"t\":" + p.type + ",\"r\":" + p.year + ",\"n\":" + Json.quote(p.title)
                + (p.issue > 0 ? ",\"c\":" + p.issue : "") + (p.cover.isEmpty() ? "" : ",\"o\":" + Json.quote(p.cover))
                + (p.articles > 1 ? ",\"a\":" + p.articles : "") + (p.changed.isEmpty() ? "" : ",\"z\":" + Json.quote(p.changed)) + "}";
    }

    /** Pořadí práce po souborech: napřed ty s rozečtenou publikací, pak od nejnovějších. Bible se nezpracovává. */
    public static List<Publication> order(Collection<Publication> waiting, Set<String> reading) {
        List<Publication> l = new ArrayList<>();
        Set<String> first = new TreeSet<>();
        for (Publication p : waiting) {
            if (p.type == BIBLE) continue;
            l.add(p);
            if (reading.contains(p.key())) first.add(p.file());
        }
        Collections.sort(l, (a, b) -> {
            String f = a.file(), g = b.file();
            if (first.contains(f) != first.contains(g)) return first.contains(f) ? -1 : 1;
            if (a.year != b.year) return Integer.compare(b.year, a.year);
            if (!f.equals(g)) return f.compareTo(g);
            return Integer.compare(b.issue, a.issue);
        });
        return l;
    }

    /** Je publikace podle záznamu ve stavech rozečtená? */
    public static boolean reading(String json) {
        try {
            Object o = Json.parse(json);
            return o instanceof Map && "rozecteno".equals(((Map<?, ?>) o).get("stav"));
        } catch (IOException | RuntimeException e) {
            return false;
        }
    }

    // ---------------------------------------------------------------- odkazy

    /** Adresa katalogu z manifestu; null = nečekaná odpověď. */
    public static String catalogUrl(String manifest) {
        try {
            String c = string(((Map<?, ?>) Json.parse(manifest)).get("current"));
            return c.matches("[A-Za-z0-9-]{8,80}") ? MANIFEST_URL.replace("manifest.json", c + "/catalog.db.gz") : null;
        } catch (IOException | RuntimeException e) {
            return null;
        }
    }

    public static String linkUrl(String symbol, int issue) {
        return "https://b.jw-cdn.org/apis/pub-media/GETPUBMEDIALINKS?pub=" + symbol + "&langwritten=B&fileformat=JWPUB&output=json" + (issue > 0 ? "&issue=" + issue : "");
    }

    /** Adresa souboru z odpovědi; null = publikace soubor ke stažení nemá. Jiný server než jw.org se nepoužije. */
    public static String fileUrl(String response) {
        try {
            Map<?, ?> files = (Map<?, ?>) ((Map<?, ?>) Json.parse(response)).get("files");
            List<?> l = (List<?>) ((Map<?, ?>) files.get("B")).get("JWPUB");
            String u = string(((Map<?, ?>) ((Map<?, ?>) l.get(0)).get("file")).get("url"));
            return safeUrl(u) ? u : null;
        } catch (IOException | RuntimeException e) {
            return null;
        }
    }

    /** Velikost souboru z téže odpovědi, 0 = neuvedená. */
    public static long fileSize(String response) {
        try {
            Map<?, ?> files = (Map<?, ?>) ((Map<?, ?>) Json.parse(response)).get("files");
            return ((Number) ((Map<?, ?>) ((List<?>) ((Map<?, ?>) files.get("B")).get("JWPUB")).get(0)).get("filesize")).longValue();
        } catch (IOException | RuntimeException e) {
            return 0;
        }
    }

    public static boolean symbol(String s) { return s.matches("[A-Za-z0-9_-]{1,60}"); }

    public static boolean safeUrl(String u) { return u.matches("https://([a-z0-9-]+\\.)*(jw-cdn\\.org|jw\\.org)/[^\\s]*"); }

    private static String string(Object o) { return o instanceof String ? (String) o : ""; }

    private static long number(Object o) { return o instanceof Double && (Double) o > 0 && (Double) o < 1e15 ? (long) (double) (Double) o : 0; }
}
