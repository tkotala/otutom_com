package com.otutom.notes.plugin;

import android.content.ContentValues;
import android.content.Context;
import android.database.Cursor;
import android.database.sqlite.SQLiteDatabase;

import com.otutom.notes.App;
import com.otutom.notes.LogStore;
import com.otutom.notes.core.Json;
import com.otutom.notes.data.Db;

import java.io.File;
import java.io.FileOutputStream;
import java.io.FilterInputStream;
import java.io.IOException;
import java.io.InputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.time.Instant;
import java.time.LocalDate;
import java.time.LocalDateTime;
import java.time.ZoneId;
import java.util.ArrayList;
import java.util.Collections;
import java.util.HashMap;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.TreeMap;
import java.util.function.BooleanSupplier;
import java.util.zip.GZIPInputStream;

/**
 * Práce serveru publikací (od 0.9.60): katalog a pak jeden soubor po druhém. Čte se rovnou ze sítě, na disku je jen po dobu čtení
 * databáze publikace. Co je hotové, pamatuje files/jwserver.db (názvy článků a otisky, žádné texty), takže přerušení nic nevrací.
 * Do kolekce doplňku jdou jen změněné záznamy. Stejný postup: JwServerWork.cs.
 */
public final class JwServerWork {
    private static final long SLICE_MS = 8 * 60_000L + 30_000, PAUSE_MS = 1500, SHARE_MS = 10 * 60_000L, STATE_MS = 15_000,
            RETRY_MS = 15 * 60_000L, DAY_MS = 86_400_000L, MAX_CATALOG = 1_000_000_000L, CATALOG_SPACE = 500_000_000L, FILE_SPACE = 150_000_000L;

    public static final class Target {
        final PluginStore.Installed plugin;
        public final JwServer.Config config;
        Target(PluginStore.Installed plugin, JwServer.Config config) { this.plugin = plugin; this.config = config; }
    }

    /** Zapnutý doplněk, pro který je tohle zařízení serverem; null = není. */
    public static Target target(App app) {
        for (PluginStore.Installed p : app.plugins.list()) {
            if (!p.enabled) continue;
            JwServer.Config c = JwServer.parse(app.plugins.getLocal(p.pkg.id, JwServer.LOCAL_KEY));
            if (c == null || !PluginHost.hasCollection(p.pkg, c.collection)) continue;
            try { JwServer.allowed(p.pkg); } catch (IOException e) { continue; }
            return new Target(p, c);
        }
        return null;
    }

    /** Server odpověděl chybou. */
    static final class Status extends IOException {
        final int code;
        Status(int code) { super("HTTP " + code); this.code = code; }
    }

    private final App app;
    private final BooleanSupplier stop;
    private final Target t;
    private final SQLiteDatabase db;
    private final File tmp;
    private String what = "";
    private long stateAt;

    private JwServerWork(App app, BooleanSupplier stop, Target t, SQLiteDatabase db, File tmp) {
        this.app = app;
        this.stop = stop;
        this.t = t;
        this.db = db;
        this.tmp = tmp;
    }

    /** Jeden kousek práce. Vrací, za kolik ms pokračovat; záporné = server tu už není. */
    public static synchronized long run(App app, BooleanSupplier stop) throws IOException {
        Target t = target(app);
        if (t == null) return -1;
        File tmp = new File(app.getCacheDir(), "jwserver");
        clear(tmp);
        if (!tmp.isDirectory() && !tmp.mkdirs()) throw new IOException("nejde založit " + tmp);
        try (SQLiteDatabase db = open(app)) {
            return new JwServerWork(app, stop, t, db, tmp).work();
        } finally {
            clear(tmp);
        }
    }

    private static void clear(File dir) {
        File[] l = dir.listFiles();
        if (l != null) for (File f : l) f.delete();
    }

