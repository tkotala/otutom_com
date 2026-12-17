package com.otutom.notes.data;

/** Jeden záznam tabulky doplňku (prostor sdílení + doplněk + kolekce + klíč → JSON). */
public final class PluginRecord {
    public final String spaceId;
    public final String pluginId;
    public final String collection;
    public final String key;
    public final String json;
    public final long updated;
    public final boolean deleted;
    public final String authorId;
    public final String authorName;

    public PluginRecord(String spaceId, String pluginId, String collection, String key, String json,
                        long updated, boolean deleted, String authorId, String authorName) {
        this.spaceId = spaceId;
        this.pluginId = pluginId;
        this.collection = collection;
        this.key = key;
        // Smazaný záznam obsah nikdy nenese.
        this.json = deleted || json == null ? "" : json;
        this.updated = updated;
        this.deleted = deleted;
        this.authorId = authorId;
        this.authorName = authorName == null ? "" : authorName;
    }

    /** Pořadí záznamů v úsecích synchronizace (jen ASCII, shodné s C# i SQLite BINARY). */
    public String position() { return collection + "/" + key; }
}
