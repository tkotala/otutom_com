using System.Buffers.Binary;

namespace NotesOtuTom.Core;

/// <summary>Spojení dvou uzlů po celých zprávách: WebSocket v síti, nebo StreamPipe nad BLE. Protějšek cast/Pipe.java.</summary>
internal interface ICastPipe
{
    /// <summary>Další zpráva, nebo null po řádném zavření.</summary>
    byte[]? Read(int max);
    void Write(byte[] msg);
    /// <summary>Řádně zavře; jen z vlákna, které smí čekat. Přes BLE se důvod nepřenáší.</summary>
    void Close(int code);
    /// <summary>Ukončí spojení hned; neblokuje.</summary>
    void Abort();
    /// <summary>Adresa pro omezení pokusů.</summary>
    string Source { get; }
    /// <summary>Pod čím uzel spojení eviduje.</summary>
    IDisposable Key { get; }
    bool Ble { get; }
}

/// <summary>Zprávy v proudu BLE: i32 délka + data, délka 0 = řádné zavření. Protějšek cast/StreamPipe.java.</summary>
internal sealed class StreamPipe : ICastPipe, IDisposable
{
    private readonly Stream _in, _out;
    private readonly Action _end;
    private readonly object _writeLock = new();
    private bool _closeSent;

    public StreamPipe(Stream input, Stream output, Action end, string source)
    {
        _in = input;
        _out = output;
        _end = end;
        Source = source;
    }

    public string Source { get; }
    public IDisposable Key => this;
    public bool Ble => true;

    public byte[]? Read(int max)
    {
        byte[] head = new byte[4];
        _in.ReadExactly(head);
        int len = BinaryPrimitives.ReadInt32BigEndian(head);
        if (len == 0) return null;
        // Záporná nebo obří délka je i „reset relace“ z BLE přenosu.
        if (len < 0 || len > max) throw new IOException(Lang.T("délka zprávy"));
        byte[] b = new byte[len];
        _in.ReadExactly(b);
        return b;
    }

    public void Write(byte[] msg)
    {
        if (msg.Length == 0) throw new IOException(Lang.T("prázdná zpráva"));
        Send(msg);
    }

    private void Send(byte[] msg)
    {
        byte[] f = new byte[4 + msg.Length];
        BinaryPrimitives.WriteInt32BigEndian(f, msg.Length);
        msg.CopyTo(f, 4);
        lock (_writeLock)
        {
            if (_closeSent) throw new IOException(Lang.T("zavřeno"));
            if (msg.Length == 0) _closeSent = true;
            _out.Write(f, 0, f.Length);
            _out.Flush();
        }
    }

    public void Close(int code)
    {
        try { Send(Array.Empty<byte>()); }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException or TimeoutException) { /* protějšek už odešel */ }
        Abort();
    }

    /// <summary>Zavření WinRT objektů může trvat a volá se i pod zámkem uzlu, proto mimo toto vlákno.</summary>
    public void Abort() => Task.Run(_end);

    public void Dispose() => Abort();
}

/// <summary>Přenos přes BLE. Nová spojení předává do CastHub.BleStream, zařízení v okolí do CastHub.BleNearby.</summary>
public interface ICastRadio
{
    /// <summary>Zapne hledání a reklamu s prvními čtyřmi bajty nodeId; opakované volání nic nemění.</summary>
    void Start(string nodeHex);
    void Stop();
    void Connect(string mac);
}
