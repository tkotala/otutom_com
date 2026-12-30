package com.otutom.notes.data;

import com.otutom.notes.core.Lang;
import com.otutom.notes.core.TagList;
import com.otutom.notes.core.TagSync;
import android.content.ContentValues;
import android.content.Context;
import android.database.Cursor;
import android.database.sqlite.SQLiteDatabase;
import android.database.sqlite.SQLiteOpenHelper;

import java.text.Normalizer;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.LinkedHashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.TreeSet;

import com.otutom.notes.core.DeviceSets;
import com.otutom.notes.core.SetRoster;
import com.otutom.notes.core.Protocol;

import com.otutom.notes.net.PluginCodec;

public final class Db extends SQLiteOpenHelper {
    private static final String NAME = "vatra.db";
    private static final int VERSION = 15;
    /** Stav štítků pro synchronizaci (core/TagSync); tabulky tags a note_tags z něj vycházejí. */
    private static final String[] TAG_STATE_SQL = {
            "CREATE TABLE IF NOT EXISTS tag_state(" +
                    "pos TEXT PRIMARY KEY," +
                    "kind TEXT NOT NULL," +
                    "id TEXT NOT NULL," +
                    "key TEXT NOT NULL," +
                    "tag TEXT NOT NULL," +
                    "renamed TEXT NOT NULL DEFAULT ''," +
                    "updated INTEGER NOT NULL," +
                    "deleted INTEGER NOT NULL DEFAULT 0," +
                    "hash INTEGER NOT NULL)",
            "CREATE INDEX IF NOT EXISTS idx_tag_state_key ON tag_state(key)",
            "CREATE INDEX IF NOT EXISTS idx_tag_state_id ON tag_state(kind, id)",
            // mine: 0 nezodpovězeno, 1 moje, 2 ne; theirs = druhé zařízení označilo toto za své.
            "CREATE TABLE IF NOT EXISTS my_devices(" +
                    "peer_id TEXT PRIMARY KEY," +
                    "mine INTEGER NOT NULL DEFAULT 0," +
                    "theirs INTEGER NOT NULL DEFAULT 0)"};
    /** Sady zařízení (0.9.45, core/DeviceSets); pos = druh, sada a id. since = odkdy je zařízení moje. */
    private static final String[] DEVICE_SETS_SQL = {
            "CREATE TABLE IF NOT EXISTS device_sets(" +
                    "pos TEXT PRIMARY KEY," +
                    "kind TEXT NOT NULL," +
                    "set_id TEXT NOT NULL," +
                    "id TEXT NOT NULL," +
                    "name TEXT NOT NULL," +
                    "updated INTEGER NOT NULL," +
                    "deleted INTEGER NOT NULL DEFAULT 0)",
            "ALTER TABLE my_devices ADD COLUMN since INTEGER NOT NULL DEFAULT 0"};

    /** Podepsané záznamy sestav sad (0.9.55, core/SetRoster), body a sig jako v rámci; noted = na co se tu už jednou upozornilo. */
    private static final String[] SET_ROSTER_SQL = {
            "CREATE TABLE IF NOT EXISTS set_roster(pos TEXT PRIMARY KEY, set_id TEXT NOT NULL, body BLOB NOT NULL, sig BLOB NOT NULL)",
            "CREATE TABLE IF NOT EXISTS noted(key TEXT PRIMARY KEY, value TEXT NOT NULL)"};

    /** Data doplňků; pos = kolekce/klíč (pořadí úseků synchronizace). */
    private static final String PLUGIN_DATA_SQL = "CREATE TABLE IF NOT EXISTS plugin_data(" +
            "space_id TEXT NOT NULL," +
            "plugin_id TEXT NOT NULL," +
            "pos TEXT NOT NULL," +
            "json TEXT NOT NULL," +
            "updated INTEGER NOT NULL," +
            "deleted INTEGER NOT NULL DEFAULT 0," +
            "author_id TEXT NOT NULL," +
            "author_name TEXT NOT NULL," +
            "digest BLOB NOT NULL," +
            "sig BLOB NOT NULL," +
            "PRIMARY KEY(space_id, plugin_id, pos))";
    /** Slučování prostorů (0.9.43). */
    private static final String[] PLUGIN_MERGE_SQL = {
            // Prostor sloučený do jiného: data v něm zůstávají jako záloha, nikde se neukazuje.
            "CREATE TABLE IF NOT EXISTS plugin_merged(" +
                    "space_id TEXT PRIMARY KEY," +
                    "into_id TEXT NOT NULL)",
            // Záznamy, které při slučování přepsal novější.
            "CREATE TABLE IF NOT EXISTS plugin_backup(" +
                    "space_id TEXT NOT NULL," +
                    "plugin_id TEXT NOT NULL," +
                    "pos TEXT NOT NULL," +
                    "json TEXT NOT NULL," +
                    "updated INTEGER NOT NULL," +
                    "PRIMARY KEY(space_id, plugin_id, pos, updated))"};
    private static Db instance;

    public static synchronized Db get(Context ctx) {
        if (instance == null) instance = new Db(ctx.getApplicationContext());
        return instance;
    }

    private Db(Context ctx) {
        super(ctx, NAME, null, VERSION);
        setWriteAheadLoggingEnabled(true);
    }

    @Override
    public void onConfigure(SQLiteDatabase db) {
        super.onConfigure(db);
        db.setForeignKeyConstraintsEnabled(false);
    }

    @Override
    public void onCreate(SQLiteDatabase db) {
        db.execSQL("CREATE TABLE contacts(" +
                "peer_id TEXT PRIMARY KEY," +
                "name TEXT NOT NULL," +
                "pub BLOB NOT NULL," +
                "status INTEGER NOT NULL," +
                "addresses TEXT," +
                "bt_addr TEXT," +
                "token BLOB," +
                "custom_name INTEGER NOT NULL DEFAULT 0," +
                "added INTEGER NOT NULL," +
                "last_seen INTEGER NOT NULL DEFAULT 0," +
                "last_msg TEXT," +
                "last_msg_time INTEGER NOT NULL DEFAULT 0," +
                "unread INTEGER NOT NULL DEFAULT 0," +
                "saved_addresses TEXT)");
        db.execSQL("CREATE TABLE pending_requests(" +
                "peer_id TEXT PRIMARY KEY," +
                "name TEXT," +
                "pub BLOB," +
                "addresses TEXT," +
                "created INTEGER NOT NULL)");
        db.execSQL("CREATE TABLE pending_invites(" +
                "token TEXT PRIMARY KEY," +
                "name TEXT," +
                "created INTEGER NOT NULL)");
        db.execSQL("CREATE TABLE groups(" +
                "id TEXT PRIMARY KEY," +
                "name TEXT NOT NULL," +
                "key BLOB NOT NULL," +
                "creator_id TEXT NOT NULL," +
                "creator_name TEXT," +
                "created INTEGER NOT NULL," +
                "last_msg TEXT," +
                "last_msg_time INTEGER NOT NULL DEFAULT 0," +
                "unread INTEGER NOT NULL DEFAULT 0," +
                "members_updated INTEGER NOT NULL DEFAULT 0," +
                "kind INTEGER NOT NULL DEFAULT 0)");
        db.execSQL("CREATE TABLE members(" +
                "group_id TEXT NOT NULL," +
                "peer_id TEXT NOT NULL," +
                "name TEXT," +
                "pub BLOB," +
                "status INTEGER NOT NULL," +
                "joined INTEGER NOT NULL," +
                "PRIMARY KEY(group_id, peer_id))");
        db.execSQL("CREATE TABLE messages(" +
                "id TEXT PRIMARY KEY," +
                "is_group INTEGER NOT NULL," +
                "peer_id TEXT," +
                "group_id TEXT," +
                "author_id TEXT NOT NULL," +
                "author_name TEXT," +
                "text TEXT," +
                "attachment_id TEXT," +
                "attachment_name TEXT," +
                "attachment_size INTEGER NOT NULL DEFAULT 0," +
                "attachment_mime TEXT," +
                "attachment_path TEXT," +
                "timestamp INTEGER NOT NULL," +
                "reply_to TEXT," +
                "sig BLOB," +
                "state INTEGER NOT NULL," +
                "incoming INTEGER NOT NULL," +
                "unread INTEGER NOT NULL DEFAULT 0)");
        db.execSQL("CREATE TABLE tags(" +
                "message_id TEXT NOT NULL," +
                "tag TEXT NOT NULL," +
                "PRIMARY KEY(message_id, tag))");
        db.execSQL("CREATE TABLE post_receipts(" +
                "message_id TEXT NOT NULL," +
                "peer_id TEXT NOT NULL," +
                "at INTEGER NOT NULL," +
                "PRIMARY KEY(message_id, peer_id))");
        db.execSQL("CREATE TABLE deleted_messages(" +
                "id TEXT PRIMARY KEY," +
                "is_group INTEGER NOT NULL," +
                "conv_id TEXT," +
                "at INTEGER NOT NULL," +
                "ts INTEGER," +
                "local INTEGER NOT NULL DEFAULT 0)");
        db.execSQL("CREATE INDEX idx_deleted_conv ON deleted_messages(conv_id, ts)");
        db.execSQL("CREATE INDEX idx_messages_peer ON messages(peer_id, timestamp)");
        db.execSQL("CREATE INDEX idx_messages_group ON messages(group_id, timestamp)");
        db.execSQL("CREATE INDEX idx_messages_out ON messages(incoming, state)");
        db.execSQL("CREATE INDEX idx_members_group ON members(group_id)");
        db.execSQL("CREATE INDEX idx_tags_tag ON tags(tag)");
        db.execSQL("CREATE TABLE notes(" +
                "id TEXT PRIMARY KEY," +
                "notebook_id TEXT NOT NULL," +
                "title TEXT NOT NULL," +
                "content TEXT NOT NULL," +
                "author_id TEXT NOT NULL," +
                "author_name TEXT," +
                "created INTEGER NOT NULL," +
                "updated INTEGER NOT NULL," +
                "deleted INTEGER NOT NULL DEFAULT 0," +
                "base_updated INTEGER NOT NULL DEFAULT 0)");
        db.execSQL("CREATE TABLE IF NOT EXISTS group_invites(" +
                "group_id TEXT PRIMARY KEY," +
                "peer_id TEXT NOT NULL," +
                "msg_id TEXT NOT NULL," +
                "name TEXT," +
                "kind INTEGER NOT NULL DEFAULT 0," +
                "payload BLOB NOT NULL," +
                "updated INTEGER NOT NULL," +
                "state INTEGER NOT NULL DEFAULT 0)");
        db.execSQL("CREATE INDEX idx_notes_notebook ON notes(notebook_id, updated)");
        db.execSQL("CREATE TABLE note_tags(" +
                "note_id TEXT NOT NULL," +
                "tag TEXT NOT NULL," +
                "PRIMARY KEY(note_id, tag))");
        db.execSQL("CREATE INDEX idx_note_tags_tag ON note_tags(tag)");
        db.execSQL("CREATE TABLE contact_meta(" +
                "peer_id TEXT PRIMARY KEY," +
                "app_version TEXT," +
                "updated INTEGER NOT NULL)");
        db.execSQL("CREATE TABLE note_payloads(" +
                "note_id TEXT PRIMARY KEY," +
                "payload BLOB NOT NULL)");
        db.execSQL(PLUGIN_DATA_SQL);
        for (String q : TAG_STATE_SQL) db.execSQL(q);
        for (String q : PLUGIN_MERGE_SQL) db.execSQL(q);
        for (String q : DEVICE_SETS_SQL) db.execSQL(q);
        for (String q : SET_ROSTER_SQL) db.execSQL(q);
    }

    @Override
    public void onUpgrade(SQLiteDatabase db, int oldVersion, int newVersion) {
        if (oldVersion < 13) for (String q : PLUGIN_MERGE_SQL) db.execSQL(q);
        if (oldVersion < 2) {
            db.execSQL("CREATE TABLE IF NOT EXISTS post_receipts(" +
                    "message_id TEXT NOT NULL," +
                    "peer_id TEXT NOT NULL," +
                    "at INTEGER NOT NULL," +
                    "PRIMARY KEY(message_id, peer_id))");
            db.execSQL("CREATE TABLE IF NOT EXISTS deleted_messages(" +
                    "id TEXT PRIMARY KEY," +
                    "is_group INTEGER NOT NULL," +
                    "conv_id TEXT," +
                    "at INTEGER NOT NULL)");
        }
        if (oldVersion < 3) {
            if (!hasColumn(db, "groups", "kind")) {
                db.execSQL("ALTER TABLE groups ADD COLUMN kind INTEGER NOT NULL DEFAULT 0");
            }
            db.execSQL("CREATE TABLE IF NOT EXISTS notes(" +
                    "id TEXT PRIMARY KEY," +
                    "notebook_id TEXT NOT NULL," +
                    "title TEXT NOT NULL," +
                    "content TEXT NOT NULL," +
                    "author_id TEXT NOT NULL," +
                    "author_name TEXT," +
                    "created INTEGER NOT NULL," +
                    "updated INTEGER NOT NULL," +
                    "deleted INTEGER NOT NULL DEFAULT 0)");
            db.execSQL("CREATE INDEX IF NOT EXISTS idx_notes_notebook ON notes(notebook_id, updated)");
            db.execSQL("CREATE TABLE IF NOT EXISTS note_tags(" +
                    "note_id TEXT NOT NULL," +
                    "tag TEXT NOT NULL," +
                    "PRIMARY KEY(note_id, tag))");
            db.execSQL("CREATE INDEX IF NOT EXISTS idx_note_tags_tag ON note_tags(tag)");
            db.execSQL("CREATE TABLE IF NOT EXISTS contact_meta(" +
                    "peer_id TEXT PRIMARY KEY," +
                    "app_version TEXT," +
                    "updated INTEGER NOT NULL)");
            db.execSQL("CREATE TABLE IF NOT EXISTS note_payloads(" +
                    "note_id TEXT PRIMARY KEY," +
                    "payload BLOB NOT NULL)");
        }
        if (oldVersion < 4) {
            // Fronta odchozích (každou sekundu) bez průchodu celé tabulky zpráv.
            db.execSQL("CREATE INDEX IF NOT EXISTS idx_messages_out ON messages(incoming, state)");
        }
        if (oldVersion < 5) {
            // ts = čas smazané zprávy (známé ID při synchronizaci skupin),
            // local = smazáno jen na tomto zařízení (nerozesílá se).
            if (!hasColumn(db, "deleted_messages", "ts")) {
                db.execSQL("ALTER TABLE deleted_messages ADD COLUMN ts INTEGER");
            }
            if (!hasColumn(db, "deleted_messages", "local")) {
                db.execSQL("ALTER TABLE deleted_messages ADD COLUMN local INTEGER NOT NULL DEFAULT 0");
            }
            db.execSQL("CREATE INDEX IF NOT EXISTS idx_deleted_conv ON deleted_messages(conv_id, ts)");
        }
        if (oldVersion < 6) {
            // Adresy zařízení zadané uživatelem (dřív globální „Vlastní adresy“).
            if (!hasColumn(db, "contacts", "saved_addresses")) {
                db.execSQL("ALTER TABLE contacts ADD COLUMN saved_addresses TEXT");
            }
        }
        if (oldVersion < 8) {
            // Pozvánky do skupin/sešitů čekající na Přijmout / Odmítnout.
            db.execSQL("CREATE TABLE IF NOT EXISTS group_invites(" +
                "group_id TEXT PRIMARY KEY," +
                "peer_id TEXT NOT NULL," +
                "msg_id TEXT NOT NULL," +
                "name TEXT," +
                "kind INTEGER NOT NULL DEFAULT 0," +
                "payload BLOB NOT NULL," +
                "updated INTEGER NOT NULL," +
                "state INTEGER NOT NULL DEFAULT 0)");
        }
        if (oldVersion < 7) {
            // Verze poznámky, kterou už znají ostatní – pro zjištění souběžné úpravy.
            if (!hasColumn(db, "notes", "base_updated")) {
                db.execSQL("ALTER TABLE notes ADD COLUMN base_updated INTEGER NOT NULL DEFAULT 0");
                db.execSQL("UPDATE notes SET base_updated=updated");
            }
        }
        if (oldVersion < 9) db.execSQL(PLUGIN_DATA_SQL);
        if (oldVersion < 11) {
            for (String q : TAG_STATE_SQL) db.execSQL(q);
            migrateTags(db, oldVersion >= 10);
        } else if (oldVersion < 12) {
            for (String q : TAG_STATE_SQL) db.execSQL(q);
        }
        if (oldVersion < 14) for (String q : DEVICE_SETS_SQL) db.execSQL(q);
        if (oldVersion < 15) for (String q : SET_ROSTER_SQL) db.execSQL(q);
    }

