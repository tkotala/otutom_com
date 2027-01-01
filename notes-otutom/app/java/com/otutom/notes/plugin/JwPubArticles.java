package com.otutom.notes.plugin;

import android.database.Cursor;
import android.database.sqlite.SQLiteDatabase;

import java.io.File;
import java.io.IOException;
import java.io.InputStream;
import java.util.ArrayList;
import java.util.HashSet;
import java.util.List;
import java.util.Set;

/** Údaje a seznam článků ze souboru .jwpub (od 0.9.59); databáze publikace je jen po dobu čtení v dočasném souboru. */
public final class JwPubArticles {
    private JwPubArticles() {}

    public static String read(InputStream in, File cacheDir) throws IOException {
        File db = File.createTempFile("jwpub-", ".db", cacheDir);
        try {
            String out = JwPub.read(in, db);
            if (db.length() == 0 || !out.startsWith("{\"ok\":true")) return out;
            try {
                return JwPub.withArticles(out, articles(db));
            } catch (RuntimeException e) { // jiná nebo poškozená databáze: zůstanou údaje o publikaci
                return out;
            }
        } finally {
            SQLiteDatabase.deleteDatabase(db);
            db.delete();
        }
    }

    private static List<String> articles(File f) {
        List<String> out = new ArrayList<>();
        try (SQLiteDatabase db = SQLiteDatabase.openDatabase(f.getPath(), null,
                SQLiteDatabase.OPEN_READONLY | SQLiteDatabase.NO_LOCALIZED_COLLATORS, x -> { })) {
            Set<String> has = new HashSet<>();
            try (Cursor c = db.rawQuery("PRAGMA table_info(Document)", null)) { while (c.moveToNext()) has.add(c.getString(1)); }
            StringBuilder q = new StringBuilder("SELECT MepsDocumentId, Title");
            for (String s : new String[]{"TocTitle", "ContextTitle", "Class"}) q.append(has.contains(s) ? ", " + s : ", ''"); // starší soubory je nemají
            Set<Long> ids = new HashSet<>();
            try (Cursor c = db.rawQuery(q + " FROM Document ORDER BY DocumentId LIMIT " + JwPub.MAX_ARTICLES, null)) {
                while (c.moveToNext()) {
                    String a = JwPub.article(c.getLong(0), c.getString(1), c.getString(2), c.getString(3), c.getString(4));
                    if (!a.isEmpty() && ids.add(c.getLong(0))) out.add(a);
                }
            }
        }
        return out;
    }
}
