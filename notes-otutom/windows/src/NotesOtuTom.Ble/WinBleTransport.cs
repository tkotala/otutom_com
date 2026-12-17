using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using NotesOtuTom.Core.Engine;
using NotesOtuTom.Core.Net;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Foundation;
using Windows.Storage.Streams;

namespace NotesOtuTom.Ble;

/// <summary>
/// WinRT BLE transport (obdoba net/BleTransport.java). Zařízení vystupuje
/// současně jako centrální (skener + GATT klient) a – pokud to adaptér umí –
/// jako periferní (GATT server + advertising služby).
/// </summary>
public sealed class WinBleTransport : IBleTransport, IBleTransportCallbacks, IDisposable
{
    private const string Tag = "VatraBLE";

    /// <summary>Služba a její charakteristiky; liší párovaná zařízení od Vysílání.</summary>
    public sealed record Uuids(Guid Service, Guid Rx, Guid Tx);

    private static readonly Uuids Devices = new(
        new("6b3d2f4e-8a71-4c1d-9b62-2f7e5a1c8d41"),
        new("6b3d2f4e-8a71-4c1d-9b62-2f7e5a1c8d42"),
        new("6b3d2f4e-8a71-4c1d-9b62-2f7e5a1c8d43"));
    public static readonly Uuids CastService = new(
        new("6b3d2f4e-8a71-4c1d-9b62-2f7e5a1c8d51"),
        new("6b3d2f4e-8a71-4c1d-9b62-2f7e5a1c8d52"),
        new("6b3d2f4e-8a71-4c1d-9b62-2f7e5a1c8d53"));

    private const ushort CompanyId = 0xFFFF;
    private const int MinMtu = 23;
    private const int MaxAttrLen = 512;
    private const int WriteTimeoutMs = 6000;
    private const int BusyRetryMs = 3000;
    private const int BusyRetryStepMs = 15;
    private const int ConnectTimeoutMs = 15000;
    private const int LinkIdleTimeoutMs = 300_000;
    private const int SessionResetIntervalMs = 5000;
    private const int NearbyThrottleMs = 2000;
    private const int SkipLogIntervalMs = 60_000;
    private const int ConnectThrottleMs = 12_000;
    private const int TickIntervalMs = 25_000;
    private const int MonitorIntervalMs = 30_000;
    private const int ScanInitialDelayMs = 2500;

    private static readonly byte[] SessionReset = { 0x7F, 0xFF, 0xFF, 0xFF };

    private readonly string? _ownPeerId;
    private readonly Uuids _uuids = Devices;
    private readonly object _gate = new();

    private readonly Dictionary<string, BleLink> _centralLinks =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, BleLink> _peripheralLinks =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _attempts =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _notedDevices =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _lastNearby =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _lastSkipLog =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _lastReset =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _peripheralMtu =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, BluetoothAddressType> _addressTypes =
        new(StringComparer.OrdinalIgnoreCase);

    private Action<Stream, Stream, string?, bool, Action?>? _onStream;
    private Func<string?, bool>? _isConnected;
    private Func<int, bool>? _isKnownTag;
    private Action<string, int, int>? _onNearby;
    private Action? _onTick;

    private volatile bool _running;
    private volatile bool _advertising;
    private volatile bool _serverReady;
    /// <summary>Adaptér neumí vysílat; spojení navazuje jen tento počítač.</summary>
    private volatile bool _centralOnly;

    public bool IsReady => _running && (_advertising || _centralOnly);
    private bool _serverSetupInProgress;

    private CancellationTokenSource? _cts;
    private BluetoothLEAdvertisementWatcher? _watcher;
    private GattServiceProvider? _provider;
    private GattLocalCharacteristic? _rxLocal;
    private GattLocalCharacteristic? _txLocal;

    public WinBleTransport()
    {
    }

    /// <summary>Pro testy nebo aplikaci, která předá vlastní peer ID.</summary>
    public WinBleTransport(string? ownPeerId, Uuids? uuids = null)
    {
        _ownPeerId = ownPeerId;
        if (uuids is not null)
            _uuids = uuids;
    }

    // ------------------------------------------------------------------ listener

    public void SetListener(
        Action<Stream, Stream, string?, bool, Action?> onStream,
        Func<string?, bool> isConnected,
        Func<int, bool> isKnownTag,
        Action<string, int, int> onNearby,
        Action onTick)
    {
        lock (_gate)
        {
            _onStream = onStream;
            _isConnected = isConnected;
            _isKnownTag = isKnownTag;
            _onNearby = onNearby;
            _onTick = onTick;
        }
    }

    // ------------------------------------------------------------------ start / stop

    public void Start()
    {
        CancellationToken ct;
        lock (_gate)
        {
            if (_running)
                return;
            _running = true;
            _cts = new CancellationTokenSource();
            ct = _cts.Token;
        }

        LogStore.Log(Tag, "BLE (GATT) start | služba " + _uuids.Service
            + ", advertising=zjišťuje se, vlastní tag=" + OwnTag().ToString("x"));

        _ = Task.Run(() => SetupServerAsync(ct));
        _ = Task.Run(() => ScanLoopAsync(ct));
        _ = Task.Run(() => TickLoopAsync(ct));
        _ = Task.Run(() => MonitorLoopAsync(ct));
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        lock (_gate)
        {
            if (!_running)
                return;
            _running = false;
            cts = _cts;
            _cts = null;
        }

        LogStore.Log(Tag, "BLE (GATT) stop | důvod: vypnuto v nastavení nebo ukončení sítě");

        try { cts?.Cancel(); } catch { }

        StopAdvertisingInternal();
        StopScanInternal();

        GattServiceProvider? provider;
        GattLocalCharacteristic? rx;
        GattLocalCharacteristic? tx;
        lock (_gate)
        {
            provider = _provider;
            rx = _rxLocal;
            tx = _txLocal;
            _provider = null;
            _rxLocal = null;
            _txLocal = null;
            _serverReady = false;
            _serverSetupInProgress = false;
            _advertising = false;
        }

        if (rx is not null)
        {
            try { rx.WriteRequested -= OnRxWriteRequested; } catch { }
        }
        if (tx is not null)
        {
            try { tx.SubscribedClientsChanged -= OnSubscribedClientsChanged; } catch { }
        }
        if (provider is not null)
        {
            try { provider.AdvertisementStatusChanged -= OnAdvertisementStatusChanged; } catch { }
            try { provider.StopAdvertising(); } catch { }
        }

        List<BleLink> links = SnapshotAllLinks();
        foreach (BleLink link in links)
        {
            try { link.CloseQuietly("BLE zastaveno"); } catch { }
        }

        lock (_gate)
        {
            _centralLinks.Clear();
            _peripheralLinks.Clear();
            _attempts.Clear();
            _notedDevices.Clear();
            _lastNearby.Clear();
            _lastSkipLog.Clear();
            _lastReset.Clear();
            _peripheralMtu.Clear();
            _addressTypes.Clear();
        }

        try { cts?.Dispose(); } catch { }
    }