    /** Dosavadní štítky do společného seznamu; nejstarší možný čas, aby se s jinými zařízeními jen sloučily. */
    private static void migrateTags(SQLiteDatabase db, boolean hasNames) {
        List<TagList.Entry> raw = new ArrayList<>();
        List<TagSync.Row> rows = new ArrayList<>();
        for (char kind : new char[]{TagSync.MESSAGE, TagSync.NOTE}) {
            try (Cursor c = db.rawQuery(kind == TagSync.NOTE ? "SELECT note_id, tag FROM note_tags"
                    : "SELECT message_id, tag FROM tags", null)) {
                while (c.moveToNext()) {
                    String t = cleanTag(c.getString(1));
                    if (t == null) continue;
                    raw.add(new TagList.Entry(t, 1));
                    rows.add(new TagSync.Row(kind, c.getString(0), t, "", TagSync.LEGACY, false));
                }
            }
        }
        if (hasNames) {
            try (Cursor c = db.rawQuery("SELECT tag FROM tag_names", null)) {
                while (c.moveToNext()) {
                    String t = cleanTag(c.getString(0));
                    if (t != null) raw.add(new TagList.Entry(t, 0));
                }
            }
        }
        Map<String, Integer> count = new LinkedHashMap<>();
        for (TagList.Entry e : raw) {
            Integer n = count.get(e.name);
            count.put(e.name, (n == null ? 0 : n) + e.count);
        }
        raw.clear();
        for (Map.Entry<String, Integer> e : count.entrySet()) raw.add(new TagList.Entry(e.getKey(), e.getValue()));
        TagStore store = new TagStore(db);
        List<TagSync.Row> changed = new ArrayList<>();
        for (TagList.Entry e : TagList.merge(raw)) {
            TagSync.apply(store, new TagSync.Row(TagSync.NAME, "", e.name, "", TagSync.LEGACY, false), changed);
        }
        for (TagSync.Row r : rows) TagSync.apply(store, r, changed);
        db.execSQL("DROP TABLE IF EXISTS tag_names");
    }

    private static boolean hasColumn(SQLiteDatabase db, String table, String column) {
        try (Cursor c = db.rawQuery("PRAGMA table_info(" + table + ")", null)) {
            while (c.moveToNext()) {
                if (column.equalsIgnoreCase(c.getString(c.getColumnIndexOrThrow("name")))) return true;
            }
        }
        return false;
    }

    // ---------------- kontakty ----------------

    public synchronized void addContact(String id, String name, byte[] pub, int status,
                                        List<String> addresses, String btAddress, byte[] token) {
        SQLiteDatabase db = getWritableDatabase();
        db.execSQL("INSERT OR IGNORE INTO contacts(peer_id,name,pub,status,addresses,bt_addr,token,added) VALUES(?,?,?,?,?,?,?,?)",
                new Object[]{id, safe(name), pub, status, join(addresses), btAddress, token, System.currentTimeMillis()});
        ContentValues v = new ContentValues();
        v.put("name", safe(name));
        v.put("pub", pub);
        v.put("status", status);
        if (addresses != null) v.put("addresses", join(addresses));
        if (btAddress != null) v.put("bt_addr", btAddress);
        if (token != null) v.put("token", token);
        db.update("contacts", v, "peer_id=?", new String[]{id});
    }

    public synchronized void addContact(String id, String name, byte[] pub, int status,
                                        List<String> addresses, String btAddress) {
        addContact(id, name, pub, status, addresses, btAddress, null);
    }

    public synchronized Contact getContact(String id) {
        Cursor c = getReadableDatabase().query("contacts", null, "peer_id=?", new String[]{id},
                null, null, null);
        try {
            return c.moveToFirst() ? readContact(c) : null;
        } finally {
            c.close();
        }
    }

    public synchronized List<Contact> getContacts() {
        return getContactsByStatus(Protocol.CONTACT_ACCEPTED);
    }

    /** Seznam v sekci Zařízení: přidaná i ta, která mě odebrala (kvůli historii). */
    public synchronized List<Contact> getDeviceList() {
        List<Contact> out = new ArrayList<>();
        Cursor c = getReadableDatabase().query("contacts", null, "status IN (1,2)",
                null, null, null, "status ASC, last_msg_time DESC, name COLLATE NOCASE ASC");
        try {
            while (c.moveToNext()) out.add(readContact(c));
        } finally {
            c.close();
        }
        return out;
    }

    public synchronized List<Contact> getPendingContacts() {
        return getContactsByStatus(Protocol.CONTACT_PENDING);
    }

    private List<Contact> getContactsByStatus(int status) {
        List<Contact> out = new ArrayList<>();
        Cursor c = getReadableDatabase().query("contacts", null, "status=?",
                new String[]{String.valueOf(status)}, null, null,
                "last_msg_time DESC, name COLLATE NOCASE ASC");
        try {
            while (c.moveToNext()) out.add(readContact(c));
        } finally {
            c.close();
        }
        return out;
    }

    public synchronized void setContactStatus(String id, int status) {
        ContentValues v = new ContentValues();
        v.put("status", status);
        getWritableDatabase().update("contacts", v, "peer_id=?", new String[]{id});
    }

    public synchronized void updateContactName(String id, String name) {
        ContentValues v = new ContentValues();
        v.put("name", safe(name));
        v.put("custom_name", 1);
        getWritableDatabase().update("contacts", v, "peer_id=?", new String[]{id});
    }

    public synchronized void updateContactToken(String id, byte[] token) {
        if (token == null || token.length != 16) return;
        ContentValues v = new ContentValues();
        v.put("token", token);
        getWritableDatabase().update("contacts", v, "peer_id=?", new String[]{id});
    }

    public synchronized void updateContactEndpoints(String id, List<String> addresses, String btAddress) {
        ContentValues v = new ContentValues();
        if (addresses != null && !addresses.isEmpty()) v.put("addresses", join(addresses));
        if (btAddress != null && !btAddress.isEmpty()) v.put("bt_addr", btAddress);
        if (v.size() > 0) getWritableDatabase().update("contacts", v, "peer_id=?", new String[]{id});
    }

    /** Sloučí nové adresy s uloženými (kontakt může být dostupný z více sítí). */
    public synchronized void mergeContactEndpoints(String id, List<String> addresses, String btAddress) {
        Contact c = getContact(id);
        if (c == null) return;
        java.util.LinkedHashSet<String> merged = new java.util.LinkedHashSet<>();
        if (c.addresses != null) merged.addAll(c.addresses);
        if (addresses != null) {
            for (String a : addresses) {
                if (a != null && !a.trim().isEmpty()) merged.add(a.trim());
            }
        }
        // Držet jen posledních 20 adres, ať kontaktní řádek neroste.
        while (merged.size() > 20) merged.remove(merged.iterator().next());
        ContentValues v = new ContentValues();
        if (!merged.isEmpty()) v.put("addresses", join(new ArrayList<>(merged)));
        if (btAddress != null && !btAddress.trim().isEmpty()) v.put("bt_addr", btAddress.trim());
        if (v.size() > 0) getWritableDatabase().update("contacts", v, "peer_id=?", new String[]{id});
    }

    /** Uložené adresy zařízení (pořadí = priorita). */
    public synchronized void setSavedAddresses(String id, List<String> addresses) {
        ContentValues v = new ContentValues();
        v.put("saved_addresses", addresses == null || addresses.isEmpty() ? null : join(addresses));
        getWritableDatabase().update("contacts", v, "peer_id=?", new String[]{id});
    }

    /** Přijetí kontaktu: status, adresy a jméno jen pokud nebylo ručně změněné. */
    public synchronized void acceptContact(String id, String name, List<String> addresses, String btAddress) {
        getWritableDatabase().execSQL("UPDATE contacts SET status=?, " +
                        "addresses=CASE WHEN ?='' THEN addresses ELSE ? END, " +
                        "bt_addr=CASE WHEN ?='' THEN bt_addr ELSE ? END, " +
                        "name=CASE WHEN custom_name=0 THEN ? ELSE name END WHERE peer_id=?",
                new Object[]{Protocol.CONTACT_ACCEPTED, join(addresses),
                        join(addresses), btAddress == null ? "" : btAddress,
                        btAddress == null ? "" : btAddress, safe(name), id});
        removePendingRequest(id);
    }

    public synchronized void touchContact(String id, String currentName) {
        ContentValues v = new ContentValues();
        v.put("last_seen", System.currentTimeMillis());
        if (currentName != null && !currentName.trim().isEmpty()) {
            getWritableDatabase().execSQL("UPDATE contacts SET last_seen=?, " +
                            "name=CASE WHEN custom_name=0 THEN ? ELSE name END WHERE peer_id=?",
                    new Object[]{System.currentTimeMillis(), safe(currentName), id});
        } else {
            getWritableDatabase().update("contacts", v, "peer_id=?", new String[]{id});
        }
    }

    public synchronized void deleteContact(String id) {
        SQLiteDatabase db = getWritableDatabase();
        db.delete("contacts", "peer_id=?", new String[]{id});
        db.delete("pending_requests", "peer_id=?", new String[]{id});
        db.delete("messages", "is_group=0 AND peer_id=?", new String[]{id});
        db.delete("my_devices", "peer_id=?", new String[]{id});
    }

    // ---------------- žádosti o kontakt ----------------

    public synchronized void addPendingRequest(String peerId, String name, byte[] pub, String addresses) {
        ContentValues v = new ContentValues();
        v.put("peer_id", peerId);
        v.put("name", safe(name));
        v.put("pub", pub);
        v.put("addresses", addresses);
        v.put("created", System.currentTimeMillis());
        getWritableDatabase().insertWithOnConflict("pending_requests", null, v,
                SQLiteDatabase.CONFLICT_REPLACE);
    }

    public synchronized List<PendingRequest> getPendingRequests() {
        List<PendingRequest> out = new ArrayList<>();
        Cursor c = getReadableDatabase().query("pending_requests", null, null, null,
                null, null, "created ASC");
        try {
            while (c.moveToNext()) {
                out.add(new PendingRequest(c.getString(c.getColumnIndexOrThrow("peer_id")),
                        c.getString(c.getColumnIndexOrThrow("name")),
                        c.getBlob(c.getColumnIndexOrThrow("pub")),
                        c.getLong(c.getColumnIndexOrThrow("created")),
                        c.getString(c.getColumnIndexOrThrow("addresses"))));
            }
        } finally {
            c.close();
        }
        return out;
    }

    public synchronized PendingRequest getPendingRequest(String peerId) {
        Cursor c = getReadableDatabase().query("pending_requests", null, "peer_id=?",
                new String[]{peerId}, null, null, null);
        try {
            if (!c.moveToFirst()) return null;
            return new PendingRequest(c.getString(c.getColumnIndexOrThrow("peer_id")),
                    c.getString(c.getColumnIndexOrThrow("name")),
                    c.getBlob(c.getColumnIndexOrThrow("pub")),
                    c.getLong(c.getColumnIndexOrThrow("created")),
                    c.getString(c.getColumnIndexOrThrow("addresses")));
        } finally {
            c.close();
        }
    }

    public synchronized void removePendingRequest(String peerId) {
        getWritableDatabase().delete("pending_requests", "peer_id=?", new String[]{peerId});
    }

    // ---------------- pozvánky ----------------

    public synchronized void addInvite(byte[] token, String name) {
        ContentValues v = new ContentValues();
        v.put("token", hex(token));
        v.put("name", safe(name));
        v.put("created", System.currentTimeMillis());
        getWritableDatabase().insertWithOnConflict("pending_invites", null, v,
                SQLiteDatabase.CONFLICT_REPLACE);
    }

    /** Vrací true, pokud token existuje a není starší než 7 dní. Token se nemaže. */
    public synchronized boolean hasInvite(byte[] token) {
        Cursor c = getReadableDatabase().query("pending_invites", null, "token=?",
                new String[]{hex(token)}, null, null, null);
        try {
            if (!c.moveToFirst()) return false;
            long created = c.getLong(c.getColumnIndexOrThrow("created"));
            return System.currentTimeMillis() - created < 7L * 24 * 3600 * 1000;
        } finally {
            c.close();
        }
    }

    public synchronized void removeInvite(byte[] token) {
        getWritableDatabase().delete("pending_invites", "token=?", new String[]{hex(token)});
    }

    public synchronized void cleanupInvites() {
        long cutoff = System.currentTimeMillis() - 7L * 24 * 3600 * 1000;
        getWritableDatabase().delete("pending_invites", "created<?", new String[]{String.valueOf(cutoff)});
    }

    // ---------------- skupiny ----------------

    public synchronized void upsertGroup(Group g) {
        SQLiteDatabase db = getWritableDatabase();
        db.execSQL("INSERT OR IGNORE INTO groups(id,name,key,creator_id,creator_name,created,members_updated,kind) " +
                        "VALUES(?,?,?,?,?,?,?,?)",
                new Object[]{g.id, safe(g.name), g.key, g.creatorId, g.creatorName,
                        g.created, g.membersUpdated, g.kind});
        ContentValues v = new ContentValues();
        v.put("name", safe(g.name));
        v.put("key", g.key);
        v.put("creator_id", g.creatorId);
        v.put("creator_name", g.creatorName);
        v.put("kind", g.kind);
        if (g.membersUpdated > 0) v.put("members_updated", g.membersUpdated);
        db.update("groups", v, "id=?", new String[]{g.id});
    }

    public synchronized Group getGroup(String id) {
        Cursor c = getReadableDatabase().query("groups", null, "id=?", new String[]{id},
                null, null, null);
        try {
            return c.moveToFirst() ? readGroup(c) : null;
        } finally {
            c.close();
        }
    }

    public synchronized List<Group> getGroups() {
        return getGroups(-1);
    }

    /** Skupiny podle druhu: -1 vše, 0 chat, 1 sešity. */
    public synchronized List<Group> getGroups(int kind) {
        List<Group> out = new ArrayList<>();
        String sql = "SELECT g.*, (SELECT COUNT(*) FROM members m WHERE m.group_id=g.id AND m.status=1) AS member_count " +
                "FROM groups g " + (kind >= 0 ? "WHERE g.kind=" + kind + " " : "") +
                "ORDER BY g.last_msg_time DESC, g.name COLLATE NOCASE ASC";
        Cursor c = getReadableDatabase().rawQuery(sql, null);
        try {
            while (c.moveToNext()) out.add(readGroup(c));
        } finally {
            c.close();
        }
        return out;
    }

    public synchronized void setGroupName(String id, String name) {
        ContentValues v = new ContentValues();
        v.put("name", safe(name));
        getWritableDatabase().update("groups", v, "id=?", new String[]{id});
    }

    public synchronized void setGroupMembersUpdated(String id, long updated) {
        ContentValues v = new ContentValues();
        v.put("members_updated", updated);
        getWritableDatabase().update("groups", v, "id=?", new String[]{id});
    }

    public synchronized void deleteGroup(String id) {
        SQLiteDatabase db = getWritableDatabase();
        db.delete("groups", "id=?", new String[]{id});
        db.delete("members", "group_id=?", new String[]{id});
        db.delete("messages", "is_group=1 AND group_id=?", new String[]{id});
        db.delete("note_payloads", "note_id IN (SELECT id FROM notes WHERE notebook_id=?)",
                new String[]{id});
        db.delete("notes", "notebook_id=?", new String[]{id});
        db.delete("plugin_data", "space_id=?", new String[]{id});
        db.delete("plugin_backup", "space_id=?", new String[]{id});
        db.delete("plugin_merged", "space_id=? OR into_id=?", new String[]{id, id});
        merged = null;
    }

    // ---------------- členové skupiny ----------------