    private static SQLiteDatabase open(Context c) {
        SQLiteDatabase db = SQLiteDatabase.openOrCreateDatabase(new File(c.getFilesDir(), "jwserver.db"), null);
        db.execSQL("CREATE TABLE IF NOT EXISTS pub(klic TEXT PRIMARY KEY, sym TEXT NOT NULL, cislo INTEGER NOT NULL, typ INTEGER NOT NULL, rok INTEGER NOT NULL, "
                + "nazev TEXT NOT NULL, obalka TEXT NOT NULL, rada TEXT NOT NULL, podpis TEXT NOT NULL, velikost INTEGER NOT NULL, schema INTEGER NOT NULL, soubor TEXT NOT NULL, "
                + "hotovo TEXT NOT NULL DEFAULT '', verze INTEGER NOT NULL DEFAULT 0, zmena TEXT NOT NULL DEFAULT '', clanku INTEGER NOT NULL DEFAULT 0, "
                + "pokusy INTEGER NOT NULL DEFAULT 0, dalsi INTEGER NOT NULL DEFAULT 0, chyba TEXT NOT NULL DEFAULT '')");
        db.execSQL("CREATE TABLE IF NOT EXISTS clanek(pub TEXT NOT NULL, poradi INTEGER NOT NULL, id INTEGER NOT NULL, nazev TEXT NOT NULL, nad TEXT NOT NULL, "
                + "otisk TEXT NOT NULL, zmena TEXT NOT NULL, novy INTEGER NOT NULL, PRIMARY KEY(pub, id)) WITHOUT ROWID");
        db.execSQL("CREATE TABLE IF NOT EXISTS soubor(jmeno TEXT PRIMARY KEY)"); // změněné, ještě nezapsané do kolekce
        db.execSQL("CREATE TABLE IF NOT EXISTS hodnota(klic TEXT PRIMARY KEY, h TEXT NOT NULL)");
        return db;
    }

    private long work() throws IOException {
        long start = System.currentTimeMillis();
        if (replaced()) return -1;
        try {
            long last = number(value("kontrola"));
            boolean ready = !value("katalog").isEmpty();
            if (!ready || !t.config.nextAfter(time(last)).isAfter(time(start)) || last > start) {
                if (!ready) state("bezi", "katalog", "", true);
                long wait = catalog();
                if (wait > 0) return wait;
                share(false, "bezi");
            }
            flush("");
            String file = "";
            for (JwServer.Publication p : waiting()) {
                if (stopped() || System.currentTimeMillis() - start > SLICE_MS) {
                    flush("");
                    state(stopped() ? "ceka" : "bezi", "", "", true);
                    return 0;
                }
                if (!file.equals(p.file())) flush("");
                file = p.file();
                if (replaced()) return -1;
                if (free() < FILE_SPACE + p.size) { if (free() < FILE_SPACE) return problem("misto", 6 * 3_600_000L); continue; }
                what = p.title;
                state("bezi", what, "", false);
                long wait = publication(p);
                if (wait > 0) { flush(""); return problem("sit", wait); }
                if (System.currentTimeMillis() - number(value("sdileno")) > SHARE_MS) share(true, "bezi");
            }
            flush("");
            int[] n = counts();
            share(true, n[0] == n[1] ? "hotovo" : "ceka");
            long now = System.currentTimeMillis(), next = millis(t.config.nextAfter(time(now)));
            try (Cursor c = db.rawQuery("SELECT min(dalsi) FROM pub WHERE dalsi > ? AND " + WAITING, new String[]{"" + now})) {
                if (c.moveToNext() && !c.isNull(0)) next = Math.min(next, c.getLong(0));
            }
            state(n[0] == n[1] ? "hotovo" : "ceka", "", "", true);
            LogStore.log("Publikace", "hotovo " + n[0] + " z " + n[1]);
            return Math.max(60_000, next - now);
        } catch (Status e) {
            LogStore.log("Publikace", "katalog " + e.getMessage());
            return problem("sit", 3_600_000L);
        } catch (IOException e) {
            LogStore.log("Publikace", "katalog " + e);
            return stopped() ? problem("", 0) : problem("sit", RETRY_MS);
        }
    }

    private boolean stopped() { return stop.getAsBoolean(); }

    private long problem(String problem, long wait) {
        state("ceka", "", problem, true);
        return wait;
    }

