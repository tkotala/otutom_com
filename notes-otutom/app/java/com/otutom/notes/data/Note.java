package com.otutom.notes.data;

/** Poznámka v sešitě. Obsah je text s lehkým značkováním (viz NoteMarkup). */
public final class Note {
    public final String id;
    public final String notebookId;
    public final String title;
    public final String content;
    public final String authorId;
    public final String authorName;
    public final long created;
    public final long updated;
    public final boolean deleted;

    public Note(String id, String notebookId, String title, String content,
                String authorId, String authorName, long created, long updated,
                boolean deleted) {
        this.id = id;
        this.notebookId = notebookId;
        this.title = title == null ? "" : title;
        this.content = content == null ? "" : content;
        this.authorId = authorId;
        this.authorName = authorName;
        this.created = created;
        this.updated = updated;
        this.deleted = deleted;
    }
}