    public synchronized void upsertMember(Member m) {
        ContentValues v = new ContentValues();
        v.put("group_id", m.groupId);
        v.put("peer_id", m.peerId);
        v.put("name", safe(m.name));
        v.put("pub", m.pub);
        v.put("status", m.status);
        v.put("joined", m.joined);
        getWritableDatabase().insertWithOnConflict("members", null, v, SQLiteDatabase.CONFLICT_REPLACE);
    }

    /** Členové bez odebraných (pro zobrazení a pozvánky). */
    public synchronized List<Member> getActiveMembers(String groupId) {
        List<Member> out = new ArrayList<>();
        for (Member m : getMembers(groupId)) {
            if (m.status != Protocol.MEMBER_LEFT) out.add(m);
        }
        return out;
    }

    public synchronized List<Member> getMembers(String groupId) {
        List<Member> out = new ArrayList<>();
        Cursor c = getReadableDatabase().query("members", null, "group_id=? AND status<>2",
                new String[]{groupId}, null, null, "joined ASC, name COLLATE NOCASE ASC");
        try {
            while (c.moveToNext()) out.add(readMember(c));
        } finally {
            c.close();
        }
        return out;
    }

    public synchronized List<String> getMemberIdsByStatus(String groupId, int status) {
        List<String> out = new ArrayList<>();
        Cursor c = getReadableDatabase().query("members", new String[]{"peer_id"},
                "group_id=? AND status=?", new String[]{groupId, String.valueOf(status)},
                null, null, null);
        try {
            while (c.moveToNext()) out.add(c.getString(0));
        } finally {
            c.close();
        }
        return out;
    }

    public synchronized Member getMember(String groupId, String peerId) {
        Cursor c = getReadableDatabase().query("members", null, "group_id=? AND peer_id=?",
                new String[]{groupId, peerId}, null, null, null);
        try {
            return c.moveToFirst() ? readMember(c) : null;
        } finally {
            c.close();
        }
    }

    public synchronized void removeMember(String groupId, String peerId) {
        removeMember(groupId, peerId, System.currentTimeMillis());
    }

    /** Odebrání člena; joined nese čas změny, aby šlo slučovat seznamy po rozpojení. */
    public synchronized void removeMember(String groupId, String peerId, long ts) {
        ContentValues v = new ContentValues();
        v.put("status", Protocol.MEMBER_LEFT);
        v.put("joined", ts);
        getWritableDatabase().update("members", v, "group_id=? AND peer_id=?",
                new String[]{groupId, peerId});
    }

    public synchronized void replaceMembers(String groupId, List<Member> members, long updated) {
        SQLiteDatabase db = getWritableDatabase();
        db.beginTransaction();
        try {
            db.delete("members", "group_id=?", new String[]{groupId});
            for (Member m : members) {
                ContentValues v = new ContentValues();
                v.put("group_id", groupId);
                v.put("peer_id", m.peerId);
                v.put("name", safe(m.name));
                v.put("pub", m.pub);
                v.put("status", m.status);
                v.put("joined", m.joined);
                db.insertWithOnConflict("members", null, v, SQLiteDatabase.CONFLICT_REPLACE);
            }
            ContentValues g = new ContentValues();
            g.put("members_updated", updated);
            db.update("groups", g, "id=?", new String[]{groupId});
            db.setTransactionSuccessful();
        } finally {
            db.endTransaction();
        }
    }

    public synchronized List<String> getMemberIds(String groupId) {
        List<String> out = new ArrayList<>();
        Cursor c = getReadableDatabase().query("members", new String[]{"peer_id"},
                "group_id=? AND status=1", new String[]{groupId}, null, null, null);
        try {
            while (c.moveToNext()) out.add(c.getString(0));
        } finally {
            c.close();
        }
        return out;
    }

    public synchronized List<String> getGroupsForMember(String peerId) {
        return getGroupsForMember(peerId, Protocol.MEMBER_JOINED);
    }

    public synchronized List<String> getGroupsForMember(String peerId, int status) {
        List<String> out = new ArrayList<>();
        Cursor c = getReadableDatabase().query("members", new String[]{"group_id"},
                "peer_id=? AND status=?", new String[]{peerId, String.valueOf(status)},
                null, null, null);
        try {
            while (c.moveToNext()) out.add(c.getString(0));
        } finally {
            c.close();
        }
        return out;
    }

    public synchronized List<Message> getOutgoingMessages(String peerId, int limit) {
        List<Message> out = new ArrayList<>();
        Cursor c = getReadableDatabase().query("messages", null,
                "is_group=0 AND peer_id=? AND incoming=0 AND state IN (1,2)",
                new String[]{peerId}, null, null,
                "timestamp ASC, id ASC LIMIT " + Math.max(1, Math.min(limit, 500)));
        try {
            while (c.moveToNext()) out.add(readMessage(c));
        } finally {
            c.close();
        }
        return out;
    }

    /** Zprávy ve frontě (čeká / selhalo) pro jeden chat. */
    public synchronized List<Message> getOutgoingQueue(boolean group, String convId, int limit) {
        List<Message> out = new ArrayList<>();
        String col = group ? "group_id" : "peer_id";
        Cursor c = getReadableDatabase().query("messages", null,
                "is_group=? AND " + col + "=? AND incoming=0 AND state IN (1,4)",
                new String[]{group ? "1" : "0", convId}, null, null,
                "timestamp ASC, id ASC LIMIT " + Math.max(1, Math.min(limit, 500)));
        try {
            while (c.moveToNext()) out.add(readMessage(c));
        } finally {
            c.close();
        }
        return out;
    }

    /** Odeslané zprávy bez potvrzení (pro opakované doručení po výpadku). */
    public synchronized List<Message> getUnconfirmedOutgoing(int limit) {
        List<Message> out = new ArrayList<>();
        long since = System.currentTimeMillis() - 7L * 24 * 60 * 60 * 1000;
        Cursor c = getReadableDatabase().query("messages", null,
                "incoming=0 AND state=2 AND timestamp>=?",
                new String[]{String.valueOf(since)}, null, null,
                "timestamp ASC, id ASC LIMIT " + Math.max(1, Math.min(limit, 500)));
        try {
            while (c.moveToNext()) out.add(readMessage(c));
        } finally {
            c.close();
        }
        return out;
    }

    public synchronized int countOutgoingQueue(boolean group, String convId) {
        String col = group ? "group_id" : "peer_id";
        Cursor c = getReadableDatabase().rawQuery(
                "SELECT COUNT(*) FROM messages WHERE is_group=? AND " + col +
                        "=? AND incoming=0 AND state IN (1,4)",
                new String[]{group ? "1" : "0", convId});
        try {
            return c.moveToFirst() ? c.getInt(0) : 0;
        } finally {
            c.close();
        }
    }

    /** Vlastní skupinové příspěvky, které ještě nebyly odeslány žádnému členovi. */
    public synchronized List<Message> getQueuedGroupPosts(String groupId, String authorId, int limit) {
        List<Message> out = new ArrayList<>();
        Cursor c = getReadableDatabase().query("messages", null,
                "is_group=1 AND group_id=? AND author_id=? AND incoming=0 AND state IN (1,4)",
                new String[]{groupId, authorId}, null, null,
                "timestamp ASC, id ASC LIMIT " + Math.max(1, Math.min(limit, 200)));
        try {
            while (c.moveToNext()) out.add(readMessage(c));
        } finally {
            c.close();
        }
        return out;
    }

    /** Vlastní skupinové příspěvky odeslané, ale ještě nepotvrzené všemi. */
    public synchronized List<Message> getAwaitingGroupPosts(String groupId, String authorId, int limit) {
        List<Message> out = new ArrayList<>();
        Cursor c = getReadableDatabase().query("messages", null,
                "is_group=1 AND group_id=? AND author_id=? AND incoming=0 AND state=2",
                new String[]{groupId, authorId}, null, null,
                "timestamp ASC, id ASC LIMIT " + Math.max(1, Math.min(limit, 200)));
        try {
            while (c.moveToNext()) out.add(readMessage(c));
        } finally {
            c.close();
        }
        return out;
    }

    /**
     * Lehká revize jednoho chatu pro jednosekundové obnovování. Změna počtu,
     * času, stavu, přílohy nebo štítku vrátí jiný řetězec.
     */
    public synchronized String conversationRevision(boolean group, String convId) {
        return cachedRevision((group ? "g:" : "c:") + convId,
                () -> computeConversationRevision(group, convId));
    }

    // ---------------- levné revize pro obnovování každou sekundu ----------------
    // Revize prochází všechny zprávy konverzace (u hlavní obrazovky celou
    // tabulku) a chat i hlavní obrazovka se ptají každou sekundu – u dlouhé
    // historie to zatěžovalo hlavní vlákno i baterii, i když se nic neměnilo.
    // Všechny zápisy jdou přes synchronizované metody s getWritableDatabase(),
    // takže počítadlo zápisů spolehlivě řekne, jestli je co přepočítávat.

    private long writeCount;
    private final Map<String, Object[]> revisionCache = new HashMap<>();

    @Override
    public SQLiteDatabase getWritableDatabase() {
        writeCount++;
        return super.getWritableDatabase();
    }

    private interface RevisionSource { String compute(); }

    private String cachedRevision(String key, RevisionSource source) {
        Object[] hit = revisionCache.get(key);
        if (hit != null && (Long) hit[0] == writeCount) return (String) hit[1];
        String rev = source.compute();
        if (revisionCache.size() > 64) revisionCache.clear();
        revisionCache.put(key, new Object[]{writeCount, rev});
        return rev;
    }

    private String computeConversationRevision(boolean group, String convId) {
        String col = group ? "group_id" : "peer_id";
        String sql = "SELECT COUNT(*), COALESCE(MAX(timestamp),0), " +
                "COALESCE(SUM(state),0), " +
                "COALESCE(SUM(CASE WHEN attachment_path IS NOT NULL AND attachment_path<>'' THEN 1 ELSE 0 END),0) " +
                "FROM messages WHERE is_group=? AND " + col + "=?";
        long count = 0, ts = 0, states = 0, atts = 0, tags = 0, members = 0;
        Cursor c = getReadableDatabase().rawQuery(sql,
                new String[]{group ? "1" : "0", convId});
        try {
            if (c.moveToFirst()) {
                count = c.getLong(0);
                ts = c.getLong(1);
                states = c.getLong(2);
                atts = c.getLong(3);
            }
        } finally {
            c.close();
        }
        Cursor t = getReadableDatabase().rawQuery(
                "SELECT COUNT(*) FROM tags t JOIN messages m ON m.id=t.message_id " +
                        "WHERE m.is_group=? AND m." + col + "=?",
                new String[]{group ? "1" : "0", convId});
        try {
            if (t.moveToFirst()) tags = t.getLong(0) * 31 + tagRevision();
        } finally {
            t.close();
        }
        if (group) {
            Group g = getGroup(convId);
            members = g == null ? 0 : g.membersUpdated;
        }
        return count + ":" + ts + ":" + states + ":" + atts + ":" + tags + ":" + members;
    }

    /** Revize kontaktů, skupin a žádostí pro hlavní obrazovku. */
    public synchronized String uiRevision() {
        return cachedRevision("ui", this::computeUiRevision);
    }

    private String computeUiRevision() {
        StringBuilder sb = new StringBuilder();
        Cursor c = getReadableDatabase().rawQuery(
                "SELECT COUNT(*), COALESCE(SUM(last_seen),0), " +
                        "COALESCE(SUM(last_msg_time),0), COALESCE(SUM(unread),0), " +
                        "COALESCE(SUM(CASE WHEN status=0 THEN 1 ELSE 0 END),0) FROM contacts", null);
        try {
            if (c.moveToFirst()) sb.append(c.getLong(0)).append(':').append(c.getLong(1))
                    .append(':').append(c.getLong(2)).append(':').append(c.getLong(3))
                    .append(':').append(c.getLong(4));
        } finally {
            c.close();
        }
        Cursor g = getReadableDatabase().rawQuery(
                "SELECT COUNT(*), COALESCE(SUM(last_msg_time),0), COALESCE(SUM(unread),0), " +
                        "COALESCE(SUM(members_updated),0) FROM groups", null);
        try {
            if (g.moveToFirst()) sb.append('|').append(g.getLong(0)).append(':')
                    .append(g.getLong(1)).append(':').append(g.getLong(2))
                    .append(':').append(g.getLong(3));
        } finally {
            g.close();
        }
        Cursor r = getReadableDatabase().rawQuery(
                "SELECT (SELECT COUNT(*) FROM pending_requests), " +
                        "(SELECT COUNT(*) FROM members WHERE status=0), " +
                        "(SELECT COUNT(*) FROM messages), " +
                        "(SELECT COUNT(*) FROM tags)", null);
        try {
            if (r.moveToFirst()) sb.append('|').append(r.getLong(0)).append(':')
                    .append(r.getLong(1)).append(':').append(r.getLong(2))
                    .append(':').append(r.getLong(3));
        } finally {
            r.close();
        }
        return sb.toString();
    }

    // ---------------- zprávy ----------------

    /** Vrací true, pokud byla zpráva vložena (nebyla duplicitní). */
    public synchronized boolean insertMessage(Message m) {
        return insertMessage(m, false);
    }

    /**
     * Vloží zprávu. Historické zprávy (backfill skupiny) se nepočítají jako
     * nepřečtené a nesmí vrátit náhled konverzace zpět v čase.
     */
    public synchronized boolean insertMessage(Message m, boolean historical) {
        SQLiteDatabase db = getWritableDatabase();
        ContentValues v = new ContentValues();
        v.put("id", m.id);
        v.put("is_group", m.group ? 1 : 0);
        v.put("peer_id", m.peerId);
        v.put("group_id", m.groupId);
        v.put("author_id", m.authorId);
        v.put("author_name", m.authorName);
        v.put("text", m.text == null ? "" : m.text);
        v.put("attachment_id", m.attachmentId);
        v.put("attachment_name", m.attachmentName);
        v.put("attachment_size", m.attachmentSize);
        v.put("attachment_mime", m.attachmentMime);
        v.put("attachment_path", m.attachmentPath);
        v.put("timestamp", m.timestamp);
        v.put("reply_to", m.replyTo);
        v.put("sig", m.signature);
        v.put("state", m.state);
        v.put("incoming", m.incoming ? 1 : 0);
        v.put("unread", (!historical && m.incoming) ? 1 : 0);
        long row = db.insertWithOnConflict("messages", null, v, SQLiteDatabase.CONFLICT_IGNORE);
        if (row == -1) return false;
        String preview = preview(m);
        int unread = (!historical && m.incoming) ? 1 : 0;
        if (m.group) {
            db.execSQL("UPDATE groups SET"
                            + " last_msg=CASE WHEN last_msg_time<=? THEN ? ELSE last_msg END,"
                            + " last_msg_time=CASE WHEN last_msg_time<=? THEN ? ELSE last_msg_time END,"
                            + " unread=unread+? WHERE id=?",
                    new Object[]{m.timestamp, preview, m.timestamp, m.timestamp, unread, m.groupId});
        } else {
            String peer = m.incoming ? m.authorId : m.peerId;
            db.execSQL("UPDATE contacts SET"
                            + " last_msg=CASE WHEN last_msg_time<=? THEN ? ELSE last_msg END,"
                            + " last_msg_time=CASE WHEN last_msg_time<=? THEN ? ELSE last_msg_time END,"
                            + " unread=unread+? WHERE peer_id=?",
                    new Object[]{m.timestamp, preview, m.timestamp, m.timestamp, unread, peer});
        }
        return true;
    }

    public synchronized Message getMessage(String id) {
        Cursor c = getReadableDatabase().query("messages", null, "id=?", new String[]{id},
                null, null, null);
        try {
            return c.moveToFirst() ? readMessage(c) : null;
        } finally {
            c.close();
        }
    }

    public synchronized Message getMessageByAttachment(String attachmentId) {
        Cursor c = getReadableDatabase().query("messages", null, "attachment_id=?",
                new String[]{attachmentId}, null, null, null);
        try {
            return c.moveToFirst() ? readMessage(c) : null;
        } finally {
            c.close();
        }
    }