    /** Vypnuto tady, nebo převzalo jiné zařízení (pak se vypne i tady). */
    private boolean replaced() throws IOException {
        Target now = target(app);
        if (now == null || !now.config.id.equals(t.config.id)) return true;
        if (!JwServer.replaced(t.config, record(JwServer.KEY_SERVER))) return false;
        LogStore.log("Publikace", "zpracování převzalo jiné zařízení");
        app.plugins.setLocal(t.plugin.pkg.id, JwServer.LOCAL_KEY, null);
        app.plugins.setLocal(t.plugin.pkg.id, JwServer.STATE_KEY, null);
        com.otutom.notes.Bus.post(com.otutom.notes.Bus.REFRESH, null);
        return true;
    }

    // ---------------------------------------------------------------- katalog

    /** 0 = máme ho, jinak za kolik ms to zkusit znovu. */
    private long catalog() throws IOException {
        HttpURLConnection c = get(JwServer.MANIFEST_URL);
        String url;
        try (InputStream in = c.getInputStream()) { url = JwServer.catalogUrl(new String(bytes(in, 100_000), StandardCharsets.UTF_8)); } finally { c.disconnect(); }
        if (url == null) { LogStore.log("Publikace", "manifest katalogu má jinou podobu"); return problem("katalog", DAY_MS); }
        if (!url.equals(value("katalog"))) {
            if (free() < CATALOG_SPACE) return problem("misto", 6 * 3_600_000L);
            File f = new File(tmp, "katalog.db");
            c = get(url);
            try (InputStream in = new GZIPInputStream(c.getInputStream(), 65536); FileOutputStream out = new FileOutputStream(f)) {
                byte[] b = new byte[65536];
                long sum = 0;
                for (int n; (n = in.read(b)) > 0; ) {
                    if (stopped()) return problem("", 1000);
                    if ((sum += n) > MAX_CATALOG) throw new IOException("katalog je moc velký");
                    out.write(b, 0, n);
                }
            } finally {
                c.disconnect();
            }
            List<JwServer.Publication> all;
            try { all = read(f); } catch (RuntimeException e) {
                LogStore.warn("Publikace", "katalog má jinou podobu", e);
                return problem("katalog", DAY_MS);
            } finally {
                f.delete();
            }
            Map<String, JwServer.Publication> before = publications();
            if (!JwServer.complete(all.size(), before.size())) {
                LogStore.log("Publikace", "katalog je neúplný: " + all.size() + " místo " + before.size());
                return problem("katalog", DAY_MS);
            }
            if (before.isEmpty()) LogStore.log("Publikace", "první katalog: " + all.size() + " publikací");
            merge(all, before);
            value("katalog", url);
        }
        value("kontrola", "" + System.currentTimeMillis());
        return 0;
    }

    private static List<JwServer.Publication> read(File f) {
        List<JwServer.Publication> out = new ArrayList<>();
        Set<String> keys = new HashSet<>();
        try (SQLiteDatabase k = SQLiteDatabase.openDatabase(f.getPath(), null, SQLiteDatabase.OPEN_READONLY | SQLiteDatabase.NO_LOCALIZED_COLLATORS, x -> { });
             Cursor c = k.rawQuery("SELECT p.KeySymbol, p.IssueTagNumber, p.PublicationTypeId, p.Title, p.IssueTitle, p.CoverTitle, p.UndatedTitle, p.Year, a.Signature, a.Size, a.SchemaVersion "
                     + "FROM Publication p JOIN PublicationAsset a ON a.PublicationId = p.Id WHERE p.MepsLanguageId = " + JwServer.LANGUAGE
                     + " AND a.MimeType = 'application/x-jwpub' ORDER BY p.Id, a.Id", null)) {
            while (c.moveToNext()) {
                JwServer.Publication p = JwServer.publication(c.getString(0), c.getInt(1), c.getInt(2), c.getString(3), c.getString(4), c.getString(5), c.getString(6), c.getInt(7));
                if (p == null || c.isNull(8) || c.getString(8).isEmpty() || !keys.add(p.key())) continue;
                p.signature = c.getString(8);
                p.size = Math.max(0, c.getLong(9));
                p.schema = c.getInt(10);
                out.add(p);
            }
        }
        return out;
    }

