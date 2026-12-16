namespace NotesOtuTom.Core.Data;

/// <summary>Odkaz na smazanou zprávu (Db.DeletedRef).</summary>
public sealed class DeletedRef
{
    public string Id { get; }
    public bool Group { get; }
    public string? ConvId { get; }

    public DeletedRef(string id, bool group, string? convId)
    {
        Id = id;
        Group = group;
        ConvId = convId;
    }
}
