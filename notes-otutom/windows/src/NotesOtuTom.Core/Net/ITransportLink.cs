using System.IO;

namespace NotesOtuTom.Core.Net;

/// <summary>
/// Abstrakce jednoho bajtového linku (TCP socket nebo BLE stream).
/// V Javě Connection dostává Closeable + InputStream + OutputStream a podle
/// <c>closeable instanceof Socket</c> pozná, zda má používat socketové časové
/// limity (20 s handshake, 135 s čtení). Zde tuto roli hraje vlastnost
/// <see cref="IsSocket"/> a metadata linku.
/// </summary>
public interface ITransportLink
{
    /// <summary>Vstupní proud (pro čtení rámců).</summary>
    Stream Input { get; }

    /// <summary>Výstupní proud (pro zápis rámců).</summary>
    Stream Output { get; }

    /// <summary>"LAN", "Tailscale" nebo "BLE".</summary>
    string Transport { get; }

    /// <summary>Iniciátor je strana, která spojení otevřela (TCP connect / BLE centrální).</summary>
    bool Initiator { get; }

    /// <summary>True u TCP socketu; jen tehdy se uplatní socketové read timeouty.</summary>
    bool IsSocket => false;

    /// <summary>Nastaví timeout čtení v ms (u TCP socketu); výchozí je no-op.</summary>
    void SetReadTimeout(int milliseconds) { }

    /// <summary>Vzdálený hostitel (u TCP), jinak null.</summary>
    string? RemoteHost => null;

    /// <summary>Bluetooth MAC adresa (u BLE), jinak null.</summary>
    string? BtMac => null;

    /// <summary>Uzavře link a uvolní jeho zdroje (idempotentní).</summary>
    void Close();
}

/// <summary>
/// Jednoduchý ITransportLink nad dvojicí proudů. Hodí se pro BLE převlečené
/// do proudů (jako Java BleTransport.Link) nebo pro testy.
/// </summary>
public sealed class StreamTransportLink : ITransportLink, IDisposable
{
    private readonly Action? _closeAction;
    private int _closed;

    public Stream Input { get; }
    public Stream Output { get; }
    public string Transport { get; }
    public string? RemoteHost { get; }
    public string? BtMac { get; }
    public bool Initiator { get; }
    public bool IsSocket { get; }

    public StreamTransportLink(
        Stream input,
        Stream output,
        string transport,
        bool initiator,
        string? remoteHost = null,
        string? btMac = null,
        bool isSocket = false,
        Action? closeAction = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(transport);
        Input = input;
        Output = output;
        Transport = transport;
        Initiator = initiator;
        RemoteHost = remoteHost;
        BtMac = btMac;
        IsSocket = isSocket;
        _closeAction = closeAction;
    }

    public void Close()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
            return;
        try
        {
            _closeAction?.Invoke();
        }
        catch
        {
            // Zavření nesmí vyhodit výjimku (stejně jako Java closeQuietly).
        }
        try { Input.Dispose(); } catch { }
        try { Output.Dispose(); } catch { }
    }

    public void Dispose() => Close();
}