    public synchronized List<Message> getMessages(boolean group, String convId, int limit) {
        String col = group ? "group_id" : "peer_id";
        String sql = "SELECT * FROM (SELECT * FROM messages WHERE " + col +
                "=? ORDER BY timestamp DESC, id DESC LIMIT ?) ORDER BY timestamp ASC, id ASC";
        Cursor c = getReadableDatabase().rawQuery(sql, new String[]{convId, String.valueOf(limit)});
        List<Message> out = new ArrayList<>();
        try {
            while (c.moveToNext()) out.add(readMessage(c));
        } finally {
            c.close();
        }
        return out;
    }

    /**
     * Stránka zpráv starších (older) nebo novějších než (ts, id), vzestupně.
     * Chat načítá historii po stránkách – dlouhá konverzace se nikdy
     * nenačítá celá.
     */
    public synchronized List<Message> getMessagesBeside(boolean group, String convId, long ts,
                                                        String id, boolean older, int limit) {
        String col = group ? "group_id" : "peer_id";
        String t = String.valueOf(ts);
        String sql = older
                ? "SELECT * FROM (SELECT * FROM messages WHERE " + col + "=? AND "
                    + "(timestamp < ? OR (timestamp = ? AND id < ?)) "
                    + "ORDER BY timestamp DESC, id DESC LIMIT ?) ORDER BY timestamp ASC, id ASC"
                : "SELECT * FROM messages WHERE " + col + "=? AND "
                    + "(timestamp > ? OR (timestamp = ? AND id > ?)) "
                    + "ORDER BY timestamp ASC, id ASC LIMIT ?";
        List<Message> out = new ArrayList<>();
        Cursor c = getReadableDatabase().rawQuery(sql,
                new String[]{convId, t, t, id, String.valueOf(Math.max(1, limit))});
        try {
            while (c.moveToNext()) out.add(readMessage(c));
        } finally {
            c.close();
        }
        return out;
    }

    /**
     * Zprávy od (fromTs, fromId) včetně po (toTs, toId) včetně; toId null =
     * až po nejnovější. Při přebytku vrací nejnovějších limit. Obnova
     * právě zobrazeného okna chatu.
     */
    public synchronized List<Message> getMessagesRange(boolean group, String convId, long fromTs,
                                                       String fromId, long toTs, String toId, int limit) {
        String col = group ? "group_id" : "peer_id";
        String f = String.valueOf(fromTs);
        List<String> args = new ArrayList<>();
        args.add(convId);
        args.add(f);
        args.add(f);
        args.add(fromId);
        StringBuilder where = new StringBuilder(col + "=? AND (timestamp > ? OR (timestamp = ? AND id >= ?))");
        if (toId != null) {
            String tt = String.valueOf(toTs);
            where.append(" AND (timestamp < ? OR (timestamp = ? AND id <= ?))");
            args.add(tt);
            args.add(tt);
            args.add(toId);
        }
        args.add(String.valueOf(Math.max(1, limit)));
        List<Message> out = new ArrayList<>();
        Cursor c = getReadableDatabase().rawQuery("SELECT * FROM (SELECT * FROM messages WHERE "
                + where + " ORDER BY timestamp DESC, id DESC LIMIT ?) ORDER BY timestamp ASC, id ASC",
                args.toArray(new String[0]));
        try {
            while (c.moveToNext()) out.add(readMessage(c));
        } finally {
            c.close();
        }
        return out;
    }

    /**
     * Okno zpráv kolem konkrétní zprávy. Používá se při skoku z hledání,
     * aby se našla i zpráva starší než běžně načítaných 800 položek.
     */
    public synchronized List<Message> getMessagesAround(boolean group, String convId,
                                                        String anchorId, int limit) {
        Message anchor = getMessage(anchorId);
        if (anchor == null) return null;
        if (group) {
            if (!anchor.group || !convId.equals(anchor.groupId)) return null;
        } else {
            if (anchor.group || !convId.equals(anchor.peerId)) return null;
        }
        int before = Math.max(1, limit / 2);
        int after = Math.max(1, limit - before);
        String col = group ? "group_id" : "peer_id";
        List<Message> out = new ArrayList<>();
        Cursor c = getReadableDatabase().rawQuery(
                "SELECT * FROM (SELECT * FROM messages WHERE " + col + "=? AND " +
                        "(timestamp < ? OR (timestamp = ? AND id <= ?)) " +
                        "ORDER BY timestamp DESC, id DESC LIMIT ?) " +
                        "ORDER BY timestamp ASC, id ASC",
                new String[]{convId, String.valueOf(anchor.timestamp),
                        String.valueOf(anchor.timestamp), anchor.id, String.valueOf(before)});
        try {
            while (c.moveToNext()) out.add(readMessage(c));
        } finally {
            c.close();
        }
        c = getReadableDatabase().rawQuery(
                "SELECT * FROM messages WHERE " + col + "=? AND " +
                        "(timestamp > ? OR (timestamp = ? AND id > ?)) " +
                        "ORDER BY timestamp ASC, id ASC LIMIT ?",
                new String[]{convId, String.valueOf(anchor.timestamp),
                        String.valueOf(anchor.timestamp), anchor.id, String.valueOf(after)});
        try {
            while (c.moveToNext()) out.add(readMessage(c));
        } finally {
            c.close();
        }
        return out;
    }

    /**
     * Nejnovější známá ID zpráv skupiny pro synchronizaci – včetně zpráv, které
     * jsou tu smazané (i jen na tomto zařízení), jinak by je ostatní posílali znovu.
     */
    public synchronized List<String> getGroupMessageIds(String groupId, int limit) {
        List<String> out = new ArrayList<>();
        Cursor c = getReadableDatabase().rawQuery(
                "SELECT id, timestamp AS t FROM messages WHERE is_group=1 AND group_id=? " +
                "UNION ALL SELECT id, ts AS t FROM deleted_messages " +
                "WHERE is_group=1 AND conv_id=? AND ts IS NOT NULL " +
                "ORDER BY t DESC LIMIT " + Math.max(1, Math.min(limit, 500)),
                new String[]{groupId, groupId});
        try {
            while (c.moveToNext()) out.add(c.getString(0));
        } finally {
            c.close();
        }
        return out;
    }

    public synchronized List<Message> getGroupPostsForSync(String groupId, List<String> known, int limit) {
        List<Message> out = new ArrayList<>();
        String sql = "SELECT * FROM messages WHERE is_group=1 AND group_id=? " +
                "ORDER BY timestamp ASC, id ASC LIMIT " + Math.max(1, Math.min(limit, 500));
        Cursor c = getReadableDatabase().rawQuery(sql, new String[]{groupId});
        try {
            while (c.moveToNext() && out.size() < limit) {
                Message m = readMessage(c);
                if (known == null || !known.contains(m.id)) out.add(m);
            }
        } finally {
            c.close();
        }
        return out;
    }

    /** Nejnovější příspěvky, které peer podle seznamu known nemá (pro běžnou synchronizaci). */
    /**
     * Příspěvky, které protistraně chybí. Když poslala plné okno svých
     * nejnovějších ID (windowFull), starší příspěvky než nejstarší z nich
     * nejspíš má – dřív se jich při každém připojení posílalo až 100 znovu.
     */
    public synchronized List<Message> getGroupPostsMissingNewest(String groupId, List<String> known,
                                                                 int limit, boolean windowFull) {
        java.util.Set<String> knownSet = known == null
                ? new java.util.HashSet<>() : new java.util.HashSet<>(known);
        List<Message> candidates = new ArrayList<>();
        long floor = Long.MIN_VALUE;
        Cursor c = getReadableDatabase().query("messages", null,
                "is_group=1 AND group_id=?", new String[]{groupId}, null, null,
                "timestamp DESC, id DESC LIMIT 600");
        try {
            while (c.moveToNext()) {
                Message m = readMessage(c);
                if (knownSet.contains(m.id)) floor = m.timestamp; // řazeno sestupně → nejstarší známý
                else candidates.add(m);
            }
        } finally {
            c.close();
        }
        List<Message> out = new ArrayList<>();
        for (Message m : candidates) {
            if (out.size() >= limit) break;
            if (windowFull && floor != Long.MIN_VALUE && m.timestamp < floor) continue;
            out.add(m);
        }
        return out;
    }

    /** Celá historie skupiny pro zpětné nahrání novému členovi. */
    public synchronized List<Message> getAllGroupPosts(String groupId, int limit) {
        List<Message> out = new ArrayList<>();
        Cursor c = getReadableDatabase().query("messages", null,
                "is_group=1 AND group_id=?", new String[]{groupId}, null, null,
                "timestamp ASC, id ASC LIMIT " + Math.max(1, Math.min(limit, 5000)));
        try {
            while (c.moveToNext()) out.add(readMessage(c));
        } finally {
            c.close();
        }
        return out;
    }

    public synchronized void updateMessageState(String id, int state) {
        ContentValues v = new ContentValues();
        v.put("state", state);
        getWritableDatabase().update("messages", v, "id=?", new String[]{id});
    }

    public synchronized void updateMessageText(String id, String text) {
        ContentValues v = new ContentValues();
        v.put("text", text);
        getWritableDatabase().update("messages", v, "id=?", new String[]{id});
    }

    public synchronized void updateAttachmentPath(String id, String path) {
        ContentValues v = new ContentValues();
        v.put("attachment_path", path);
        getWritableDatabase().update("messages", v, "id=?", new String[]{id});
    }

    public synchronized List<Message> getMissingDirectAttachments(String peerId, int limit) {
        List<Message> out = new ArrayList<>();
        Cursor c = getReadableDatabase().query("messages", null,
                "is_group=0 AND peer_id=? AND incoming=1 AND attachment_id IS NOT NULL " +
                        "AND attachment_id<>'' AND (attachment_path IS NULL OR attachment_path='')",
                new String[]{peerId}, null, null, "timestamp DESC LIMIT " + Math.max(1, Math.min(limit, 100)));
        try {
            while (c.moveToNext()) out.add(readMessage(c));
        } finally {
            c.close();
        }
        return out;
    }

    public synchronized List<Message> getMissingGroupAttachments(String groupId, int limit) {
        List<Message> out = new ArrayList<>();
        Cursor c = getReadableDatabase().query("messages", null,
                "is_group=1 AND group_id=? AND attachment_id IS NOT NULL " +
                        "AND attachment_id<>'' AND (attachment_path IS NULL OR attachment_path='')",
                new String[]{groupId}, null, null, "timestamp DESC LIMIT " + Math.max(1, Math.min(limit, 100)));
        try {
            while (c.moveToNext()) out.add(readMessage(c));
        } finally {
            c.close();
        }
        return out;
    }

    public synchronized void markConversationRead(boolean group, String convId) {
        String col = group ? "group_id" : "peer_id";
        SQLiteDatabase db = getWritableDatabase();
        db.execSQL("UPDATE messages SET unread=0 WHERE " + col + "=?", new Object[]{convId});
        db.execSQL("UPDATE " + (group ? "groups" : "contacts") + " SET unread=0 WHERE " +
                (group ? "id" : "peer_id") + "=?", new Object[]{convId});
    }

    /** Trvale označí zprávu jako smazanou, aby ji opožděný přenos nevrátil. */
    public synchronized void markMessageDeleted(String id, boolean group, String convId) {
        markMessageDeleted(id, group, convId, null, false);
    }

    /** @param local smazáno jen tady – nerozesílá se ostatním zařízením */
    public synchronized void markMessageDeleted(String id, boolean group, String convId,
                                                Long ts, boolean local) {
        ContentValues v = new ContentValues();
        v.put("id", id);
        v.put("is_group", group ? 1 : 0);
        v.put("conv_id", convId);
        v.put("at", System.currentTimeMillis());
        if (ts != null) v.put("ts", ts);
        v.put("local", local ? 1 : 0);
        getWritableDatabase().insertWithOnConflict("deleted_messages", null, v,
                SQLiteDatabase.CONFLICT_IGNORE);
    }

    /** Smazané zprávy za posledních 30 dní pro dorovnání u ostatních zařízení. */
    public synchronized List<DeletedRef> getDeletedRefs(int limit) {
        List<DeletedRef> out = new ArrayList<>();
        long since = System.currentTimeMillis() - 30L * 24 * 60 * 60 * 1000;
        Cursor c = getReadableDatabase().query("deleted_messages",
                new String[]{"id", "is_group", "conv_id"},
                "local=0 AND at>=?", new String[]{String.valueOf(since)},
                null, null, "at DESC LIMIT " + Math.max(1, Math.min(limit, 1000)));
        try {
            while (c.moveToNext()) {
                out.add(new DeletedRef(c.getString(0), c.getInt(1) == 1, c.getString(2)));
            }
        } finally {
            c.close();
        }
        return out;
    }

    public static final class DeletedRef {
        public final String id;
        public final boolean group;
        public final String convId;

        DeletedRef(String id, boolean group, String convId) {
            this.id = id;
            this.group = group;
            this.convId = convId;
        }
    }

    public synchronized boolean isMessageDeleted(String id) {
        Cursor c = getReadableDatabase().query("deleted_messages", new String[]{"id"},
                "id=?", new String[]{id}, null, null, null);
        try {
            return c.moveToFirst();
        } finally {
            c.close();
        }
    }

    public synchronized void deleteMessage(String id) {
        deleteMessage(id, false);
    }

    /** @param local smazat jen na tomto zařízení (náhrobek se nerozesílá) */
    public synchronized void deleteMessage(String id, boolean local) {
        SQLiteDatabase db = getWritableDatabase();
        Message m = getMessage(id);
        if (m == null) return;
        markMessageDeleted(id, m.group, m.group ? m.groupId : m.peerId, m.timestamp, local);
        db.delete("post_receipts", "message_id=?", new String[]{id});
        // Štítky zůstávají v tag_state: zpráva může být dál na jiném zařízení.
        db.delete("messages", "id=?", new String[]{id});
        String col = m.group ? "group_id" : "peer_id";
        String conv = m.group ? m.groupId : (m.incoming ? m.authorId : m.peerId);
        if (conv != null) {
            Cursor c = db.query("messages", null, col + "=?", new String[]{conv},
                    null, null, "timestamp DESC, id DESC LIMIT 1");
            try {
                ContentValues v = new ContentValues();
                if (c.moveToFirst()) {
                    Message last = readMessage(c);
                    v.put("last_msg", preview(last));
                    v.put("last_msg_time", last.timestamp);
                } else {
                    v.put("last_msg", "");
                    v.put("last_msg_time", 0);
                }
                db.update(m.group ? "groups" : "contacts", v,
                        (m.group ? "id" : "peer_id") + "=?", new String[]{conv});
            } finally {
                c.close();
            }
        }
    }

    /**
     * Smaže všechny zprávy konverzace jen na tomto zařízení. Náhrobky brání
     * tomu, aby se zprávy vrátily synchronizací, a nerozesílají se.
     * @return ID příloh smazaných zpráv (soubory maže volající)
     */
    public synchronized List<String> clearConversation(boolean group, String convId) {
        List<String> attachments = new ArrayList<>();
        if (convId == null) return attachments;
        String where = group ? "is_group=1 AND group_id=?" : "is_group=0 AND peer_id=?";
        String[] args = {convId};
        SQLiteDatabase db = getWritableDatabase();
        db.beginTransaction();
        try {
            Cursor c = db.query("messages", new String[]{"attachment_id"},
                    where + " AND attachment_id IS NOT NULL", args, null, null, null);
            try {
                while (c.moveToNext()) attachments.add(c.getString(0));
            } finally {
                c.close();
            }
            db.execSQL("INSERT OR IGNORE INTO deleted_messages(id, is_group, conv_id, at, ts, local) " +
                    "SELECT id, " + (group ? 1 : 0) + ", ?, ?, timestamp, 1 FROM messages WHERE " + where,
                    new Object[]{convId, System.currentTimeMillis(), convId});
            String sub = "message_id IN (SELECT id FROM messages WHERE " + where + ")";
            db.delete("post_receipts", sub, args);
            db.delete("messages", where, args);
            ContentValues v = new ContentValues();
            v.put("last_msg", "");
            v.put("last_msg_time", 0);
            v.put("unread", 0);
            db.update(group ? "groups" : "contacts", v, (group ? "id" : "peer_id") + "=?", args);
            db.setTransactionSuccessful();
        } finally {
            db.endTransaction();
        }
        return attachments;
    }

    // ---------------- potvrzení skupinových příspěvků ----------------

