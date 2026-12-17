using System.Globalization;

namespace NotesOtuTom.Core.Engine;

/// <summary>
/// Platformní BLE transport (obdoba net/BleTransport.java).
/// Obsahuje metody, které net/Engine.java volá na instanci BleTransport:
/// start, stop, connectTo a resetAttempt. Vlastní WinRT implementace
/// (GATT server, advertising, skener) je mimo jádro.
/// </summary>
public interface IBleTransport
{
    /// <summary>Spustí advertising, GATT server a skener.</summary>
    void Start();

    /// <summary>Je Bluetooth na tomto počítači zapnuté a připravené ke spojení?</summary>
    bool IsReady { get; }

    /// <summary>Zastaví BLE a zavře všechna spojení.</summary>
    void Stop();

    /// <summary>Zkusí se připojit k zařízení podle MAC adresy.</summary>
    void ConnectTo(string mac);

    /// <summary>Zapomene throttle pokusů o připojení k dané MAC.</summary>
    void ResetAttempt(string mac);

    /// <summary>
    /// První čtyři bajty peer ID jako int – stejný výpočet jako
    /// BleTransport.tagOf. Neplatné ID vrací 0.
    /// </summary>
    static int TagOf(string? peerId)
    {
        if (peerId is null || peerId.Length < 8)
            return 0;
        return uint.TryParse(
            peerId.AsSpan(0, 8),
            NumberStyles.HexNumber,
            CultureInfo.InvariantCulture,
            out uint value)
            ? unchecked((int)value)
            : 0;
    }

    /// <summary>Big-endian bajty tagu (BleTransport.tagBytes).</summary>
    static byte[] TagBytes(int tag)
    {
        uint value = unchecked((uint)tag);
        return new[]
        {
            (byte)(value >> 24),
            (byte)(value >> 16),
            (byte)(value >> 8),
            (byte)value
        };
    }
}
