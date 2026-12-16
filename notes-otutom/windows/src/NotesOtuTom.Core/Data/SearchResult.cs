using System.Collections.Generic;

namespace NotesOtuTom.Core.Data;

/// <summary>Výsledek hledání zprávy (data/SearchResult.java).</summary>
public sealed class SearchResult
{
    public Message Message { get; }
    public string? GroupName { get; }
    public List<string>? Tags { get; }

    public SearchResult(Message message, string? groupName, List<string>? tags)
    {
        Message = message;
        GroupName = groupName;
        Tags = tags;
    }
}