    public synchronized void addPostReceipt(String messageId, String peerId) {
        ContentValues v = new ContentValues();
        v.put("message_id", messageId);
        v.put("peer_id", peerId);
        v.put("at", System.currentTimeMillis());
        getWritableDatabase().insertWithOnConflict("post_receipts", null, v,
                SQLiteDatabase.CONFLICT_IGNORE);
    }

    /** Potvrdil už tento člen skupinový příspěvek? */
    public synchronized boolean hasPostReceipt(String messageId, String peerId) {
        Cursor c = getReadableDatabase().rawQuery(
                "SELECT 1 FROM post_receipts WHERE message_id=? AND peer_id=? LIMIT 1",
                new String[]{messageId, peerId});
        try {
            return c.moveToFirst();
        } finally {
            c.close();
        }
    }

    public synchronized int countPostReceipts(String messageId) {
        Cursor c = getReadableDatabase().rawQuery(
                "SELECT COUNT(*) FROM post_receipts WHERE message_id=?",
                new String[]{messageId});
        try {
            return c.moveToFirst() ? c.getInt(0) : 0;
        } finally {
            c.close();
        }
    }

    /** Všechny štítky napříč skupinami (pro globální filtr). */
    public synchronized List<String> getAllGroupTags() {
        Set<String> set = new TreeSet<>(String.CASE_INSENSITIVE_ORDER);
        Cursor c = getReadableDatabase().rawQuery(
                "SELECT DISTINCT t.tag FROM tags t JOIN messages m ON m.id=t.message_id " +
                        "WHERE m.is_group=1", null);
        try {
            while (c.moveToNext()) set.add(c.getString(0));
        } finally {
            c.close();
        }
        return new ArrayList<>(set);
    }

    // ---------------- okno štítků (0.9.32) ----------------

    public static final int MAX_TAGS = 20;
    /** Štítky poznámek (společné všem sešitům). */
    public static final String NOTE_TAGS = "n";
    /** Štítky zpráv všech skupin. */
    public static final String ALL_GROUP_TAGS = "a";

    /** Štítky zpráv jednoho chatu. */
    public static String tagScope(boolean group, String convId) {
        return (group ? "g:" : "p:") + convId;
    }

    /** Štítky záznamů jedné kolekce doplňku (0.9.37); ids jsou klíče záznamů. */
    public static String pluginTagScope(String spaceId, String pluginId, String collection) {
        return "d:" + spaceId + "/" + pluginId + "/" + collection + "/";
    }

    private static boolean pluginScope(String scope) { return scope.startsWith("d:"); }

    /**
     * Platné štítky záznamů doplňků s platnou podobou názvu, jen u záznamů, které tu opravdu jsou.
     * Smazaný záznam se tak v počtech neobjeví a po obnovení má štítky zpět.
     */
    private static final String PLUGIN_TAGS = " FROM tag_state s LEFT JOIN tag_state n ON n.kind='t' AND n.deleted=0 AND n.key=s.key " +
            "JOIN plugin_data p ON p.deleted=0 AND p.space_id=substr(s.id,1,32) " +
            "AND p.plugin_id=substr(s.id,34,instr(substr(s.id,34),'/')-1) " +
            "AND p.pos=substr(s.id,34+instr(substr(s.id,34),'/')) WHERE s.kind='d' AND s.deleted=0 " +
            "AND p.space_id NOT IN (SELECT space_id FROM plugin_merged)";
    /** '0' je v ASCII hned za '/': rozsah pokryje právě jednu kolekci. */
    private static final String IN_SCOPE = " AND s.id>? AND s.id<?";

    private static String[] pluginRange(String scope) {
        String from = scope.substring(2);
        return new String[]{from, from.substring(0, from.length() - 1) + "0"};
    }

    /** Štítky všech záznamů kolekce najednou: klíč záznamu → štítky podle abecedy. */
    public synchronized Map<String, List<String>> getPluginTags(String scope) {
        Map<String, List<String>> out = new LinkedHashMap<>();
        int skip = scope.length() - 2;
        try (Cursor c = getReadableDatabase().rawQuery("SELECT s.id, IFNULL(n.tag, s.tag)" + PLUGIN_TAGS + IN_SCOPE, pluginRange(scope))) {
            while (c.moveToNext()) {
                String key = c.getString(0).substring(skip);
                List<String> l = out.get(key);
                if (l == null) out.put(key, l = new ArrayList<>());
                l.add(c.getString(1));
            }
        }
        for (List<String> l : out.values()) TagList.sort(l);
        return out;
    }

    /** Převezme štítky, které si doplněk vedl sám (TagSync.adopt); names = i založené a nepoužité. */
    public synchronized void adoptPluginTags(String scope, Map<String, List<String>> tags, List<String> names) {
        String prefix = scope.substring(2);
        tagChange((s, at, out) -> {
            for (Map.Entry<String, List<String>> e : tags.entrySet()) {
                for (String t : e.getValue()) {
                    String name = TagList.clean(t);
                    if (name != null) TagSync.adopt(s, TagSync.PLUGIN, prefix + e.getKey(), name, at, out);
                }
            }
            for (String t : names) {
                String name = TagList.clean(t);
                if (name != null && s.get(TagSync.pos(TagSync.NAME, "", TagSync.key(name))) == null) TagSync.name(s, name, TagSync.LEGACY, out);
            }
        });
    }

    /** Podmínka pro tabulku zpráv m; argument je ID chatu (u všech skupin žádný). */
    private static String tagWhere(String scope) {
        return scope.equals(ALL_GROUP_TAGS) ? "m.is_group=1"
                : scope.startsWith("g:") ? "m.is_group=1 AND m.group_id=?" : "m.is_group=0 AND m.peer_id=?";
    }

    private static String[] tagArgs(String scope) {
        if (pluginScope(scope)) return pluginRange(scope);
        return scope.equals(ALL_GROUP_TAGS) || scope.equals(NOTE_TAGS) ? null : new String[]{scope.substring(2)};
    }

    /** Společný seznam štítků celé aplikace s počtem zpráv nebo poznámek v rozsahu; podle abecedy. */
    public synchronized List<TagList.Entry> tagEntries(String scope) {
        List<TagList.Entry> raw = new ArrayList<>();
        String sql = pluginScope(scope) ? "SELECT IFNULL(n.tag, s.tag), COUNT(*)" + PLUGIN_TAGS + IN_SCOPE + " GROUP BY s.key"
                : scope.equals(NOTE_TAGS)
                ? "SELECT t.tag, COUNT(*) FROM note_tags t JOIN notes n ON n.id=t.note_id WHERE n.deleted=0 GROUP BY t.tag"
                : "SELECT t.tag, COUNT(*) FROM tags t JOIN messages m ON m.id=t.message_id WHERE "
                        + tagWhere(scope) + " GROUP BY t.tag";
        try (Cursor c = getReadableDatabase().rawQuery(sql, tagArgs(scope))) {
            while (c.moveToNext()) raw.add(new TagList.Entry(c.getString(0), c.getInt(1)));
        }
        try (Cursor c = getReadableDatabase().rawQuery("SELECT tag FROM tag_state WHERE kind='t' AND deleted=0", null)) {
            while (c.moveToNext()) raw.add(new TagList.Entry(c.getString(0), 0));
        }
        return TagList.merge(raw);
    }

    /** Počet zpráv nebo poznámek bez jediného štítku. */
    public synchronized int countUntagged(String scope) {
        if (pluginScope(scope)) {
            String[] id = scope.substring(2).split("/");
            try (Cursor c = getReadableDatabase().rawQuery("SELECT COUNT(*) FROM plugin_data WHERE space_id=? AND plugin_id=? " +
                    "AND pos>? AND pos<? AND deleted=0", new String[]{id[0], id[1], id[2] + "/", id[2] + "0"})) {
                return (c.moveToFirst() ? c.getInt(0) : 0) - getPluginTags(scope).size();
            }
        }
        String sql = scope.equals(NOTE_TAGS)
                ? "SELECT COUNT(*) FROM notes WHERE deleted=0 AND id NOT IN (SELECT note_id FROM note_tags)"
                : "SELECT COUNT(*) FROM messages m WHERE " + tagWhere(scope)
                        + " AND m.id NOT IN (SELECT message_id FROM tags)";
        try (Cursor c = getReadableDatabase().rawQuery(sql, tagArgs(scope))) {
            return c.moveToFirst() ? c.getInt(0) : 0;
        }
    }

    /** Kolik zpráv, poznámek a záznamů doplňků štítek má v celé aplikaci. */
    public synchronized int[] tagUse(String name) {
        int[] n = new int[3];
        String[] sql = {"SELECT t.tag, COUNT(*) FROM tags t JOIN messages m ON m.id=t.message_id GROUP BY t.tag",
                "SELECT t.tag, COUNT(*) FROM note_tags t JOIN notes n ON n.id=t.note_id WHERE n.deleted=0 GROUP BY t.tag",
                "SELECT IFNULL(n.tag, s.tag), COUNT(*)" + PLUGIN_TAGS + " GROUP BY s.key"};
        for (int i = 0; i < sql.length; i++) {
            try (Cursor c = getReadableDatabase().rawQuery(sql[i], null)) {
                while (c.moveToNext()) if (c.getString(0).equalsIgnoreCase(name)) n[i] += c.getInt(1);
            }
        }
        return n;
    }

    public synchronized void addTagName(String name) {
        tagChange((s, at, out) -> TagSync.name(s, name, at, out));
    }

    /** Zapne nebo vypne štítek u zpráv (poznámek, záznamů doplňku); false = někde už je štítků nejvyšší počet. */
    public synchronized boolean setTag(String scope, List<String> ids, String name, boolean on) {
        boolean notes = scope.equals(NOTE_TAGS);
        boolean plugin = pluginScope(scope);
        Map<String, List<String>> map = plugin ? getPluginTags(scope) : null;
        boolean[] all = {true};
        tagChange((s, at, out) -> {
            for (String id : ids) {
                List<String> has = plugin ? map.get(id) : notes ? getNoteTags(id) : getTags(id);
                if (has == null) has = new ArrayList<>();
                if (TagList.has(has, name) == on) continue;
                if (on && has.size() >= MAX_TAGS) all[0] = false;
                else TagSync.set(s, plugin ? TagSync.PLUGIN : notes ? TagSync.NOTE : TagSync.MESSAGE,
                        plugin ? scope.substring(2) + id : id, name, on, at, out);
            }
        });
        return all[0];
    }

    /** Přejmenuje štítek v celé aplikaci (existující cíl = sloučení); to = null ho smaže. */
    public synchronized void replaceTag(String name, String to) {
        tagChange((s, at, out) -> TagSync.replace(s, name, to, at, out));
    }

    // ---------------- stav štítků a synchronizace (0.9.33) ----------------

    public interface TagListener { void changed(List<TagSync.Row> rows); }

    private interface TagWork { void run(TagStore s, long at, List<TagSync.Row> out); }

    private volatile TagListener tagListener;

    /** Místní změny štítků k rozeslání; volá se uvnitř zámku, práci má předat jinam. */
    public void setTagListener(TagListener l) { tagListener = l; }

    /** Jediné místo, kudy se štítky na tomto zařízení mění. */
    private void tagChange(TagWork work) {
        List<TagSync.Row> out = new ArrayList<>();
        SQLiteDatabase db = getWritableDatabase();
        db.beginTransaction();
        try {
            long last = 0;
            try (Cursor c = db.rawQuery("SELECT IFNULL(MAX(updated),0) FROM tag_state", null)) {
                if (c.moveToFirst()) last = c.getLong(0);
            }
            work.run(new TagStore(db), Math.max(System.currentTimeMillis(), last + 1), out);
            db.setTransactionSuccessful();
        } finally {
            db.endTransaction();
        }
        TagListener l = tagListener;
        if (l != null && !out.isEmpty()) l.changed(out);
    }

    /** Přijaté změny; vrátí, co se tím u nás změnilo (i odvozené). */
    public synchronized List<TagSync.Row> applyTags(List<TagSync.Row> rows) {
        List<TagSync.Row> out = new ArrayList<>();
        long now = System.currentTimeMillis();
        SQLiteDatabase db = getWritableDatabase();
        db.beginTransaction();
        try {
            TagStore s = new TagStore(db);
            for (TagSync.Row r : rows) if (TagSync.valid(r, now)) TagSync.apply(s, r, out);
            db.setTransactionSuccessful();
        } finally {
            db.endTransaction();
        }
        return out;
    }

    /** Součty otisků po přihrádkách; plugins = i štítky doplňků (protějšek od 0.9.37). */
    public synchronized long[] tagSums(boolean plugins) {
        long[] sums = new long[TagSync.BUCKETS];
        try (Cursor c = getReadableDatabase().rawQuery("SELECT substr(pos,1,2), hash FROM tag_state" + (plugins ? "" : " WHERE kind<>'d'"), null)) {
            while (c.moveToNext()) sums[TagSync.bucket(c.getString(0))] ^= c.getLong(1);
        }
        return sums;
    }

    public synchronized List<TagSync.Known> tagKnown(int bucket, boolean plugins) {
        List<TagSync.Known> out = new ArrayList<>();
        String p = String.format(java.util.Locale.ROOT, "%02x", bucket);
        try (Cursor c = getReadableDatabase().rawQuery(
                "SELECT pos, updated, hash FROM tag_state WHERE pos>=? AND pos<?" + (plugins ? "" : " AND kind<>'d'") + " ORDER BY pos", new String[]{p, p + "~"})) {
            while (c.moveToNext()) out.add(new TagSync.Known(c.getString(0), c.getLong(1), c.getLong(2)));
        }
        return out;
    }

    public synchronized List<TagSync.Row> tagRows(List<String> positions) {
        List<TagSync.Row> out = new ArrayList<>();
        TagStore s = new TagStore(getReadableDatabase());
        for (String p : positions) {
            TagSync.Row r = s.get(p);
            if (r != null) out.add(r);
        }
        return out;
    }

    private long tagRevision() {
        try (Cursor c = getReadableDatabase().rawQuery("SELECT COUNT(*) + IFNULL(SUM(updated),0) FROM tag_state", null)) {
            return c.moveToFirst() ? c.getLong(0) : 0;
        }
    }

    private static final class TagStore implements TagSync.Store {
        private static final String COLUMNS = "SELECT kind, id, tag, renamed, updated, deleted FROM tag_state WHERE ";
        private final SQLiteDatabase db;

        TagStore(SQLiteDatabase db) { this.db = db; }

        private List<TagSync.Row> rows(String where, String arg) {
            List<TagSync.Row> out = new ArrayList<>();
            try (Cursor c = db.rawQuery(COLUMNS + where, new String[]{arg})) {
                while (c.moveToNext()) out.add(new TagSync.Row(c.getString(0).charAt(0), c.getString(1), c.getString(2),
                        c.getString(3), c.getLong(4), c.getInt(5) != 0));
            }
            return out;
        }

        @Override public TagSync.Row get(String pos) {
            List<TagSync.Row> l = rows("pos=?", pos);
            return l.isEmpty() ? null : l.get(0);
        }

        @Override public List<TagSync.Row> assigned(String key) { return rows("key=? AND deleted=0 AND kind<>'t'", key); }

        @Override public void put(TagSync.Row r) {
            TagSync.Row old = r.kind == TagSync.NAME ? get(r.pos()) : null;
            ContentValues v = new ContentValues();
            v.put("pos", r.pos());
            v.put("kind", String.valueOf(r.kind));
            v.put("id", r.id);
            v.put("key", r.key);
            v.put("tag", r.tag);
            v.put("renamed", r.to);
            v.put("updated", r.updated);
            v.put("deleted", r.deleted ? 1 : 0);
            v.put("hash", r.hash());
            db.insertWithOnConflict("tag_state", null, v, SQLiteDatabase.CONFLICT_REPLACE);
            if (r.kind != TagSync.NAME) {
                TagSync.Row name = r.deleted ? null : get(TagSync.pos(TagSync.NAME, "", r.key));
                show(r, name != null && !name.deleted ? name.tag : r.tag);
            } else if (!r.deleted && (old == null || old.deleted || !old.tag.equals(r.tag))) {
                for (TagSync.Row x : assigned(r.key)) show(x, r.tag);
            }
        }

