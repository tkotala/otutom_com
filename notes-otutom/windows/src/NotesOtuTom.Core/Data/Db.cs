using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using NotesOtuTom.Core.Engine;

namespace NotesOtuTom.Core.Data;

/// <summary>
/// SQLite databáze (přepis data/Db.java, schéma verze 10).
/// Cesta k souboru se předává konstruktoru; všechny operace jsou serializované
/// zámkem nad jedním spojením, takže je Db vláknově bezpečná.
/// </summary>
public sealed class Db : IDisposable
{
    private const int VERSION = 14;
    private const long INVITE_TTL_MS = 7L * 24 * 3600 * 1000;
    private const long UNCONFIRMED_TTL_MS = 7L * 24 * 60 * 60 * 1000;
    private const long DELETED_TTL_MS = 30L * 24 * 60 * 60 * 1000;

    private const string INVITE_COLS =
        "group_id,peer_id,msg_id,name,kind,payload,updated,state";

    private static readonly string[] SchemaStatements =
    {
        "CREATE TABLE IF NOT EXISTS contacts(" +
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
            "saved_addresses TEXT)",
        "CREATE TABLE IF NOT EXISTS pending_requests(" +
            "peer_id TEXT PRIMARY KEY," +
            "name TEXT," +
            "pub BLOB," +
            "addresses TEXT," +
            "created INTEGER NOT NULL)",
        "CREATE TABLE IF NOT EXISTS pending_invites(" +
            "token TEXT PRIMARY KEY," +
            "name TEXT," +
            "created INTEGER NOT NULL)",
        "CREATE TABLE IF NOT EXISTS groups(" +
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
            "kind INTEGER NOT NULL DEFAULT 0)",
        "CREATE TABLE IF NOT EXISTS members(" +
            "group_id TEXT NOT NULL," +
            "peer_id TEXT NOT NULL," +
            "name TEXT," +
            "pub BLOB," +
            "status INTEGER NOT NULL," +
            "joined INTEGER NOT NULL," +
            "PRIMARY KEY(group_id, peer_id))",
        "CREATE TABLE IF NOT EXISTS messages(" +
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
            "unread INTEGER NOT NULL DEFAULT 0)",
        "CREATE TABLE IF NOT EXISTS tags(" +
            "message_id TEXT NOT NULL," +
            "tag TEXT NOT NULL," +
            "PRIMARY KEY(message_id, tag))",
        "CREATE TABLE IF NOT EXISTS post_receipts(" +
            "message_id TEXT NOT NULL," +
            "peer_id TEXT NOT NULL," +
            "at INTEGER NOT NULL," +
            "PRIMARY KEY(message_id, peer_id))",
        "CREATE TABLE IF NOT EXISTS deleted_messages(" +
            "id TEXT PRIMARY KEY," +
            "is_group INTEGER NOT NULL," +
            "conv_id TEXT," +
            "at INTEGER NOT NULL," +
            "ts INTEGER," +
            "local INTEGER NOT NULL DEFAULT 0)",
        "CREATE INDEX IF NOT EXISTS idx_deleted_conv ON deleted_messages(conv_id, ts)",
        "CREATE INDEX IF NOT EXISTS idx_messages_peer ON messages(peer_id, timestamp)",
        "CREATE INDEX IF NOT EXISTS idx_messages_group ON messages(group_id, timestamp)",
        "CREATE INDEX IF NOT EXISTS idx_messages_out ON messages(incoming, state)",
        "CREATE INDEX IF NOT EXISTS idx_members_group ON members(group_id)",
        "CREATE INDEX IF NOT EXISTS idx_tags_tag ON tags(tag)",
        "CREATE TABLE IF NOT EXISTS notes(" +
            "id TEXT PRIMARY KEY," +
            "notebook_id TEXT NOT NULL," +
            "title TEXT NOT NULL," +
            "content TEXT NOT NULL," +
            "author_id TEXT NOT NULL," +
            "author_name TEXT," +
            "created INTEGER NOT NULL," +
            "updated INTEGER NOT NULL," +
            "deleted INTEGER NOT NULL DEFAULT 0," +
            "base_updated INTEGER NOT NULL DEFAULT 0)",
        "CREATE TABLE IF NOT EXISTS group_invites(" +
            "group_id TEXT PRIMARY KEY," +
            "peer_id TEXT NOT NULL," +
            "msg_id TEXT NOT NULL," +
            "name TEXT," +
            "kind INTEGER NOT NULL DEFAULT 0," +
            "payload BLOB NOT NULL," +
            "updated INTEGER NOT NULL," +
            "state INTEGER NOT NULL DEFAULT 0)",
        "CREATE INDEX IF NOT EXISTS idx_notes_notebook ON notes(notebook_id, updated)",
        "CREATE TABLE IF NOT EXISTS note_tags(" +
            "note_id TEXT NOT NULL," +
            "tag TEXT NOT NULL," +
            "PRIMARY KEY(note_id, tag))",
        "CREATE INDEX IF NOT EXISTS idx_note_tags_tag ON note_tags(tag)",
        "CREATE TABLE IF NOT EXISTS contact_meta(" +
            "peer_id TEXT PRIMARY KEY," +
            "app_version TEXT," +
            "updated INTEGER NOT NULL)",
        "CREATE TABLE IF NOT EXISTS note_payloads(" +
            "note_id TEXT PRIMARY KEY," +
            "payload BLOB NOT NULL)",
        // Data doplňků; pos = kolekce/klíč (pořadí úseků synchronizace).
        "CREATE TABLE IF NOT EXISTS plugin_data(" +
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
            "PRIMARY KEY(space_id, plugin_id, pos))",
        // Stav štítků pro synchronizaci (TagSync); tabulky tags a note_tags z něj vycházejí.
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
            "theirs INTEGER NOT NULL DEFAULT 0," +
            "since INTEGER NOT NULL DEFAULT 0)",
        // Sady zařízení (0.9.45, DeviceSets); pos = druh, sada a id.
        "CREATE TABLE IF NOT EXISTS device_sets(" +
            "pos TEXT PRIMARY KEY," +
            "kind TEXT NOT NULL," +
            "set_id TEXT NOT NULL," +
            "id TEXT NOT NULL," +
            "name TEXT NOT NULL," +
            "updated INTEGER NOT NULL," +
            "deleted INTEGER NOT NULL DEFAULT 0)",
        // Podepsané záznamy sestav sad (0.9.55, SetRoster); body a sig jako v rámci.
        "CREATE TABLE IF NOT EXISTS set_roster(" +
            "pos TEXT PRIMARY KEY," +
            "set_id TEXT NOT NULL," +
            "body BLOB NOT NULL," +
            "sig BLOB NOT NULL)",
        // Na co se tu už jednou upozornilo.
        "CREATE TABLE IF NOT EXISTS noted(" +
            "key TEXT PRIMARY KEY," +
            "value TEXT NOT NULL)",
        // Prostor doplňku sloučený do jiného (0.9.43): data v něm zůstávají jako záloha, nikde se neukazuje.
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
            "PRIMARY KEY(space_id, plugin_id, pos, updated))"
    };

    private readonly SqliteConnection _conn;
    private readonly object _sync = new();
    private bool _disposed;

    // Počítadlo zápisů pro levné revize (stejné jako v Java Db).
    private long _writeCount;
    private readonly Dictionary<string, (long WriteCount, string Revision)> _revisionCache = new();

