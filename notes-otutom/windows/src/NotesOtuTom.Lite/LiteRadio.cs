using NotesOtuTom.Ble;
using NotesOtuTom.Core;

namespace NotesOtuTom.Lite;

/// <summary>Vysílání přes BLE; bez adaptéru nebo na starších Windows se jen nic nenajde.</summary>
internal sealed class LiteRadio : ICastRadio
{
    private readonly CastHub _hub;
    private WinBleTransport? _ble;

    public LiteRadio(CastHub hub) => _hub = hub;

    public void Start(string nodeHex)
    {
        if (_ble == null)
        {
            _ble = new WinBleTransport(nodeHex, WinBleTransport.CastService);
            _ble.SetListener(
                (input, output, mac, initiator, close) => _hub.BleStream(input, output, () => close?.Invoke(), mac ?? "", initiator),
                _ => false, _ => false, (mac, tag, _) => _hub.BleNearby(mac, tag), () => { });
        }
        _ble.Start();
    }

    public void Stop() => _ble?.Stop();

    public void Connect(string mac) => _ble?.ConnectTo(mac);
}