        /** Promítne přiřazení do tabulky, ze které čtou obrazovky. */
        private void show(TagSync.Row r, String text) {
            if (r.kind == TagSync.PLUGIN) return; // čtou se rovnou ze stavu (getPluginTags)
            boolean note = r.kind == TagSync.NOTE;
            String table = note ? "note_tags" : "tags", col = note ? "note_id" : "message_id";
            List<String> old = new ArrayList<>();
            try (Cursor c = db.rawQuery("SELECT tag FROM " + table + " WHERE " + col + "=?", new String[]{r.id})) {
                while (c.moveToNext()) if (TagSync.key(c.getString(0)).equals(r.key)) old.add(c.getString(0));
            }
            for (String t : old) db.delete(table, col + "=? AND tag=?", new String[]{r.id, t});
            if (r.deleted) return;
            ContentValues v = new ContentValues();
            v.put(col, r.id);
            v.put("tag", text);
            db.insertWithOnConflict(table, null, v, SQLiteDatabase.CONFLICT_IGNORE);
        }
    }

    // ---------------- moje zařízení ----------------

    /** 0 = ještě se neptalo, 1 = moje, 2 = ne. */
    public synchronized int myDevice(String peerId) { return deviceFlag(peerId, "mine"); }

    /** Označilo druhé zařízení toto za své? */
    public synchronized boolean markedByPeer(String peerId) { return deviceFlag(peerId, "theirs") == 1; }

    private int deviceFlag(String peerId, String col) {
        try (Cursor c = getReadableDatabase().rawQuery("SELECT " + col + " FROM my_devices WHERE peer_id=?", new String[]{peerId})) {
            return c.moveToFirst() ? c.getInt(0) : 0;
        }
    }

    public synchronized void setMyDevice(String peerId, boolean mine) { setDeviceFlag(peerId, "mine", mine ? 1 : 2); }

    public synchronized void setMarkedByPeer(String peerId, boolean on) {
        if (markedByPeer(peerId) != on) setDeviceFlag(peerId, "theirs", on ? 1 : 0);
    }

    private void setDeviceFlag(String peerId, String col, int value) {
        SQLiteDatabase db = getWritableDatabase();
        db.execSQL("INSERT OR IGNORE INTO my_devices(peer_id) VALUES(?)", new Object[]{peerId});
        db.execSQL("UPDATE my_devices SET since=CASE WHEN ?=1 AND " + col + "<>1 THEN ? ELSE since END, " + col + "=? WHERE peer_id=?",
                new Object[]{value, System.currentTimeMillis(), value, peerId});
    }

    /** Zařízení označená oboustranně jako moje a odkdy (0 = od doby před 0.9.45). */
    public synchronized java.util.Map<String, Long> myDevicesSince() {
        java.util.Map<String, Long> out = new java.util.HashMap<>();
        try (Cursor c = getReadableDatabase().rawQuery("SELECT peer_id, since FROM my_devices WHERE mine=1 AND theirs=1", null)) {
            while (c.moveToNext()) out.put(c.getString(0), c.getLong(1));
        }
        return out;
    }

    // ---------------- sady zařízení (0.9.45) ----------------

    public synchronized List<DeviceSets.Row> deviceSetRows() {
        List<DeviceSets.Row> out = new ArrayList<>();
        try (Cursor c = getReadableDatabase().rawQuery("SELECT kind, set_id, id, name, updated, deleted FROM device_sets ORDER BY pos", null)) {
            while (c.moveToNext()) {
                out.add(new DeviceSets.Row(c.getString(0).charAt(0), c.getString(1), c.getString(2), c.getString(3), c.getLong(4), c.getInt(5) != 0));
            }
        }
        return out;
    }

    /** Zapíše platné novější řádky a vrátí ty, které něco změnily. */
    public synchronized List<DeviceSets.Row> putDeviceSetRows(List<DeviceSets.Row> rows) {
        java.util.Map<String, DeviceSets.Row> old = new java.util.HashMap<>();
        for (DeviceSets.Row r : deviceSetRows()) old.put(r.pos(), r);
        List<DeviceSets.Row> changed = new ArrayList<>();
        SQLiteDatabase db = getWritableDatabase();
        db.beginTransaction();
        try {
            for (DeviceSets.Row r : rows) {
                DeviceSets.Row o = old.get(r.pos());
                if (!DeviceSets.valid(r, System.currentTimeMillis()) || o != null && DeviceSets.compare(r, o) <= 0) continue;
                db.execSQL("INSERT OR REPLACE INTO device_sets(pos,kind,set_id,id,name,updated,deleted) VALUES(?,?,?,?,?,?,?)",
                        new Object[]{r.pos(), String.valueOf(r.kind), r.set, r.id, r.name, r.updated, r.deleted ? 1 : 0});
                old.put(r.pos(), r);
                changed.add(r);
            }
            db.setTransactionSuccessful();
        } finally {
            db.endTransaction();
        }
        return changed;
    }

    // ---------------- sestavy sad (0.9.55) ----------------

    public synchronized List<String> rosterSets() {
        List<String> out = new ArrayList<>();
        try (Cursor c = getReadableDatabase().rawQuery("SELECT DISTINCT set_id FROM set_roster ORDER BY set_id", null)) {
            while (c.moveToNext()) out.add(c.getString(0));
        }
        return out;
    }

    public synchronized List<SetRoster.Item> rosterItems(String set) {
        List<SetRoster.Item> out = new ArrayList<>();
        try (Cursor c = getReadableDatabase().rawQuery("SELECT body, sig FROM set_roster WHERE set_id=? ORDER BY pos", new String[]{set})) {
            while (c.moveToNext()) out.add(SetRoster.decodeItem(c.getBlob(0), c.getBlob(1)));
        } catch (java.io.IOException e) {
            throw new IllegalStateException(e);
        }
        return out;
    }

    public synchronized void replaceRosterItems(String set, List<SetRoster.Item> items) {
        SQLiteDatabase db = getWritableDatabase();
        db.beginTransaction();
        try {
            db.delete("set_roster", "set_id=?", new String[]{set});
            for (SetRoster.Item i : items) {
                db.execSQL("INSERT OR REPLACE INTO set_roster(pos,set_id,body,sig) VALUES(?,?,?,?)", new Object[]{i.pos(), set, i.body, i.sig});
            }
            db.setTransactionSuccessful();
        } finally {
            db.endTransaction();
        }
    }

    /** true jen poprvé, kdy má klíč tuto hodnotu. */
    public synchronized boolean noteOnce(String key, String value) {
        try (Cursor c = getReadableDatabase().rawQuery("SELECT value FROM noted WHERE key=?", new String[]{key})) {
            if (c.moveToFirst() && value.equals(c.getString(0))) return false;
        }
        getWritableDatabase().execSQL("INSERT OR REPLACE INTO noted(key,value) VALUES(?,?)", new Object[]{key, value});
        return true;
    }

    /** Přidaná zařízení, u kterých uživatel ještě neřekl, jestli jsou jeho. */
    public synchronized List<Contact> undecidedDevices() {
        List<Contact> out = new ArrayList<>();
        for (Contact c : getContacts()) if (myDevice(c.id) == 0) out.add(c);
        return out;
    }

    // ---------------- štítky a hledání ve fórech ----------------

    public synchronized void setTags(String messageId, List<String> tags) { setAll(TagSync.MESSAGE, messageId, tags); }

    /** Nastaví zprávě nebo poznámce přesně tyto štítky. */
    private void setAll(char kind, String id, List<String> tags) {
        Set<String> want = cleanTags(tags);
        List<String> has = kind == TagSync.NOTE ? getNoteTags(id) : getTags(id);
        tagChange((s, at, out) -> {
            for (String t : has) if (!TagList.has(want, t)) TagSync.set(s, kind, id, t, false, at, out);
            for (String t : want) TagSync.set(s, kind, id, t, true, at, out);
        });
    }

    private static Set<String> cleanTags(List<String> tags) {
        Set<String> out = new TreeSet<>(String.CASE_INSENSITIVE_ORDER);
        if (tags != null) for (String t : tags) {
            t = cleanTag(t);
            if (t != null && out.size() < MAX_TAGS) out.add(t);
        }
        return out;
    }

    /** Přidá štítky k více zprávám najednou (bez smazání existujících). */
    public synchronized void addTagsToMessages(List<String> messageIds, List<String> tags) {
        Set<String> clean = cleanTags(tags);
        if (messageIds == null || clean.isEmpty()) return;
        tagChange((s, at, out) -> {
            for (String id : messageIds) {
                if (id == null) continue;
                List<String> has = getTags(id);
                int n = has.size();
                for (String t : clean) {
                    if (TagList.has(has, t) || n >= MAX_TAGS) continue;
                    TagSync.set(s, TagSync.MESSAGE, id, t, true, at, out);
                    n++;
                }
            }
        });
    }

    public synchronized List<String> getTags(String messageId) {
        List<String> out = new ArrayList<>();
        Cursor c = getReadableDatabase().query("tags", new String[]{"tag"}, "message_id=?",
                new String[]{messageId}, null, null, "tag COLLATE NOCASE ASC");
        try {
            while (c.moveToNext()) out.add(c.getString(0));
        } finally {
            c.close();
        }
        return out;
    }

    /** Všechny štítky zpráv jednoho chatu – skupiny i přímého. */
    public synchronized List<String> getConversationTags(boolean group, String convId) {
        Set<String> set = new TreeSet<>(String.CASE_INSENSITIVE_ORDER);
        Cursor c = getReadableDatabase().rawQuery(
                "SELECT DISTINCT t.tag FROM tags t JOIN messages m ON m.id=t.message_id " +
                        "WHERE m.is_group=? AND " + (group ? "m.group_id" : "m.peer_id") + "=?",
                new String[]{group ? "1" : "0", convId});
        try {
            while (c.moveToNext()) set.add(c.getString(0));
        } finally {
            c.close();
        }
        return new ArrayList<>(set);
    }

    /** Všechny štítky zpráv jedné skupiny (pro dialog a filtr). */
    public synchronized List<String> getGroupTags(String groupId) {
        return getConversationTags(true, groupId);
    }

    /** Štítky jednoho chatu s počtem zpráv, seřazené abecedně. */
    public synchronized LinkedHashMap<String, Integer> getConversationTagCounts(
            boolean group, String convId) {
        LinkedHashMap<String, Integer> out = new LinkedHashMap<>();
        Cursor c = getReadableDatabase().rawQuery(
                "SELECT t.tag, COUNT(*) FROM tags t JOIN messages m ON m.id=t.message_id " +
                        "WHERE m.is_group=? AND " + (group ? "m.group_id" : "m.peer_id") + "=? " +
                        "GROUP BY t.tag COLLATE NOCASE ORDER BY t.tag COLLATE NOCASE ASC",
                new String[]{group ? "1" : "0", convId});
        try {
            while (c.moveToNext()) out.put(c.getString(0), c.getInt(1));
        } finally {
            c.close();
        }
        return out;
    }

    /**
     * Štítky jen pro dané zprávy (okno chatu). Po dávkách 400 – starší SQLite
     * má limit 999 proměnných v dotazu. Při velkém počtu otagovaných zpráv
     * se tak nenačítají štítky celé historie.
     */
    public synchronized Map<String, List<String>> getTagsForMessages(List<String> ids) {
        Map<String, List<String>> map = new HashMap<>();
        if (ids == null || ids.isEmpty()) return map;
        for (int from = 0; from < ids.size(); from += 400) {
            List<String> part = ids.subList(from, Math.min(ids.size(), from + 400));
            StringBuilder q = new StringBuilder();
            for (int i = 0; i < part.size(); i++) q.append(i == 0 ? "?" : ",?");
            Cursor c = getReadableDatabase().rawQuery(
                    "SELECT message_id, tag FROM tags WHERE message_id IN (" + q +
                            ") ORDER BY tag COLLATE NOCASE ASC", part.toArray(new String[0]));
            try {
                while (c.moveToNext()) {
                    List<String> list = map.get(c.getString(0));
                    if (list == null) {
                        list = new ArrayList<>();
                        map.put(c.getString(0), list);
                    }
                    list.add(c.getString(1));
                }
            } finally {
                c.close();
            }
        }
        return map;
    }

    /** Mapa messageId -> štítky pro všechny zprávy jednoho chatu. */
    public synchronized Map<String, List<String>> getTagsForConversation(boolean group,
                                                                         String convId) {
        Map<String, List<String>> map = new HashMap<>();
        Cursor c = getReadableDatabase().rawQuery(
                "SELECT t.message_id, t.tag FROM tags t JOIN messages m ON m.id=t.message_id " +
                        "WHERE m.is_group=? AND " + (group ? "m.group_id" : "m.peer_id") + "=? " +
                        "ORDER BY t.tag COLLATE NOCASE ASC",
                new String[]{group ? "1" : "0", convId});
        try {
            while (c.moveToNext()) {
                String id = c.getString(0);
                List<String> list = map.get(id);
                if (list == null) {
                    list = new ArrayList<>();
                    map.put(id, list);
                }
                list.add(c.getString(1));
            }
        } finally {
            c.close();
        }
        return map;
    }

    /** Mapa messageId -> štítky pro všechny zprávy skupiny. */
    public synchronized Map<String, List<String>> getTagsForGroup(String groupId) {
        return getTagsForConversation(true, groupId);
    }

    /**
     * Fulltextové hledání v jednom chatu (skupina i přímá zpráva). Hledá v textu,
     * jménu autora a štítcích. Diakritika a velikost písmen se ignorují.
     * Prázdný dotaz + štítek = filtr štítku.
     */
    // Hledání záměrně bez synchronized: běží na pozadí a prochází celou
    // historii; se zámkem Db by hlavní vlákno čekalo na jeho konec.
    // Čtení přes SQLiteDatabase je vláknově bezpečné.
    public List<SearchResult> searchConversationMessages(boolean group,
                                                                      String convId,
                                                                      String query,
                                                                      String tag,
                                                                      int limit) {
        return searchConversationMessages(group, convId, query, oneTag(tag), limit, null);
    }

    /** cancelled: hledání skončí, jakmile uživatel napíše jiný dotaz. */
    public List<SearchResult> searchConversationMessages(boolean group, String convId, String query,
                                                         List<String> filter, int limit,
                                                         java.util.function.BooleanSupplier cancelled) {
        String name;
        if (group) {
            Group g = getGroup(convId);
            if (g == null) return new ArrayList<>();
            name = g.name;
        } else {
            Contact ct = getContact(convId);
            if (ct == null) return new ArrayList<>();
            name = ct.name;
        }
        List<SearchResult> out = new ArrayList<>();
        String q = normalized(query);
        String[] tokens = q.isEmpty() ? new String[0] : q.split("\\s+");
        Map<String, List<String>> allTags = getTagsForConversation(group, convId);
        Cursor c = getReadableDatabase().query("messages", null,
                "is_group=? AND " + (group ? "group_id" : "peer_id") + "=?",
                new String[]{group ? "1" : "0", convId}, null, null,
                "timestamp DESC, id DESC");
        try {
            int seen = 0;
            while (c.moveToNext() && out.size() < limit) {
                if (cancelled != null && (++seen & 255) == 0 && cancelled.getAsBoolean()) break;
                Message m = readMessage(c);
                List<String> tags = allTags.get(m.id);
                if (!TagList.matches(tags, filter)) continue;
                if (!matches(m, tags, tokens)) continue;
                out.add(new SearchResult(m, name, tags == null ? new ArrayList<>() : tags));
            }
        } finally {
            c.close();
        }
        return out;
    }

    /** Fulltextové hledání v jedné skupině. */
    public List<SearchResult> searchGroupMessages(String groupId, String query,
                                                               String tag, int limit) {
        return searchConversationMessages(true, groupId, query, tag, limit);
    }

    /** Hledání napříč všemi skupinami. */
    public List<SearchResult> searchAllGroupMessages(String query, String tag, int limit) {
        return searchAllGroupMessages(query, oneTag(tag), limit, null);
    }