    public Db(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        _conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString());
        _conn.Open();
        try
        {
            using (SqliteCommand pragma = _conn.CreateCommand())
            {
                pragma.CommandText = "PRAGMA journal_mode=WAL";
                pragma.ExecuteScalar();
            }
            ExecNonQuery("PRAGMA foreign_keys=OFF", null);
            ExecNonQuery("PRAGMA busy_timeout=5000", null);
            EnsureSchema();
        }
        catch
        {
            _conn.Dispose();
            throw;
        }
    }

    private void EnsureSchema()
    {
        long version = AsLong(Scalar("PRAGMA user_version", null));
        if (version < VERSION)
        {
            foreach (string sql in SchemaStatements)
                ExecNonQuery(sql, null);
            if (AsInt(Scalar("SELECT COUNT(*) FROM pragma_table_info('my_devices') WHERE name='since'", null)) == 0)
                ExecNonQuery("ALTER TABLE my_devices ADD COLUMN since INTEGER NOT NULL DEFAULT 0", null);
            if (version < 11) MigrateTags();
            ExecNonQuery("PRAGMA user_version=" + VERSION.ToString(CultureInfo.InvariantCulture), null);
        }
    }

    /// <summary>
    /// Dosavadní štítky do společného seznamu; nejstarší možný čas, aby se s jinými zařízeními jen sloučily.
    /// </summary>
    private void MigrateTags()
    {
        var count = new Dictionary<string, int>(StringComparer.Ordinal);
        var rows = new List<TagSync.Row>();
        foreach (char kind in new[] { TagSync.Message, TagSync.Note })
            foreach ((string id, string tag) in QueryList(kind == TagSync.Note ? "SELECT note_id, tag FROM note_tags"
                         : "SELECT message_id, tag FROM tags", r => (GetStr(r, 0), GetStr(r, 1))))
            {
                string? t = CleanTag(tag);
                if (t == null) continue;
                count[t] = count.GetValueOrDefault(t) + 1;
                rows.Add(new TagSync.Row(kind, id, t, "", TagSync.Legacy, false));
            }
        if (AsInt(Scalar("SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='tag_names'", null)) > 0)
            foreach (string tag in QueryList("SELECT tag FROM tag_names", r => GetStr(r, 0)))
                if (CleanTag(tag) is { } t) count.TryAdd(t, 0);
        using SqliteTransaction tx = _conn.BeginTransaction();
        var store = new TagStore(this, tx);
        var changed = new List<TagSync.Row>();
        foreach (TagList.Entry e in TagList.Merge(count.Select(c => new TagList.Entry(c.Key, c.Value))))
            TagSync.Apply(store, new TagSync.Row(TagSync.Name, "", e.Name, "", TagSync.Legacy, false), changed);
        foreach (TagSync.Row r in rows) TagSync.Apply(store, r, changed);
        ExecNonQuery("DROP TABLE IF EXISTS tag_names", tx);
        tx.Commit();
    }

    /// <summary>Uzavře spojení (SQLiteOpenHelper.close()).</summary>
    public void Close()
    {
        Dispose();
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _conn.Dispose();
        }
        GC.SuppressFinalize(this);
    }

    // ---------------- kontakty ----------------

    public void AddContact(string id, string name, byte[]? pub, int status,
        List<string>? addresses, string? btAddress, byte[]? token)
    {
        lock (_sync)
        {
            MarkWrite();
            string joined = Join(addresses);
            ExecNonQuery(
                "INSERT OR IGNORE INTO contacts(peer_id,name,pub,status,addresses,bt_addr,token,added) " +
                "VALUES($id,$name,$pub,$status,$addr,$bt,$token,$added)",
                null,
                ("$id", id), ("$name", Safe(name)), ("$pub", pub), ("$status", status),
                ("$addr", joined), ("$bt", btAddress), ("$token", token), ("$added", NowMillis()));

            var sets = new List<string> { "name=$name", "pub=$pub", "status=$status" };
            var ps = new List<(string Name, object? Value)>
            {
                ("$name", Safe(name)), ("$pub", pub), ("$status", status)
            };
            if (addresses != null)
            {
                sets.Add("addresses=$addr");
                ps.Add(("$addr", joined));
            }
            if (btAddress != null)
            {
                sets.Add("bt_addr=$bt");
                ps.Add(("$bt", btAddress));
            }
            if (token != null)
            {
                sets.Add("token=$token");
                ps.Add(("$token", token));
            }
            ps.Add(("$id", id));
            ExecNonQuery("UPDATE contacts SET " + string.Join(", ", sets) + " WHERE peer_id=$id",
                null, ps.ToArray());
        }
    }

    public void AddContact(string id, string name, byte[]? pub, int status,
        List<string>? addresses, string? btAddress)
    {
        AddContact(id, name, pub, status, addresses, btAddress, null);
    }

    public Contact? GetContact(string id)
    {
        lock (_sync)
        {
            return QueryFirst("SELECT * FROM contacts WHERE peer_id=$id", ReadContact, ("$id", id));
        }
    }

    public List<Contact> GetContacts()
    {
        lock (_sync)
        {
            return GetContactsByStatus(Protocol.ContactAccepted);
        }
    }

    /// <summary>Seznam v sekci Zařízení: přidaná i ta, která mě odebrala (kvůli historii).</summary>
    public List<Contact> GetDeviceList()
    {
        lock (_sync)
        {
            using SqliteCommand cmd = NewCommand(
                "SELECT * FROM contacts WHERE status IN (1,2) " +
                "ORDER BY status ASC, last_msg_time DESC, name COLLATE NOCASE ASC", null);
            return ReadList(cmd, ReadContact);
        }
    }

    public List<Contact> GetPendingContacts()
    {
        lock (_sync)
        {
            return GetContactsByStatus(Protocol.ContactPending);
        }
    }

    private List<Contact> GetContactsByStatus(int status)
    {
        // Řazení řeší SQL (COLLATE NOCASE), proto používám přímo dotaz.
        using SqliteCommand cmd = NewCommand(
            "SELECT * FROM contacts WHERE status=$status " +
            "ORDER BY last_msg_time DESC, name COLLATE NOCASE ASC",
            null, ("$status", status));
        return ReadList(cmd, ReadContact);
    }

    public void SetContactStatus(string id, int status)
    {
        lock (_sync)
        {
            MarkWrite();
            ExecNonQuery("UPDATE contacts SET status=$status WHERE peer_id=$id", null,
                ("$status", status), ("$id", id));
        }
    }

    public void UpdateContactName(string id, string? name)
    {
        lock (_sync)
        {
            MarkWrite();
            ExecNonQuery("UPDATE contacts SET name=$name, custom_name=1 WHERE peer_id=$id", null,
                ("$name", Safe(name)), ("$id", id));
        }
    }

    public void UpdateContactToken(string id, byte[]? token)
    {
        lock (_sync)
        {
            if (token == null || token.Length != 16) return;
            MarkWrite();
            ExecNonQuery("UPDATE contacts SET token=$token WHERE peer_id=$id", null,
                ("$token", token), ("$id", id));
        }
    }

    public void UpdateContactEndpoints(string id, List<string>? addresses, string? btAddress)
    {
        lock (_sync)
        {
            var sets = new List<string>();
            var ps = new List<(string Name, object? Value)>();
            if (addresses != null && addresses.Count > 0)
            {
                sets.Add("addresses=$addr");
                ps.Add(("$addr", Join(addresses)));
            }
            if (btAddress != null && btAddress.Length > 0)
            {
                sets.Add("bt_addr=$bt");
                ps.Add(("$bt", btAddress));
            }
            if (sets.Count == 0) return;
            MarkWrite();
            ps.Add(("$id", id));
            ExecNonQuery("UPDATE contacts SET " + string.Join(", ", sets) + " WHERE peer_id=$id",
                null, ps.ToArray());
        }
    }

    /// <summary>Sloučí nové adresy s uloženými (kontakt může být dostupný z více sítí).</summary>
    public void MergeContactEndpoints(string id, List<string>? addresses, string? btAddress)
    {
        lock (_sync)
        {
            Contact? c = GetContact(id);
            if (c == null) return;
            var merged = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (c.Addresses != null)
            {
                foreach (string a in c.Addresses)
                    if (seen.Add(a)) merged.Add(a);
            }
            if (addresses != null)
            {
                foreach (string a in addresses)
                {
                    if (a is null) continue;
                    string t = JavaTrim(a);
                    if (t.Length > 0 && seen.Add(t)) merged.Add(t);
                }
            }
            // Držet jen posledních 20 adres, ať kontaktní řádek neroste.
            while (merged.Count > 20) merged.RemoveAt(0);

            var sets = new List<string>();
            var ps = new List<(string Name, object? Value)>();
            if (merged.Count > 0)
            {
                sets.Add("addresses=$addr");
                ps.Add(("$addr", Join(merged)));
            }
            if (btAddress != null)
            {
                string bt = JavaTrim(btAddress);
                if (bt.Length > 0)
                {
                    sets.Add("bt_addr=$bt");
                    ps.Add(("$bt", bt));
                }
            }
            if (sets.Count == 0) return;
            MarkWrite();
            ps.Add(("$id", id));
            ExecNonQuery("UPDATE contacts SET " + string.Join(", ", sets) + " WHERE peer_id=$id",
                null, ps.ToArray());
        }
    }

    /// <summary>Uložené adresy zařízení (pořadí = priorita).</summary>
    public void SetSavedAddresses(string id, List<string>? addresses)
    {
        lock (_sync)
        {
            MarkWrite();
            object? saved = addresses == null || addresses.Count == 0 ? null : Join(addresses);
            ExecNonQuery("UPDATE contacts SET saved_addresses=$saved WHERE peer_id=$id", null,
                ("$saved", saved), ("$id", id));
        }
    }

    /// <summary>Přijetí kontaktu: status, adresy a jméno jen pokud nebylo ručně změněné.</summary>
    public void AcceptContact(string id, string? name, List<string>? addresses, string? btAddress)
    {
        lock (_sync)
        {
            MarkWrite();
            string joined = Join(addresses);
            string bt = btAddress ?? "";
            ExecNonQuery(
                "UPDATE contacts SET status=$status, " +
                "addresses=CASE WHEN $addr1='' THEN addresses ELSE $addr2 END, " +
                "bt_addr=CASE WHEN $bt1='' THEN bt_addr ELSE $bt2 END, " +
                "name=CASE WHEN custom_name=0 THEN $name ELSE name END WHERE peer_id=$id",
                null,
                ("$status", Protocol.ContactAccepted),
                ("$addr1", joined), ("$addr2", joined),
                ("$bt1", bt), ("$bt2", bt),
                ("$name", Safe(name)), ("$id", id));
            RemovePendingRequest(id);
        }
    }

    public void TouchContact(string id, string? currentName)
    {
        lock (_sync)
        {
            MarkWrite();
            long now = NowMillis();
            if (currentName != null && JavaTrim(currentName).Length > 0)
            {
                ExecNonQuery(
                    "UPDATE contacts SET last_seen=$now, " +
                    "name=CASE WHEN custom_name=0 THEN $name ELSE name END WHERE peer_id=$id",
                    null, ("$now", now), ("$name", Safe(currentName)), ("$id", id));
            }
            else
            {
                ExecNonQuery("UPDATE contacts SET last_seen=$now WHERE peer_id=$id", null,
                    ("$now", now), ("$id", id));
            }
        }
    }

    public void DeleteContact(string id)
    {
        lock (_sync)
        {
            MarkWrite();
            ExecNonQuery("DELETE FROM contacts WHERE peer_id=$id", null, ("$id", id));
            ExecNonQuery("DELETE FROM pending_requests WHERE peer_id=$id", null, ("$id", id));
            ExecNonQuery("DELETE FROM messages WHERE is_group=0 AND peer_id=$id", null, ("$id", id));
            ExecNonQuery("DELETE FROM my_devices WHERE peer_id=$id", null, ("$id", id));
        }
    }

    // ---------------- žádosti o kontakt ----------------

    public void AddPendingRequest(string peerId, string? name, byte[]? pub, string? addresses)
    {
        lock (_sync)
        {
            MarkWrite();
            ExecNonQuery(
                "INSERT OR REPLACE INTO pending_requests(peer_id,name,pub,addresses,created) " +
                "VALUES($id,$name,$pub,$addr,$created)",
                null,
                ("$id", peerId), ("$name", Safe(name)), ("$pub", pub),
                ("$addr", addresses), ("$created", NowMillis()));
        }
    }

    public List<PendingRequest> GetPendingRequests()
    {
        lock (_sync)
        {
            return QueryList("SELECT * FROM pending_requests ORDER BY created ASC",
                r => new PendingRequest(
                    GetStr(r, "peer_id"),
                    GetStrOrNull(r, "name"),
                    GetBlobOrNull(r, "pub"),
                    GetLong(r, "created"),
                    GetStrOrNull(r, "addresses")));
        }
    }

    public PendingRequest? GetPendingRequest(string peerId)
    {
        lock (_sync)
        {
            return QueryFirst("SELECT * FROM pending_requests WHERE peer_id=$id",
                r => new PendingRequest(
                    GetStr(r, "peer_id"),
                    GetStrOrNull(r, "name"),
                    GetBlobOrNull(r, "pub"),
                    GetLong(r, "created"),
                    GetStrOrNull(r, "addresses")),
                ("$id", peerId));
        }
    }

    public void RemovePendingRequest(string peerId)
    {
        lock (_sync)
        {
            MarkWrite();
            ExecNonQuery("DELETE FROM pending_requests WHERE peer_id=$id", null, ("$id", peerId));
        }
    }

    // ---------------- pozvánky ----------------

    public void AddInvite(byte[] token, string? name)
    {
        lock (_sync)
        {
            MarkWrite();
            ExecNonQuery(
                "INSERT OR REPLACE INTO pending_invites(token,name,created) VALUES($token,$name,$created)",
                null, ("$token", Hex(token)), ("$name", Safe(name)), ("$created", NowMillis()));
        }
    }

    /// <summary>Vrací true, pokud token existuje a není starší než 7 dní. Token se nemaže.</summary>
    public bool HasInvite(byte[] token)
    {
        lock (_sync)
        {
            using SqliteCommand cmd = NewCommand(
                "SELECT created FROM pending_invites WHERE token=$token", null,
                ("$token", Hex(token)));
            using SqliteDataReader r = cmd.ExecuteReader();
            if (!r.Read()) return false;
            long created = r.GetInt64(0);
            return NowMillis() - created < INVITE_TTL_MS;
        }
    }

    public void RemoveInvite(byte[] token)
    {
        lock (_sync)
        {
            MarkWrite();
            ExecNonQuery("DELETE FROM pending_invites WHERE token=$token", null,
                ("$token", Hex(token)));
        }
    }

    public void CleanupInvites()
    {
        lock (_sync)
        {
            MarkWrite();
            long cutoff = NowMillis() - INVITE_TTL_MS;
            ExecNonQuery("DELETE FROM pending_invites WHERE created<$cutoff", null,
                ("$cutoff", cutoff));
        }
    }

    // ---------------- skupiny ----------------

    public void UpsertGroup(Group g)
    {
        lock (_sync)
        {
            MarkWrite();
            ExecNonQuery(
                "INSERT OR IGNORE INTO groups(id,name,key,creator_id,creator_name,created,members_updated,kind) " +
                "VALUES($id,$name,$key,$creatorId,$creatorName,$created,$mu,$kind)",
                null,
                ("$id", g.Id), ("$name", Safe(g.Name)), ("$key", g.Key),
                ("$creatorId", g.CreatorId), ("$creatorName", g.CreatorName),
                ("$created", g.Created), ("$mu", g.MembersUpdated), ("$kind", g.Kind));

            var sets = new List<string>
            {
                "name=$name", "key=$key", "creator_id=$creatorId",
                "creator_name=$creatorName", "kind=$kind"
            };
            var ps = new List<(string Name, object? Value)>
            {
                ("$name", Safe(g.Name)), ("$key", g.Key), ("$creatorId", g.CreatorId),
                ("$creatorName", g.CreatorName), ("$kind", g.Kind)
            };
            if (g.MembersUpdated > 0)
            {
                sets.Add("members_updated=$mu");
                ps.Add(("$mu", g.MembersUpdated));
            }
            ps.Add(("$id", g.Id));
            ExecNonQuery("UPDATE groups SET " + string.Join(", ", sets) + " WHERE id=$id",
                null, ps.ToArray());
        }
    }

    public Group? GetGroup(string id)
    {
        lock (_sync)
        {
            return QueryFirst("SELECT * FROM groups WHERE id=$id", ReadGroup, ("$id", id));
        }
    }

    public List<Group> GetGroups()
    {
        lock (_sync)
        {
            return GetGroups(-1);
        }
    }

    /// <summary>Skupiny podle druhu: -1 vše, 0 chat, 1 sešity.</summary>
    public List<Group> GetGroups(int kind)
    {
        lock (_sync)
        {
            string sql = "SELECT g.*, " +
                "(SELECT COUNT(*) FROM members m WHERE m.group_id=g.id AND m.status=1) AS member_count " +
                "FROM groups g " +
                (kind >= 0 ? "WHERE g.kind=" + kind.ToString(CultureInfo.InvariantCulture) + " " : "") +
                "ORDER BY g.last_msg_time DESC, g.name COLLATE NOCASE ASC";
            using SqliteCommand cmd = NewCommand(sql, null);
            return ReadList(cmd, ReadGroup);
        }
    }

    public void SetGroupName(string id, string? name)
    {
        lock (_sync)
        {
            MarkWrite();
            ExecNonQuery("UPDATE groups SET name=$name WHERE id=$id", null,
                ("$name", Safe(name)), ("$id", id));
        }
    }

    public void SetGroupMembersUpdated(string id, long updated)
    {
        lock (_sync)
        {
            MarkWrite();
            ExecNonQuery("UPDATE groups SET members_updated=$updated WHERE id=$id", null,
                ("$updated", updated), ("$id", id));
        }
    }

    public void DeleteGroup(string id)
    {
        lock (_sync)
        {
            MarkWrite();
            ExecNonQuery("DELETE FROM groups WHERE id=$id", null, ("$id", id));
            ExecNonQuery("DELETE FROM members WHERE group_id=$id", null, ("$id", id));
            ExecNonQuery("DELETE FROM messages WHERE is_group=1 AND group_id=$id", null, ("$id", id));
            ExecNonQuery("DELETE FROM note_payloads WHERE note_id IN " +
                "(SELECT id FROM notes WHERE notebook_id=$id)", null, ("$id", id));
            ExecNonQuery("DELETE FROM notes WHERE notebook_id=$id", null, ("$id", id));
            ExecNonQuery("DELETE FROM plugin_data WHERE space_id=$id", null, ("$id", id));
            ExecNonQuery("DELETE FROM plugin_backup WHERE space_id=$id", null, ("$id", id));
            ExecNonQuery("DELETE FROM plugin_merged WHERE space_id=$id OR into_id=$id", null, ("$id", id));
            _merged = null;
        }
    }

    // ---------------- členové skupiny ----------------

    public void UpsertMember(Member m)
    {
        lock (_sync)
        {
            MarkWrite();
            ExecNonQuery(
                "INSERT OR REPLACE INTO members(group_id,peer_id,name,pub,status,joined) " +
                "VALUES($gid,$pid,$name,$pub,$status,$joined)",
                null,
                ("$gid", m.GroupId), ("$pid", m.PeerId), ("$name", Safe(m.Name)),
                ("$pub", m.Pub), ("$status", m.Status), ("$joined", m.Joined));
        }
    }

    /// <summary>Členové bez odebraných (pro zobrazení a pozvánky).</summary>
    public List<Member> GetActiveMembers(string groupId)
    {
        lock (_sync)
        {
            var result = new List<Member>();
            foreach (Member m in GetMembers(groupId))
            {
                if (m.Status != Protocol.MemberLeft) result.Add(m);
            }
            return result;
        }
    }

    public List<Member> GetMembers(string groupId)
    {
        lock (_sync)
        {
            return QueryList("SELECT * FROM members WHERE group_id=$gid AND status<>2 " +
                "ORDER BY joined ASC, name COLLATE NOCASE ASC",
                ReadMember, ("$gid", groupId));
        }
    }

    public List<string> GetMemberIdsByStatus(string groupId, int status)
    {
        lock (_sync)
        {
            return QueryList("SELECT peer_id FROM members WHERE group_id=$gid AND status=$status",
                r => GetStr(r, "peer_id"), ("$gid", groupId), ("$status", status));
        }
    }

    public Member? GetMember(string groupId, string peerId)
    {
        lock (_sync)
        {
            return QueryFirst("SELECT * FROM members WHERE group_id=$gid AND peer_id=$pid",
                ReadMember, ("$gid", groupId), ("$pid", peerId));
        }
    }

    public void RemoveMember(string groupId, string peerId)
    {
        RemoveMember(groupId, peerId, NowMillis());
    }

    /// <summary>Odebrání člena; joined nese čas změny, aby šlo slučovat seznamy po rozpojení.</summary>
    public void RemoveMember(string groupId, string peerId, long ts)
    {
        lock (_sync)
        {
            MarkWrite();
            ExecNonQuery(
                "UPDATE members SET status=$status, joined=$ts WHERE group_id=$gid AND peer_id=$pid",
                null,
                ("$status", Protocol.MemberLeft), ("$ts", ts),
                ("$gid", groupId), ("$pid", peerId));
        }
    }

    public void ReplaceMembers(string groupId, List<Member> members, long updated)
    {
        lock (_sync)
        {
            MarkWrite();
            using SqliteTransaction tx = _conn.BeginTransaction();
            try
            {
                ExecNonQuery("DELETE FROM members WHERE group_id=$gid", tx, ("$gid", groupId));
                foreach (Member m in members)
                {
                    ExecNonQuery(
                        "INSERT OR REPLACE INTO members(group_id,peer_id,name,pub,status,joined) " +
                        "VALUES($gid,$pid,$name,$pub,$status,$joined)",
                        tx,
                        ("$gid", groupId), ("$pid", m.PeerId), ("$name", Safe(m.Name)),
                        ("$pub", m.Pub), ("$status", m.Status), ("$joined", m.Joined));
                }
                ExecNonQuery("UPDATE groups SET members_updated=$updated WHERE id=$gid", tx,
                    ("$updated", updated), ("$gid", groupId));
                tx.Commit();
            }
            finally
            {
                // Dispose při neúspěchu transakci vrátí zpět.
            }
        }
    }

    /// <summary>
    /// Sloučení dvou seznamů členů (Engine.mergeMembers). U každého člena vyhrává
    /// novější změna; při shodě času odebrání před členstvím a členství před pozvánkou.
    /// </summary>
    public static List<Member> MergeMembers(List<Member> a, List<Member> b)
    {
        var map = new Dictionary<string, Member>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (Member m in a)
        {
            if (!map.ContainsKey(m.PeerId)) order.Add(m.PeerId);
            map[m.PeerId] = m;
        }
        foreach (Member m in b)
        {
            if (!map.TryGetValue(m.PeerId, out Member? o))
            {
                order.Add(m.PeerId);
                map[m.PeerId] = m;
                continue;
            }
            if (m.Joined > o.Joined ||
                (m.Joined == o.Joined && StatusRank(m.Status) > StatusRank(o.Status)))
            {
                Member keep = m;
                if ((m.Pub == null || m.Pub.Length == 0) && o.Pub != null)
                {
                    keep = new Member(m.GroupId, m.PeerId, m.Name, o.Pub, m.Status, m.Joined);
                }
                map[m.PeerId] = keep;
            }
        }
        var result = new List<Member>(order.Count);
        foreach (string id in order) result.Add(map[id]);
        return result;
    }

    private static int StatusRank(int status) =>
        status == Protocol.MemberLeft ? 3 : status == Protocol.MemberJoined ? 2 : 1;

    public List<string> GetMemberIds(string groupId)
    {
        lock (_sync)
        {
            return QueryList("SELECT peer_id FROM members WHERE group_id=$gid AND status=1",
                r => GetStr(r, "peer_id"), ("$gid", groupId));
        }
    }

    public List<string> GetGroupsForMember(string peerId)
    {
        return GetGroupsForMember(peerId, Protocol.MemberJoined);
    }

    public List<string> GetGroupsForMember(string peerId, int status)
    {
        lock (_sync)
        {
            return QueryList("SELECT group_id FROM members WHERE peer_id=$pid AND status=$status",
                r => GetStr(r, "group_id"), ("$pid", peerId), ("$status", status));
        }
    }

    public List<Message> GetOutgoingMessages(string peerId, int limit)
    {
        lock (_sync)
        {
            string sql = "SELECT * FROM messages WHERE is_group=0 AND peer_id=$pid " +
                "AND incoming=0 AND state IN (1,2) ORDER BY timestamp ASC, id ASC LIMIT " +
                Clamp(limit, 500).ToString(CultureInfo.InvariantCulture);
            return QueryList(sql, ReadMessage, ("$pid", peerId));
        }
    }

    /// <summary>Zprávy ve frontě (čeká / selhalo) pro jeden chat.</summary>
    public List<Message> GetOutgoingQueue(bool group, string convId, int limit)
    {
        lock (_sync)
        {
            string col = group ? "group_id" : "peer_id";
            string sql = "SELECT * FROM messages WHERE is_group=$ig AND " + col +
                "=$conv AND incoming=0 AND state IN (1,4) ORDER BY timestamp ASC, id ASC LIMIT " +
                Clamp(limit, 500).ToString(CultureInfo.InvariantCulture);
            return QueryList(sql, ReadMessage,
                ("$ig", group ? 1 : 0), ("$conv", convId));
        }
    }

    /// <summary>Odeslané zprávy bez potvrzení (pro opakované doručení po výpadku).</summary>
    public List<Message> GetUnconfirmedOutgoing(int limit)
    {
        lock (_sync)
        {
            long since = NowMillis() - UNCONFIRMED_TTL_MS;
            string sql = "SELECT * FROM messages WHERE incoming=0 AND state=2 AND timestamp>=$since " +
                "ORDER BY timestamp ASC, id ASC LIMIT " +
                Clamp(limit, 500).ToString(CultureInfo.InvariantCulture);
            return QueryList(sql, ReadMessage, ("$since", since));
        }
    }

    public int CountOutgoingQueue(bool group, string convId)
    {
        lock (_sync)
        {
            string col = group ? "group_id" : "peer_id";
            string sql = "SELECT COUNT(*) FROM messages WHERE is_group=$ig AND " + col +
                "=$conv AND incoming=0 AND state IN (1,4)";
            return AsInt(Scalar(sql, null, ("$ig", group ? 1 : 0), ("$conv", convId)));
        }
    }

    /// <summary>Vlastní skupinové příspěvky, které ještě nebyly odeslány žádnému členovi.</summary>
    public List<Message> GetQueuedGroupPosts(string groupId, string authorId, int limit)
    {
        lock (_sync)
        {
            string sql = "SELECT * FROM messages WHERE is_group=1 AND group_id=$gid " +
                "AND author_id=$aid AND incoming=0 AND state IN (1,4) " +
                "ORDER BY timestamp ASC, id ASC LIMIT " +
                Clamp(limit, 200).ToString(CultureInfo.InvariantCulture);
            return QueryList(sql, ReadMessage, ("$gid", groupId), ("$aid", authorId));
        }
    }

    /// <summary>Vlastní skupinové příspěvky odeslané, ale ještě nepotvrzené všemi.</summary>
    public List<Message> GetAwaitingGroupPosts(string groupId, string authorId, int limit)
    {
        lock (_sync)
        {
            string sql = "SELECT * FROM messages WHERE is_group=1 AND group_id=$gid " +
                "AND author_id=$aid AND incoming=0 AND state=2 " +
                "ORDER BY timestamp ASC, id ASC LIMIT " +
                Clamp(limit, 200).ToString(CultureInfo.InvariantCulture);
            return QueryList(sql, ReadMessage, ("$gid", groupId), ("$aid", authorId));
        }
    }

    /// <summary>
    /// Lehká revize jednoho chatu pro jednosekundové obnovování. Změna počtu,
    /// času, stavu, přílohy nebo štítku vrátí jiný řetězec.
    /// </summary>
    public string ConversationRevision(bool group, string convId)
    {
        lock (_sync)
        {
            return CachedRevision((group ? "g:" : "c:") + convId,
                () => ComputeConversationRevision(group, convId));
        }
    }

    private string CachedRevision(string key, Func<string> source)
    {
        if (_revisionCache.TryGetValue(key, out var hit) && hit.WriteCount == _writeCount)
            return hit.Revision;
        string rev = source();
        if (_revisionCache.Count > 64) _revisionCache.Clear();
        _revisionCache[key] = (_writeCount, rev);
        return rev;
    }

    private string ComputeConversationRevision(bool group, string convId)
    {
        string col = group ? "group_id" : "peer_id";
        string sql = "SELECT COUNT(*), COALESCE(MAX(timestamp),0), " +
            "COALESCE(SUM(state),0), " +
            "COALESCE(SUM(CASE WHEN attachment_path IS NOT NULL AND attachment_path<>'' THEN 1 ELSE 0 END),0) " +
            "FROM messages WHERE is_group=$ig AND " + col + "=$conv";
        long count = 0, ts = 0, states = 0, atts = 0, tags = 0, members = 0;
        using (SqliteCommand cmd = NewCommand(sql, null, ("$ig", group ? 1 : 0), ("$conv", convId)))
        using (SqliteDataReader r = cmd.ExecuteReader())
        {
            if (r.Read())
            {
                count = GetLong(r, 0);
                ts = GetLong(r, 1);
                states = GetLong(r, 2);
                atts = GetLong(r, 3);
            }
        }
        using (SqliteCommand cmd = NewCommand(
            "SELECT COUNT(*) FROM tags t JOIN messages m ON m.id=t.message_id " +
            "WHERE m.is_group=$ig AND m." + col + "=$conv",
            null, ("$ig", group ? 1 : 0), ("$conv", convId)))
        using (SqliteDataReader r = cmd.ExecuteReader())
        {
            if (r.Read()) tags = GetLong(r, 0) * 31 + TagRevision();
        }
        if (group)
        {
            Group? g = GetGroup(convId);
            members = g == null ? 0 : g.MembersUpdated;
        }
        return string.Join(":", new[]
        {
            count.ToString(CultureInfo.InvariantCulture),
            ts.ToString(CultureInfo.InvariantCulture),
            states.ToString(CultureInfo.InvariantCulture),
            atts.ToString(CultureInfo.InvariantCulture),
            tags.ToString(CultureInfo.InvariantCulture),
            members.ToString(CultureInfo.InvariantCulture)
        });
    }

    /// <summary>Revize kontaktů, skupin a žádostí pro hlavní obrazovku.</summary>
    public string UiRevision()
    {
        lock (_sync)
        {
            return CachedRevision("ui", ComputeUiRevision);
        }
    }

    private string ComputeUiRevision()
    {
        var sb = new StringBuilder();
        using (SqliteCommand cmd = NewCommand(
            "SELECT COUNT(*), COALESCE(SUM(last_seen),0), " +
            "COALESCE(SUM(last_msg_time),0), COALESCE(SUM(unread),0), " +
            "COALESCE(SUM(CASE WHEN status=0 THEN 1 ELSE 0 END),0) FROM contacts", null))
        using (SqliteDataReader r = cmd.ExecuteReader())
        {
            if (r.Read())
            {
                sb.Append(GetLong(r, 0).ToString(CultureInfo.InvariantCulture)).Append(':')
                    .Append(GetLong(r, 1).ToString(CultureInfo.InvariantCulture)).Append(':')
                    .Append(GetLong(r, 2).ToString(CultureInfo.InvariantCulture)).Append(':')
                    .Append(GetLong(r, 3).ToString(CultureInfo.InvariantCulture)).Append(':')
                    .Append(GetLong(r, 4).ToString(CultureInfo.InvariantCulture));
            }
        }
        using (SqliteCommand cmd = NewCommand(
            "SELECT COUNT(*), COALESCE(SUM(last_msg_time),0), COALESCE(SUM(unread),0), " +
            "COALESCE(SUM(members_updated),0) FROM groups", null))
        using (SqliteDataReader r = cmd.ExecuteReader())
        {
            if (r.Read())
            {
                sb.Append('|')
                    .Append(GetLong(r, 0).ToString(CultureInfo.InvariantCulture)).Append(':')
                    .Append(GetLong(r, 1).ToString(CultureInfo.InvariantCulture)).Append(':')
                    .Append(GetLong(r, 2).ToString(CultureInfo.InvariantCulture)).Append(':')
                    .Append(GetLong(r, 3).ToString(CultureInfo.InvariantCulture));
            }
        }
        using (SqliteCommand cmd = NewCommand(
            "SELECT (SELECT COUNT(*) FROM pending_requests), " +
            "(SELECT COUNT(*) FROM members WHERE status=0), " +
            "(SELECT COUNT(*) FROM messages), " +
            "(SELECT COUNT(*) FROM tags)", null))
        using (SqliteDataReader r = cmd.ExecuteReader())
        {
            if (r.Read())
            {
                sb.Append('|')
                    .Append(GetLong(r, 0).ToString(CultureInfo.InvariantCulture)).Append(':')
                    .Append(GetLong(r, 1).ToString(CultureInfo.InvariantCulture)).Append(':')
                    .Append(GetLong(r, 2).ToString(CultureInfo.InvariantCulture)).Append(':')
                    .Append(GetLong(r, 3).ToString(CultureInfo.InvariantCulture));
            }
        }
        return sb.ToString();
    }

    // ---------------- zprávy ----------------

    /// <summary>Vrací true, pokud byla zpráva vložena (nebyla duplicitní).</summary>
    public bool InsertMessage(Message m)
    {
        return InsertMessage(m, false);
    }

    /// <summary>
    /// Vloží zprávu. Historické zprávy (backfill skupiny) se nepočítají jako
    /// nepřečtené a nesmí vrátit náhled konverzace zpět v čase.
    /// </summary>
    public bool InsertMessage(Message m, bool historical)
    {
        lock (_sync)
        {
            MarkWrite();
            int unread = (!historical && m.Incoming) ? 1 : 0;
            int row = ExecNonQuery(
                "INSERT OR IGNORE INTO messages(" +
                "id,is_group,peer_id,group_id,author_id,author_name,text," +
                "attachment_id,attachment_name,attachment_size,attachment_mime,attachment_path," +
                "timestamp,reply_to,sig,state,incoming,unread) " +
                "VALUES($id,$ig,$pid,$gid,$aid,$aname,$text,$atid,$atname,$atsize,$atmime,$atpath," +
                "$ts,$reply,$sig,$state,$incoming,$unread)",
                null,
                ("$id", m.Id), ("$ig", m.Group ? 1 : 0),
                ("$pid", m.PeerId), ("$gid", m.GroupId),
                ("$aid", m.AuthorId), ("$aname", m.AuthorName),
                ("$text", m.Text ?? ""), ("$atid", m.AttachmentId),
                ("$atname", m.AttachmentName), ("$atsize", m.AttachmentSize),
                ("$atmime", m.AttachmentMime), ("$atpath", m.AttachmentPath),
                ("$ts", m.Timestamp), ("$reply", m.ReplyTo), ("$sig", m.Signature),
                ("$state", m.State), ("$incoming", m.Incoming ? 1 : 0),
                ("$unread", unread));
            if (row <= 0) return false;

            string preview = Preview(m);
            if (m.Group)
            {
                ExecNonQuery(
                    "UPDATE groups SET " +
                    "last_msg=CASE WHEN last_msg_time<=$t1 THEN $preview ELSE last_msg END, " +
                    "last_msg_time=CASE WHEN last_msg_time<=$t2 THEN $t3 ELSE last_msg_time END, " +
                    "unread=unread+$unread WHERE id=$id",
                    null,
                    ("$t1", m.Timestamp), ("$preview", preview),
                    ("$t2", m.Timestamp), ("$t3", m.Timestamp),
                    ("$unread", unread), ("$id", m.GroupId));
            }
            else
            {
                string? peer = m.Incoming ? m.AuthorId : m.PeerId;
                ExecNonQuery(
                    "UPDATE contacts SET " +
                    "last_msg=CASE WHEN last_msg_time<=$t1 THEN $preview ELSE last_msg END, " +
                    "last_msg_time=CASE WHEN last_msg_time<=$t2 THEN $t3 ELSE last_msg_time END, " +
                    "unread=unread+$unread WHERE peer_id=$id",
                    null,
                    ("$t1", m.Timestamp), ("$preview", preview),
                    ("$t2", m.Timestamp), ("$t3", m.Timestamp),
                    ("$unread", unread), ("$id", peer));
            }
            return true;
        }
    }

    public Message? GetMessage(string id)
    {
        lock (_sync)
        {
            return QueryFirst("SELECT * FROM messages WHERE id=$id", ReadMessage, ("$id", id));
        }
    }

    public Message? GetMessageByAttachment(string attachmentId)
    {
        lock (_sync)
        {
            return QueryFirst("SELECT * FROM messages WHERE attachment_id=$aid",
                ReadMessage, ("$aid", attachmentId));
        }
    }

    public List<Message> GetMessages(bool group, string convId, int limit)
    {
        lock (_sync)
        {
            string col = group ? "group_id" : "peer_id";
            string sql = "SELECT * FROM (SELECT * FROM messages WHERE " + col +
                "=$conv ORDER BY timestamp DESC, id DESC LIMIT $limit) " +
                "ORDER BY timestamp ASC, id ASC";
            return QueryList(sql, ReadMessage, ("$conv", convId), ("$limit", limit));
        }
    }

    /// <summary>
    /// Stránka zpráv starších (older) nebo novějších než (ts, id), vzestupně.
    /// </summary>
    public List<Message> GetMessagesBeside(bool group, string convId, long ts,
        string id, bool older, int limit)
    {
        lock (_sync)
        {
            string col = group ? "group_id" : "peer_id";
            int lim = Math.Max(1, limit);
            string sql = older
                ? "SELECT * FROM (SELECT * FROM messages WHERE " + col + "=$conv AND " +
                    "(timestamp < $t1 OR (timestamp = $t2 AND id < $id)) " +
                    "ORDER BY timestamp DESC, id DESC LIMIT $limit) ORDER BY timestamp ASC, id ASC"
                : "SELECT * FROM messages WHERE " + col + "=$conv AND " +
                    "(timestamp > $t1 OR (timestamp = $t2 AND id > $id)) " +
                    "ORDER BY timestamp ASC, id ASC LIMIT $limit";
            return QueryList(sql, ReadMessage,
                ("$conv", convId), ("$t1", ts), ("$t2", ts), ("$id", id), ("$limit", lim));
        }
    }

    /// <summary>
    /// Zprávy od (fromTs, fromId) včetně po (toTs, toId) včetně; toId null =
    /// až po nejnovější. Při přebytku vrací nejnovějších limit.
    /// </summary>
    public List<Message> GetMessagesRange(bool group, string convId, long fromTs,
        string fromId, long toTs, string? toId, int limit)
    {
        lock (_sync)
        {
            string col = group ? "group_id" : "peer_id";
            var where = new StringBuilder();
            where.Append(col)
                .Append("=$conv AND (timestamp > $ft1 OR (timestamp = $ft2 AND id >= $fid))");
            var ps = new List<(string Name, object? Value)>
            {
                ("$conv", convId), ("$ft1", fromTs), ("$ft2", fromTs), ("$fid", fromId)
            };
            if (toId != null)
            {
                where.Append(" AND (timestamp < $tt1 OR (timestamp = $tt2 AND id <= $tid))");
                ps.Add(("$tt1", toTs));
                ps.Add(("$tt2", toTs));
                ps.Add(("$tid", toId));
            }
            ps.Add(("$limit", Math.Max(1, limit)));
            string sql = "SELECT * FROM (SELECT * FROM messages WHERE " + where +
                " ORDER BY timestamp DESC, id DESC LIMIT $limit) ORDER BY timestamp ASC, id ASC";
            return QueryList(sql, ReadMessage, ps.ToArray());
        }
    }

    /// <summary>Okno zpráv kolem konkrétní zprávy.</summary>
    public List<Message>? GetMessagesAround(bool group, string convId,
        string anchorId, int limit)
    {
        lock (_sync)
        {
            Message? anchor = GetMessage(anchorId);
            if (anchor == null) return null;
            if (group)
            {
                if (!anchor.Group || !string.Equals(convId, anchor.GroupId, StringComparison.Ordinal))
                    return null;
            }
            else
            {
                if (anchor.Group || !string.Equals(convId, anchor.PeerId, StringComparison.Ordinal))
                    return null;
            }
            int before = Math.Max(1, limit / 2);
            int after = Math.Max(1, limit - before);
            string col = group ? "group_id" : "peer_id";
            var result = new List<Message>();
            using (SqliteCommand cmd = NewCommand(
                "SELECT * FROM (SELECT * FROM messages WHERE " + col + "=$conv AND " +
                "(timestamp < $t1 OR (timestamp = $t2 AND id <= $id)) " +
                "ORDER BY timestamp DESC, id DESC LIMIT $limit) ORDER BY timestamp ASC, id ASC",
                null,
                ("$conv", convId), ("$t1", anchor.Timestamp), ("$t2", anchor.Timestamp),
                ("$id", anchor.Id), ("$limit", before)))
            using (SqliteDataReader r = cmd.ExecuteReader())
            {
                while (r.Read()) result.Add(ReadMessage(r));
            }
            using (SqliteCommand cmd = NewCommand(
                "SELECT * FROM messages WHERE " + col + "=$conv AND " +
                "(timestamp > $t1 OR (timestamp = $t2 AND id > $id)) " +
                "ORDER BY timestamp ASC, id ASC LIMIT $limit",
                null,
                ("$conv", convId), ("$t1", anchor.Timestamp), ("$t2", anchor.Timestamp),
                ("$id", anchor.Id), ("$limit", after)))
            using (SqliteDataReader r = cmd.ExecuteReader())
            {
                while (r.Read()) result.Add(ReadMessage(r));
            }
            return result;
        }
    }

    /// <summary>
    /// Nejnovější známá ID zpráv skupiny pro synchronizaci – včetně zpráv, které
    /// jsou tu smazané (i jen na tomto zařízení).
    /// </summary>
    public List<string> GetGroupMessageIds(string groupId, int limit)
    {
        lock (_sync)
        {
            string sql = "SELECT id, timestamp AS t FROM messages WHERE is_group=1 AND group_id=$g1 " +
                "UNION ALL SELECT id, ts AS t FROM deleted_messages " +
                "WHERE is_group=1 AND conv_id=$g2 AND ts IS NOT NULL " +
                "ORDER BY t DESC LIMIT " +
                Clamp(limit, 500).ToString(CultureInfo.InvariantCulture);
            return QueryList(sql, r => GetStr(r, 0), ("$g1", groupId), ("$g2", groupId));
        }
    }

    public List<Message> GetGroupPostsForSync(string groupId, List<string>? known, int limit)
    {
        lock (_sync)
        {
            string sql = "SELECT * FROM messages WHERE is_group=1 AND group_id=$gid " +
                "ORDER BY timestamp ASC, id ASC LIMIT " +
                Clamp(limit, 500).ToString(CultureInfo.InvariantCulture);
            var result = new List<Message>();
            using SqliteCommand cmd = NewCommand(sql, null, ("$gid", groupId));
            using SqliteDataReader r = cmd.ExecuteReader();
            while (r.Read() && result.Count < limit)
            {
                Message m = ReadMessage(r);
                if (known == null || !known.Contains(m.Id)) result.Add(m);
            }
            return result;
        }
    }

    /// <summary>
    /// Příspěvky, které protistraně chybí. Když poslala plné okno svých
    /// nejnovějších ID (windowFull), starší příspěvky než nejstarší z nich
    /// nejspíš má.
    /// </summary>
    public List<Message> GetGroupPostsMissingNewest(string groupId, List<string>? known,
        int limit, bool windowFull)
    {
        lock (_sync)
        {
            var knownSet = known == null
                ? new HashSet<string>(StringComparer.Ordinal)
                : new HashSet<string>(known, StringComparer.Ordinal);
            var candidates = new List<Message>();
            long floor = long.MinValue;
            using (SqliteCommand cmd = NewCommand(
                "SELECT * FROM messages WHERE is_group=1 AND group_id=$gid " +
                "ORDER BY timestamp DESC, id DESC LIMIT 600",
                null, ("$gid", groupId)))
            using (SqliteDataReader r = cmd.ExecuteReader())
            {
                while (r.Read())
                {
                    Message m = ReadMessage(r);
                    if (knownSet.Contains(m.Id)) floor = m.Timestamp; // sestupně → nejstarší známý
                    else candidates.Add(m);
                }
            }
            var result = new List<Message>();
            foreach (Message m in candidates)
            {
                if (result.Count >= limit) break;
                if (windowFull && floor != long.MinValue && m.Timestamp < floor) continue;
                result.Add(m);
            }
            return result;
        }
    }

    /// <summary>Celá historie skupiny pro zpětné nahrání novému členovi.</summary>
    public List<Message> GetAllGroupPosts(string groupId, int limit)
    {
        lock (_sync)
        {
            string sql = "SELECT * FROM messages WHERE is_group=1 AND group_id=$gid " +
                "ORDER BY timestamp ASC, id ASC LIMIT " +
                Clamp(limit, 5000).ToString(CultureInfo.InvariantCulture);
            return QueryList(sql, ReadMessage, ("$gid", groupId));
        }
    }

    public void UpdateMessageState(string id, int state)
    {
        lock (_sync)
        {
            MarkWrite();
            ExecNonQuery("UPDATE messages SET state=$state WHERE id=$id", null,
                ("$state", state), ("$id", id));
        }
    }

    public void UpdateMessageText(string id, string? text)
    {
        lock (_sync)
        {
            MarkWrite();
            ExecNonQuery("UPDATE messages SET text=$text WHERE id=$id", null,
                ("$text", text), ("$id", id));
        }
    }

    public void UpdateAttachmentPath(string id, string? path)
    {
        lock (_sync)
        {
            MarkWrite();
            ExecNonQuery("UPDATE messages SET attachment_path=$path WHERE id=$id", null,
                ("$path", path), ("$id", id));
        }
    }

    public List<Message> GetMissingDirectAttachments(string peerId, int limit)
    {
        lock (_sync)
        {
            string sql = "SELECT * FROM messages WHERE is_group=0 AND peer_id=$pid AND incoming=1 " +
                "AND attachment_id IS NOT NULL AND attachment_id<>'' " +
                "AND (attachment_path IS NULL OR attachment_path='') " +
                "ORDER BY timestamp DESC LIMIT " +
                Clamp(limit, 100).ToString(CultureInfo.InvariantCulture);
            return QueryList(sql, ReadMessage, ("$pid", peerId));
        }
    }

    public List<Message> GetMissingGroupAttachments(string groupId, int limit)
    {
        lock (_sync)
        {
            string sql = "SELECT * FROM messages WHERE is_group=1 AND group_id=$gid " +
                "AND attachment_id IS NOT NULL AND attachment_id<>'' " +
                "AND (attachment_path IS NULL OR attachment_path='') " +
                "ORDER BY timestamp DESC LIMIT " +
                Clamp(limit, 100).ToString(CultureInfo.InvariantCulture);
            return QueryList(sql, ReadMessage, ("$gid", groupId));
        }
    }

    public void MarkConversationRead(bool group, string convId)
    {
        lock (_sync)
        {
            MarkWrite();
            string col = group ? "group_id" : "peer_id";
            ExecNonQuery("UPDATE messages SET unread=0 WHERE " + col + "=$conv", null,
                ("$conv", convId));
            ExecNonQuery("UPDATE " + (group ? "groups" : "contacts") + " SET unread=0 WHERE " +
                (group ? "id" : "peer_id") + "=$conv", null, ("$conv", convId));
        }
    }

    /// <summary>Trvale označí zprávu jako smazanou, aby ji opožděný přenos nevrátil.</summary>
    public void MarkMessageDeleted(string id, bool group, string? convId)
    {
        MarkMessageDeleted(id, group, convId, null, false);
    }

    /// <param name="local">smazáno jen tady – nerozesílá se ostatním zařízením</param>
    public void MarkMessageDeleted(string id, bool group, string? convId,
        long? ts, bool local)
    {
        lock (_sync)
        {
            MarkWrite();
            ExecNonQuery(
                "INSERT OR IGNORE INTO deleted_messages(id,is_group,conv_id,at,ts,local) " +
                "VALUES($id,$ig,$conv,$at,$ts,$local)",
                null,
                ("$id", id), ("$ig", group ? 1 : 0), ("$conv", convId),
                ("$at", NowMillis()), ("$ts", ts), ("$local", local ? 1 : 0));
        }
    }

    /// <summary>Smazané zprávy za posledních 30 dní pro dorovnání u ostatních zařízení.</summary>
    public List<DeletedRef> GetDeletedRefs(int limit)
    {
        lock (_sync)
        {
            long since = NowMillis() - DELETED_TTL_MS;
            string sql = "SELECT id, is_group, conv_id FROM deleted_messages " +
                "WHERE local=0 AND at>=$since ORDER BY at DESC LIMIT " +
                Clamp(limit, 1000).ToString(CultureInfo.InvariantCulture);
            return QueryList(sql,
                r => new DeletedRef(GetStr(r, 0), GetInt(r, 1) == 1, GetStrOrNull(r, 2)),
                ("$since", since));
        }
    }

    public bool IsMessageDeleted(string id)
    {
        lock (_sync)
        {
            using SqliteCommand cmd = NewCommand(
                "SELECT id FROM deleted_messages WHERE id=$id", null, ("$id", id));
            using SqliteDataReader r = cmd.ExecuteReader();
            return r.Read();
        }
    }

    public void DeleteMessage(string id)
    {
        DeleteMessage(id, false);
    }

    /// <param name="local">smazat jen na tomto zařízení (náhrobek se nerozesílá)</param>
    public void DeleteMessage(string id, bool local)
    {
        lock (_sync)
        {
            MarkWrite();
            Message? m = GetMessage(id);
            if (m == null) return;
            MarkMessageDeleted(id, m.Group, m.Group ? m.GroupId : m.PeerId, m.Timestamp, local);
            ExecNonQuery("DELETE FROM post_receipts WHERE message_id=$id", null, ("$id", id));
            // Štítky zůstávají v tag_state: zpráva může být dál na jiném zařízení.
            ExecNonQuery("DELETE FROM messages WHERE id=$id", null, ("$id", id));

            string col = m.Group ? "group_id" : "peer_id";
            string? conv = m.Group ? m.GroupId : (m.Incoming ? m.AuthorId : m.PeerId);
            if (conv != null)
            {
                Message? last = null;
                using (SqliteCommand cmd = NewCommand(
                    "SELECT * FROM messages WHERE " + col + "=$conv " +
                    "ORDER BY timestamp DESC, id DESC LIMIT 1",
                    null, ("$conv", conv)))
                using (SqliteDataReader r = cmd.ExecuteReader())
                {
                    if (r.Read()) last = ReadMessage(r);
                }
                string lastMsg = last == null ? "" : Preview(last);
                long lastTs = last == null ? 0 : last.Timestamp;
                ExecNonQuery(
                    "UPDATE " + (m.Group ? "groups" : "contacts") + " SET last_msg=$last, " +
                    "last_msg_time=$ts WHERE " + (m.Group ? "id" : "peer_id") + "=$conv",
                    null, ("$last", lastMsg), ("$ts", lastTs), ("$conv", conv));
            }
        }
    }

    /// <summary>
    /// Smaže všechny zprávy konverzace jen na tomto zařízení. Náhrobky brání
    /// tomu, aby se zprávy vrátily synchronizací, a nerozesílají se.
    /// </summary>
    /// <returns>ID příloh smazaných zpráv (soubory maže volající)</returns>
    public List<string> ClearConversation(bool group, string? convId)
    {
        lock (_sync)
        {
            var attachments = new List<string>();
            if (convId == null) return attachments;
            MarkWrite();
            string whereBase = group ? "is_group=1 AND group_id=" : "is_group=0 AND peer_id=";
            using SqliteTransaction tx = _conn.BeginTransaction();
            using (SqliteCommand cmd = NewCommand(
                "SELECT attachment_id FROM messages WHERE " + whereBase + "$s " +
                "AND attachment_id IS NOT NULL",
                tx, ("$s", convId)))
            using (SqliteDataReader r = cmd.ExecuteReader())
            {
                while (r.Read())
                {
                    if (!r.IsDBNull(0)) attachments.Add(r.GetString(0));
                }
            }
            ExecNonQuery(
                "INSERT OR IGNORE INTO deleted_messages(id, is_group, conv_id, at, ts, local) " +
                "SELECT id, " + (group ? "1" : "0") + ", $c, $at, timestamp, 1 " +
                "FROM messages WHERE " + whereBase + "$w",
                tx, ("$c", convId), ("$at", NowMillis()), ("$w", convId));
            string sub = "message_id IN (SELECT id FROM messages WHERE " + whereBase + "$s)";
            ExecNonQuery("DELETE FROM post_receipts WHERE " + sub, tx, ("$s", convId));
            ExecNonQuery("DELETE FROM messages WHERE " + whereBase + "$d", tx, ("$d", convId));
            ExecNonQuery(
                "UPDATE " + (group ? "groups" : "contacts") +
                " SET last_msg='', last_msg_time=0, unread=0 WHERE " +
                (group ? "id" : "peer_id") + "=$u",
                tx, ("$u", convId));
            tx.Commit();
            return attachments;
        }
    }

    // ---------------- potvrzení skupinových příspěvků ----------------

    public void AddPostReceipt(string messageId, string peerId)
    {
        lock (_sync)
        {
            MarkWrite();
            ExecNonQuery(
                "INSERT OR IGNORE INTO post_receipts(message_id,peer_id,at) VALUES($mid,$pid,$at)",
                null, ("$mid", messageId), ("$pid", peerId), ("$at", NowMillis()));
        }
    }

    /// <summary>Potvrdil už tento člen skupinový příspěvek?</summary>
    public bool HasPostReceipt(string messageId, string peerId)
    {
        lock (_sync)
        {
            using SqliteCommand cmd = NewCommand(
                "SELECT 1 FROM post_receipts WHERE message_id=$mid AND peer_id=$pid LIMIT 1",
                null, ("$mid", messageId), ("$pid", peerId));
            using SqliteDataReader r = cmd.ExecuteReader();
            return r.Read();
        }
    }

    public int CountPostReceipts(string messageId)
    {
        lock (_sync)
        {
            return AsInt(Scalar("SELECT COUNT(*) FROM post_receipts WHERE message_id=$mid",
                null, ("$mid", messageId)));
        }
    }

    // ---------------- štítky a hledání ve fórech ----------------

    /// <summary>Všechny štítky napříč skupinami (pro globální filtr).</summary>
    public List<string> GetAllGroupTags()
    {
        lock (_sync)
        {
            var set = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            using SqliteCommand cmd = NewCommand(
                "SELECT DISTINCT t.tag FROM tags t JOIN messages m ON m.id=t.message_id " +
                "WHERE m.is_group=1", null);
            using SqliteDataReader r = cmd.ExecuteReader();
            while (r.Read()) set.Add(GetStr(r, 0));
            return new List<string>(set);
        }
    }

    // ---------------- okno štítků (0.9.32) ----------------

    public const int MaxTags = 20;
    /// <summary>Štítky poznámek (společné všem sešitům).</summary>
    public const string NoteTagScope = "n";
    /// <summary>Zprávy všech skupin a poznámky.</summary>
    public const string AllTagScope = "a";

    /// <summary>Štítky zpráv jednoho chatu.</summary>
    public static string TagScope(bool group, string convId) => (group ? "g:" : "p:") + convId;

    /// <summary>Poznámky a zprávy jednoho sešitu.</summary>
    public static string NotebookTagScope(string notebookId) => "s:" + notebookId;

    /// <summary>Štítky záznamů jedné kolekce doplňku (0.9.37); ids jsou klíče záznamů.</summary>
    public static string PluginTagScope(string spaceId, string pluginId, string collection) => $"d:{spaceId}/{pluginId}/{collection}/";

    private static bool PluginScope(string scope) => scope.StartsWith("d:", StringComparison.Ordinal);

    /// <summary>
    /// Platné štítky záznamů doplňků s platnou podobou názvu, jen u záznamů, které tu opravdu jsou.
    /// Smazaný záznam se tak v počtech neobjeví a po obnovení má štítky zpět.
    /// </summary>
    private const string PluginTagRows = " FROM tag_state s LEFT JOIN tag_state n ON n.kind='t' AND n.deleted=0 AND n.key=s.key " +
        "JOIN plugin_data p ON p.deleted=0 AND p.space_id=substr(s.id,1,32) " +
        "AND p.plugin_id=substr(s.id,34,instr(substr(s.id,34),'/')-1) " +
        "AND p.pos=substr(s.id,34+instr(substr(s.id,34),'/')) WHERE s.kind='d' AND s.deleted=0 " +
        "AND p.space_id NOT IN (SELECT space_id FROM plugin_merged)";
    /// <summary>'0' je v ASCII hned za '/': rozsah pokryje právě jednu kolekci.</summary>
    private const string InScope = " AND s.id>$from AND s.id<$to";

    private static (string, object?)[] PluginRange(string scope) => new (string, object?)[] { ("$from", scope[2..]), ("$to", scope[2..^1] + "0") };

    /// <summary>Štítky všech záznamů kolekce najednou: klíč záznamu → štítky podle abecedy.</summary>
    public Dictionary<string, List<string>> GetPluginTags(string scope)
    {
        lock (_sync)
            return QueryList("SELECT s.id, IFNULL(n.tag, s.tag)" + PluginTagRows + InScope,
                    r => (Key: GetStr(r, 0)[(scope.Length - 2)..], Tag: GetStr(r, 1)), PluginRange(scope))
                .GroupBy(x => x.Key, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => TagList.Sorted(g.Select(x => x.Tag)), StringComparer.Ordinal);
    }

    /// <summary>Převezme štítky, které si doplněk vedl sám (TagSync.Adopt); names = i založené a nepoužité.</summary>
    public void AdoptPluginTags(string scope, IReadOnlyDictionary<string, List<string>> tags, IEnumerable<string> names) => TagChange((s, at, changed) =>
    {
        foreach ((string key, List<string> l) in tags)
            foreach (string name in l.Select(TagList.Clean).OfType<string>())
                TagSync.Adopt(s, TagSync.Plugin, scope[2..] + key, name, at, changed);
        foreach (string name in names.Select(TagList.Clean).OfType<string>())
            if (s.Get(TagSync.Pos(TagSync.Name, "", TagSync.Key(name))) == null) TagSync.EnsureName(s, name, TagSync.Legacy, changed);
    });

    private static bool ScopeNotes(string scope) => scope is NoteTagScope or AllTagScope || scope.StartsWith("s:", StringComparison.Ordinal);

    private static string NoteWhere(string scope) => scope.StartsWith("s:", StringComparison.Ordinal) ? "n.notebook_id=$conv" : "1=1";

    private static string MessageWhere(string scope) => scope == AllTagScope ? "m.is_group=1"
        : scope.StartsWith("p:", StringComparison.Ordinal) ? "m.is_group=0 AND m.peer_id=$conv" : "m.is_group=1 AND m.group_id=$conv";

    private static (string, object?) ConvArg(string scope) => ("$conv", scope.Length > 2 ? scope[2..] : "");

    /// <summary>Společný seznam štítků celé aplikace s počtem zpráv nebo poznámek v rozsahu; podle abecedy.</summary>
    public List<TagList.Entry> TagEntries(string scope)
    {
        lock (_sync)
        {
            var raw = new List<TagList.Entry>();
            if (PluginScope(scope))
                raw.AddRange(QueryList("SELECT IFNULL(n.tag, s.tag), COUNT(*)" + PluginTagRows + InScope + " GROUP BY s.key",
                    r => new TagList.Entry(GetStr(r, 0), GetInt(r, 1)), PluginRange(scope)));
            else if (scope != NoteTagScope)
                raw.AddRange(QueryList("SELECT t.tag, COUNT(*) FROM tags t JOIN messages m ON m.id=t.message_id WHERE " +
                    MessageWhere(scope) + " GROUP BY t.tag", r => new TagList.Entry(GetStr(r, 0), GetInt(r, 1)), ConvArg(scope)));
            if (ScopeNotes(scope))
                raw.AddRange(QueryList("SELECT t.tag, COUNT(*) FROM note_tags t JOIN notes n ON n.id=t.note_id WHERE n.deleted=0 AND " +
                    NoteWhere(scope) + " GROUP BY t.tag", r => new TagList.Entry(GetStr(r, 0), GetInt(r, 1)), ConvArg(scope)));
            raw.AddRange(QueryList("SELECT tag FROM tag_state WHERE kind='t' AND deleted=0", r => new TagList.Entry(GetStr(r, 0), 0)));
            return TagList.Merge(raw);
        }
    }

    /// <summary>Počet zpráv nebo poznámek bez jediného štítku.</summary>
    public int CountUntagged(string scope)
    {
        lock (_sync)
        {
            if (PluginScope(scope))
            {
                string[] id = scope[2..].Split('/');
                return AsInt(Scalar("SELECT COUNT(*) FROM plugin_data WHERE space_id=$space AND plugin_id=$plugin AND pos>$from AND pos<$to AND deleted=0",
                    null, ("$space", id[0]), ("$plugin", id[1]), ("$from", id[2] + "/"), ("$to", id[2] + "0"))) - GetPluginTags(scope).Count;
            }
            int n = 0;
            if (scope != NoteTagScope)
                n += AsInt(Scalar("SELECT COUNT(*) FROM messages m WHERE " + MessageWhere(scope) +
                    " AND m.id NOT IN (SELECT message_id FROM tags)", null, ConvArg(scope)));
            if (ScopeNotes(scope))
                n += AsInt(Scalar("SELECT COUNT(*) FROM notes n WHERE n.deleted=0 AND " + NoteWhere(scope) +
                    " AND n.id NOT IN (SELECT note_id FROM note_tags)", null, ConvArg(scope)));
            return n;
        }
    }

    /// <summary>Kolik zpráv, poznámek a záznamů doplňků štítek má v celé aplikaci.</summary>
    public (int Messages, int Notes, int Plugins) TagUse(string name)
    {
        lock (_sync)
        {
            int Count(string sql) => QueryList(sql, r => (Tag: GetStr(r, 0), N: GetInt(r, 1)))
                .Where(x => TagList.Same(x.Tag, name)).Sum(x => x.N);
            return (Count("SELECT t.tag, COUNT(*) FROM tags t JOIN messages m ON m.id=t.message_id GROUP BY t.tag"),
                Count("SELECT t.tag, COUNT(*) FROM note_tags t JOIN notes n ON n.id=t.note_id WHERE n.deleted=0 GROUP BY t.tag"),
                Count("SELECT IFNULL(n.tag, s.tag), COUNT(*)" + PluginTagRows + " GROUP BY s.key"));
        }
    }

    public void AddTagName(string name) => TagChange((s, at, changed) => TagSync.EnsureName(s, name, at, changed));

    /// <summary>Zapne nebo vypne štítek u zpráv (poznámek, záznamů doplňku); false = někde už je štítků nejvyšší počet.</summary>
    public bool SetTag(string scope, IEnumerable<string> ids, string name, bool on)
    {
        bool notes = scope == NoteTagScope, plugin = PluginScope(scope), all = true;
        Dictionary<string, List<string>>? map = plugin ? GetPluginTags(scope) : null;
        TagChange((s, at, changed) =>
        {
            foreach (string id in ids)
            {
                List<string> has = map == null ? s.Shown(notes, id) : map.GetValueOrDefault(id) ?? new();
                if (TagList.Has(has, name) == on) continue;
                if (on && has.Count >= MaxTags) all = false;
                else TagSync.Set(s, plugin ? TagSync.Plugin : notes ? TagSync.Note : TagSync.Message, plugin ? scope[2..] + id : id, name, on, at, changed);
            }
        });
        return all;
    }

    /// <summary>Přejmenuje štítek v celé aplikaci (existující cíl = sloučení); to = null ho smaže.</summary>
    public void ReplaceTag(string name, string? to) => TagChange((s, at, changed) => TagSync.Replace(s, name, to, at, changed));

    // ---------------- stav štítků a synchronizace (0.9.33) ----------------

    /// <summary>Místní změny štítků k rozeslání.</summary>
    public event Action<List<TagSync.Row>>? TagsChanged;

    /// <summary>Jediné místo, kudy se štítky na tomto zařízení mění.</summary>
    private void TagChange(Action<TagStore, long, List<TagSync.Row>> work)
    {
        var changed = new List<TagSync.Row>();
        lock (_sync)
        {
            MarkWrite();
            using SqliteTransaction tx = _conn.BeginTransaction();
            long last = AsLong(Scalar("SELECT IFNULL(MAX(updated),0) FROM tag_state", tx));
            work(new TagStore(this, tx), Math.Max(NowMillis(), last + 1), changed);
            tx.Commit();
        }
        if (changed.Count > 0) TagsChanged?.Invoke(changed);
    }

    /// <summary>Přijaté změny; vrátí, co se tím u nás změnilo (i odvozené).</summary>
    public List<TagSync.Row> ApplyTags(IEnumerable<TagSync.Row> rows)
    {
        var changed = new List<TagSync.Row>();
        long now = NowMillis();
        lock (_sync)
        {
            MarkWrite();
            using SqliteTransaction tx = _conn.BeginTransaction();
            var s = new TagStore(this, tx);
            foreach (TagSync.Row r in rows)
                if (TagSync.Valid(r, now)) TagSync.Apply(s, r, changed);
            tx.Commit();
        }
        return changed;
    }

    /// <summary>Součty otisků po přihrádkách; plugins = i štítky doplňků (protějšek od 0.9.37).</summary>
    public long[] TagSums(bool plugins = true)
    {
        lock (_sync)
        {
            var sums = new long[TagSync.Buckets];
            foreach ((string b, long h) in QueryList("SELECT substr(pos,1,2), hash FROM tag_state" + (plugins ? "" : " WHERE kind<>'d'"), r => (GetStr(r, 0), GetLong(r, 1))))
                sums[TagSync.BucketOf(b)] ^= h;
            return sums;
        }
    }

    public List<TagSync.Known> TagKnown(int bucket, bool plugins = true)
    {
        lock (_sync)
        {
            string p = bucket.ToString("x2", CultureInfo.InvariantCulture);
            return QueryList("SELECT pos, updated, hash FROM tag_state WHERE pos>=$a AND pos<$b" + (plugins ? "" : " AND kind<>'d'") + " ORDER BY pos",
                r => new TagSync.Known(GetStr(r, 0), GetLong(r, 1), GetLong(r, 2)), ("$a", p), ("$b", p + "~"));
        }
    }

    public List<TagSync.Row> TagRows(IEnumerable<string> positions)
    {
        lock (_sync)
        {
            var s = new TagStore(this, null);
            return positions.Select(s.Get).OfType<TagSync.Row>().ToList();
        }
    }

    private long TagRevision() => AsLong(Scalar("SELECT COUNT(*) + IFNULL(SUM(updated),0) FROM tag_state", null));

    private sealed class TagStore : TagSync.IStore
    {
        private readonly Db _db;
        private readonly SqliteTransaction? _tx;

        public TagStore(Db db, SqliteTransaction? tx)
        {
            _db = db;
            _tx = tx;
        }

        private List<TagSync.Row> Rows(string where, string arg)
        {
            using SqliteCommand cmd = _db.NewCommand(
                "SELECT kind, id, tag, renamed, updated, deleted FROM tag_state WHERE " + where, _tx, ("$a", arg));
            return ReadList(cmd, r => new TagSync.Row(GetStr(r, 0)[0], GetStr(r, 1), GetStr(r, 2), GetStr(r, 3),
                GetLong(r, 4), GetInt(r, 5) != 0));
        }

        public TagSync.Row? Get(string pos) => Rows("pos=$a", pos).FirstOrDefault();

        public List<TagSync.Row> Assigned(string key) => Rows("key=$a AND deleted=0 AND kind<>'t'", key);

        public List<string> Shown(bool notes, string id)
        {
            using SqliteCommand cmd = _db.NewCommand(notes ? "SELECT tag FROM note_tags WHERE note_id=$id"
                : "SELECT tag FROM tags WHERE message_id=$id", _tx, ("$id", id));
            return ReadList(cmd, r => GetStr(r, 0));
        }

        public void Put(TagSync.Row r)
        {
            string pos = r.Pos();
            TagSync.Row? old = r.Kind == TagSync.Name ? Get(pos) : null;
            _db.ExecNonQuery("INSERT OR REPLACE INTO tag_state(pos,kind,id,key,tag,renamed,updated,deleted,hash) " +
                "VALUES($pos,$kind,$id,$key,$tag,$to,$updated,$deleted,$hash)", _tx,
                ("$pos", pos), ("$kind", r.Kind.ToString()), ("$id", r.Id), ("$key", r.Key), ("$tag", r.Tag), ("$to", r.To),
                ("$updated", r.Updated), ("$deleted", r.Deleted ? 1 : 0), ("$hash", r.Hash()));
            if (r.Kind != TagSync.Name)
            {
                TagSync.Row? name = r.Deleted ? null : Get(TagSync.Pos(TagSync.Name, "", r.Key));
                Show(r, name is { Deleted: false } ? name.Tag : r.Tag);
            }
            else if (!r.Deleted && (old == null || old.Deleted || old.Tag != r.Tag))
            {
                foreach (TagSync.Row x in Assigned(r.Key)) Show(x, r.Tag);
            }
        }

        /// <summary>Promítne přiřazení do tabulky, ze které čtou obrazovky.</summary>
        private void Show(TagSync.Row r, string text)
        {
            if (r.Kind == TagSync.Plugin) return; // čtou se rovnou ze stavu (GetPluginTags)
            bool note = r.Kind == TagSync.Note;
            foreach (string t in Shown(note, r.Id).Where(t => TagSync.Key(t) == r.Key))
                _db.ExecNonQuery(note ? "DELETE FROM note_tags WHERE note_id=$id AND tag=$tag"
                    : "DELETE FROM tags WHERE message_id=$id AND tag=$tag", _tx, ("$id", r.Id), ("$tag", t));
            if (r.Deleted) return;
            _db.ExecNonQuery(note ? "INSERT OR IGNORE INTO note_tags(note_id,tag) VALUES($id,$tag)"
                : "INSERT OR IGNORE INTO tags(message_id,tag) VALUES($id,$tag)", _tx, ("$id", r.Id), ("$tag", text));
        }
    }

    // ---------------- moje zařízení ----------------

    /// <summary>0 = ještě se neptalo, 1 = moje, 2 = ne.</summary>
    public int MyDevice(string peerId)
    {
        lock (_sync) return AsInt(Scalar("SELECT mine FROM my_devices WHERE peer_id=$id", null, ("$id", peerId)));
    }

    /// <summary>Označilo druhé zařízení toto za své?</summary>
    public bool MarkedByPeer(string peerId)
    {
        lock (_sync) return AsInt(Scalar("SELECT theirs FROM my_devices WHERE peer_id=$id", null, ("$id", peerId))) == 1;
    }

    public void SetMyDevice(string peerId, bool mine) => SetDeviceFlag(peerId, "mine", mine ? 1 : 2);

    public void SetMarkedByPeer(string peerId, bool on)
    {
        if (MarkedByPeer(peerId) != on) SetDeviceFlag(peerId, "theirs", on ? 1 : 0);
    }

    private void SetDeviceFlag(string peerId, string column, int value)
    {
        lock (_sync)
        {
            MarkWrite();
            ExecNonQuery("INSERT OR IGNORE INTO my_devices(peer_id) VALUES($id)", null, ("$id", peerId));
            ExecNonQuery("UPDATE my_devices SET since=CASE WHEN $v=1 AND " + column + "<>1 THEN $now ELSE since END, " + column + "=$v WHERE peer_id=$id",
                null, ("$v", value), ("$now", NowMillis()), ("$id", peerId));
        }
    }

    /// <summary>Zařízení označená oboustranně jako moje a odkdy (0 = od doby před 0.9.45).</summary>
    public Dictionary<string, long> MyDevicesSince()
    {
        lock (_sync)
            return QueryList("SELECT peer_id, since FROM my_devices WHERE mine=1 AND theirs=1", r => (GetStr(r, 0), r.GetInt64(1)))
                .ToDictionary(x => x.Item1, x => x.Item2, StringComparer.Ordinal);
    }

    // ---------------- sady zařízení (0.9.45) ----------------

    public List<DeviceSets.Row> DeviceSetRows()
    {
        lock (_sync)
            return QueryList("SELECT kind, set_id, id, name, updated, deleted FROM device_sets ORDER BY pos",
                r => new DeviceSets.Row(GetStr(r, 0)[0], GetStr(r, 1), GetStr(r, 2), GetStr(r, 3), r.GetInt64(4), r.GetInt64(5) != 0));
    }

    /// <summary>Zapíše platné novější řádky a vrátí ty, které něco změnily.</summary>
    public List<DeviceSets.Row> PutDeviceSetRows(IEnumerable<DeviceSets.Row> rows)
    {
        lock (_sync)
        {
            MarkWrite();
            Dictionary<string, DeviceSets.Row> old = DeviceSetRows().ToDictionary(r => r.Pos(), StringComparer.Ordinal);
            var changed = new List<DeviceSets.Row>();
            using SqliteTransaction tx = _conn.BeginTransaction();
            foreach (DeviceSets.Row r in rows)
            {
                if (!DeviceSets.Valid(r, NowMillis()) || old.TryGetValue(r.Pos(), out DeviceSets.Row? o) && DeviceSets.Compare(r, o) <= 0) continue;
                ExecNonQuery("INSERT OR REPLACE INTO device_sets(pos,kind,set_id,id,name,updated,deleted) VALUES($p,$k,$s,$i,$n,$u,$d)", tx,
                    ("$p", r.Pos()), ("$k", r.Kind.ToString()), ("$s", r.SetId), ("$i", r.Id), ("$n", r.Name), ("$u", r.Updated), ("$d", r.Deleted ? 1 : 0));
                old[r.Pos()] = r;
                changed.Add(r);
            }
            tx.Commit();
            return changed;
        }
    }

    // ---------------- sestavy sad (0.9.55) ----------------

    public List<string> RosterSets()
    {
        lock (_sync) return QueryList("SELECT DISTINCT set_id FROM set_roster ORDER BY set_id", r => GetStr(r, 0));
    }

    public List<SetRoster.Item> RosterItems(string set)
    {
        lock (_sync)
            return QueryList("SELECT body, sig FROM set_roster WHERE set_id=$s ORDER BY pos",
                r => SetRoster.DecodeItem((byte[])r.GetValue(0), (byte[])r.GetValue(1)), ("$s", set));
    }

    public void ReplaceRosterItems(string set, IEnumerable<SetRoster.Item> items)
    {
        lock (_sync)
        {
            MarkWrite();
            using SqliteTransaction tx = _conn.BeginTransaction();
            ExecNonQuery("DELETE FROM set_roster WHERE set_id=$s", tx, ("$s", set));
            foreach (SetRoster.Item i in items)
                ExecNonQuery("INSERT OR REPLACE INTO set_roster(pos,set_id,body,sig) VALUES($p,$s,$b,$g)", tx, ("$p", i.Pos()), ("$s", set), ("$b", i.Body), ("$g", i.Sig));
            tx.Commit();
        }
    }

    /// <summary>true jen poprvé, kdy má klíč tuto hodnotu.</summary>
    public bool NoteOnce(string key, string value)
    {
        lock (_sync)
        {
            if (QueryList("SELECT value FROM noted WHERE key=$k", r => GetStr(r, 0), ("$k", key)).FirstOrDefault() == value) return false;
            MarkWrite();
            ExecNonQuery("INSERT OR REPLACE INTO noted(key,value) VALUES($k,$v)", null, ("$k", key), ("$v", value));
            return true;
        }
    }

    /// <summary>Přidaná zařízení, u kterých uživatel ještě neřekl, jestli jsou jeho.</summary>
    public List<Contact> UndecidedDevices()
    {
        lock (_sync) return GetContacts().Where(c => MyDevice(c.Id) == 0).ToList();
    }

    private static List<string>? OneTag(string? tag) =>
        tag == null || JavaTrim(tag).Length == 0 ? null : new List<string> { JavaTrim(tag) };

    public void SetTags(string messageId, List<string>? tags) => SetAll(TagSync.Message, messageId, tags);

    /// <summary>Nastaví zprávě nebo poznámce přesně tyto štítky.</summary>
    private void SetAll(char kind, string id, List<string>? tags)
    {
        List<string> want = CleanTags(tags);
        TagChange((s, at, changed) =>
        {
            foreach (string t in s.Shown(kind == TagSync.Note, id).Where(t => !TagList.Has(want, t)))
                TagSync.Set(s, kind, id, t, false, at, changed);
            foreach (string t in want) TagSync.Set(s, kind, id, t, true, at, changed);
        });
    }

    private static List<string> CleanTags(List<string>? tags) => (tags ?? new()).Select(t => CleanTag(t)).OfType<string>()
        .Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxTags).ToList();

    /// <summary>Přidá štítky k více zprávám najednou (bez smazání existujících).</summary>
    public void AddTagsToMessages(List<string>? messageIds, List<string>? tags)
    {
        List<string> clean = CleanTags(tags);
        if (messageIds == null || clean.Count == 0) return;
        TagChange((s, at, changed) =>
        {
            foreach (string id in messageIds.Where(id => id != null))
            {
                List<string> has = s.Shown(false, id);
                foreach (string t in clean.Where(t => !TagList.Has(has, t)).Take(Math.Max(0, MaxTags - has.Count)))
                    TagSync.Set(s, TagSync.Message, id, t, true, at, changed);
            }
        });
    }

    public List<string> GetTags(string messageId)
    {
        lock (_sync)
        {
            return QueryList(
                "SELECT tag FROM tags WHERE message_id=$id ORDER BY tag COLLATE NOCASE ASC",
                r => GetStr(r, 0), ("$id", messageId));
        }
    }

    /// <summary>Všechny štítky zpráv jednoho chatu – skupiny i přímého.</summary>
    public List<string> GetConversationTags(bool group, string convId)
    {
        lock (_sync)
        {
            var set = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            string sql = "SELECT DISTINCT t.tag FROM tags t JOIN messages m ON m.id=t.message_id " +
                "WHERE m.is_group=$ig AND m." + (group ? "group_id" : "peer_id") + "=$conv";
            using SqliteCommand cmd = NewCommand(sql, null,
                ("$ig", group ? 1 : 0), ("$conv", convId));
            using SqliteDataReader r = cmd.ExecuteReader();
            while (r.Read()) set.Add(GetStr(r, 0));
            return new List<string>(set);
        }
    }

    /// <summary>Všechny štítky zpráv jedné skupiny (pro dialog a filtr).</summary>
    public List<string> GetGroupTags(string groupId)
    {
        return GetConversationTags(true, groupId);
    }

    /// <summary>Štítky jednoho chatu s počtem zpráv, seřazené abecedně.</summary>
    public Dictionary<string, int> GetConversationTagCounts(bool group, string convId)
    {
        lock (_sync)
        {
            var result = new Dictionary<string, int>();
            string sql = "SELECT t.tag, COUNT(*) FROM tags t JOIN messages m ON m.id=t.message_id " +
                "WHERE m.is_group=$ig AND m." + (group ? "group_id" : "peer_id") + "=$conv " +
                "GROUP BY t.tag COLLATE NOCASE ORDER BY t.tag COLLATE NOCASE ASC";
            using SqliteCommand cmd = NewCommand(sql, null,
                ("$ig", group ? 1 : 0), ("$conv", convId));
            using SqliteDataReader r = cmd.ExecuteReader();
            while (r.Read()) result[GetStr(r, 0)] = GetInt(r, 1);
            return result;
        }
    }

    /// <summary>
    /// Štítky jen pro dané zprávy (okno chatu). Po dávkách 400 – starší SQLite
    /// má limit 999 proměnných v dotazu.
    /// </summary>
    public Dictionary<string, List<string>> GetTagsForMessages(List<string>? ids)
    {
        lock (_sync)
        {
            var result = new Dictionary<string, List<string>>();
            if (ids == null || ids.Count == 0) return result;
            for (int from = 0; from < ids.Count; from += 400)
            {
                int to = Math.Min(ids.Count, from + 400);
                List<string> part = ids.GetRange(from, to - from);
                var q = new StringBuilder("SELECT message_id, tag FROM tags WHERE message_id IN (");
                var ps = new List<(string Name, object? Value)>();
                for (int i = 0; i < part.Count; i++)
                {
                    if (i > 0) q.Append(',');
                    string pn = "$p" + i.ToString(CultureInfo.InvariantCulture);
                    q.Append(pn);
                    ps.Add((pn, part[i]));
                }
                q.Append(") ORDER BY tag COLLATE NOCASE ASC");
                using SqliteCommand cmd = NewCommand(q.ToString(), null, ps.ToArray());
                using SqliteDataReader r = cmd.ExecuteReader();
                while (r.Read())
                {
                    string id = GetStr(r, 0);
                    if (!result.TryGetValue(id, out List<string>? list))
                    {
                        list = new List<string>();
                        result[id] = list;
                    }
                    list.Add(GetStr(r, 1));
                }
            }
            return result;
        }
    }

    /// <summary>Mapa messageId -> štítky pro všechny zprávy jednoho chatu.</summary>
    public Dictionary<string, List<string>> GetTagsForConversation(bool group, string convId)
    {
        lock (_sync)
        {
            var result = new Dictionary<string, List<string>>();
            string sql = "SELECT t.message_id, t.tag FROM tags t JOIN messages m ON m.id=t.message_id " +
                "WHERE m.is_group=$ig AND m." + (group ? "group_id" : "peer_id") + "=$conv " +
                "ORDER BY t.tag COLLATE NOCASE ASC";
            using SqliteCommand cmd = NewCommand(sql, null,
                ("$ig", group ? 1 : 0), ("$conv", convId));
            using SqliteDataReader r = cmd.ExecuteReader();
            while (r.Read())
            {
                string id = GetStr(r, 0);
                if (!result.TryGetValue(id, out List<string>? list))
                {
                    list = new List<string>();
                    result[id] = list;
                }
                list.Add(GetStr(r, 1));
            }
            return result;
        }
    }

    /// <summary>Mapa messageId -> štítky pro všechny zprávy skupiny.</summary>
    public Dictionary<string, List<string>> GetTagsForGroup(string groupId)
    {
        return GetTagsForConversation(true, groupId);
    }

    /// <summary>
    /// Fulltextové hledání v jednom chatu (skupina i přímá zpráva). Hledá v textu,
    /// jménu autora a štítcích. Diakritika a velikost písmen se ignorují.
    /// Prázdný dotaz + štítek = filtr štítku.
    /// </summary>
    public List<SearchResult> SearchConversationMessages(bool group, string convId,
        string? query, string? tag, int limit)
    {
        return SearchConversationMessages(group, convId, query, OneTag(tag), limit, null);
    }

    /// <param name="cancelled">hledání skončí, jakmile vrátí true (Java BooleanSupplier)</param>
    public List<SearchResult> SearchConversationMessages(bool group, string convId,
        string? query, List<string>? filter, int limit, Func<bool>? cancelled)
    {
        lock (_sync)
        {
            string? name;
            if (group)
            {
                Group? g = GetGroup(convId);
                if (g == null) return new List<SearchResult>();
                name = g.Name;
            }
            else
            {
                Contact? ct = GetContact(convId);
                if (ct == null) return new List<SearchResult>();
                name = ct.Name;
            }
            var result = new List<SearchResult>();
            string q = Normalized(query);
            string[] tokens = SplitSearchTokens(q);
            Dictionary<string, List<string>> allTags = GetTagsForConversation(group, convId);
            string sql = "SELECT * FROM messages WHERE is_group=$ig AND " +
                (group ? "group_id" : "peer_id") + "=$conv ORDER BY timestamp DESC, id DESC";
            using SqliteCommand cmd = NewCommand(sql, null,
                ("$ig", group ? 1 : 0), ("$conv", convId));
            using SqliteDataReader r = cmd.ExecuteReader();
            int seen = 0;
            while (r.Read() && result.Count < limit)
            {
                if (cancelled != null && (++seen & 255) == 0 && cancelled()) break;
                Message m = ReadMessage(r);
                allTags.TryGetValue(m.Id, out List<string>? tags);
                if (!TagList.Matches(tags, filter)) continue;
                if (!Matches(m, tags, tokens)) continue;
                result.Add(new SearchResult(m, name, tags ?? new List<string>()));
            }
            return result;
        }
    }

    /// <summary>Fulltextové hledání v jedné skupině.</summary>
    public List<SearchResult> SearchGroupMessages(string groupId, string? query,
        string? tag, int limit)
    {
        return SearchConversationMessages(true, groupId, query, tag, limit);
    }

    /// <summary>Hledání napříč všemi skupinami.</summary>
    public List<SearchResult> SearchAllGroupMessages(string? query, string? tag, int limit)
    {
        return SearchAllGroupMessages(query, OneTag(tag), limit, null);
    }

    public List<SearchResult> SearchAllGroupMessages(string? query, List<string>? filter, int limit,
        Func<bool>? cancelled)
    {
        lock (_sync)
        {
            var result = new List<SearchResult>();
            var allTags = new Dictionary<string, List<string>>();
            using (SqliteCommand tc = NewCommand(
                "SELECT t.message_id, t.tag FROM tags t JOIN messages m ON m.id=t.message_id " +
                "WHERE m.is_group=1 ORDER BY t.tag COLLATE NOCASE ASC", null))
            using (SqliteDataReader tr = tc.ExecuteReader())
            {
                while (tr.Read())
                {
                    string id = GetStr(tr, 0);
                    if (!allTags.TryGetValue(id, out List<string>? list))
                    {
                        list = new List<string>();
                        allTags[id] = list;
                    }
                    list.Add(GetStr(tr, 1));
                }
            }
            string q = Normalized(query);
            string[] tokens = SplitSearchTokens(q);
            string sql = "SELECT m.*, g.name AS gname FROM messages m " +
                "JOIN groups g ON g.id=m.group_id WHERE m.is_group=1 " +
                "ORDER BY m.timestamp DESC, m.id DESC";
            using SqliteCommand cmd = NewCommand(sql, null);
            using SqliteDataReader r = cmd.ExecuteReader();
            int seen = 0;
            while (r.Read() && result.Count < limit)
            {
                if (cancelled != null && (++seen & 255) == 0 && cancelled()) break;
                Message m = ReadMessage(r);
                allTags.TryGetValue(m.Id, out List<string>? tags);
                tags ??= new List<string>();
                if (!TagList.Matches(tags, filter)) continue;
                if (!Matches(m, tags, tokens)) continue;
                string? gname = GetStrOrNull(r, "gname");
                result.Add(new SearchResult(m, gname, tags));
            }
            return result;
        }
    }

    private static bool Matches(Message m, List<string>? tags, string[] tokens)
    {
        if (tokens.Length == 0) return true;
        var sb = new StringBuilder();
        sb.Append(m.Text ?? "").Append(' ').Append(m.AuthorName ?? "").Append(' ');
        if (tags != null)
        {
            foreach (string t in tags) sb.Append(t).Append(' ');
        }
        string hay = Normalized(sb.ToString());
        foreach (string t in tokens)
        {
            if (!hay.Contains(t, StringComparison.Ordinal)) return false;
        }
        return true;
    }

    // Java String.split("\\s+") dělí jen ASCII bílé znaky, ne všechny Unicode.
    private static readonly char[] SearchWhitespace =
        { ' ', '\t', '\n', '\x0B', '\f', '\r' };

    private static string[] SplitSearchTokens(string q)
    {
        if (q.Length == 0) return Array.Empty<string>();
        return q.Split(SearchWhitespace, StringSplitOptions.RemoveEmptyEntries);
    }

    public static string Normalized(string? s)
    {
        if (s == null) return "";
        string decomposed = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (char ch in decomposed)
        {
            UnicodeCategory cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat == UnicodeCategory.NonSpacingMark ||
                cat == UnicodeCategory.SpacingCombiningMark ||
                cat == UnicodeCategory.EnclosingMark)
            {
                continue;
            }
            sb.Append(ch);
        }
        return JavaTrim(sb.ToString().ToLowerInvariant());
    }

    private static string? CleanTag(string? s)
    {
        if (s == null) return null;
        s = JavaTrim(s).Replace('\n', ' ').Replace('\r', ' ');
        while (s.Contains("  ")) s = s.Replace("  ", " ");
        if (s.Length == 0) return null;
        if (s.Length > 64) s = JavaTrim(s.Substring(0, 64));
        return s.Length == 0 ? null : s;
    }

    public int CountMessages()
    {
        lock (_sync)
        {
            return AsInt(Scalar("SELECT COUNT(*) FROM messages", null));
        }
    }

    public void ClearAll()
    {
        lock (_sync)
        {
            MarkWrite();
            using SqliteTransaction tx = _conn.BeginTransaction();
            ExecNonQuery("DELETE FROM tags", tx);
            ExecNonQuery("DELETE FROM messages", tx);
            ExecNonQuery("DELETE FROM members", tx);
            ExecNonQuery("DELETE FROM groups", tx);
            ExecNonQuery("DELETE FROM contacts", tx);
            ExecNonQuery("DELETE FROM pending_requests", tx);
            ExecNonQuery("DELETE FROM pending_invites", tx);
            ExecNonQuery("DELETE FROM notes", tx);
            ExecNonQuery("DELETE FROM note_tags", tx);
            ExecNonQuery("DELETE FROM tag_state", tx);
            ExecNonQuery("DELETE FROM my_devices", tx);
            ExecNonQuery("DELETE FROM device_sets", tx);
            ExecNonQuery("DELETE FROM set_roster", tx);
            ExecNonQuery("DELETE FROM noted", tx);
            ExecNonQuery("DELETE FROM note_payloads", tx);
            ExecNonQuery("DELETE FROM plugin_data", tx);
            ExecNonQuery("DELETE FROM plugin_merged", tx);
            ExecNonQuery("DELETE FROM plugin_backup", tx);
            ExecNonQuery("DELETE FROM contact_meta", tx);
            tx.Commit();
            _merged = null;
        }
    }

    // ---------------- sešity a poznámky ----------------

    /// <summary>Uloží poznámku; při ifNewer=true se starší verze ignoruje (synchronizace).</summary>
    public bool PutNote(Note? n, bool ifNewer)
    {
        lock (_sync)
        {
            if (n == null || n.Id == null) return false;
            if (ifNewer)
            {
                Note? old = GetNote(n.Id);
                if (old != null && n.Updated <= old.Updated) return false;
            }
            MarkWrite();
            ExecNonQuery(
                "INSERT OR REPLACE INTO notes(" +
                "id,notebook_id,title,content,author_id,author_name,created,updated,deleted) " +
                "VALUES($id,$nb,$title,$content,$aid,$aname,$created,$updated,$deleted)",
                null,
                ("$id", n.Id), ("$nb", n.NotebookId),
                ("$title", n.Title ?? ""), ("$content", n.Content ?? ""),
                ("$aid", n.AuthorId), ("$aname", n.AuthorName),
                ("$created", n.Created > 0 ? n.Created : n.Updated),
                ("$updated", n.Updated), ("$deleted", n.Deleted ? 1 : 0));
            return true;
        }
    }

    public Note? GetNote(string id)
    {
        lock (_sync)
        {
            return QueryFirst("SELECT * FROM notes WHERE id=$id", ReadNote, ("$id", id));
        }
    }

    /// <summary>Poznámky pro seznam, volitelně filtr sešitu, textu a štítku.</summary>
    public List<Note> GetNotes(string? notebookId, string? query, List<string>? filter,
        bool alphabetical, int limit)
    {
        lock (_sync)
        {
            var sql = new StringBuilder("SELECT n.* FROM notes n WHERE n.deleted=0");
            var ps = new List<(string Name, object? Value)>();
            if (!string.IsNullOrEmpty(notebookId))
            {
                sql.Append(" AND n.notebook_id=$nb");
                ps.Add(("$nb", notebookId));
            }
            if (query != null && JavaTrim(query).Length > 0)
            {
                // % a _ jsou v LIKE zástupné znaky – hledání „_“ dřív našlo vše.
                sql.Append(" AND (n.title LIKE $q1 ESCAPE '\\' OR n.content LIKE $q2 ESCAPE '\\')");
                string q = "%" + JavaTrim(query)
                    .Replace("\\", "\\\\")
                    .Replace("%", "\\%")
                    .Replace("_", "\\_") + "%";
                ps.Add(("$q1", q));
                ps.Add(("$q2", q));
            }
            if (filter != null && filter.Contains(TagList.None))
            {
                sql.Append(" AND n.id NOT IN (SELECT note_id FROM note_tags)");
            }
            else if (filter is { Count: > 0 })
            {
                List<string> known = GetAllNoteTags();
                foreach (string f in filter)
                {
                    // SQLite bez ohledu na velikost porovná jen ASCII – varianty se vyberou tady.
                    var names = new List<string>();
                    foreach (string t in known.Where(t => t != f && TagList.Same(t, f)).Prepend(f))
                    {
                        string p = "$t" + ps.Count.ToString(CultureInfo.InvariantCulture);
                        names.Add(p);
                        ps.Add((p, t));
                    }
                    sql.Append(" AND n.id IN (SELECT note_id FROM note_tags WHERE tag IN (").Append(string.Join(',', names)).Append("))");
                }
            }
            sql.Append(alphabetical
                ? " ORDER BY n.title COLLATE NOCASE ASC, n.updated DESC"
                : " ORDER BY n.updated DESC");
            sql.Append(" LIMIT ").Append(Clamp(limit, 1000).ToString(CultureInfo.InvariantCulture));
            using SqliteCommand cmd = NewCommand(sql.ToString(), null, ps.ToArray());
            return ReadList(cmd, ReadNote);
        }
    }

    public List<Note> GetAllNotes(string? notebookId, int limit)
    {
        lock (_sync)
        {
            string sql = "SELECT * FROM notes WHERE notebook_id=$nb ORDER BY updated ASC LIMIT " +
                Clamp(limit, 1000).ToString(CultureInfo.InvariantCulture);
            return QueryList(sql, ReadNote, ("$nb", notebookId));
        }
    }

    public int CountNotes(string? notebookId)
    {
        lock (_sync)
        {
            if (notebookId == null)
                return AsInt(Scalar("SELECT COUNT(*) FROM notes WHERE deleted=0", null));
            return AsInt(Scalar(
                "SELECT COUNT(*) FROM notes WHERE deleted=0 AND notebook_id=$nb",
                null, ("$nb", notebookId)));
        }
    }

    public string NotesRevision()
    {
        lock (_sync)
        {
            return CachedRevision("notes", ComputeNotesRevision);
        }
    }

    private string ComputeNotesRevision()
    {
        var sb = new StringBuilder();
        using (SqliteCommand cmd = NewCommand(
            "SELECT COUNT(*), IFNULL(MAX(updated),0) FROM notes", null))
        using (SqliteDataReader r = cmd.ExecuteReader())
        {
            if (r.Read())
            {
                sb.Append(GetLong(r, 0).ToString(CultureInfo.InvariantCulture)).Append(':')
                    .Append(GetLong(r, 1).ToString(CultureInfo.InvariantCulture));
            }
        }
        using (SqliteCommand cmd = NewCommand(
            "SELECT COUNT(*), IFNULL(MAX(members_updated),0) FROM groups WHERE kind=1", null))
        using (SqliteDataReader r = cmd.ExecuteReader())
        {
            if (r.Read())
            {
                sb.Append('|')
                    .Append(GetLong(r, 0).ToString(CultureInfo.InvariantCulture)).Append(':')
                    .Append(GetLong(r, 1).ToString(CultureInfo.InvariantCulture));
            }
        }
        return sb.Append('|').Append(TagRevision().ToString(CultureInfo.InvariantCulture)).ToString();
    }

    public void SetNoteTags(string noteId, List<string>? tags) => SetAll(TagSync.Note, noteId, tags);

    public List<string> GetNoteTags(string noteId)
    {
        lock (_sync)
        {
            return QueryList(
                "SELECT tag FROM note_tags WHERE note_id=$id ORDER BY tag COLLATE NOCASE ASC",
                r => GetStr(r, 0), ("$id", noteId));
        }
    }

    public List<string> GetAllNoteTags()
    {
        lock (_sync)
        {
            return QueryList(
                "SELECT DISTINCT tag FROM note_tags ORDER BY tag COLLATE NOCASE ASC",
                r => GetStr(r, 0));
        }
    }

    public Dictionary<string, List<string>> GetNoteTagsFor(string? notebookId)
    {
        lock (_sync)
        {
            var result = new Dictionary<string, List<string>>();
            string sql = "SELECT t.note_id, t.tag FROM note_tags t" +
                (notebookId == null
                    ? ""
                    : " JOIN notes n ON n.id=t.note_id WHERE n.notebook_id=$nb") +
                " ORDER BY t.tag COLLATE NOCASE ASC";
            using SqliteCommand cmd = notebookId == null
                ? NewCommand(sql, null)
                : NewCommand(sql, null, ("$nb", notebookId));
            using SqliteDataReader r = cmd.ExecuteReader();
            while (r.Read())
            {
                string id = GetStr(r, 0);
                if (!result.TryGetValue(id, out List<string>? tags))
                {
                    tags = new List<string>();
                    result[id] = tags;
                }
                tags.Add(GetStr(r, 1));
            }
            return result;
        }
    }

    // ---------------- pozvánky do skupin ----------------

    public GroupInvite? GetGroupInvite(string groupId)
    {
        lock (_sync)
        {
            return QueryFirst(
                "SELECT " + INVITE_COLS + " FROM group_invites WHERE group_id=$gid",
                ReadGroupInvite, ("$gid", groupId));
        }
    }

    /// <summary>Nepotvrzená pozvánka ke sdílení doplňku s tímto názvem (sdílí se pod názvem doplňku), jinak null.</summary>
    public GroupInvite? GetPendingPluginInvite(string name)
    {
        lock (_sync)
        {
            return QueryFirst(
                "SELECT " + INVITE_COLS + " FROM group_invites WHERE kind=2 AND state=0 AND name=$n ORDER BY updated DESC",
                ReadGroupInvite, ("$n", name));
        }
    }

    /// <summary>Pozvánky zobrazené jako zprávy v přímém chatu (klíč = ID zprávy).</summary>
    public Dictionary<string, GroupInvite> GetGroupInvitesFor(string peerId)
    {
        lock (_sync)
        {
            var result = new Dictionary<string, GroupInvite>();
            using SqliteCommand cmd = NewCommand(
                "SELECT " + INVITE_COLS + " FROM group_invites WHERE peer_id=$pid",
                null, ("$pid", peerId));
            using SqliteDataReader r = cmd.ExecuteReader();
            while (r.Read())
            {
                GroupInvite g = ReadGroupInvite(r);
                result[g.MsgId] = g;
            }
            return result;
        }
    }

    public void PutGroupInvite(string groupId, string peerId, string msgId, string? name,
        int kind, byte[]? payload, long updated)
    {
        lock (_sync)
        {
            MarkWrite();
            ExecNonQuery(
                "INSERT OR REPLACE INTO group_invites(" +
                "group_id,peer_id,msg_id,name,kind,payload,updated,state) " +
                "VALUES($gid,$pid,$mid,$name,$kind,$payload,$updated,0)",
                null,
                ("$gid", groupId), ("$pid", peerId), ("$mid", msgId),
                ("$name", name), ("$kind", kind), ("$payload", payload),
                ("$updated", updated));
        }
    }

    public void SetGroupInviteState(string groupId, int state)
    {
        lock (_sync)
        {
            MarkWrite();
            ExecNonQuery("UPDATE group_invites SET state=$state WHERE group_id=$gid", null,
                ("$state", state), ("$gid", groupId));
        }
    }

    /// <summary>Verze poznámky, kterou už viděli ostatní (0 = neznámo).</summary>
    public long GetNoteBase(string id)
    {
        lock (_sync)
        {
            return AsLong(Scalar("SELECT base_updated FROM notes WHERE id=$id", null, ("$id", id)));
        }
    }

    public void SetNoteBase(string id, long updated)
    {
        lock (_sync)
        {
            MarkWrite();
            ExecNonQuery(
                "UPDATE notes SET base_updated=MAX(base_updated, $updated) WHERE id=$id",
                null, ("$updated", updated), ("$id", id));
        }
    }

    public void PutNotePayload(string noteId, byte[]? payload)
    {
        lock (_sync)
        {
            if (noteId == null || payload == null) return;
            MarkWrite();
            ExecNonQuery(
                "INSERT OR REPLACE INTO note_payloads(note_id,payload) VALUES($id,$payload)",
                null, ("$id", noteId), ("$payload", payload));
        }
    }

    public byte[]? GetNotePayload(string noteId)
    {
        lock (_sync)
        {
            using SqliteCommand cmd = NewCommand(
                "SELECT payload FROM note_payloads WHERE note_id=$id", null, ("$id", noteId));
            using SqliteDataReader r = cmd.ExecuteReader();
            return r.Read() ? GetBlobOrNull(r, 0) : null;
        }
    }

    // ---------------- data doplňků ----------------

    /// <summary>Uložený záznam s otiskem a podpisem autora (pro přeposlání beze změny).</summary>
    public sealed record PluginRow(PluginRecord Record, byte[] Digest, byte[] Signature);

    /// <summary>
    /// Uloží podepsaný záznam, jen když je novější než uložený (čas, při shodě otisk).
    /// Vrací false, pokud se nic nezměnilo.
    /// </summary>
    public bool PutPluginRecord(PluginRecord r, byte[] digest, byte[] sig)
    {
        lock (_sync)
        {
            PluginRow? old = GetPluginRecord(r.SpaceId, r.PluginId, r.Position);
            if (old is not null && PluginCodec.Compare(r.Updated, digest, old.Record.Updated, old.Digest) <= 0)
                return false;
            MarkWrite();
            ExecNonQuery("INSERT OR REPLACE INTO plugin_data" +
                "(space_id,plugin_id,pos,json,updated,deleted,author_id,author_name,digest,sig) " +
                "VALUES($space,$plugin,$pos,$json,$updated,$deleted,$author,$name,$digest,$sig)", null,
                ("$space", r.SpaceId), ("$plugin", r.PluginId), ("$pos", r.Position), ("$json", r.Json),
                ("$updated", r.Updated), ("$deleted", r.Deleted ? 1 : 0), ("$author", r.AuthorId),
                ("$name", r.AuthorName), ("$digest", digest), ("$sig", sig));
            return true;
        }
    }

    public PluginRow? GetPluginRecord(string spaceId, string pluginId, string position)
        => PluginRows("space_id=$space AND plugin_id=$plugin AND pos=$pos", 1,
            ("$space", spaceId), ("$plugin", pluginId), ("$pos", position)).FirstOrDefault();

    /// <summary>Platné (nesmazané) záznamy jedné kolekce.</summary>
    public List<PluginRow> GetPluginCollection(string spaceId, string pluginId, string collection)
        // '0' je v ASCII hned za '/', takže rozsah pokryje právě tuto kolekci a využije klíč tabulky.
        => PluginRows("space_id=$space AND plugin_id=$plugin AND pos>$from AND pos<$to AND deleted=0", -1,
            ("$space", spaceId), ("$plugin", pluginId), ("$from", collection + "/"), ("$to", collection + "0"));

    /// <summary>Záznamy včetně smazaných za pozicí after, vzestupně (stránka synchronizace).</summary>
    public List<PluginRow> GetPluginPage(string spaceId, string pluginId, string after, int limit)
        => PluginRows("space_id=$space AND plugin_id=$plugin AND pos>$after", limit,
            ("$space", spaceId), ("$plugin", pluginId), ("$after", after));

    /// <summary>Změní se s každou změnou záznamů doplňků nebo štítků.</summary>
    public string PluginRevision()
    {
        lock (_sync)
        {
            return AsLong(Scalar("SELECT COUNT(*) FROM plugin_data", null)) + "-" + AsLong(Scalar("SELECT IFNULL(SUM(updated),0) FROM plugin_data", null))
                + "-" + AsLong(Scalar("SELECT IFNULL(SUM(deleted),0) FROM plugin_data", null)) + "-" + TagRevision();
        }
    }

    /// <summary>Prostory, ve kterých má doplněk nějaká data.</summary>
    public List<string> GetPluginSpaces(string pluginId)
    {
        lock (_sync)
        {
            var output = new List<string>();
            using SqliteCommand cmd = NewCommand(
                "SELECT DISTINCT space_id FROM plugin_data WHERE plugin_id=$plugin ORDER BY space_id", null, ("$plugin", pluginId));
            using SqliteDataReader r = cmd.ExecuteReader();
            while (r.Read()) output.Add(r.GetString(0));
            return output;
        }
    }

    /// <summary>Má doplněk v prostoru aspoň jeden platný (nesmazaný) záznam?</summary>
    public bool HasPluginData(string spaceId, string pluginId)
    {
        lock (_sync)
        {
            using SqliteCommand cmd = NewCommand(
                "SELECT 1 FROM plugin_data WHERE space_id=$space AND plugin_id=$plugin AND deleted=0 LIMIT 1",
                null, ("$space", spaceId), ("$plugin", pluginId));
            return cmd.ExecuteScalar() != null;
        }
    }

    /// <summary>Doplňky, které mají v prostoru nějaká data (i když tu nejsou nainstalované).</summary>
    public List<string> GetPluginIds(string spaceId)
    {
        lock (_sync)
        {
            var output = new List<string>();
            using SqliteCommand cmd = NewCommand(
                "SELECT DISTINCT plugin_id FROM plugin_data WHERE space_id=$space ORDER BY plugin_id",
                null, ("$space", spaceId));
            using SqliteDataReader r = cmd.ExecuteReader();
            while (r.Read()) output.Add(r.GetString(0));
            return output;
        }
    }

    // ---------------- sloučené prostory (0.9.43) ----------------

    /// <summary>Obsah plugin_merged v paměti (prostor se zjišťuje při každém čtení a zápisu doplňku); null = načíst znovu. Pod _sync.</summary>
    private Dictionary<string, string>? _merged;

    private Dictionary<string, string> Merged() => _merged ??=
        QueryList("SELECT space_id, into_id FROM plugin_merged", r => (From: GetStr(r, 0), Into: GetStr(r, 1))).ToDictionary(x => x.From, x => x.Into, StringComparer.Ordinal);

    /// <summary>Prostor, ve kterém data opravdu jsou: u sloučeného ten společný, jinak stejný.</summary>
    public string PluginSpace(string spaceId)
    {
        lock (_sync)
        {
            Dictionary<string, string> merged = Merged();
            for (int i = 0; i < 16 && merged.TryGetValue(spaceId, out string? into); i++) spaceId = into;
            return spaceId;
        }
    }

    public bool PluginSpaceMerged(string spaceId) => PluginSpace(spaceId) != spaceId;

    /// <summary>Prostory sloučené do tohoto.</summary>
    public List<string> PluginSpacesIn(string target)
    {
        lock (_sync)
            return Merged().Keys.Where(s => PluginSpace(s) == target).OrderBy(s => s, StringComparer.Ordinal).ToList();
    }

    public void SetPluginMerged(string source, string target)
    {
        if (source == target) return;
        lock (_sync)
        {
            MarkWrite();
            // Cíl nesmí sám nikam ukazovat, jinak by vznikl kruh.
            ExecNonQuery("DELETE FROM plugin_merged WHERE space_id=$id", null, ("$id", target));
            ExecNonQuery("INSERT OR REPLACE INTO plugin_merged(space_id,into_id) VALUES($id,$into)", null, ("$id", source), ("$into", target));
            _merged = null;
        }
    }

    public void ClearPluginMerged(string spaceId)
    {
        lock (_sync)
        {
            MarkWrite();
            ExecNonQuery("DELETE FROM plugin_merged WHERE space_id=$id", null, ("$id", spaceId));
            _merged = null;
        }
    }

    /// <summary>Záznamy (i smazané), které jsou ve zdroji novější než v cíli nebo v cíli chybí.</summary>
    public List<PluginRow> NewerPluginRows(string source, string target, string pluginId)
        => PluginRows("space_id=$space AND plugin_id=$plugin AND NOT EXISTS (SELECT 1 FROM plugin_data t WHERE t.space_id=$target " +
            "AND t.plugin_id=plugin_data.plugin_id AND t.pos=plugin_data.pos AND t.updated>=plugin_data.updated)", -1,
            ("$space", source), ("$plugin", pluginId), ("$target", target));

    /// <summary>Odloží záznam, který se má při slučování přepsat.</summary>
    public void BackupPluginRecord(PluginRecord r)
    {
        lock (_sync)
        {
            MarkWrite();
            ExecNonQuery("INSERT OR REPLACE INTO plugin_backup(space_id,plugin_id,pos,json,updated) VALUES($space,$plugin,$pos,$json,$updated)", null,
                ("$space", r.SpaceId), ("$plugin", r.PluginId), ("$pos", r.Position), ("$json", r.Json), ("$updated", r.Updated));
        }
    }

    public List<string> PluginBackups(string spaceId, string pluginId)
    {
        lock (_sync)
            return QueryList("SELECT json FROM plugin_backup WHERE space_id=$space AND plugin_id=$plugin ORDER BY pos, updated", r => GetStr(r, 0),
                ("$space", spaceId), ("$plugin", pluginId));
    }

    /// <summary>Stav štítků (i smazaných) u záznamů doplňku v prostoru.</summary>
    public List<TagSync.Row> PluginTagState(string spaceId, string pluginId)
    {
        lock (_sync)
            return QueryList("SELECT id, tag, updated, deleted FROM tag_state WHERE kind='d' AND id>$from AND id<$to",
                r => new TagSync.Row(TagSync.Plugin, GetStr(r, 0), GetStr(r, 1), "", GetLong(r, 2), GetInt(r, 3) != 0),
                ("$from", spaceId + "/" + pluginId + "/"), ("$to", spaceId + "/" + pluginId + "0"));
    }

    private List<PluginRow> PluginRows(string where, int limit, params (string, object?)[] args)
    {
        lock (_sync)
        {
            var output = new List<PluginRow>();
            using SqliteCommand cmd = NewCommand(
                "SELECT space_id,plugin_id,pos,json,updated,deleted,author_id,author_name,digest,sig " +
                "FROM plugin_data WHERE " + where + " ORDER BY pos" +
                (limit > 0 ? " LIMIT " + limit.ToString(CultureInfo.InvariantCulture) : ""), null, args);
            using SqliteDataReader r = cmd.ExecuteReader();
            while (r.Read())
            {
                string pos = r.GetString(2);
                int i = pos.IndexOf('/');
                output.Add(new PluginRow(new PluginRecord(r.GetString(0), r.GetString(1), pos[..i], pos[(i + 1)..],
                    r.GetString(3), r.GetInt64(4), r.GetInt64(5) == 1, r.GetString(6), r.GetString(7)),
                    r.GetFieldValue<byte[]>(8), r.GetFieldValue<byte[]>(9)));
            }
            return output;
        }
    }

    // ---------------- verze aplikace u kontaktů ----------------

    public void SetContactAppVersion(string peerId, string? version)
    {
        lock (_sync)
        {
            MarkWrite();
            ExecNonQuery(
                "INSERT OR REPLACE INTO contact_meta(peer_id,app_version,updated) " +
                "VALUES($pid,$ver,$updated)",
                null, ("$pid", peerId), ("$ver", version), ("$updated", NowMillis()));
        }
    }

    public string? GetContactAppVersion(string peerId)
    {
        lock (_sync)
        {
            object? value = Scalar(
                "SELECT app_version FROM contact_meta WHERE peer_id=$pid",
                null, ("$pid", peerId));
            if (value == null || value == DBNull.Value) return null;
            return Convert.ToString(value, CultureInfo.InvariantCulture);
        }
    }

    /// <summary>Otisk fronty pro levné obnovení obrazovky bez porovnávání všech zpráv.</summary>
    public string QueueRevision()
    {
        lock (_sync)
        {
            return CachedRevision("queue", ComputeQueueRevision);
        }
    }

    private string ComputeQueueRevision()
    {
        using SqliteCommand cmd = NewCommand(
            "SELECT COUNT(*), IFNULL(SUM(state),0), IFNULL(MAX(timestamp),0) " +
            "FROM messages WHERE incoming=0 AND (state=$q1 OR state=$q2)",
            null, ("$q1", Protocol.StateQueued), ("$q2", Protocol.StateFailed));
        using SqliteDataReader r = cmd.ExecuteReader();
        if (!r.Read()) return "";
        return string.Join(":", new[]
        {
            GetLong(r, 0).ToString(CultureInfo.InvariantCulture),
            GetLong(r, 1).ToString(CultureInfo.InvariantCulture),
            GetLong(r, 2).ToString(CultureInfo.InvariantCulture)
        });
    }

    public List<Message> GetOutgoingQueueAll(int limit)
    {
        lock (_sync)
        {
            string sql = "SELECT * FROM messages WHERE incoming=0 AND (state=1 OR state=4) " +
                "ORDER BY timestamp DESC LIMIT " +
                Clamp(limit, 500).ToString(CultureInfo.InvariantCulture);
            return QueryList(sql, ReadMessage);
        }
    }

    // ---------------- čtení řádků ----------------

    private static Contact ReadContact(SqliteDataReader r)
    {
        return new Contact(
            GetStr(r, "peer_id"),
            GetStr(r, "name"),
            GetBlobOrNull(r, "pub"),
            GetInt(r, "status"),
            Split(GetStrOrNull(r, "addresses")),
            GetStrOrNull(r, "bt_addr"),
            GetBlobOrNull(r, "token"),
            GetLong(r, "added"),
            GetLong(r, "last_seen"),
            GetStrOrNull(r, "last_msg"),
            GetLong(r, "last_msg_time"),
            GetInt(r, "unread"),
            Split(GetStrOrNull(r, "saved_addresses")));
    }

    private static Group ReadGroup(SqliteDataReader r)
    {
        int mc = HasColumn(r, "member_count") ? r.GetOrdinal("member_count") : -1;
        int kindOrd = HasColumn(r, "kind") ? r.GetOrdinal("kind") : -1;
        return new Group(
            GetStr(r, "id"),
            GetStr(r, "name"),
            GetBlobOrNull(r, "key"),
            GetStrOrNull(r, "creator_id"),
            GetStrOrNull(r, "creator_name"),
            GetLong(r, "created"),
            GetStrOrNull(r, "last_msg"),
            GetLong(r, "last_msg_time"),
            GetInt(r, "unread"),
            mc >= 0 ? GetInt(r, mc) : 0,
            GetLong(r, "members_updated"),
            kindOrd >= 0 ? GetInt(r, kindOrd) : 0);
    }

    private static Member ReadMember(SqliteDataReader r)
    {
        return new Member(
            GetStr(r, "group_id"),
            GetStr(r, "peer_id"),
            GetStrOrNull(r, "name"),
            GetBlobOrNull(r, "pub"),
            GetInt(r, "status"),
            GetLong(r, "joined"));
    }

    private static Message ReadMessage(SqliteDataReader r)
    {
        return new Message(
            GetStr(r, "id"),
            GetInt(r, "is_group") == 1,
            GetStrOrNull(r, "peer_id"),
            GetStrOrNull(r, "group_id"),
            GetStrOrNull(r, "author_id"),
            GetStrOrNull(r, "author_name"),
            GetStrOrNull(r, "text"),
            GetStrOrNull(r, "attachment_id"),
            GetStrOrNull(r, "attachment_name"),
            GetLong(r, "attachment_size"),
            GetStrOrNull(r, "attachment_mime"),
            GetStrOrNull(r, "attachment_path"),
            GetLong(r, "timestamp"),
            GetStrOrNull(r, "reply_to"),
            GetBlobOrNull(r, "sig"),
            GetInt(r, "state"),
            GetInt(r, "incoming") == 1);
    }

    private static Note ReadNote(SqliteDataReader r)
    {
        return new Note(
            GetStr(r, "id"),
            GetStr(r, "notebook_id"),
            GetStrOrNull(r, "title"),
            GetStrOrNull(r, "content"),
            GetStrOrNull(r, "author_id"),
            GetStrOrNull(r, "author_name"),
            GetLong(r, "created"),
            GetLong(r, "updated"),
            GetInt(r, "deleted") == 1);
    }

    private static GroupInvite ReadGroupInvite(SqliteDataReader r)
    {
        return new GroupInvite(
            GetStr(r, 0),
            GetStr(r, 1),
            GetStr(r, 2),
            GetStrOrNull(r, 3),
            GetInt(r, 4),
            GetBlobOrNull(r, 5),
            GetLong(r, 6),
            GetInt(r, 7));
    }

    // ---------------- pomocné ----------------

    public static string Preview(Message m)
    {
        string text;
        if (m.HasAttachment())
        {
            if (m.IsImage())
            {
                text = Lang.T("📷 Fotografie");
            }
            else
            {
                text = "📎 " + (m.AttachmentName == null ? "Soubor" : m.AttachmentName);
            }
            if (m.Text != null && JavaTrim(m.Text).Length > 0)
                text += " – " + JavaTrim(m.Text);
        }
        else
        {
            text = m.Text == null ? "" : JavaTrim(m.Text);
        }
        text = text.Replace('\n', ' ');
        if (text.Length > 120) text = text.Substring(0, 120) + "…";
        return text;
    }

    private static string Safe(string? s)
    {
        return s ?? "";
    }

    private static string Join(List<string>? list)
    {
        if (list == null || list.Count == 0) return "";
        var sb = new StringBuilder();
        foreach (string? s in list)
        {
            if (s == null || JavaTrim(s).Length == 0) continue;
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(JavaTrim(s));
        }
        return sb.ToString();
    }

    public static List<string> Split(string? s)
    {
        var result = new List<string>();
        if (s == null || JavaTrim(s).Length == 0) return result;
        foreach (string part in s.Split('\n'))
        {
            string trimmed = JavaTrim(part);
            if (trimmed.Length > 0) result.Add(trimmed);
        }
        return result;
    }

    private static string Hex(byte[] b)
    {
        if (b == null) throw new ArgumentNullException(nameof(b));
        return Convert.ToHexString(b).ToLowerInvariant();
    }

    private static string JavaTrim(string? s)
    {
        if (s == null) return "";
        int start = 0;
        int end = s.Length;
        while (start < end && s[start] <= ' ') start++;
        while (end > start && s[end - 1] <= ' ') end--;
        if (start == 0 && end == s.Length) return s;
        return s.Substring(start, end - start);
    }

    private static string GetStr(SqliteDataReader r, int ordinal)
    {
        return r.IsDBNull(ordinal) ? "" : r.GetString(ordinal);
    }

    private static string GetStr(SqliteDataReader r, string column)
    {
        return GetStr(r, r.GetOrdinal(column));
    }

    private static string? GetStrOrNull(SqliteDataReader r, int ordinal)
    {
        return r.IsDBNull(ordinal) ? null : r.GetString(ordinal);
    }

    private static string? GetStrOrNull(SqliteDataReader r, string column)
    {
        return GetStrOrNull(r, r.GetOrdinal(column));
    }

    private static int GetInt(SqliteDataReader r, int ordinal)
    {
        return r.IsDBNull(ordinal) ? 0 : (int)r.GetInt64(ordinal);
    }

    private static int GetInt(SqliteDataReader r, string column)
    {
        return GetInt(r, r.GetOrdinal(column));
    }

    private static long GetLong(SqliteDataReader r, int ordinal)
    {
        return r.IsDBNull(ordinal) ? 0L : r.GetInt64(ordinal);
    }

    private static long GetLong(SqliteDataReader r, string column)
    {
        return GetLong(r, r.GetOrdinal(column));
    }

    private static byte[]? GetBlobOrNull(SqliteDataReader r, int ordinal)
    {
        if (r.IsDBNull(ordinal)) return null;
        object value = r.GetValue(ordinal);
        return value as byte[] ?? Array.Empty<byte>();
    }

    private static byte[]? GetBlobOrNull(SqliteDataReader r, string column)
    {
        return GetBlobOrNull(r, r.GetOrdinal(column));
    }

    private static bool HasColumn(SqliteDataReader r, string column)
    {
        for (int i = 0; i < r.FieldCount; i++)
        {
            if (string.Equals(r.GetName(i), column, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    // ---------------- SQLite pomocné ----------------

    private void MarkWrite()
    {
        _writeCount++;
    }

    private static long NowMillis()
    {
        return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    }

    private static int Clamp(int limit, int max)
    {
        return Math.Max(1, Math.Min(limit, max));
    }

    private static long AsLong(object? value)
    {
        if (value == null || value == DBNull.Value) return 0L;
        return Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    private static int AsInt(object? value)
    {
        if (value == null || value == DBNull.Value) return 0;
        return Convert.ToInt32(value, CultureInfo.InvariantCulture);
    }

    private SqliteCommand NewCommand(string sql, SqliteTransaction? tx,
        params (string Name, object? Value)[] ps)
    {
        SqliteCommand cmd = _conn.CreateCommand();
        cmd.CommandText = sql;
        if (tx != null) cmd.Transaction = tx;
        foreach ((string name, object? value) in ps)
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    private int ExecNonQuery(string sql, SqliteTransaction? tx,
        params (string Name, object? Value)[] ps)
    {
        using SqliteCommand cmd = NewCommand(sql, tx, ps);
        return cmd.ExecuteNonQuery();
    }

    private object? Scalar(string sql, SqliteTransaction? tx,
        params (string Name, object? Value)[] ps)
    {
        using SqliteCommand cmd = NewCommand(sql, tx, ps);
        return cmd.ExecuteScalar();
    }

    private List<T> QueryList<T>(string sql, Func<SqliteDataReader, T> map,
        params (string Name, object? Value)[] ps)
    {
        using SqliteCommand cmd = NewCommand(sql, null, ps);
        return ReadList(cmd, map);
    }

    private static List<T> ReadList<T>(SqliteCommand cmd, Func<SqliteDataReader, T> map)
    {
        using SqliteDataReader r = cmd.ExecuteReader();
        var list = new List<T>();
        while (r.Read()) list.Add(map(r));
        return list;
    }

    private T? QueryFirst<T>(string sql, Func<SqliteDataReader, T> map,
        params (string Name, object? Value)[] ps) where T : class
    {
        using SqliteCommand cmd = NewCommand(sql, null, ps);
        using SqliteDataReader r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return map(r);
    }
}