    private void merge(List<JwServer.Publication> all, Map<String, JwServer.Publication> before) {
        db.beginTransaction();
        try {
            for (JwServer.Publication p : all) {
                JwServer.Publication old = before.remove(p.key());
                ContentValues v = new ContentValues();
                v.put("sym", p.symbol);
                v.put("cislo", p.issue);
                v.put("typ", p.type);
                v.put("rok", p.year);
                v.put("nazev", p.title);
                v.put("obalka", p.cover);
                v.put("rada", p.series);
                v.put("podpis", p.signature);
                v.put("velikost", p.size);
                v.put("schema", p.schema);
                v.put("soubor", p.file());
                if (old == null || !old.signature.equals(p.signature)) { v.put("pokusy", 0); v.put("dalsi", 0); v.put("chyba", ""); }
                if (old == null) {
                    v.put("klic", p.key());
                    db.insertOrThrow("pub", null, v);
                } else {
                    db.update("pub", v, "klic = ?", new String[]{p.key()});
                }
            }
            for (JwServer.Publication p : before.values()) { // z katalogu zmizela
                db.delete("pub", "klic = ?", new String[]{p.key()});
                db.delete("clanek", "pub = ?", new String[]{p.key()});
                dirty(p.file());
            }
            db.setTransactionSuccessful();
        } finally {
            db.endTransaction();
        }
    }

    // ---------------------------------------------------------------- publikace

    private static final String WAITING = "typ <> " + JwServer.BIBLE + " AND (hotovo <> podpis OR verze <> schema + " + JwServer.PRINT_VERSION * 1000 + ")";

    private List<JwServer.Publication> waiting() {
        List<JwServer.Publication> l = new ArrayList<>();
        try (Cursor c = db.rawQuery("SELECT " + COLUMNS + " FROM pub WHERE dalsi <= ? AND " + WAITING, new String[]{"" + System.currentTimeMillis()})) {
            while (c.moveToNext()) l.add(row(c));
        }
        Set<String> reading = new HashSet<>();
        if (!t.config.states.isEmpty() && PluginHost.hasCollection(t.plugin.pkg, t.config.states)) {
            for (Db.PluginRow r : app.db.getPluginCollection(space(), t.plugin.pkg.id, t.config.states)) if (JwServer.reading(r.record.json)) reading.add(r.record.key);
        }
        return JwServer.order(l, reading);
    }

    /** 0 = vyřízeno (i s chybou, ta počká na další pokus), jinak za kolik ms zkusit síť znovu. */
    private long publication(JwServer.Publication p) {
        String url;
        try {
            Thread.sleep(PAUSE_MS); // šetrně k serveru
            HttpURLConnection c = get(JwServer.linkUrl(p.symbol, p.issue));
            try (InputStream in = c.getInputStream()) { url = JwServer.fileUrl(new String(bytes(in, 2_000_000), StandardCharsets.UTF_8)); } finally { c.disconnect(); }
        } catch (Status e) {
            if (e.code == 404) url = null;
            else if (e.code == 429 || e.code == 503) return 3_600_000L;
            else { failed(p, e.getMessage()); return 0; }
        } catch (IOException e) {
            LogStore.log("Publikace", p.key() + " odkaz " + e);
            return RETRY_MS;
        } catch (InterruptedException e) {
            return 1000;
        }
        List<JwServer.Article> now = new ArrayList<>(); // bez odkazu = není ke stažení, nemá ani články
        if (url != null) {
            File f = new File(tmp, "pub.db");
            try {
                HttpURLConnection c = get(url);
                try {
                    Net in = new Net(c.getInputStream());
                    String out = JwPub.read(in, f);
                    if (in.error != null) throw in.error;
                    if (!out.startsWith("{\"ok\":true") || f.length() == 0) throw new IOException("soubor nejde přečíst");
                } finally {
                    c.disconnect();
                }
                now = articles(f);
            } catch (IOException | RuntimeException e) {
                failed(p, e.toString());
                return 0;
            } finally {
                SQLiteDatabase.deleteDatabase(f);
                f.delete();
            }
        }
        save(p, now);
        return 0;
    }