    public List<SearchResult> searchAllGroupMessages(String query, List<String> filter, int limit,
                                                     java.util.function.BooleanSupplier cancelled) {
        List<SearchResult> out = new ArrayList<>();
        // Štítky všech skupinových zpráv jedním dotazem (dřív dotaz na každou zprávu).
        Map<String, List<String>> allTags = new HashMap<>();
        Cursor tc = getReadableDatabase().rawQuery(
                "SELECT t.message_id, t.tag FROM tags t JOIN messages m ON m.id=t.message_id " +
                        "WHERE m.is_group=1 ORDER BY t.tag COLLATE NOCASE ASC", null);
        try {
            while (tc.moveToNext()) {
                List<String> list = allTags.get(tc.getString(0));
                if (list == null) {
                    list = new ArrayList<>();
                    allTags.put(tc.getString(0), list);
                }
                list.add(tc.getString(1));
            }
        } finally {
            tc.close();
        }
        String q = normalized(query);
        String[] tokens = q.isEmpty() ? new String[0] : q.split("\\s+");
        String sql = "SELECT m.*, g.name AS gname FROM messages m JOIN groups g ON g.id=m.group_id " +
                "WHERE m.is_group=1 ORDER BY m.timestamp DESC, m.id DESC";
        Cursor c = getReadableDatabase().rawQuery(sql, null);
        try {
            int seen = 0;
            while (c.moveToNext() && out.size() < limit) {
                if (cancelled != null && (++seen & 255) == 0 && cancelled.getAsBoolean()) break;
                Message m = readMessage(c);
                List<String> tags = allTags.get(m.id);
                if (tags == null) tags = new ArrayList<>();
                if (!TagList.matches(tags, filter)) continue;
                if (!matches(m, tags, tokens)) continue;
                String gname = c.getString(c.getColumnIndexOrThrow("gname"));
                out.add(new SearchResult(m, gname, tags));
            }
        } finally {
            c.close();
        }
        return out;
    }

    private static List<String> oneTag(String tag) {
        return tag == null || tag.trim().isEmpty() ? null : java.util.Collections.singletonList(tag.trim());
    }

    private static boolean matches(Message m, List<String> tags, String[] tokens) {
        if (tokens.length == 0) return true;
        StringBuilder sb = new StringBuilder();
        sb.append(m.text == null ? "" : m.text).append(' ')
                .append(m.authorName == null ? "" : m.authorName).append(' ');
        if (tags != null) for (String t : tags) sb.append(t).append(' ');
        String hay = normalized(sb.toString());
        for (String t : tokens) if (!hay.contains(t)) return false;
        return true;
    }

    public static String normalized(String s) {
        if (s == null) return "";
        String n = Normalizer.normalize(s, Normalizer.Form.NFD)
                .replaceAll("\\p{M}+", "");
        return n.toLowerCase(Locale.ROOT).trim();
    }

    private static String cleanTag(String s) {
        if (s == null) return null;
        s = s.trim().replace('\n', ' ').replace('\r', ' ');
        while (s.contains("  ")) s = s.replace("  ", " ");
        if (s.isEmpty()) return null;
        if (s.length() > 64) s = s.substring(0, 64).trim();
        return s.isEmpty() ? null : s;
    }

    public synchronized int countMessages() {        Cursor c = getReadableDatabase().rawQuery("SELECT COUNT(*) FROM messages", null);
        try {
            return c.moveToFirst() ? c.getInt(0) : 0;
        } finally {
            c.close();
        }
    }

    public synchronized void clearAll() {
        SQLiteDatabase db = getWritableDatabase();
        db.beginTransaction();
        try {
            db.delete("tags", null, null);
            db.delete("tag_state", null, null);
            db.delete("my_devices", null, null);
            db.delete("device_sets", null, null);
            db.delete("set_roster", null, null);
            db.delete("noted", null, null);
            db.delete("messages", null, null);
            db.delete("members", null, null);
            db.delete("groups", null, null);
            db.delete("contacts", null, null);
            db.delete("pending_requests", null, null);
            db.delete("pending_invites", null, null);
            db.delete("notes", null, null);
            db.delete("note_tags", null, null);
            db.delete("note_payloads", null, null);
            db.delete("plugin_data", null, null);
            db.delete("plugin_merged", null, null);
            db.delete("plugin_backup", null, null);
            db.delete("contact_meta", null, null);
            db.setTransactionSuccessful();
        } finally {
            db.endTransaction();
            merged = null;
        }
    }

    // ---------------- sešity a poznámky ----------------

    /** Uloží poznámku; při ifNewer=true se starší verze ignoruje (synchronizace). */
    public synchronized boolean putNote(Note n, boolean ifNewer) {
        if (n == null || n.id == null) return false;
        if (ifNewer) {
            Note old = getNote(n.id);
            if (old != null && n.updated <= old.updated) return false;
        }
        ContentValues v = new ContentValues();
        v.put("id", n.id);
        v.put("notebook_id", n.notebookId);
        v.put("title", n.title == null ? "" : n.title);
        v.put("content", n.content == null ? "" : n.content);
        v.put("author_id", n.authorId);
        v.put("author_name", n.authorName);
        v.put("created", n.created > 0 ? n.created : n.updated);
        v.put("updated", n.updated);
        v.put("deleted", n.deleted ? 1 : 0);
        getWritableDatabase().insertWithOnConflict("notes", null, v,
                SQLiteDatabase.CONFLICT_REPLACE);
        return true;
    }

    public synchronized Note getNote(String id) {
        Cursor c = getReadableDatabase().query("notes", null, "id=?",
                new String[]{id}, null, null, null);
        try {
            return c.moveToFirst() ? readNote(c) : null;
        } finally {
            c.close();
        }
    }

    /** Poznámky pro seznam, volitelně filtr sešitu, textu a štítku. */
    public synchronized List<Note> getNotes(String notebookId, String query, List<String> filter,
                                            boolean alphabetical, int limit) {
        List<Note> out = new ArrayList<>();
        StringBuilder sql = new StringBuilder("SELECT n.* FROM notes n WHERE n.deleted=0");
        List<String> args = new ArrayList<>();
        if (notebookId != null && !notebookId.isEmpty()) {
            sql.append(" AND n.notebook_id=?");
            args.add(notebookId);
        }
        if (query != null && !query.trim().isEmpty()) {
            // % a _ jsou v LIKE zástupné znaky – hledání „_“ dřív našlo vše.
            sql.append(" AND (n.title LIKE ? ESCAPE '\\' OR n.content LIKE ? ESCAPE '\\')");
            String q = "%" + query.trim().replace("\\", "\\\\").replace("%", "\\%")
                    .replace("_", "\\_") + "%";
            args.add(q);
            args.add(q);
        }
        if (filter != null && filter.contains(TagList.NONE)) {
            sql.append(" AND n.id NOT IN (SELECT note_id FROM note_tags)");
        } else if (filter != null && !filter.isEmpty()) {
            List<String> known = getAllNoteTags();
            for (String f : filter) {
                // SQLite bez ohledu na velikost porovná jen ASCII – varianty se vyberou v Javě.
                StringBuilder q = new StringBuilder("?");
                args.add(f);
                for (String t : known) {
                    if (t.equals(f) || !t.equalsIgnoreCase(f)) continue;
                    q.append(",?");
                    args.add(t);
                }
                sql.append(" AND n.id IN (SELECT note_id FROM note_tags WHERE tag IN (").append(q).append("))");
            }
        }
        sql.append(alphabetical
                ? " ORDER BY n.title COLLATE NOCASE ASC, n.updated DESC"
                : " ORDER BY n.updated DESC");
        sql.append(" LIMIT ").append(Math.max(1, Math.min(limit, 1000)));
        Cursor c = getReadableDatabase().rawQuery(sql.toString(), args.toArray(new String[0]));
        try {
            while (c.moveToNext()) out.add(readNote(c));
        } finally {
            c.close();
        }
        return out;
    }

    public synchronized List<Note> getAllNotes(String notebookId, int limit) {
        List<Note> out = new ArrayList<>();
        Cursor c = getReadableDatabase().query("notes", null, "notebook_id=?",
                new String[]{notebookId}, null, null, "updated ASC LIMIT "
                        + Math.max(1, Math.min(limit, 1000)));
        try {
            while (c.moveToNext()) out.add(readNote(c));
        } finally {
            c.close();
        }
        return out;
    }

    public synchronized int countNotes(String notebookId) {
        Cursor c = notebookId == null
                ? getReadableDatabase().rawQuery(
                        "SELECT COUNT(*) FROM notes WHERE deleted=0", null)
                : getReadableDatabase().rawQuery(
                        "SELECT COUNT(*) FROM notes WHERE deleted=0 AND notebook_id=?",
                        new String[]{notebookId});
        try {
            return c.moveToFirst() ? c.getInt(0) : 0;
        } finally {
            c.close();
        }
    }

    public synchronized String notesRevision() {
        return cachedRevision("notes", this::computeNotesRevision);
    }

    private String computeNotesRevision() {
        StringBuilder sb = new StringBuilder();
        Cursor c = getReadableDatabase().rawQuery(
                "SELECT COUNT(*), IFNULL(MAX(updated),0) FROM notes", null);
        try {
            if (c.moveToFirst()) sb.append(c.getLong(0)).append(':').append(c.getLong(1));
        } finally {
            c.close();
        }
        Cursor g = getReadableDatabase().rawQuery(
                "SELECT COUNT(*), IFNULL(MAX(members_updated),0) FROM groups WHERE kind=1",
                null);
        try {
            if (g.moveToFirst()) sb.append('|').append(g.getLong(0)).append(':')
                    .append(g.getLong(1));
        } finally {
            g.close();
        }
        return sb.append('|').append(tagRevision()).toString();
    }

    public synchronized void setNoteTags(String noteId, List<String> tags) { setAll(TagSync.NOTE, noteId, tags); }

    public synchronized List<String> getNoteTags(String noteId) {
        List<String> out = new ArrayList<>();
        Cursor c = getReadableDatabase().query("note_tags", new String[]{"tag"},
                "note_id=?", new String[]{noteId}, null, null, "tag COLLATE NOCASE ASC");
        try {
            while (c.moveToNext()) out.add(c.getString(0));
        } finally {
            c.close();
        }
        return out;
    }

    public synchronized List<String> getAllNoteTags() {
        List<String> out = new ArrayList<>();
        Cursor c = getReadableDatabase().rawQuery(
                "SELECT DISTINCT tag FROM note_tags ORDER BY tag COLLATE NOCASE ASC", null);
        try {
            while (c.moveToNext()) out.add(c.getString(0));
        } finally {
            c.close();
        }
        return out;
    }

    public synchronized Map<String, List<String>> getNoteTagsFor(String notebookId) {
        Map<String, List<String>> map = new LinkedHashMap<>();
        String sql = "SELECT t.note_id, t.tag FROM note_tags t" +
                (notebookId == null ? "" :
                        " JOIN notes n ON n.id=t.note_id WHERE n.notebook_id=?") +
                " ORDER BY t.tag COLLATE NOCASE ASC";
        Cursor c = notebookId == null
                ? getReadableDatabase().rawQuery(sql, null)
                : getReadableDatabase().rawQuery(sql, new String[]{notebookId});
        try {
            while (c.moveToNext()) {
                String id = c.getString(0);
                List<String> tags = map.get(id);
                if (tags == null) {
                    tags = new ArrayList<>();
                    map.put(id, tags);
                }
                tags.add(c.getString(1));
            }
        } finally {
            c.close();
        }
        return map;
    }

    // ---------------- pozvánky do skupin ----------------

    public static final class GroupInvite {
        public final String groupId, peerId, msgId, name;
        public final int kind, state;
        public final byte[] payload;
        public final long updated;

        GroupInvite(Cursor c) {
            groupId = c.getString(0);
            peerId = c.getString(1);
            msgId = c.getString(2);
            name = c.getString(3);
            kind = c.getInt(4);
            payload = c.getBlob(5);
            updated = c.getLong(6);
            state = c.getInt(7);
        }

        public boolean notebook() {
            return kind == 1;
        }

        public boolean pluginSpace() {
            return kind == 2;
        }
    }

    private static final String INVITE_COLS = "group_id,peer_id,msg_id,name,kind,payload,updated,state";

    public synchronized GroupInvite getGroupInvite(String groupId) {
        try (Cursor c = getReadableDatabase().rawQuery("SELECT " + INVITE_COLS
                + " FROM group_invites WHERE group_id=?", new String[]{groupId})) {
            return c.moveToFirst() ? new GroupInvite(c) : null;
        }
    }

    /** Nepotvrzená pozvánka ke sdílení doplňku s tímto názvem (sdílí se pod názvem doplňku), jinak null. */
    public synchronized GroupInvite getPendingPluginInvite(String name) {
        try (Cursor c = getReadableDatabase().rawQuery("SELECT " + INVITE_COLS
                + " FROM group_invites WHERE kind=2 AND state=0 AND name=? ORDER BY updated DESC", new String[]{name})) {
            return c.moveToFirst() ? new GroupInvite(c) : null;
        }
    }

    /** Pozvánky zobrazené jako zprávy v přímém chatu (klíč = ID zprávy). */
    public synchronized java.util.Map<String, GroupInvite> getGroupInvitesFor(String peerId) {
        java.util.Map<String, GroupInvite> out = new java.util.HashMap<>();
        try (Cursor c = getReadableDatabase().rawQuery("SELECT " + INVITE_COLS
                + " FROM group_invites WHERE peer_id=?", new String[]{peerId})) {
            while (c.moveToNext()) {
                GroupInvite g = new GroupInvite(c);
                out.put(g.msgId, g);
            }
        }
        return out;
    }

    public synchronized void putGroupInvite(String groupId, String peerId, String msgId, String name,
                                            int kind, byte[] payload, long updated) {
        ContentValues v = new ContentValues();
        v.put("group_id", groupId);
        v.put("peer_id", peerId);
        v.put("msg_id", msgId);
        v.put("name", name);
        v.put("kind", kind);
        v.put("payload", payload);
        v.put("updated", updated);
        v.put("state", 0);
        getWritableDatabase().insertWithOnConflict("group_invites", null, v,
                SQLiteDatabase.CONFLICT_REPLACE);
    }

    public synchronized void setGroupInviteState(String groupId, int state) {
        ContentValues v = new ContentValues();
        v.put("state", state);
        getWritableDatabase().update("group_invites", v, "group_id=?", new String[]{groupId});
    }

    /** Verze poznámky, kterou už viděli ostatní (0 = neznámo). */
    public synchronized long getNoteBase(String id) {
        try (Cursor c = getReadableDatabase().rawQuery(
                "SELECT base_updated FROM notes WHERE id=?", new String[]{id})) {
            return c.moveToFirst() ? c.getLong(0) : 0;
        }
    }

    public synchronized void setNoteBase(String id, long updated) {
        getWritableDatabase().execSQL("UPDATE notes SET base_updated=MAX(base_updated, ?) WHERE id=?",
                new Object[]{updated, id});
    }

    public synchronized void putNotePayload(String noteId, byte[] payload) {
        if (noteId == null || payload == null) return;
        ContentValues v = new ContentValues();
        v.put("note_id", noteId);
        v.put("payload", payload);
        getWritableDatabase().insertWithOnConflict("note_payloads", null, v,
                SQLiteDatabase.CONFLICT_REPLACE);
    }

    public synchronized byte[] getNotePayload(String noteId) {
        Cursor c = getReadableDatabase().query("note_payloads", new String[]{"payload"},
                "note_id=?", new String[]{noteId}, null, null, null);
        try {
            return c.moveToFirst() ? c.getBlob(0) : null;
        } finally {
            c.close();
        }
    }

    // ---------------- data doplňků ----------------

    /**
     * Uloží podepsaný záznam, jen když je novější než uložený (čas, při shodě otisk).
     * Vrací false, pokud se nic nezměnilo.
     */
    public synchronized boolean putPluginRecord(PluginRecord r, byte[] digest, byte[] sig) {
        SQLiteDatabase db = getWritableDatabase();
        db.beginTransaction();
        try {
            try (Cursor c = db.rawQuery("SELECT updated, digest FROM plugin_data " +
                    "WHERE space_id=? AND plugin_id=? AND pos=?",
                    new String[]{r.spaceId, r.pluginId, r.position()})) {
                if (c.moveToFirst() && PluginCodec.compare(r.updated, digest,
                        c.getLong(0), c.getBlob(1)) <= 0) return false;
            }
            ContentValues v = new ContentValues();
            v.put("space_id", r.spaceId);
            v.put("plugin_id", r.pluginId);
            v.put("pos", r.position());
            v.put("json", r.json);
            v.put("updated", r.updated);
            v.put("deleted", r.deleted ? 1 : 0);
            v.put("author_id", r.authorId);
            v.put("author_name", r.authorName);
            v.put("digest", digest);
            v.put("sig", sig);
            db.insertWithOnConflict("plugin_data", null, v, SQLiteDatabase.CONFLICT_REPLACE);
            db.setTransactionSuccessful();
            return true;
        } finally {
            db.endTransaction();
        }
    }

