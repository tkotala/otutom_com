using System.Collections.Generic;

namespace NotesOtuTom.Core.Data;

/// <summary>Kontakt / zařízení (data/Contact.java).</summary>
public sealed class Contact
{
    public string Id { get; }
    public string Name { get; }
    public byte[]? Pub { get; }
    public int Status { get; }
    public List<string>? Addresses { get; }
    public string? BtAddress { get; }
    public byte[]? Token { get; }
    public long Added { get; }
    public long LastSeen { get; }
    public string? LastMessage { get; }
    public long LastMessageTime { get; }
    public int Unread { get; }
    /// <summary>Adresy zařízení zadané uživatelem (domácí IP, Tailscale); zkoušejí se první.</summary>
    public List<string> Saved { get; }

    public Contact(string id, string name, byte[]? pub, int status, List<string>? addresses,
        string? btAddress, byte[]? token, long added, long lastSeen, string? lastMessage,
        long lastMessageTime, int unread)
        : this(id, name, pub, status, addresses, btAddress, token, added, lastSeen, lastMessage,
            lastMessageTime, unread, null)
    {
    }

    public Contact(string id, string name, byte[]? pub, int status, List<string>? addresses,
        string? btAddress, byte[]? token, long added, long lastSeen, string? lastMessage,
        long lastMessageTime, int unread, List<string>? saved)
    {
        Id = id;
        Name = name;
        Pub = pub;
        Status = status;
        Addresses = addresses;
        BtAddress = btAddress;
        Token = token;
        Added = added;
        LastSeen = lastSeen;
        LastMessage = lastMessage;
        LastMessageTime = lastMessageTime;
        Unread = unread;
        Saved = saved ?? new List<string>();
    }

    /// <summary>Druhé zařízení mě odebralo – je potřeba znovu spárovat.</summary>
    public bool Removed() => Status == 2;

    public bool Accepted() => Status == 1;

    public string? FirstAddress() =>
        Addresses is null || Addresses.Count == 0 ? null : Addresses[0];
}