    /** Pozná výpadek sítě nebo zastavení od špatného souboru: JwPub.read chyby čtení spolkne. */
    private final class Net extends FilterInputStream {
        IOException error;
        Net(InputStream in) { super(in); }

        @Override
        public int read() throws IOException {
            byte[] b = new byte[1];
            return read(b, 0, 1) < 0 ? -1 : b[0] & 255;
        }

        @Override
        public int read(byte[] b, int off, int len) throws IOException {
            if (error != null) throw error;
            try {
                if (stopped()) throw new IOException("zastaveno");
                return super.read(b, off, len);
            } catch (IOException e) {
                throw error = e;
            }
        }
    }

    private void failed(JwServer.Publication p, String why) {
        int n = 1;
        try (Cursor c = db.rawQuery("SELECT pokusy FROM pub WHERE klic = ?", new String[]{p.key()})) { if (c.moveToNext()) n = c.getInt(0) + 1; }
        db.execSQL("UPDATE pub SET pokusy = ?, dalsi = ?, chyba = ? WHERE klic = ?", new Object[]{n, System.currentTimeMillis() + JwServer.retry(n), why, p.key()});
        LogStore.log("Publikace", p.key() + " " + n + ". pokus: " + why);
    }

    private static List<JwServer.Article> articles(File f) {
        List<JwServer.Article> out = new ArrayList<>();
        try (SQLiteDatabase k = SQLiteDatabase.openDatabase(f.getPath(), null, SQLiteDatabase.OPEN_READONLY | SQLiteDatabase.NO_LOCALIZED_COLLATORS, x -> { })) {
            Set<String> tables = new HashSet<>(), has = new HashSet<>();
            try (Cursor c = k.rawQuery("SELECT name FROM sqlite_master WHERE type = 'table'", null)) { while (c.moveToNext()) tables.add(c.getString(0)); }
            try (Cursor c = k.rawQuery("PRAGMA table_info(Document)", null)) { while (c.moveToNext()) has.add(c.getString(1)); }
            Map<Integer, Integer> units = new HashMap<>();
            JwServer.Prints prints = new JwServer.Prints();
            if (tables.contains("TextUnit") && tables.contains("SearchIndexDocument") && tables.contains("Word")) {
                try (Cursor c = k.rawQuery("SELECT Id, TextUnitId FROM TextUnit WHERE Type = 'Document'", null)) { while (c.moveToNext()) units.put(c.getInt(0), c.getInt(1)); }
                try (Cursor c = k.rawQuery("SELECT w.Word, s.TextUnitIndices, s.PositionalListIndex, s.PositionalList FROM SearchIndexDocument s JOIN Word w ON w.WordId = s.WordId", null)) {
                    while (c.moveToNext()) prints.word(c.getString(0), blob(c, 1), blob(c, 2), blob(c, 3));
                }
            }
            StringBuilder q = new StringBuilder("SELECT DocumentId, MepsDocumentId, Title");
            for (String s : new String[]{"TocTitle", "ContextTitle", "Class"}) q.append(has.contains(s) ? ", " + s : ", ''"); // starší soubory je nemají
            Set<Long> ids = new HashSet<>();
            try (Cursor c = k.rawQuery(q + " FROM Document ORDER BY DocumentId LIMIT " + JwPub.MAX_ARTICLES, null)) {
                while (c.moveToNext()) {
                    Integer u = units.get(c.getInt(0));
                    String print = u == null ? null : prints.of(u);
                    JwServer.Article a = JwServer.article(c.getLong(1), c.getString(2), c.getString(3), c.getString(4), c.getString(5), print);
                    if (a == null || !ids.add(a.id)) continue;
                    if (print == null) a.print = content(k, c.getInt(0));
                    out.add(a);
                }
            }
        }
        return out;
    }

    private static byte[] blob(Cursor c, int i) { return c.isNull(i) ? new byte[0] : c.getBlob(i); }

