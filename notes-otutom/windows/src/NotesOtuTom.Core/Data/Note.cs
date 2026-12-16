namespace NotesOtuTom.Core.Data;

/// <summary>Poznámka v sešitě. Obsah je text s lehkým značkováním (viz NoteMarkup).</summary>
public sealed class Note
{
    public string Id { get; }
    public string NotebookId { get; }
    public string Title { get; }
    public string Content { get; }
    public string? AuthorId { get; }
    public string? AuthorName { get; }
    public long Created { get; }
    public long Updated { get; }
    public bool Deleted { get; }

    public Note(string id, string notebookId, string? title, string? content,
        string? authorId, string? authorName, long created, long updated,
        bool deleted)
    {
        Id = id;
        NotebookId = notebookId;
        Title = title ?? "";
        Content = content ?? "";
        AuthorId = authorId;
        AuthorName = authorName;
        Created = created;
        Updated = updated;
        Deleted = deleted;
    }
}