    public void ResetAttempt(string? mac)
    {
        string key = NormalizeMac(mac);
        if (key.Length == 0)
            return;
        lock (_gate)
            _attempts.Remove(key);
    }

    public void Dispose() => Stop();

    // ------------------------------------------------------------------ centrální role: skenování

    private async Task ScanLoopAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(ScanInitialDelayMs, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        int logCycle = 0;
        while (_running && !ct.IsCancellationRequested)
        {
            try
            {
                BluetoothAdapter? adapter = await BluetoothAdapter.GetDefaultAsync().AsTask(ct)
                    .ConfigureAwait(false);
                if (adapter is null || !adapter.IsLowEnergySupported || !adapter.IsCentralRoleSupported)
                {
                    LogOnce(ref logCycle, 6, "BLE skenování není dostupné | důvod: adaptér nebo centrální role");
                    await Task.Delay(5000, ct).ConfigureAwait(false);
                    continue;
                }

                BluetoothLEAdvertisementWatcher watcher = new()
                {
                    ScanningMode = BluetoothLEScanningMode.Active
                };
                BluetoothLEAdvertisementFilter filter = new();
                filter.Advertisement.ServiceUuids.Add(_uuids.Service);
                watcher.AdvertisementFilter = filter;
                watcher.Received += OnAdvertisementReceived;
                watcher.Stopped += OnWatcherStopped;

                lock (_gate)
                    _watcher = watcher;

                watcher.Start();
                LogStore.Log(Tag, "BLE skenování běží (nepřetržitě) | hledám službu " + _uuids.Service);

                while (_running && !ct.IsCancellationRequested
                    && watcher.Status == BluetoothLEAdvertisementWatcherStatus.Started)
                {
                    await Task.Delay(1000, ct).ConfigureAwait(false);
                }

                if (!_running || ct.IsCancellationRequested)
                    break;

                LogStore.Log(Tag, "BLE skenování se zastavilo (stav="
                    + SafeWatcherStatus(watcher) + "), restartuji");
                StopWatcher(watcher);
                await Task.Delay(2000, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception t)
            {
                StopScanInternal();
                LogStore.Warn(Tag, "BLE skenování selhalo", t);
                try { await Task.Delay(5000, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    private void LogOnce(ref int counter, int every, string message)
    {
        counter++;
        if (counter == 1 || counter % every == 0)
            LogStore.Log(Tag, message);
    }

    private static string SafeWatcherStatus(BluetoothLEAdvertisementWatcher watcher)
    {
        try { return watcher.Status.ToString(); }
        catch { return "?"; }
    }

    private void StopScanInternal()
    {
        BluetoothLEAdvertisementWatcher? watcher;
        lock (_gate)
        {
            watcher = _watcher;
            _watcher = null;
        }
        if (watcher is not null)
            StopWatcher(watcher);
    }

    private void StopWatcher(BluetoothLEAdvertisementWatcher watcher)
    {
        try { watcher.Received -= OnAdvertisementReceived; } catch { }
        try { watcher.Stopped -= OnWatcherStopped; } catch { }
        try { watcher.Stop(); } catch { }
    }

    private void OnWatcherStopped(BluetoothLEAdvertisementWatcher sender,
        BluetoothLEAdvertisementWatcherStoppedEventArgs args)
    {
        try
        {
            LogStore.Log(Tag, "BLE skenování zastaveno | error=" + args.Error);
        }
        catch
        {
            // Log nesmí shodit callback.
        }
    }

    private void OnAdvertisementReceived(BluetoothLEAdvertisementWatcher sender,
        BluetoothLEAdvertisementReceivedEventArgs args)
    {
        try
        {
            BluetoothLEAdvertisement adv = args.Advertisement;
            if (adv is null)
                return;

            bool ourService = false;
            foreach (Guid uuid in adv.ServiceUuids)
            {
                if (uuid == _uuids.Service)
                {
                    ourService = true;
                    break;
                }
            }
            if (!ourService)
                return;

            string mac = FormatMac(args.BluetoothAddress);
            int tag = TagFromAdvertisement(adv);
            int rssi = args.RawSignalStrengthInDBm;

            lock (_gate)
                _addressTypes[mac] = args.BluetoothAddressType;

            bool first;
            lock (_gate)
                first = _notedDevices.Add(mac);

            bool known = SafeIsKnownTag(tag);
            if (first)
            {
                LogStore.Log(Tag, "BLE v okolí: mac=" + mac
                    + " tag=" + (tag == 0 ? "?" : tag.ToString("x"))
                    + " rssi=" + rssi
                    + (known ? " (známý kontakt)" : " (neznámý)"));
            }

            long now = Environment.TickCount64;
            lock (_gate)
            {
                if (_lastNearby.TryGetValue(mac, out long last)
                    && now - last < NearbyThrottleMs)
                    return;
                _lastNearby[mac] = now;
            }

            Action<string, int, int>? cb;
            lock (_gate)
                cb = _onNearby;
            try { cb?.Invoke(mac, tag, rssi); }
            catch (Exception t) { LogStore.Warn(Tag, "BLE nearby callback", t); }
        }
        catch (Exception t)
        {
            LogStore.Warn(Tag, "BLE zpracování reklamy selhalo", t);
        }
    }

    private static int TagFromAdvertisement(BluetoothLEAdvertisement adv)
    {
        try
        {
            foreach (BluetoothLEManufacturerData md in adv.ManufacturerData)
            {
                if (md.CompanyId != CompanyId)
                    continue;
                byte[] data = BufferToBytes(md.Data);
                if (data.Length < 4)
                    return 0;
                return BinaryPrimitives.ReadInt32BigEndian(data);
            }
        }
        catch
        {
            // Poškozená reklama = žádný tag.
        }
        return 0;
    }

    private bool SafeIsKnownTag(int tag)
    {
        Func<int, bool>? cb;
        lock (_gate)
            cb = _isKnownTag;
        try { return cb?.Invoke(tag) ?? false; }
        catch { return false; }
    }

    // ------------------------------------------------------------------ centrální role: připojení

    public void ConnectTo(string? mac)
    {
        string key = NormalizeMac(mac ?? "");
        if (key.Length == 0)
            return;

        if (!_running)
        {
            LogStore.Log(Tag, "BLE připojení " + key + " přeskočeno | důvod: BLE není spuštěno");
            return;
        }

        if (!TryParseMac(key, out ulong address))
        {
            LogStore.Log(Tag, "BLE připojení " + key + " přeskočeno | důvod: neplatná adresa");
            return;
        }

        lock (_gate)
        {
            if (_centralLinks.TryGetValue(key, out BleLink? existing) && !existing.Closed)
            {
                long t = Environment.TickCount64;
                if (!_lastSkipLog.TryGetValue(key, out long logged)
                    || t - logged >= SkipLogIntervalMs)
                {
                    _lastSkipLog[key] = t;
                    LogStore.Log(Tag, "BLE připojení " + key + " přeskočeno | důvod: link už existuje"
                        + " (" + (existing.Ready ? "připraven" : "navazuje se") + ")");
                }
                return;
            }

            long now = Environment.TickCount64;
            if (_attempts.TryGetValue(key, out long last) && now - last < ConnectThrottleMs)
                return;
            _attempts[key] = now;
        }

        LogStore.Log(Tag, "BLE připojuji " + key + " (centrální role)");
        _ = Task.Run(() => ConnectCentralAsync(key, address));
    }

    private async Task ConnectCentralAsync(string mac, ulong address)
    {
        BleLink? link = null;
        try
        {
            BluetoothAdapter? adapter = await BluetoothAdapter.GetDefaultAsync().AsTask()
                .ConfigureAwait(false);
            if (adapter is null || !adapter.IsLowEnergySupported)
                throw new IOException("adaptér není dostupný");

            if (!_running)
                return;

            BluetoothAddressType addressType = BluetoothAddressType.Unspecified;
            lock (_gate)
                _addressTypes.TryGetValue(mac, out addressType);

            IAsyncOperation<BluetoothLEDevice> deviceOp = addressType != BluetoothAddressType.Unspecified
                ? BluetoothLEDevice.FromBluetoothAddressAsync(address, addressType)
                : BluetoothLEDevice.FromBluetoothAddressAsync(address);
            BluetoothLEDevice? device = await deviceOp.AsTask()
                .WaitAsync(TimeSpan.FromMilliseconds(ConnectTimeoutMs))
                .ConfigureAwait(false);
            if (device is null)
                throw new IOException("FromBluetoothAddressAsync vrátil null");

            link = new BleLink(this, mac, central: true, client: null, localTx: null);
            link.AttachDevice(device);

            lock (_gate)
            {
                if (!_running)
                {
                    link.CloseQuietly("BLE zastaveno");
                    return;
                }
                if (_centralLinks.TryGetValue(mac, out BleLink? existing) && !existing.Closed)
                {
                    link.CloseQuietly("link už existuje");
                    return;
                }
                _centralLinks[mac] = link;
            }

            _ = Task.Run(() => TimeoutConnectAsync(mac, link));

            // GattSession otevře ATT spojení a udrží ho; systém při tom vyjedná MTU.
            GattSession? session = null;
            try
            {
                session = await WithTimeoutAsync(
                    GattSession.FromDeviceIdAsync(device.BluetoothDeviceId),
                    ConnectTimeoutMs, link.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception t)
            {
                LogStore.Warn(Tag, "BLE " + mac + ": GattSession nelze otevřít", t);
            }
            if (session is not null)
            {
                link.AttachSession(session);
                try { session.MaintainConnection = true; } catch { }
                link.SetMtu(session.MaxPduSize);
            }

            if (link.Closed)
                return;

            GattDeviceServicesResult svcResult = await WithTimeoutAsync(
                device.GetGattServicesForUuidAsync(_uuids.Service, BluetoothCacheMode.Uncached),
                ConnectTimeoutMs, link.Token).ConfigureAwait(false);
            if (svcResult.Status != GattCommunicationStatus.Success)
                throw new IOException("GetGattServicesForUuid status=" + svcResult.Status);
            if (svcResult.Services is null || svcResult.Services.Count == 0)
                throw new IOException("služba nenalezena");
            GattDeviceService? service = svcResult.Services[0];
            if (service is null)
                throw new IOException("služba nenalezena");
            link.AttachService(service);

            GattCharacteristicsResult rxResult = await WithTimeoutAsync(
                service.GetCharacteristicsForUuidAsync(_uuids.Rx, BluetoothCacheMode.Uncached),
                ConnectTimeoutMs, link.Token).ConfigureAwait(false);
            if (rxResult.Status != GattCommunicationStatus.Success)
                throw new IOException("GetCharacteristics RX status=" + rxResult.Status);
            GattCharacteristic? rx = rxResult.Characteristics?.Count > 0
                ? rxResult.Characteristics[0]
                : null;
            if (rx is null)
                throw new IOException("chybí RX charakteristika");

            GattCharacteristicsResult txResult = await WithTimeoutAsync(
                service.GetCharacteristicsForUuidAsync(_uuids.Tx, BluetoothCacheMode.Uncached),
                ConnectTimeoutMs, link.Token).ConfigureAwait(false);
            if (txResult.Status != GattCommunicationStatus.Success)
                throw new IOException("GetCharacteristics TX status=" + txResult.Status);
            GattCharacteristic? tx = txResult.Characteristics?.Count > 0
                ? txResult.Characteristics[0]
                : null;
            if (tx is null)
                throw new IOException("chybí TX charakteristika");

            // Handler ValueChanged musí být zaregistrovaný dřív než CCCD.
            link.AttachCentralCharacteristics(service, rx, tx);

            // CCCD zapsat právě jednou za spojení (opakovaný zápis = nová relace).
            // Jen pokud samotné volání vyhodí výjimku (např. zaneprázdněný GATT),
            // zkusíme znovu; výsledkový status už opakovat nebudeme.
            int cccdAttempt = 0;
            while (true)
            {
                if (link.Closed)
                    return;
                try
                {
                    GattCommunicationStatus status = await WithTimeoutAsync(
                        tx.WriteClientCharacteristicConfigurationDescriptorAsync(
                            GattClientCharacteristicConfigurationDescriptorValue.Notify),
                        WriteTimeoutMs, link.Token).ConfigureAwait(false);
                    if (status != GattCommunicationStatus.Success)
                        throw new IOException("CCCD status=" + status);
                    break;
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (IOException)
                {
                    throw;
                }
                catch (Exception t) when (cccdAttempt < 2)
                {
                    cccdAttempt++;
                    LogStore.Log(Tag, "BLE " + mac + ": CCCD zápis selhal, opakuji ("
                        + (cccdAttempt + 1) + "/3): " + t.Message);
                    try { await Task.Delay(400, link.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return; }
                }
            }

            if (link.Closed)
                return;
            link.MarkSubscribed();
            LogStore.Log(Tag, "BLE " + mac + ": notifikace zapnuty, link připraven");
            link.StartIfReady(centralReady: true);
        }
        catch (OperationCanceledException)
        {
            // Link byl mezitím uzavřen nebo timeout.
        }
        catch (Exception t)
        {
            if (link is not null)
            {
                if (!link.Closed)
                {
                    LogStore.Warn(Tag, "BLE připojení " + mac + " selhalo | důvod: " + t.Message, t);
                    link.CloseQuietly(t.Message);
                }
            }
            else
            {
                LogStore.Warn(Tag, "BLE připojení " + mac + " selhalo | důvod: " + t.Message, t);
            }
        }
    }

    private async Task TimeoutConnectAsync(string mac, BleLink link)
    {
        try
        {
            await Task.Delay(ConnectTimeoutMs, link.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (!link.Ready && !link.Closed)
        {
            LogStore.Log(Tag, "BLE spojení " + mac + " timeout po "
                + (ConnectTimeoutMs / 1000) + " s");
            link.CloseQuietly("GATT timeout");
        }
    }

    // ------------------------------------------------------------------ periferní role: GATT server

    private async Task SetupServerAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            if (!_running || _serverReady || _serverSetupInProgress)
                return;
            _serverSetupInProgress = true;
        }

        try
        {
            BluetoothAdapter? adapter = await BluetoothAdapter.GetDefaultAsync().AsTask(ct)
                .ConfigureAwait(false);
            if (!_running || ct.IsCancellationRequested)
                return;
            if (adapter is null || !adapter.IsLowEnergySupported)
                return;
            if (!adapter.IsPeripheralRoleSupported)
            {
                LogStore.Log(Tag, "BLE advertising není podporován |"
                    + " důvod: adaptér neumí periferní roli, zůstává jen centrální");
                return;
            }

            GattServiceProviderResult result = await GattServiceProvider.CreateAsync(_uuids.Service)
                .AsTask(ct).ConfigureAwait(false);
            if (result.ServiceProvider is null || result.Error != BluetoothError.Success)
                throw new IOException("GattServiceProvider.CreateAsync error=" + result.Error);
            GattServiceProvider provider = result.ServiceProvider;

            if (!_running || ct.IsCancellationRequested)
            {
                try { provider.StopAdvertising(); } catch { }
                return;
            }

            GattLocalService service = provider.Service;
            GattLocalCharacteristicParameters rxParams = new()
            {
                CharacteristicProperties = GattCharacteristicProperties.Write
                    | GattCharacteristicProperties.WriteWithoutResponse,
                WriteProtectionLevel = GattProtectionLevel.Plain
            };
            GattLocalCharacteristicResult rxResult = await service.CreateCharacteristicAsync(
                _uuids.Rx, rxParams).AsTask(ct).ConfigureAwait(false);
            if (rxResult.Characteristic is null || rxResult.Error != BluetoothError.Success)
                throw new IOException("RX charakteristika se nepodařila vytvořit: " + rxResult.Error);
            GattLocalCharacteristic rx = rxResult.Characteristic;

            GattLocalCharacteristicParameters txParams = new()
            {
                CharacteristicProperties = GattCharacteristicProperties.Notify,
                ReadProtectionLevel = GattProtectionLevel.Plain
            };
            GattLocalCharacteristicResult txResult = await service.CreateCharacteristicAsync(
                _uuids.Tx, txParams).AsTask(ct).ConfigureAwait(false);
            if (txResult.Characteristic is null || txResult.Error != BluetoothError.Success)
                throw new IOException("TX charakteristika se nepodařila vytvořit: " + txResult.Error);
            GattLocalCharacteristic tx = txResult.Characteristic;

            rx.WriteRequested += OnRxWriteRequested;
            tx.SubscribedClientsChanged += OnSubscribedClientsChanged;
            provider.AdvertisementStatusChanged += OnAdvertisementStatusChanged;

            lock (_gate)
            {
                if (!_running || ct.IsCancellationRequested)
                {
                    try { rx.WriteRequested -= OnRxWriteRequested; } catch { }
                    try { tx.SubscribedClientsChanged -= OnSubscribedClientsChanged; } catch { }
                    try { provider.AdvertisementStatusChanged -= OnAdvertisementStatusChanged; } catch { }
                    try { provider.StopAdvertising(); } catch { }
                    return;
                }
                _provider = provider;
                _rxLocal = rx;
                _txLocal = tx;
                _serverReady = true;
            }

            LogStore.Log(Tag, "BLE server: GATT služba připravena");
            StartAdvertisingInternal();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception t)
        {
            lock (_gate)
                _serverReady = false;
            LogStore.Warn(Tag, "BLE server se nepodařilo připravit | důvod: "
                + t.Message, t);
        }
        finally
        {
            lock (_gate)
                _serverSetupInProgress = false;
        }
    }

    private void StartAdvertisingInternal()
    {
        GattServiceProvider? provider;
        lock (_gate)
        {
            if (!_running || _advertising)
                return;
            provider = _provider;
            if (provider is null)
                return;
            _advertising = true;
        }

        try
        {
            GattServiceProviderAdvertisingParameters parameters = new()
            {
                IsConnectable = true,
                IsDiscoverable = true
            };
            provider.StartAdvertising(parameters);
            LogStore.Log(Tag, "BLE advertising běží | služba=" + _uuids.Service
                + ", tag=" + OwnTag().ToString("x"));
        }
        catch (Exception t)
        {
            lock (_gate)
                _advertising = false;
            LogStore.Warn(Tag, "BLE advertising nelze spustit", t);
        }
    }

    private void StopAdvertisingInternal()
    {
        GattServiceProvider? provider;
        lock (_gate)
        {
            _advertising = false;
            provider = _provider;
        }
        if (provider is not null)
        {
            try { provider.StopAdvertising(); } catch { }
        }
    }

    private void OnAdvertisementStatusChanged(GattServiceProvider sender,
        GattServiceProviderAdvertisementStatusChangedEventArgs args)
    {
        try
        {
            bool active = args.Status == GattServiceProviderAdvertisementStatus.Started
                || args.Status == GattServiceProviderAdvertisementStatus.StartedWithoutAllAdvertisementData;
            lock (_gate)
            {
                if (!ReferenceEquals(_provider, sender))
                    return;
                _advertising = active;
            }
            Bus.Post(Bus.CONNECTION, null);
            LogStore.Log(Tag, "BLE advertising stav=" + args.Status
                + (args.Error == BluetoothError.Success ? "" : " error=" + args.Error));
        }
        catch
        {
            // Callback nesmí shodit stack.
        }
    }

    private void OnSubscribedClientsChanged(GattLocalCharacteristic sender, object args)
    {
        try
        {
            ReconcileSubscribedClients(sender);
        }
        catch (Exception t)
        {
            LogStore.Warn(Tag, "BLE server: SubscribedClientsChanged", t);
        }
    }

    private void ReconcileSubscribedClients(GattLocalCharacteristic tx)
    {
        List<GattSubscribedClient> clients;
        try
        {
            clients = tx.SubscribedClients.ToList();
        }
        catch (Exception t)
        {
            LogStore.Warn(Tag, "BLE server: nelze přečíst SubscribedClients", t);
            return;
        }

        HashSet<string> activeKeys = new(StringComparer.OrdinalIgnoreCase);
        foreach (GattSubscribedClient client in clients)
        {
            GattSession? session = client.Session;
            string sessionKey = SessionKey(session);
            activeKeys.Add(sessionKey);
            string mac = MacFromSession(session);
            if (mac.Length == 0)
                mac = sessionKey;

            BleLink? toStart = null;
            lock (_gate)
            {
                _peripheralLinks.TryGetValue(mac, out BleLink? existing);
                if (existing is not null && !existing.Closed && existing.MatchesClient(client))
                    continue;

                if (existing is not null && !existing.Closed)
                    existing.Retire("protistrana obnovila odběr (nová relace)");

                int mtu = MinMtu;
                if (_peripheralMtu.TryGetValue(mac, out int stored))
                    mtu = stored;
                try
                {
                    // Aktuální velikost notifikace klienta je pro nový link
                    // autoritativní (může být menší než hodnota z minulé relace).
                    if (client.MaxNotificationSize > 0)
                        mtu = client.MaxNotificationSize + 3;
                }
                catch { }
                if (mtu < MinMtu)
                    mtu = MinMtu;

                BleLink link = new(this, mac, central: false, client, tx);
                link.SetMtu(mtu);
                link.MarkSubscribed();
                link.AttachClient(client);
                _peripheralLinks[mac] = link;
                toStart = link;

                LogStore.Log(Tag, "BLE server: vytvářím link pro mac=" + mac
                    + " MTU=" + link.Mtu);
            }

            if (toStart is not null)
            {
                try { toStart.StartIfReady(centralReady: false); }
                catch (Exception t)
                {
                    LogStore.Warn(Tag, "BLE server: nelze předat link", t);
                    toStart.CloseQuietly("engine odmítl link");
                }
            }
        }

        List<BleLink> stale = new();
        lock (_gate)
        {
            foreach (KeyValuePair<string, BleLink> pair in _peripheralLinks)
            {
                BleLink l = pair.Value;
                if (l.Closed)
                {
                    stale.Add(l);
                    continue;
                }
                if (!activeKeys.Contains(l.SessionKey))
                    stale.Add(l);
            }
        }
        foreach (BleLink l in stale)
        {
            if (!l.Closed)
                l.Retire("protistrana vypnula notifikace");
            else
                RemoveLink(l);
        }
    }

    private async void OnRxWriteRequested(GattLocalCharacteristic sender,
        GattWriteRequestedEventArgs args)
    {
        Deferral? deferral = null;
        try
        {
            deferral = args.GetDeferral();
            GattWriteRequest? request;
            try
            {
                request = await args.GetRequestAsync().AsTask().ConfigureAwait(false);
            }
            catch (Exception t)
            {
                LogStore.Warn(Tag, "BLE server: GetRequestAsync selhalo", t);
                return;
            }
            if (request is null)
                return;

            byte[] value = BufferToBytes(request.Value);

            // Write Request potvrdit, Write Without Response nepotvrzovat.
            if (request.Option == GattWriteOption.WriteWithResponse)
            {
                try { request.Respond(); }
                catch (Exception t) { LogStore.Warn(Tag, "BLE server: Respond selhalo", t); }
            }

            GattSession? session = args.Session;
            string mac = MacFromSession(session);
            if (mac.Length == 0)
                mac = SessionKey(session);

            BleLink? link = FindPeripheralLink(session, mac);
            if (link is null || link.Closed || !link.Subscribed)
            {
                // Zapisuje centrální strana bez odběru notifikací = stará relace.
                await SendSessionResetAsync(session, mac).ConfigureAwait(false);
                return;
            }

            if (value.Length > 0)
                link.Deliver(value);
        }
        catch (Exception t)
        {
            LogStore.Warn(Tag, "BLE server: WriteRequested", t);
        }
        finally
        {
            try { deferral?.Complete(); } catch { }
        }
    }

    private BleLink? FindPeripheralLink(GattSession? session, string mac)
    {
        string key = SessionKey(session);
        lock (_gate)
        {
            if (_peripheralLinks.TryGetValue(mac, out BleLink? byMac)
                && !byMac.Closed
                && string.Equals(byMac.SessionKey, key, StringComparison.OrdinalIgnoreCase))
                return byMac;

            foreach (BleLink link in _peripheralLinks.Values)
            {
                if (!link.Closed
                    && string.Equals(link.SessionKey, key, StringComparison.OrdinalIgnoreCase))
                    return link;
            }
        }
        return null;
    }

    private async Task SendSessionResetAsync(GattSession? session, string mac)
    {
        long now = Environment.TickCount64;
        lock (_gate)
        {
            if (_lastReset.TryGetValue(mac, out long last)
                && now - last < SessionResetIntervalMs)
                return;
            _lastReset[mac] = now;
        }

        try
        {
            GattLocalCharacteristic? tx;
            lock (_gate)
                tx = _txLocal;
            if (tx is null)
            {
                LogStore.Log(Tag, "BLE zápis od mac=" + mac + " bez odběru (stará relace"
                    + " protistrany) → data zahozena, TX charakteristika není dostupná");
                return;
            }

            GattSubscribedClient? client = null;
            if (session is not null)
            {
                string key = SessionKey(session);
                foreach (GattSubscribedClient candidate in tx.SubscribedClients)
                {
                    if (string.Equals(SessionKey(candidate.Session), key,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        client = candidate;
                        break;
                    }
                }
            }

            if (client is null)
            {
                LogStore.Log(Tag, "BLE zápis od mac=" + mac + " bez odběru (stará relace"
                    + " protistrany) → data zahozena, nelze poslat reset relace");
                return;
            }

            IBuffer buffer = BytesToBuffer(SessionReset);
            GattClientNotificationResult result = await tx.NotifyValueAsync(buffer, client)
                .AsTask().ConfigureAwait(false);
            LogStore.Log(Tag, "BLE zápis od mac=" + mac + " bez odběru (stará relace"
                + " protistrany) → data zahozena, posílám reset relace (kód "
                + result.Status + ")");
        }
        catch (Exception t)
        {
            LogStore.Warn(Tag, "BLE server: SESSION_RESET se nepodařilo poslat", t);
        }
    }

    // ------------------------------------------------------------------ smyčky

    private async Task TickLoopAsync(CancellationToken ct)
    {
        while (_running && !ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TickIntervalMs, ct).ConfigureAwait(false);
                if (!_running)
                    return;
                Action? cb;
                lock (_gate)
                    cb = _onTick;
                try { cb?.Invoke(); }
                catch (Exception t) { LogStore.Warn(Tag, "BLE tick", t); }
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task MonitorLoopAsync(CancellationToken ct)
    {
        while (_running && !ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(MonitorIntervalMs, ct).ConfigureAwait(false);
                if (!_running)
                    return;

                BluetoothAdapter? adapter = null;
                try { adapter = await BluetoothAdapter.GetDefaultAsync().AsTask(ct).ConfigureAwait(false); }
                catch (Exception t) when (t is not OperationCanceledException) { }

                if (adapter is null || !adapter.IsLowEnergySupported)
                {
                    bool wasAdvertising = _advertising;
                    lock (_gate)
                        _advertising = false;
                    _centralOnly = false;
                    if (wasAdvertising)
                        LogStore.Log(Tag, "BLE: adaptér vypnut, spojení se ukončují");
                    continue;
                }

                _centralOnly = !adapter.IsPeripheralRoleSupported;
                bool needServer;
                bool needAdvertising;
                lock (_gate)
                {
                    needServer = !_serverReady && !_serverSetupInProgress
                        && adapter.IsPeripheralRoleSupported;
                    needAdvertising = _serverReady && !_advertising;
                }

                if (needServer)
                    _ = Task.Run(() => SetupServerAsync(ct));
                else if (needAdvertising)
                    StartAdvertisingInternal();

                long now = Environment.TickCount64;
                foreach (BleLink link in SnapshotAllLinks())
                {
                    if (!link.Closed && now - link.LastInbound > LinkIdleTimeoutMs)
                        link.CloseQuietly("žádná data " + (LinkIdleTimeoutMs / 1000)
                            + " s (watchdog)");
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception t)
            {
                LogStore.Warn(Tag, "BLE monitor", t);
            }
        }
    }

    // ------------------------------------------------------------------ pomocné pro transport

    private void DeliverStream(BleLink link)
    {
        Action<Stream, Stream, string?, bool, Action?>? cb;
        lock (_gate)
            cb = _onStream;

        if (cb is null)
            throw new IOException("listener není nastaven");
        cb(link.Input, link.Output, link.Mac, link.Central, link.Close);
    }

    private void RemoveLink(BleLink link)
    {
        lock (_gate)
        {
            if (_centralLinks.TryGetValue(link.Mac, out BleLink? c) && ReferenceEquals(c, link))
                _centralLinks.Remove(link.Mac);
            if (_peripheralLinks.TryGetValue(link.Mac, out BleLink? p) && ReferenceEquals(p, link))
                _peripheralLinks.Remove(link.Mac);
        }
    }

    private bool HasCentralLink(string mac)
    {
        lock (_gate)
            return _centralLinks.TryGetValue(mac, out BleLink? link) && !link.Closed;
    }

    private void RememberPeripheralMtu(string mac, int mtu)
    {
        if (mtu < MinMtu)
            mtu = MinMtu;
        lock (_gate)
            _peripheralMtu[mac] = mtu;
    }

    private List<BleLink> SnapshotAllLinks()
    {
        lock (_gate)
        {
            List<BleLink> list = new(_centralLinks.Count + _peripheralLinks.Count);
            HashSet<BleLink> seen = new();
            foreach (BleLink l in _centralLinks.Values)
                if (seen.Add(l)) list.Add(l);
            foreach (BleLink l in _peripheralLinks.Values)
                if (seen.Add(l)) list.Add(l);
            return list;
        }
    }

    private int OwnTag()
    {
        try
        {
            string id = _ownPeerId ?? IdentityStore.Get().Id;
            return IBleTransport.TagOf(id);
        }
        catch
        {
            return 0;
        }
    }

    private static string NormalizeMac(string? mac)
    {
        if (string.IsNullOrWhiteSpace(mac))
            return "";
        return mac.Trim().ToUpperInvariant();
    }

    private static bool TryParseMac(string mac, out ulong address)
    {
        address = 0;
        string[] parts = mac.Replace('-', ':').Split(':');
        if (parts.Length != 6)
            return false;
        foreach (string part in parts)
        {
            if (part.Length != 2
                || !byte.TryParse(part, NumberStyles.HexNumber,
                    CultureInfo.InvariantCulture, out byte b))
                return false;
            address = (address << 8) | b;
        }
        return true;
    }

    private static string FormatMac(ulong address)
    {
        string hex = address.ToString("X12", CultureInfo.InvariantCulture);
        return hex.Substring(0, 2) + ":" + hex.Substring(2, 2) + ":" + hex.Substring(4, 2)
            + ":" + hex.Substring(6, 2) + ":" + hex.Substring(8, 2) + ":"
            + hex.Substring(10, 2);
    }

    private static string SessionKey(GattSession? session)
    {
        try
        {
            return session?.DeviceId?.Id ?? "?";
        }
        catch
        {
            return "?";
        }
    }

    private static readonly Regex MacRegex = new(
        "(?:[0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static string MacFromSession(GattSession? session)
    {
        string id = SessionKey(session);
        if (id.Length == 0 || id == "?")
            return "";
        Match m = MacRegex.Match(id);
        if (m.Success)
            return m.Value.Replace('-', ':').ToUpperInvariant();
        return "";
    }

    internal static byte[] BufferToBytes(IBuffer? buffer)
    {
        if (buffer is null || buffer.Length == 0)
            return Array.Empty<byte>();
        byte[] data = new byte[buffer.Length];
        using (DataReader reader = DataReader.FromBuffer(buffer))
            reader.ReadBytes(data);
        return data;
    }

    internal static IBuffer BytesToBuffer(byte[] data)
    {
        using DataWriter writer = new();
        writer.WriteBytes(data);
        return writer.DetachBuffer();
    }

    private static async Task<T> WithTimeoutAsync<T>(
        IAsyncOperation<T> operation, int timeoutMs, CancellationToken ct)
    {
        Task<T> task = operation.AsTask(ct);
        return await task.WaitAsync(TimeSpan.FromMilliseconds(timeoutMs), ct)
            .ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ link

    private sealed class BleLink : ITransportLink, IDisposable
    {
        private readonly WinBleTransport _owner;
        private readonly InQueueStream _input = new();
        private readonly OutStream _output;
        private readonly SemaphoreSlim _writeLock = new(1, 1);
        private readonly CancellationTokenSource _cts = new();

        private int _closed;
        private int _started;
        private volatile bool _subscribed;
        private volatile bool _ready;
        private volatile bool _connectedSeen;
        private int _mtu = MinMtu;
        private long _lastInbound = Environment.TickCount64;

        private BluetoothLEDevice? _device;
        private GattSession? _session;
        private GattDeviceService? _service;
        private GattCharacteristic? _rx;
        private GattCharacteristic? _tx;

        private GattSubscribedClient? _client;
        private GattSession? _clientSession;
        private GattLocalCharacteristic? _localTx;
        private readonly string _sessionKey;

        public string Mac { get; }
        public bool Central { get; }
        public string SessionKey => _sessionKey;
        public bool Subscribed => _subscribed;
        public bool Ready => _ready;
        public bool Closed => Volatile.Read(ref _closed) != 0;
        public int Mtu => Math.Max(MinMtu, Volatile.Read(ref _mtu));
        public long LastInbound => Volatile.Read(ref _lastInbound);
        public CancellationToken Token => _cts.Token;

        public Stream Input => _input;
        public Stream Output => _output;
        public string Transport => "BLE";
        public bool Initiator => Central;
        public string? BtMac => Mac;
        public bool IsSocket => false;

        public BleLink(WinBleTransport owner, string mac, bool central,
            GattSubscribedClient? client, GattLocalCharacteristic? localTx)
        {
            _owner = owner;
            Mac = mac;
            Central = central;
            _client = client;
            _localTx = localTx;
            _output = new OutStream(this);
            _sessionKey = client is not null ? SessionKey(client.Session) : "?";
        }

        public bool MatchesClient(GattSubscribedClient client)
        {
            if (_client is null)
                return false;
            if (ReferenceEquals(_client, client))
                return true;
            try
            {
                return string.Equals(SessionKey(_client.Session), SessionKey(client.Session),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        public void SetMtu(int value)
        {
            int mtu = Math.Max(MinMtu, value);
            Volatile.Write(ref _mtu, mtu);
            if (!Central)
                _owner.RememberPeripheralMtu(Mac, mtu);
        }

        public int MaxPayload()
        {
            return Math.Min(MaxAttrLen, Math.Max(20, Mtu - 3));
        }

        public void MarkSubscribed() => _subscribed = true;

        public void AttachDevice(BluetoothLEDevice device)
        {
            _device = device;
            try { device.ConnectionStatusChanged += OnDeviceConnectionStatusChanged; } catch { }
            try
            {
                if (device.ConnectionStatus == BluetoothConnectionStatus.Connected)
                    _connectedSeen = true;
            }
            catch { }
        }

        public void AttachSession(GattSession session)
        {
            _session = session;
            try
            {
                session.MaxPduSizeChanged += OnSessionMaxPduSizeChanged;
                session.SessionStatusChanged += OnSessionStatusChanged;
            }
            catch { }
            try { SetMtu(session.MaxPduSize); } catch { }
        }

        public void AttachService(GattDeviceService service)
        {
            _service = service;
        }

        public void AttachCentralCharacteristics(
            GattDeviceService service, GattCharacteristic rx, GattCharacteristic tx)
        {
            _service = service;
            _rx = rx;
            _tx = tx;
            try { tx.ValueChanged += OnTxValueChanged; } catch { }
        }

        public void AttachClient(GattSubscribedClient client)
        {
            _client = client;
            try
            {
                _clientSession = client.Session;
                client.MaxNotificationSizeChanged += OnClientMaxNotificationSizeChanged;
                if (_clientSession is not null)
                    _clientSession.SessionStatusChanged += OnSessionStatusChanged;
            }
            catch { }
        }

        private void OnDeviceConnectionStatusChanged(BluetoothLEDevice sender, object args)
        {
            try
            {
                if (Closed)
                    return;
                if (sender.ConnectionStatus == BluetoothConnectionStatus.Connected)
                {
                    _connectedSeen = true;
                    LogStore.Log(Tag, "BLE centrální stav " + Mac + ": připojeno");
                }
                else
                {
                    LogStore.Log(Tag, "BLE centrální stav " + Mac + ": odpojeno");
                    if (_connectedSeen)
                        CloseQuietly("centrální GATT odpojeno");
                }
            }
            catch (Exception t)
            {
                LogStore.Warn(Tag, "BLE centrální stav", t);
            }
        }

        private void OnSessionMaxPduSizeChanged(GattSession sender, object args)
        {
            try
            {
                if (Closed)
                    return;
                SetMtu(sender.MaxPduSize);
                LogStore.Log(Tag, "BLE " + Mac + ": MTU=" + sender.MaxPduSize);
            }
            catch { }
        }

        private void OnClientMaxNotificationSizeChanged(GattSubscribedClient sender, object args)
        {
            try
            {
                if (Closed)
                    return;
                int size = sender.MaxNotificationSize;
                if (size > 0)
                    SetMtu(size + 3);
                LogStore.Log(Tag, "BLE server: MTU=" + Mtu + " mac=" + Mac);
            }
            catch { }
        }

        private void OnSessionStatusChanged(GattSession sender, GattSessionStatusChangedEventArgs args)
        {
            try
            {
                if (Closed)
                    return;
                if (args.Status == GattSessionStatus.Closed && (_connectedSeen || _ready))
                {
                    if (Central)
                        CloseQuietly("GATT session uzavřena");
                    else
                        CloseQuietly("periferní GATT odpojeno");
                }
            }
            catch { }
        }

        private void OnTxValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
        {
            try
            {
                if (Closed)
                    return;
                byte[] data = BufferToBytes(args.CharacteristicValue);
                if (data.Length > 0)
                    Deliver(data);
            }
            catch (Exception t)
            {
                LogStore.Warn(Tag, "BLE " + Mac + ": ValueChanged", t);
            }
        }

        public void Deliver(byte[] value)
        {
            if (Closed || value is null || value.Length == 0)
                return;
            Volatile.Write(ref _lastInbound, Environment.TickCount64);
            _input.Offer(value);
        }

        public void StartIfReady(bool centralReady)
        {
            if (Closed || !_subscribed)
                return;
            if (Central && !centralReady)
                return;
            if (Interlocked.Exchange(ref _started, 1) != 0)
                return;
            _ready = true;
            LogStore.Log(Tag, "BLE link připraven mac=" + Mac
                + " role=" + (Central ? "centrální" : "periferní")
                + " MTU=" + Mtu);
            try
            {
                _owner.DeliverStream(this);
            }
            catch (Exception t)
            {
                LogStore.Warn(Tag, "BLE link " + Mac + " nelze předat enginu", t);
                CloseQuietly("engine odmítl link");
            }
        }

        // ---------------- zápis

        public async Task SendBytesAsync(byte[] data, CancellationToken ct)
        {
            if (Closed)
                throw new IOException("BLE link uzavřen");
            int offset = 0;
            while (offset < data.Length)
            {
                if (Closed)
                    throw new IOException("BLE link uzavřen");
                int chunkLen = MaxPayload();
                int n = Math.Min(chunkLen, data.Length - offset);
                byte[] chunk = new byte[n];
                System.Buffer.BlockCopy(data, offset, chunk, 0, n);
                await SendChunkAsync(chunk, ct).ConfigureAwait(false);
                offset += n;
            }
        }

        private async Task SendChunkAsync(byte[] chunk, CancellationToken ct)
        {
            if (chunk.Length > MaxAttrLen)
            {
                throw new IOException("BLE blok " + chunk.Length + " B je delší než "
                    + MaxAttrLen + " B");
            }

            using CancellationTokenSource linked =
                CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);
            CancellationToken token = linked.Token;

            try
            {
                await _writeLock.WaitAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                throw new IOException("BLE link uzavřen");
            }

            try
            {
                long deadline = Environment.TickCount64 + BusyRetryMs;
                int tries = 0;
                while (true)
                {
                    if (Closed)
                        throw new IOException("BLE link uzavřen");
                    if (!_subscribed)
                        throw new IOException("BLE notifikace nejsou zapnuté");

                    tries++;
                    GattCommunicationStatus status;
                    try
                    {
                        status = await SubmitAsync(chunk, token).ConfigureAwait(false);
                    }
                    catch (TimeoutException)
                    {
                        throw new IOException("BLE zápis timeout " + WriteTimeoutMs + " ms");
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (OperationCanceledException)
                    {
                        throw new IOException("BLE link uzavřen");
                    }
                    catch (IOException)
                    {
                        throw;
                    }
                    catch (Exception t)
                    {
                        if (Environment.TickCount64 >= deadline)
                        {
                            throw new IOException((Central
                                ? "writeCharacteristic odmítnuto"
                                : "notifyCharacteristicChanged odmítnuto")
                                + " (pokusů " + tries + "): " + t.Message, t);
                        }
                        try { await Task.Delay(BusyRetryStepMs, token).ConfigureAwait(false); }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                        catch (OperationCanceledException) { throw new IOException("BLE link uzavřen"); }
                        continue;
                    }

                    if (status == GattCommunicationStatus.Success)
                        return;

                    bool retryable = status == GattCommunicationStatus.Unreachable
                        || status == GattCommunicationStatus.ProtocolError;
                    if (!retryable || Environment.TickCount64 >= deadline)
                    {
                        throw new IOException((Central
                            ? "writeCharacteristic odmítnuto"
                            : "notifyCharacteristicChanged odmítnuto")
                            + " (kód " + status + ", pokusů " + tries + ")");
                    }
                    try { await Task.Delay(BusyRetryStepMs, token).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (OperationCanceledException) { throw new IOException("BLE link uzavřen"); }
                }
            }
            finally
            {
                try { _writeLock.Release(); } catch { }
            }
        }

        private async Task<GattCommunicationStatus> SubmitAsync(
            byte[] chunk, CancellationToken token)
        {
            if (Closed)
                throw new IOException("BLE link uzavřen");
            IBuffer buffer = BytesToBuffer(chunk);

            if (Central)
            {
                GattCharacteristic? rx = _rx;
                if (rx is null)
                    throw new IOException("chybí RX charakteristika");
                GattWriteResult result = await WithTimeoutAsync(
                    rx.WriteValueWithResultAsync(buffer, GattWriteOption.WriteWithResponse),
                    WriteTimeoutMs, token).ConfigureAwait(false);
                return result.Status;
            }
            else
            {
                GattLocalCharacteristic? tx = _localTx;
                GattSubscribedClient? client = _client;
                if (tx is null)
                    throw new IOException("chybí TX charakteristika");
                if (client is null)
                    throw new IOException("klient není přihlášen k odběru");
                GattClientNotificationResult result = await WithTimeoutAsync(
                    tx.NotifyValueAsync(buffer, client),
                    WriteTimeoutMs, token).ConfigureAwait(false);
                return result.Status;
            }
        }

        // ---------------- zavření

        public void Retire(string? reason)
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0)
                return;
            _ready = false;
            _subscribed = false;
            try { _cts.Cancel(); } catch { }
            _input.Eof();
            _owner.RemoveLink(this);
            DetachEvents();
            LogStore.Log(Tag, "BLE link ukončen mac=" + Mac
                + (reason is null ? "" : " | důvod: " + reason));
        }

        public void CloseQuietly(string? reason)
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0)
                return;
            _ready = false;
            _subscribed = false;
            try { _cts.Cancel(); } catch { }
            _input.Eof();
            _owner.RemoveLink(this);
            DetachEvents();

            if (Central)
            {
                GattSession? session = _session;
                if (session is not null)
                {
                    try { session.MaintainConnection = false; } catch { }
                    try { session.Dispose(); } catch { }
                }
                try { _service?.Dispose(); } catch { }
                try { _device?.Dispose(); } catch { }
            }
            else
            {
                // Fyzické spojení může sdílet i centrální link ke stejnému MAC.
                if (!_owner.HasCentralLink(Mac))
                {
                    try
                    {
                        if (_clientSession is not null)
                        {
                            _clientSession.MaintainConnection = false;
                            _clientSession.Dispose();
                        }
                    }
                    catch { }
                }
            }

            LogStore.Log(Tag, "BLE link uzavřen mac=" + Mac
                + (reason is null ? "" : " | důvod: " + reason));
        }

        private void DetachEvents()
        {
            BluetoothLEDevice? device = _device;
            if (device is not null)
            {
                try { device.ConnectionStatusChanged -= OnDeviceConnectionStatusChanged; } catch { }
            }
            GattCharacteristic? tx = _tx;
            if (tx is not null)
            {
                try { tx.ValueChanged -= OnTxValueChanged; } catch { }
            }
            GattSession? session = _session;
            if (session is not null)
            {
                try { session.MaxPduSizeChanged -= OnSessionMaxPduSizeChanged; } catch { }
                try { session.SessionStatusChanged -= OnSessionStatusChanged; } catch { }
            }
            GattSubscribedClient? client = _client;
            if (client is not null)
            {
                try { client.MaxNotificationSizeChanged -= OnClientMaxNotificationSizeChanged; } catch { }
            }
            GattSession? clientSession = _clientSession;
            if (clientSession is not null && !ReferenceEquals(clientSession, session))
            {
                try { clientSession.SessionStatusChanged -= OnSessionStatusChanged; } catch { }
            }
        }

        public void Close() => CloseQuietly(null);

        public void Dispose() => CloseQuietly(null);
    }

    // ------------------------------------------------------------------ proudy

    private sealed class InQueueStream : Stream
    {
        private readonly Channel<byte[]> _channel = Channel.CreateUnbounded<byte[]>(
            new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false,
                AllowSynchronousContinuations = false
            });
        private byte[]? _current;
        private int _pos;

        public void Offer(byte[] data)
        {
            if (data is null || data.Length == 0)
                return;
            try { _channel.Writer.TryWrite(data); } catch { }
        }

        public void Eof()
        {
            try { _channel.Writer.TryComplete(); } catch { }
        }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (buffer.Length == 0)
                return 0;
            while (true)
            {
                if (_current is not null)
                {
                    int n = Math.Min(buffer.Length, _current.Length - _pos);
                    _current.AsMemory(_pos, n).CopyTo(buffer);
                    _pos += n;
                    if (_pos >= _current.Length)
                    {
                        _current = null;
                        _pos = 0;
                    }
                    return n;
                }

                byte[]? next;
                try
                {
                    if (!await _channel.Reader.WaitToReadAsync(cancellationToken)
                        .ConfigureAwait(false))
                        return 0;
                    if (!_channel.Reader.TryRead(out next))
                        continue;
                }
                catch (ChannelClosedException)
                {
                    return 0;
                }

                if (next.Length == 0)
                    return 0;
                _current = next;
                _pos = 0;
            }
        }

        public override Task<int> ReadAsync(
            byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            return ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None)
                .AsTask().GetAwaiter().GetResult();
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();
    }

    private sealed class OutStream : Stream
    {
        private readonly BleLink _link;
        private readonly object _bufferGate = new();
        private readonly MemoryStream _buffer = new();

        public OutStream(BleLink link)
        {
            _link = link;
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            Append(buffer.AsSpan(offset, count));
        }

        public override ValueTask WriteAsync(
            ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Append(buffer.Span);
            return ValueTask.CompletedTask;
        }

        public override Task WriteAsync(
            byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Append(buffer.AsSpan(offset, count));
            return Task.CompletedTask;
        }

        public override void WriteByte(byte value)
        {
            lock (_bufferGate)
                _buffer.WriteByte(value);
        }

        private void Append(ReadOnlySpan<byte> data)
        {
            if (data.Length == 0)
                return;
            lock (_bufferGate)
                _buffer.Write(data);
        }

        public override async Task FlushAsync(CancellationToken cancellationToken)
        {
            byte[] data;
            lock (_bufferGate)
            {
                if (_buffer.Length == 0)
                    return;
                data = _buffer.ToArray();
                _buffer.SetLength(0);
            }
            await _link.SendBytesAsync(data, cancellationToken).ConfigureAwait(false);
        }

        public override void Flush()
        {
            FlushAsync(CancellationToken.None).GetAwaiter().GetResult();
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