    /** Náhradní otisk článku bez rejstříku; po částech, řádek může být větší než okno kurzoru. */
    private static String content(SQLiteDatabase k, int document) {
        java.io.ByteArrayOutputStream b = new java.io.ByteArrayOutputStream();
        String id = "" + document;
        for (int from = 1; ; from += 500_000) {
            try (Cursor c = k.rawQuery("SELECT substr(Content, " + from + ", 500000) FROM Document WHERE DocumentId = ?", new String[]{id})) {
                byte[] x = c.moveToNext() ? blob(c, 0) : new byte[0];
                b.write(x, 0, x.length);
                if (x.length < 500_000) return JwServer.contentPrint(b.toByteArray());
            }
        }
    }

    private void save(JwServer.Publication p, List<JwServer.Article> now) {
        boolean track;
        String changed;
        try (Cursor c = db.rawQuery("SELECT hotovo, verze, zmena FROM pub WHERE klic = ?", new String[]{p.key()})) {
            if (!c.moveToNext()) return;
            track = !c.getString(0).isEmpty() && c.getInt(1) == p.version();
            changed = c.getString(2);
        }
        boolean first = false;
        List<JwServer.Article> old = load(p.key());
        if (old.isEmpty() && !track) { // první zpracování tady: dny změn od dřívějšího serveru zůstanou
            first = true;
            old = shared(p);
        }
        if (JwServer.merge(old, now, track, LocalDate.now().toString())) changed = LocalDate.now().toString();
        if (first) for (JwServer.Article a : now) if (a.changed.compareTo(changed) > 0) changed = a.changed;
        db.beginTransaction();
        try {
            db.delete("clanek", "pub = ?", new String[]{p.key()});
            int i = 0;
            for (JwServer.Article a : now) {
                db.execSQL("INSERT INTO clanek VALUES(?, ?, ?, ?, ?, ?, ?, ?)", new Object[]{p.key(), i++, a.id, a.title, a.above, a.print, a.changed, a.added ? 1 : 0});
            }
            db.execSQL("UPDATE pub SET hotovo = podpis, verze = ?, zmena = ?, clanku = ?, pokusy = 0, dalsi = 0, chyba = '' WHERE klic = ? AND podpis = ?",
                    new Object[]{p.version(), changed, now.size(), p.key(), p.signature});
            dirty(p.file());
            db.setTransactionSuccessful();
        } finally {
            db.endTransaction();
        }
    }

    private List<JwServer.Article> load(String pub) {
        List<JwServer.Article> l = new ArrayList<>();
        try (Cursor c = db.rawQuery("SELECT id, nazev, nad, otisk, zmena, novy FROM clanek WHERE pub = ? ORDER BY poradi", new String[]{pub})) {
            while (c.moveToNext()) {
                JwServer.Article a = new JwServer.Article();
                a.id = c.getLong(0);
                a.title = c.getString(1);
                a.above = c.getString(2);
                a.print = c.getString(3);
                a.changed = c.getString(4);
                a.added = c.getInt(5) == 1;
                l.add(a);
            }
        }
        return l;
    }

    private List<JwServer.Article> shared(JwServer.Publication p) {
        List<JwServer.Article> l = new ArrayList<>();
        int parts = 0;
        for (int i = 0; i <= parts && i < 100; i++) {
            try {
                Map<?, ?> m = (Map<?, ?>) Json.parse(record("c." + p.file() + (i > 0 ? "." + i : "")));
                if (i == 0 && m.get("dal") instanceof Double) parts = ((Double) m.get("dal")).intValue();
                Object part = ((Map<?, ?>) m.get("d")).get(p.key());
                if (part != null) for (Object o : (List<?>) part) {
                    Map<?, ?> x = (Map<?, ?>) o;
                    if (!(x.get("z") instanceof String)) continue;
                    JwServer.Article a = new JwServer.Article();
                    a.id = ((Double) x.get("i")).longValue();
                    a.changed = (String) x.get("z");
                    a.added = x.get("j") != null;
                    l.add(a);
                }
            } catch (IOException | RuntimeException e) {
                break; // záznam není nebo je v jiném tvaru
            }
        }
        return l;
    }