    public synchronized PluginRow getPluginRecord(String spaceId, String pluginId, String position) {
        List<PluginRow> l = pluginRows("space_id=? AND plugin_id=? AND pos=?",
                new String[]{spaceId, pluginId, position}, 1);
        return l.isEmpty() ? null : l.get(0);
    }

    /** Platné (nesmazané) záznamy jedné kolekce. */
    public synchronized List<PluginRow> getPluginCollection(String spaceId, String pluginId, String collection) {
        // '0' je v ASCII hned za '/', takže rozsah pokryje právě tuto kolekci a využije klíč tabulky.
        return pluginRows("space_id=? AND plugin_id=? AND pos>? AND pos<? AND deleted=0",
                new String[]{spaceId, pluginId, collection + "/", collection + "0"}, -1);
    }

    /** Záznamy včetně smazaných za pozicí after, vzestupně (stránka synchronizace). */
    public synchronized List<PluginRow> getPluginPage(String spaceId, String pluginId, String after, int limit) {
        return pluginRows("space_id=? AND plugin_id=? AND pos>?",
                new String[]{spaceId, pluginId, after}, limit);
    }

    /** Změní se s každou změnou záznamů doplňků nebo štítků. */
    public synchronized String pluginRevision() {
        try (Cursor c = getReadableDatabase().rawQuery("SELECT (SELECT COUNT(*) || '-' || IFNULL(SUM(updated),0) || '-' || IFNULL(SUM(deleted),0) FROM plugin_data) || '-' || "
                + "(SELECT COUNT(*) || '-' || IFNULL(SUM(updated),0) FROM tag_state)", null)) {
            return c.moveToFirst() ? c.getString(0) : "";
        }
    }

    /** Prostory, ve kterých má doplněk nějaká data. */
    public synchronized List<String> getPluginSpaces(String pluginId) {
        List<String> out = new ArrayList<>();
        try (Cursor c = getReadableDatabase().rawQuery(
                "SELECT DISTINCT space_id FROM plugin_data WHERE plugin_id=? ORDER BY space_id", new String[]{pluginId})) {
            while (c.moveToNext()) out.add(c.getString(0));
        }
        return out;
    }

    /** Má doplněk v prostoru aspoň jeden platný (nesmazaný) záznam? */
    public synchronized boolean hasPluginData(String spaceId, String pluginId) {
        try (Cursor c = getReadableDatabase().rawQuery(
                "SELECT 1 FROM plugin_data WHERE space_id=? AND plugin_id=? AND deleted=0 LIMIT 1",
                new String[]{spaceId, pluginId})) {
            return c.moveToFirst();
        }
    }

    /** Doplňky, které mají v prostoru nějaká data (i když tu nejsou nainstalované). */
    public synchronized List<String> getPluginIds(String spaceId) {
        List<String> out = new ArrayList<>();
        try (Cursor c = getReadableDatabase().rawQuery(
                "SELECT DISTINCT plugin_id FROM plugin_data WHERE space_id=? ORDER BY plugin_id",
                new String[]{spaceId})) {
            while (c.moveToNext()) out.add(c.getString(0));
        }
        return out;
    }

    // ---------------- sloučené prostory (0.9.43) ----------------

    /** Obsah plugin_merged v paměti (prostor se zjišťuje při každém čtení a zápisu doplňku); null = načíst znovu. */
    private java.util.TreeMap<String, String> merged;

    private java.util.TreeMap<String, String> merged() {
        if (merged == null) {
            java.util.TreeMap<String, String> m = new java.util.TreeMap<>();
            try (Cursor c = getReadableDatabase().rawQuery("SELECT space_id, into_id FROM plugin_merged", null)) {
                while (c.moveToNext()) m.put(c.getString(0), c.getString(1));
            }
            merged = m;
        }
        return merged;
    }

    /** Prostor, ve kterém data opravdu jsou: u sloučeného ten společný, jinak stejný. */
    public synchronized String pluginSpace(String spaceId) {
        for (int i = 0; i < 16; i++) {
            String into = merged().get(spaceId);
            if (into == null) break;
            spaceId = into;
        }
        return spaceId;
    }

    public boolean pluginSpaceMerged(String spaceId) { return !pluginSpace(spaceId).equals(spaceId); }

    /** Prostory sloučené do tohoto. */
    public synchronized List<String> pluginSpacesIn(String target) {
        List<String> out = new ArrayList<>();
        for (String s : merged().keySet()) if (pluginSpace(s).equals(target)) out.add(s);
        return out;
    }

    public synchronized void setPluginMerged(String source, String target) {
        if (source.equals(target)) return;
        SQLiteDatabase db = getWritableDatabase();
        // Cíl nesmí sám nikam ukazovat, jinak by vznikl kruh.
        db.delete("plugin_merged", "space_id=?", new String[]{target});
        db.execSQL("INSERT OR REPLACE INTO plugin_merged(space_id,into_id) VALUES(?,?)", new Object[]{source, target});
        merged = null;
    }

    public synchronized void clearPluginMerged(String spaceId) {
        getWritableDatabase().delete("plugin_merged", "space_id=?", new String[]{spaceId});
        merged = null;
    }

    /** Záznamy (i smazané), které jsou ve zdroji novější než v cíli nebo v cíli chybí. */
    public synchronized List<PluginRow> newerPluginRows(String source, String target, String pluginId) {
        return pluginRows("space_id=? AND plugin_id=? AND NOT EXISTS (SELECT 1 FROM plugin_data t WHERE t.space_id=? "
                + "AND t.plugin_id=plugin_data.plugin_id AND t.pos=plugin_data.pos AND t.updated>=plugin_data.updated)",
                new String[]{source, pluginId, target}, -1);
    }

    /** Odloží záznam, který se má při slučování přepsat. */
    public synchronized void backupPluginRecord(PluginRecord r) {
        getWritableDatabase().execSQL("INSERT OR REPLACE INTO plugin_backup(space_id,plugin_id,pos,json,updated) VALUES(?,?,?,?,?)",
                new Object[]{r.spaceId, r.pluginId, r.position(), r.json, r.updated});
    }

    /** Stav štítků (i smazaných) u záznamů doplňku v prostoru. */
    public synchronized List<TagSync.Row> pluginTagState(String spaceId, String pluginId) {
        List<TagSync.Row> out = new ArrayList<>();
        try (Cursor c = getReadableDatabase().rawQuery("SELECT id, tag, updated, deleted FROM tag_state WHERE kind='d' AND id>? AND id<?",
                new String[]{spaceId + "/" + pluginId + "/", spaceId + "/" + pluginId + "0"})) {
            while (c.moveToNext()) out.add(new TagSync.Row(TagSync.PLUGIN, c.getString(0), c.getString(1), "", c.getLong(2), c.getInt(3) != 0));
        }
        return out;
    }

    private List<PluginRow> pluginRows(String where, String[] args, int limit) {
        List<PluginRow> out = new ArrayList<>();
        try (Cursor c = getReadableDatabase().rawQuery(
                "SELECT space_id, plugin_id, pos, json, updated, deleted, author_id, author_name, digest, sig " +
                        "FROM plugin_data WHERE " + where + " ORDER BY pos"
                        + (limit > 0 ? " LIMIT " + limit : ""), args)) {
            while (c.moveToNext()) {
                String pos = c.getString(2);
                int i = pos.indexOf('/');
                out.add(new PluginRow(new PluginRecord(c.getString(0), c.getString(1),
                        pos.substring(0, i), pos.substring(i + 1), c.getString(3), c.getLong(4),
                        c.getInt(5) == 1, c.getString(6), c.getString(7)), c.getBlob(8), c.getBlob(9)));
            }
        }
        return out;
    }

    /** Uložený záznam s otiskem a podpisem autora (pro přeposlání beze změny). */
    public static final class PluginRow {
        public final PluginRecord record;
        public final byte[] digest;
        public final byte[] signature;

        PluginRow(PluginRecord record, byte[] digest, byte[] signature) {
            this.record = record;
            this.digest = digest;
            this.signature = signature;
        }
    }

    private static Note readNote(Cursor c) {
        return new Note(
                c.getString(c.getColumnIndexOrThrow("id")),
                c.getString(c.getColumnIndexOrThrow("notebook_id")),
                c.getString(c.getColumnIndexOrThrow("title")),
                c.getString(c.getColumnIndexOrThrow("content")),
                c.getString(c.getColumnIndexOrThrow("author_id")),
                c.getString(c.getColumnIndexOrThrow("author_name")),
                c.getLong(c.getColumnIndexOrThrow("created")),
                c.getLong(c.getColumnIndexOrThrow("updated")),
                c.getInt(c.getColumnIndexOrThrow("deleted")) == 1);
    }

    // ---------------- verze aplikace u kontaktů ----------------

    public synchronized void setContactAppVersion(String peerId, String version) {
        ContentValues v = new ContentValues();
        v.put("peer_id", peerId);
        v.put("app_version", version);
        v.put("updated", System.currentTimeMillis());
        getWritableDatabase().insertWithOnConflict("contact_meta", null, v,
                SQLiteDatabase.CONFLICT_REPLACE);
    }

    public synchronized String getContactAppVersion(String peerId) {
        Cursor c = getReadableDatabase().query("contact_meta", new String[]{"app_version"},
                "peer_id=?", new String[]{peerId}, null, null, null);
        try {
            return c.moveToFirst() ? c.getString(0) : null;
        } finally {
            c.close();
        }
    }

    /** Otisk fronty pro levné obnovení obrazovky bez porovnávání všech zpráv. */
    public synchronized String queueRevision() {
        return cachedRevision("queue", this::computeQueueRevision);
    }

    private String computeQueueRevision() {
        Cursor c = getReadableDatabase().rawQuery(
                "SELECT COUNT(*), IFNULL(SUM(state),0), IFNULL(MAX(timestamp),0) " +
                        "FROM messages WHERE incoming=0 AND (state=? OR state=?)",
                new String[]{String.valueOf(com.otutom.notes.core.Protocol.STATE_QUEUED),
                        String.valueOf(com.otutom.notes.core.Protocol.STATE_FAILED)});
        try {
            return c.moveToFirst()
                    ? c.getLong(0) + ":" + c.getLong(1) + ":" + c.getLong(2) : "";
        } finally {
            c.close();
        }
    }

    public synchronized List<Message> getOutgoingQueueAll(int limit) {
        List<Message> out = new ArrayList<>();
        Cursor c = getReadableDatabase().query("messages", null,
                "incoming=0 AND (state=1 OR state=4)", null, null, null,
                "timestamp DESC LIMIT " + Math.max(1, Math.min(limit, 500)));
        try {
            while (c.moveToNext()) out.add(readMessage(c));
        } finally {
            c.close();
        }
        return out;
    }

    // ---------------- čtení řádků ----------------

    private static Contact readContact(Cursor c) {
        return new Contact(
                c.getString(c.getColumnIndexOrThrow("peer_id")),
                c.getString(c.getColumnIndexOrThrow("name")),
                c.getBlob(c.getColumnIndexOrThrow("pub")),
                c.getInt(c.getColumnIndexOrThrow("status")),
                split(c.getString(c.getColumnIndexOrThrow("addresses"))),
                c.getString(c.getColumnIndexOrThrow("bt_addr")),
                c.getBlob(c.getColumnIndexOrThrow("token")),
                c.getLong(c.getColumnIndexOrThrow("added")),
                c.getLong(c.getColumnIndexOrThrow("last_seen")),
                c.getString(c.getColumnIndexOrThrow("last_msg")),
                c.getLong(c.getColumnIndexOrThrow("last_msg_time")),
                c.getInt(c.getColumnIndexOrThrow("unread")),
                split(c.getString(c.getColumnIndexOrThrow("saved_addresses"))));
    }

    private static Group readGroup(Cursor c) {
        int mc = c.getColumnIndex("member_count");
        String last = c.getString(c.getColumnIndexOrThrow("last_msg"));
        return new Group(
                c.getString(c.getColumnIndexOrThrow("id")),
                c.getString(c.getColumnIndexOrThrow("name")),
                c.getBlob(c.getColumnIndexOrThrow("key")),
                c.getString(c.getColumnIndexOrThrow("creator_id")),
                c.getString(c.getColumnIndexOrThrow("creator_name")),
                c.getLong(c.getColumnIndexOrThrow("created")),
                last,
                c.getLong(c.getColumnIndexOrThrow("last_msg_time")),
                c.getInt(c.getColumnIndexOrThrow("unread")),
                mc >= 0 ? c.getInt(mc) : 0,
                c.getLong(c.getColumnIndexOrThrow("members_updated")),
                c.getColumnIndex("kind") >= 0 ? c.getInt(c.getColumnIndexOrThrow("kind")) : 0);
    }

    private static Member readMember(Cursor c) {
        return new Member(
                c.getString(c.getColumnIndexOrThrow("group_id")),
                c.getString(c.getColumnIndexOrThrow("peer_id")),
                c.getString(c.getColumnIndexOrThrow("name")),
                c.getBlob(c.getColumnIndexOrThrow("pub")),
                c.getInt(c.getColumnIndexOrThrow("status")),
                c.getLong(c.getColumnIndexOrThrow("joined")));
    }

    private static Message readMessage(Cursor c) {
        return new Message(
                c.getString(c.getColumnIndexOrThrow("id")),
                c.getInt(c.getColumnIndexOrThrow("is_group")) == 1,
                c.getString(c.getColumnIndexOrThrow("peer_id")),
                c.getString(c.getColumnIndexOrThrow("group_id")),
                c.getString(c.getColumnIndexOrThrow("author_id")),
                c.getString(c.getColumnIndexOrThrow("author_name")),
                c.getString(c.getColumnIndexOrThrow("text")),
                c.getString(c.getColumnIndexOrThrow("attachment_id")),
                c.getString(c.getColumnIndexOrThrow("attachment_name")),
                c.getLong(c.getColumnIndexOrThrow("attachment_size")),
                c.getString(c.getColumnIndexOrThrow("attachment_mime")),
                c.getString(c.getColumnIndexOrThrow("attachment_path")),
                c.getLong(c.getColumnIndexOrThrow("timestamp")),
                c.getString(c.getColumnIndexOrThrow("reply_to")),
                c.getBlob(c.getColumnIndexOrThrow("sig")),
                c.getInt(c.getColumnIndexOrThrow("state")),
                c.getInt(c.getColumnIndexOrThrow("incoming")) == 1);
    }

    // ---------------- pomocné ----------------

    public static String preview(Message m) {
        String text;
        if (m.hasAttachment()) {
            if (m.isImage()) text = Lang.t("📷 Fotografie");
            else text = "📎 " + (m.attachmentName == null ? "Soubor" : m.attachmentName);
            if (m.text != null && !m.text.trim().isEmpty()) text += " – " + m.text.trim();
        } else {
            text = m.text == null ? "" : m.text.trim();
        }
        text = text.replace('\n', ' ');
        if (text.length() > 120) text = text.substring(0, 120) + "…";
        return text;
    }

    private static String safe(String s) {
        return s == null ? "" : s;
    }

    private static String join(List<String> list) {
        if (list == null || list.isEmpty()) return "";
        StringBuilder sb = new StringBuilder();
        for (String s : list) {
            if (s == null || s.trim().isEmpty()) continue;
            if (sb.length() > 0) sb.append('\n');
            sb.append(s.trim());
        }
        return sb.toString();
    }

    public static List<String> split(String s) {
        List<String> out = new ArrayList<>();
        if (s == null || s.trim().isEmpty()) return out;
        for (String part : s.split("\n")) if (!part.trim().isEmpty()) out.add(part.trim());
        return out;
    }

    private static String hex(byte[] b) {
        StringBuilder sb = new StringBuilder();
        for (byte x : b) sb.append(String.format("%02x", x & 0xFF));
        return sb.toString();
    }
}
