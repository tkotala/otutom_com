namespace NotesOtuTom.Core.Engine;

/// <summary>
/// Kanály a ID oznámení podle service/Notifier.java.
/// </summary>
public static class NotifierChannels
{
    public const string Service = "service";
    public const string Messages = "messages";
    public const string Requests = "requests";
    public const int ServiceId = 1001;
}

/// <summary>
/// Platformní oznámení (obdoba service/Notifier.java). Androidový kontext
/// a PendingIntent zde nejsou; implementaci dodá WPF vrstva.
/// </summary>
public interface INotifier
{
    /// <summary>Vytvoří oznamovací kanály (na Windows no-op nebo registrace toastů).</summary>
    void Init();

    /// <summary>Trvalé oznámení běžící služby se stavem připojení.</summary>
    void Foreground(int connections);

    /// <summary>Nová zpráva; pokud je konverzace otevřená, implementace nic nezobrazí.</summary>
    void Message(string key, bool group, string title, string text);

    /// <summary>Příchozí žádost o kontakt.</summary>
    void Request(string peerId, string name);

    /// <summary>Druhé zařízení chce spárovat – otevře průvodce s kódem.</summary>
    void Pairing(string peerId, string? name);

    /// <summary>Sada zařízení čeká na krok na tomto zařízení, nebo návrh někdo odmítl.</summary>
    void SetStep(string title, string text) { }

    /// <summary>Zruší oznámení podle klíče konverzace/žádosti.</summary>
    void Cancel(string? key);
}