    // ---------------------------------------------------------------- výsledek do kolekce doplňku

    private void dirty(String file) { db.execSQL("INSERT OR IGNORE INTO soubor VALUES(?)", new Object[]{file}); }

    /** Zapíše záznamy změněných souborů, kromě except. */
    private void flush(String except) {
        List<String> files = new ArrayList<>();
        try (Cursor c = db.rawQuery("SELECT jmeno FROM soubor WHERE jmeno <> ?", new String[]{except})) { while (c.moveToNext()) files.add(c.getString(0)); }
        for (String f : files) {
            Map<String, List<JwServer.Article>> pubs = new LinkedHashMap<>();
            try (Cursor c = db.rawQuery("SELECT klic FROM pub WHERE soubor = ? AND clanku > 1 ORDER BY cislo", new String[]{f})) {
                while (c.moveToNext()) pubs.put(c.getString(0), load(c.getString(0)));
            }
            Map<String, String> records = JwServer.articleRecords(f, pubs);
            write(records);
            for (int i = 0; i < 100; i++) { // díly, které už nejsou
                String k = "c." + f + (i > 0 ? "." + i : "");
                if (records.containsKey(k)) continue;
                if (record(k) == null) break;
                delete(k);
            }
            db.execSQL("DELETE FROM soubor WHERE jmeno = ?", new Object[]{f});
        }
    }

    /** Seznam publikací (ranges = i kde který článek je) a průběh pro ostatní zařízení. */
    private void share(boolean ranges, String state) {
        List<String> before = parts();
        Map<String, String> records = JwServer.catalogRecords(new ArrayList<>(publications().values()));
        if (ranges) {
            TreeMap<Long, String> where = new TreeMap<>();
            try (Cursor c = db.rawQuery("SELECT c.id, p.soubor, p.klic, p.clanku FROM clanek c JOIN pub p ON p.klic = c.pub ORDER BY p.rok, p.klic", null)) {
                while (c.moveToNext()) where.put(c.getLong(0), c.getInt(3) > 1 ? c.getString(1) : "=" + c.getString(2));
            }
            records.put(JwServer.KEY_RANGES, JwServer.ranges(where));
        }
        int[] n = counts();
        long now = System.currentTimeMillis();
        records.put(JwServer.KEY_SERVER, JwServer.record(t.config, app.prefs.name(), n[0], n[1], state, now));
        write(records);
        for (String k : before) if (!records.containsKey(k)) delete(k);
        value("sdileno", "" + now);
    }

    private List<String> parts() {
        List<String> l = new ArrayList<>();
        try {
            for (Object o : (List<?>) ((Map<?, ?>) Json.parse(record(JwServer.KEY_CATALOG))).get("dily")) if (o instanceof String && ((String) o).startsWith("k.")) l.add((String) o);
        } catch (IOException | RuntimeException e) { // zatím žádný
            return Collections.emptyList();
        }
        return l;
    }

    private String space() { return app.db.pluginSpace(t.plugin.spaceId); }

    private String record(String key) {
        Db.PluginRow r = app.db.getPluginRecord(space(), t.plugin.pkg.id, t.config.collection + "/" + key);
        return r == null || r.record.deleted ? null : r.record.json;
    }

    private void write(Map<String, String> records) {
        List<PluginImport.Row> l = new ArrayList<>();
        for (Map.Entry<String, String> e : records.entrySet()) l.add(new PluginImport.Row(t.config.collection, e.getKey(), e.getValue()));
        app.engine.importPluginRecords(t.plugin.spaceId, t.plugin.pkg.id, l); // shodné vynechá
    }

    private void delete(String key) { app.engine.savePluginRecord(t.plugin.spaceId, t.plugin.pkg.id, t.config.collection, key, null, true); }

    // ---------------------------------------------------------------- pomocné

    private static final String COLUMNS = "sym, cislo, typ, rok, nazev, obalka, rada, podpis, velikost, schema, zmena, clanku";

    private static JwServer.Publication row(Cursor c) {
        JwServer.Publication p = new JwServer.Publication();
        p.symbol = c.getString(0);
        p.issue = c.getInt(1);
        p.type = c.getInt(2);
        p.year = c.getInt(3);
        p.title = c.getString(4);
        p.cover = c.getString(5);
        p.series = c.getString(6);
        p.signature = c.getString(7);
        p.size = c.getLong(8);
        p.schema = c.getInt(9);
        p.changed = c.getString(10);
        p.articles = c.getInt(11);
        return p;
    }

    private Map<String, JwServer.Publication> publications() {
        Map<String, JwServer.Publication> m = new LinkedHashMap<>();
        try (Cursor c = db.rawQuery("SELECT " + COLUMNS + " FROM pub ORDER BY sym, cislo", null)) {
            while (c.moveToNext()) { JwServer.Publication p = row(c); m.put(p.key(), p); }
        }
        return m;
    }

    /** {hotovo, celkem} */
    private int[] counts() {
        try (Cursor c = db.rawQuery("SELECT count(*), sum(CASE WHEN " + WAITING + " THEN 1 ELSE 0 END) FROM pub WHERE typ <> " + JwServer.BIBLE, null)) {
            c.moveToNext();
            return new int[]{c.getInt(0) - c.getInt(1), c.getInt(0)};
        }
    }

    private void state(String state, String what, String problem, boolean now) {
        long t0 = System.currentTimeMillis();
        if (!now && t0 - stateAt < STATE_MS) return;
        stateAt = t0;
        int[] n = counts();
        try {
            if (target(app) == null) return; // mezitím vypnuto
            app.plugins.setLocal(t.plugin.pkg.id, JwServer.STATE_KEY, JwServer.state(n[0], n[1], state, what, problem, t0));
            com.otutom.notes.Bus.post(com.otutom.notes.Bus.REFRESH, null);
        } catch (IOException e) {
            LogStore.log("Publikace", "průběh " + e);
        }
    }

    private String value(String key) {
        try (Cursor c = db.rawQuery("SELECT h FROM hodnota WHERE klic = ?", new String[]{key})) { return c.moveToNext() ? c.getString(0) : ""; }
    }

    private void value(String key, String h) { db.execSQL("INSERT OR REPLACE INTO hodnota VALUES(?, ?)", new Object[]{key, h}); }

    private static long number(String s) { return s.isEmpty() ? 0 : Long.parseLong(s); }

    private static LocalDateTime time(long ms) { return LocalDateTime.ofInstant(Instant.ofEpochMilli(ms), ZoneId.systemDefault()); }

    private static long millis(LocalDateTime t) { return t.atZone(ZoneId.systemDefault()).toInstant().toEpochMilli(); }

    private long free() { return tmp.getUsableSpace(); }

    private HttpURLConnection get(String url) throws IOException { return get(app, url); }

    static HttpURLConnection get(android.content.Context app, String url) throws IOException {
        if (!JwServer.safeUrl(url)) throw new IOException("adresa mimo jw.org");
        HttpURLConnection c = (HttpURLConnection) new URL(url).openConnection();
        boolean ok = false;
        try {
            c.setConnectTimeout(20_000);
            c.setReadTimeout(60_000);
            c.setRequestProperty("User-Agent", "NotesOtuTom/" + App.versionName(app));
            int code = c.getResponseCode();
            if (!JwServer.safeUrl(c.getURL().toString())) throw new IOException("přesměrováno mimo jw.org");
            if (code != 200) throw new Status(code);
            ok = true;
            return c;
        } finally {
            if (!ok) c.disconnect();
        }
    }

    static byte[] bytes(InputStream in, int max) throws IOException {
        java.io.ByteArrayOutputStream b = new java.io.ByteArrayOutputStream();
        byte[] buf = new byte[16384];
        for (int n; (n = in.read(buf)) > 0; ) {
            b.write(buf, 0, n);
            if (b.size() > max) throw new IOException("odpověď je moc dlouhá");
        }
        return b.toByteArray();
    }
}
