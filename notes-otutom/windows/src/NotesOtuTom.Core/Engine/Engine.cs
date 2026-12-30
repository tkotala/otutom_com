using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NotesOtuTom.Core.Net;
using DataContact = NotesOtuTom.Core.Data.Contact;
using DataDb = NotesOtuTom.Core.Data.Db;
using DataGroup = NotesOtuTom.Core.Data.Group;
using DataMember = NotesOtuTom.Core.Data.Member;
using DataMessage = NotesOtuTom.Core.Data.Message;
using DataNote = NotesOtuTom.Core.Data.Note;
using DataPendingRequest = NotesOtuTom.Core.Data.PendingRequest;
using CodecMessage = NotesOtuTom.Core.Message;
using CodecGroup = NotesOtuTom.Core.Group;
using CodecMember = NotesOtuTom.Core.Member;
using CodecNote = NotesOtuTom.Core.Note;

namespace NotesOtuTom.Core.Engine;

/// <summary>
/// Síťový engine: TCP (LAN/Tailscale), Bluetooth, kontaktní protokol, skupiny
/// a soubory (přepis androidího net/Engine.java).
/// </summary>
public sealed partial class Engine
{
    private const string TAG = "VatraEngine";

    public const int AddrConnected = 2;
    public const int AddrTrying = 1;
    public const int AddrFailed = 0;

    public const int ADDR_CONNECTED = AddrConnected;
    public const int ADDR_TRYING = AddrTrying;
    public const int ADDR_FAILED = AddrFailed;

    public const int InvitePending = 0;
    public const int InviteAccepted = 1;
    public const int InviteDeclined = 2;

    public const int INVITE_PENDING = InvitePending;
    public const int INVITE_ACCEPTED = InviteAccepted;
    public const int INVITE_DECLINED = InviteDeclined;

    private readonly Prefs _prefs;
    private readonly DataDb _db;
    private readonly IBleTransport? _ble;
    private readonly INotifier? _notifier;
    /// <summary>TCP port tohoto zařízení; výchozí je síťová konstanta protokolu.</summary>
    private readonly int _port;

    private readonly object _lifecycleGate = new();
    private readonly object _settingsGate = new();
    private readonly object _controlGate = new();
    private readonly object _lanGate = new();

    private ConnectionIdentity? _connIdentity;
    private IdentityStore.Identity? _identity;
    private LanTransport? _lan;
    private Discovery? _discovery;
    private bool _bleStarted;
    private volatile bool _running;
    private CancellationTokenSource? _loopsCts;
    private Task? _keepaliveTask;
    private Task? _retryTask;
    private int _bleCallbackRegistered;

    /// <summary>Primární datové spojení: LAN/Tailscale má přednost, jinak Bluetooth.</summary>
    private readonly ConcurrentDictionary<string, Connection> _connections = new(StringComparer.Ordinal);
    /// <summary>Trvale otevřené BLE GATT spojení (nejvýš jedno na peer).</summary>
    private readonly ConcurrentDictionary<string, Connection> _bleConnections = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SeenPeer> _seen = new(StringComparer.Ordinal);
    /// <summary>Neznámá BLE zařízení, která neodpověděla na handshake: MAC → {počet, odloženo do, poslední pokus}.</summary>
    private readonly ConcurrentDictionary<string, long[]> _bleUnknownFail = new(StringComparer.Ordinal);
    private const long BleUnknownBackoffMs = 10 * 60_000L;
    private const long BleUnknownRetryMs = 30_000L;
    private const long SeenTtlMs = 5 * 60_000L;
    private readonly ConcurrentDictionary<string, long> _connectAttempts = new(StringComparer.Ordinal);
    /// <summary>Zařízení, u kterých se právě zkoušejí adresy; nedostupných bývá víc a každá trvá až 8 s.</summary>
    private readonly ConcurrentDictionary<string, bool> _connecting = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, long> _lanUpgrades = new(StringComparer.Ordinal);
    /// <summary>ID zpráv čekajících na potvrzení → [nejbližší pokus, počet pokusů].</summary>
    private readonly ConcurrentDictionary<string, long[]> _receiptRetries = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, long> _syncTimes = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, long> _fileRequests = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Transfer> _transfers = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, long> _noteFileRequests = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Transfer> _noteTransfers = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _backfills = new(StringComparer.Ordinal);
    /// <summary>Běží příjem historické dávky: klíč peerId:groupId.</summary>
    private readonly ConcurrentDictionary<string, byte> _historyIncoming = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, long> _historyUiRefresh = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, TransferProgress> _transferProgress = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SeenPeer> _nearbyIntent = new(StringComparer.Ordinal);
    /// <summary>Právě odesílané soubory (id:peer).</summary>
    private readonly ConcurrentDictionary<string, byte> _outgoingStreams = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _manualHosts = new(StringComparer.Ordinal);
    /// <summary>Probíhající párování podle peerId (nebo "host:" + IP).</summary>
    private readonly ConcurrentDictionary<string, Pairing> _pairings = new(StringComparer.Ordinal);
    /// <summary>Poslední výsledek TCP pokusu podle hostu: kladný čas = úspěch, záporný = selhání.</summary>
    private readonly ConcurrentDictionary<string, long> _hostResults = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, long> _removedNotices = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, long> _leftNotices = new(StringComparer.Ordinal);

    public Action<int>? StateListener { get; set; }
    public event Action<int>? ConnectionsChanged;

    public Prefs Prefs => _prefs;
    public DataDb Db => _db;
    public bool IsRunning => _running;

    /// <summary>Port, na kterém engine poslouchá a který inzeruje protějšku.</summary>
    public int Port => _port;

    public Engine()
        : this(new Prefs(), null, null, null)
    {
    }

    public Engine(Prefs prefs, DataDb? db = null, IBleTransport? ble = null,
        INotifier? notifier = null, int port = NetInfo.DefaultPort)
    {
        ArgumentNullException.ThrowIfNull(prefs);
        if (port < 1 || port > 65535)
            throw new ArgumentOutOfRangeException(nameof(port));
        _prefs = prefs;
        _port = port;
        string? dir = Path.GetDirectoryName(prefs.FilePath);
        if (string.IsNullOrWhiteSpace(dir))
            dir = AppInfo.DataDir;
        _db = db ?? new DataDb(Path.Combine(dir!, "vatra.db"));
        _db.TagsChanged += rows => _ = Task.Run(() => ShareTags(rows, null));
        Plugins = new NotesOtuTom.Core.Plugins.PluginStore(Path.Combine(dir!, "doplnky"), AppInfo.VersionName, "windows");
        _ble = ble;
        _notifier = notifier;
    }

    public Engine(string dataDir, IBleTransport? ble = null, INotifier? notifier = null,
        int port = NetInfo.DefaultPort)
        : this(new Prefs(dataDir), null, ble, notifier, port)
    {
    }

    public void SetStateListener(Action<int>? l) => StateListener = l;

    // ------------------------------------------------------------------ životní cyklus

    public void Start()
    {
        lock (_lifecycleGate)
        {
            if (_running)
                return;
            IdentityStore.Identity id;
            try
            {
                id = EnsureIdentity();
            }
            catch (Exception t)
            {
                LogStore.Warn(TAG, "Bez identity nelze spustit síť", t);
                return;
            }

            try { _notifier?.Init(); }
            catch (Exception t) { LogStore.Warn(TAG, "Notifier.Init", t); }

            try { MigrateCustomAddresses(); }
            catch (Exception t) { LogStore.Warn(TAG, "převod vlastních adres", t); }
            try { CleanupOrphanMembers(); }
            catch (Exception t) { LogStore.Warn(TAG, "úklid členů", t); }

            _running = true;
            try
            {
                LanTransport lan = EnsureLan();
                lan.LocalName = _prefs.Name();
                if (!lan.IsRunning)
                    lan.Start();
            }
            catch (Exception t)
            {
                LogStore.Warn(TAG, "TCP server", t);
            }

            var cts = new CancellationTokenSource();
            _loopsCts = cts;
            _keepaliveTask = Task.Factory.StartNew(
                () => KeepaliveLoop(cts.Token), CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
            _retryTask = Task.Factory.StartNew(
                () => ReceiptRetryLoop(cts.Token), CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);

            try
            {
                foreach (DataMessage m in _db.GetUnconfirmedOutgoing(300))
                    ScheduleReceiptRetry(m.Id);
            }
            catch (Exception t)
            {
                LogStore.Warn(TAG, "obnova čekajících potvrzení", t);
            }

            ApplySettingsNow();
            try { _db.CleanupInvites(); }
            catch (Exception t) { LogStore.Warn(TAG, "úklid pozvánek", t); }

            SchedulePluginMerge();
            LogStore.Log(TAG, "engine start, " + AppInfo.VersionLabel + ", ID " + id.Id);
        }
    }

    public void Stop()
    {
        lock (_lifecycleGate)
        {
            if (!_running)
                return;
            _running = false;
            try { _loopsCts?.Cancel(); } catch { }
            _loopsCts = null;
            _keepaliveTask = null;
            _retryTask = null;

            LanTransport? lan;
            lock (_lanGate)
            {
                lan = _lan;
                _lan = null;
            }
            try { lan?.Stop(); } catch { }

            lock (_settingsGate)
            {
                try { _discovery?.Stop(); } catch { }
                _discovery = null;
                try { _ble?.Stop(); } catch { }
                _bleStarted = false;
            }

            foreach (Connection c in _connections.Values)
            {
                try { c.Close(null); } catch { }
            }
            _connections.Clear();
            foreach (Connection c in _bleConnections.Values)
            {
                try { c.Close(null); } catch { }
            }
            _bleConnections.Clear();
            NotifyConnections();
            LogStore.Log(TAG, "engine stop");
        }
    }

    /// <summary>Reaguje na změnu přepínačů v nastavení (vždy mimo hlavní vlákno).</summary>
    public void ApplySettings()
    {
        RunControl(ApplySettingsNow);
    }

    private void RunControl(Action action)
    {
        try
        {
            _ = Task.Run(() =>
            {
                lock (_controlGate)
                {
                    try
                    {
                        action();
                    }
                    catch (Exception t)
                    {
                        LogStore.Warn(TAG, "control", t);
                    }
                }
            });
        }
        catch (Exception t)
        {
            LogStore.Warn(TAG, "applySettings", t);
        }
    }

    private void ApplySettingsNow()
    {
        if (!_running)
            return;

        lock (_settingsGate)
        {
            if (!_running)
                return;
            if (_prefs.LanEnabled())
            {
                StartDiscoveryLocked();
            }
            else
            {
                try { _discovery?.Stop(); } catch { }
                _discovery = null;
            }

            if (_prefs.BtEnabled())
            {
                StartBluetoothLocked();
            }
            else
            {
                try { _ble?.Stop(); } catch { }
                _bleStarted = false;
                foreach (Connection c in _bleConnections.Values)
                {
                    try { c.Close(new IOException("Bluetooth vypnuto v nastavení")); } catch { }
                }
            }

            if (_discovery != null)
            {
                _discovery.SetInterval(_prefs.Eco() ? 90 : 30);
                _discovery.SetExtraAddresses(_prefs.CustomAddresses());
            }
        }

        LogStore.Log(TAG, "nastavení sítě: LAN=" + (_prefs.LanEnabled() ? "zap" : "vyp")
            + " Bluetooth=" + (_prefs.BtEnabled() ? "zap" : "vyp")
            + " režim=" + (_prefs.Eco() ? "úsporný" : "normální")
            + " adresy=" + _prefs.CustomAddresses().Count
            + " | důvod: " + (_prefs.LanEnabled()
                ? "LAN/Tailscale má přednost pro data; " : "LAN vypnuta v nastavení; ")
            + (_prefs.BtEnabled()
                ? "BLE běží souběžně s LAN" : "Bluetooth vypnuto v nastavení"));
        RefreshEndpoints();
    }

    private void RefreshEndpoints()
    {
        foreach (Connection c in _connections.Values)
        {
            if (c.PeerId is null)
                continue;
            DataContact? ct = _db.GetContact(c.PeerId);
            if (ct != null && ct.Accepted() && c.Handshaken)
                SendContactAccept(c);
        }
    }

    private void StartDiscoveryLocked()
    {
        if (_discovery != null)
            return;
        IdentityStore.Identity id = EnsureIdentity();
        try
        {
            var d = new Discovery(id.Id, _prefs.Name(), _port, OnPeerSeen);
            d.SetExtraAddresses(_prefs.CustomAddresses());
            d.Start();
            _discovery = d;
        }
        catch (Exception t)
        {
            LogStore.Warn(TAG, "Discovery", t);
            _discovery = null;
        }
    }

    private void OnPeerSeen(SeenPeer peer)
    {
        if (peer.Id is null)
            return;
        if (_seen.TryGetValue(peer.Id, out SeenPeer? old))
            _seen[peer.Id] = old.Merge(peer);
        else
            _seen[peer.Id] = peer;

        DataContact? ct = _db.GetContact(peer.Id);
        if (ct != null)
        {
            if (peer.Addresses.Count > 0)
                _db.MergeContactEndpoints(peer.Id, peer.Addresses.ToList(), null);
            if (ct.Accepted())
            {
                if (!_connections.TryGetValue(peer.Id, out Connection? c) || c.IsClosed)
                    EnsureConnected(peer.Id);
            }
        }
        Bus.Post(Bus.REFRESH, null);
    }

    private void StartBluetoothLocked()
    {
        if (_ble == null)
            return;
        try
        {
            if (Interlocked.Exchange(ref _bleCallbackRegistered, 1) == 0
                && _ble is IBleTransportCallbacks callbacks)
            {
                callbacks.SetListener(
                    OnBleStream,
                    mac => IsBleConnected(mac),
                    tag => IsKnownBleTag(tag),
                    OnBleNearby,
                    OnBleTick);
            }
            if (!_bleStarted)
            {
                _ble.Start();
                _bleStarted = true;
            }
        }
        catch (Exception t)
        {
            LogStore.Warn(TAG, "Bluetooth", t);
        }
    }

    // ---------------- BLE most z platformního transportu ----------------

    private bool IsBleConnected(string? mac)
    {
        if (mac is null)
            return false;
        return HasBleMac(mac);
    }

    private bool IsKnownBleTag(int tag) => tag != 0 && ContactIdForTag(tag) != null;

    /// <summary>
    /// Vstup pro BLE transport: nový proud převedený na Connection.
    /// </summary>
    public void OnBleStream(Stream input, Stream output, string? mac, bool initiator,
        Action? closeAction = null)
    {
        try
        {
            var link = new StreamTransportLink(input, output, "BLE", initiator, null, mac,
                false, closeAction);
            Connection c = new Connection(link, ConnIdentity);
            AttachConnection(c);
            _ = c.StartWithHelloAsync(CreateHello(Protocol.FlagBt));
        }
        catch (Exception t)
        {
            LogStore.Warn(TAG, "BLE stream", t);
            try { closeAction?.Invoke(); }
            catch { }
            try { input.Dispose(); } catch { }
            try { output.Dispose(); } catch { }
        }
    }

    /// <summary>Callback BLE transportu: v okolí spatřeno zařízení s naším tagem.</summary>
    public void OnBleNearby(string mac, int tag, int rssi)
    {
        if (string.IsNullOrEmpty(mac))
            return;
        // Zařízení s touto MAC už známe z handshake: obnovit „naposledy viděno“,
        // aby v seznamu okolí zůstalo, dokud vysílá.
        long seenNow = NowMillis();
        foreach (SeenPeer sp in _seen.Values)
        {
            if (sp.BtMac != null && string.Equals(sp.BtMac, mac, StringComparison.OrdinalIgnoreCase)
                && seenNow - sp.LastSeen > 30_000L)
            {
                _seen[sp.Id] = sp.Touched(seenNow);
            }
        }
        // S tímto MAC už běží hotové BLE spojení – nic dalšího.
        if (HasBleMac(mac))
            return;
        string? pid = tag == 0 ? null : ContactIdForTag(tag);
        DataContact? ct = pid == null ? null : _db.GetContact(pid);
        if (ct != null)
        {
            if (ct.Accepted())
            {
                string old = ct.BtAddress ?? "";
                if (!string.Equals(mac, old, StringComparison.OrdinalIgnoreCase))
                    _db.MergeContactEndpoints(pid!, null, mac);
                if (!HasBleConnection(pid!) && _ble != null)
                {
                    lock (_settingsGate)
                    {
                        if (_bleStarted)
                            _ble.ConnectTo(mac);
                    }
                }
            }
            return;
        }
        if (!RecentlyDiscoveredBle(mac))
        {
            long now = NowMillis();
            long[] f = _bleUnknownFail.GetOrAdd(
                mac.ToUpperInvariant(), _ => new long[3]);
            bool attempt;
            lock (f)
            {
                // Odložené zařízení (opakovaně bez handshake) a pokus, který
                // ještě běží, nezkoušíme znovu – skener hlásí MAC každé 2 s.
                attempt = now >= f[1] && now - f[2] >= BleUnknownRetryMs;
                if (attempt)
                    f[2] = now;
            }
            if (!attempt)
                return;
            LogStore.Log(TAG, "BLE v okolí: neznámé zařízení mac=" + mac
                + " → zjišťuji identitu");
            lock (_settingsGate)
            {
                if (_bleStarted)
                    _ble?.ConnectTo(mac);
            }
        }
    }

    /// <summary>
    /// Neznámé zařízení s naší BLE službou neodpovědělo na úvodní handshake. Po druhém
    /// neúspěchu ho na 10 minut odložíme, ať se baterie a log nezahltí opakováním.
    /// </summary>
    private void NoteUnknownBleFailure(string mac)
    {
        long[] f = _bleUnknownFail.GetOrAdd(
            mac.ToUpperInvariant(), _ => new long[3]);
        lock (f)
        {
            f[0]++;
            if (f[0] >= 2)
            {
                f[1] = NowMillis() + BleUnknownBackoffMs;
                LogStore.Log(TAG, "BLE zařízení mac=" + mac + " odloženo na 10 min | důvod: "
                    + f[0] + "× bez úvodního handshake – nejspíš jiná aplikace nebo starší verze"
                    + " (např. BriarTK) se stejnou službou, nebo zařízení v Notes OtuTom není spárované"
                    + " | další krok: spárujte ho přes Přidat zařízení, případně aktualizujte aplikaci");
                f[0] = 0;
            }
        }
    }

    /// <summary>Periodický BLE tick: doplní chybějící BLE spojení kontaktům.</summary>
    public void OnBleTick()
    {
        if (!_bleStarted || _ble == null)
            return;
        foreach (DataContact ct in _db.GetContacts())
        {
            if (!ct.Accepted())
                continue;
            if (string.IsNullOrEmpty(ct.BtAddress))
                continue;
            if (!HasBleConnection(ct.Id))
                _ble.ConnectTo(ct.BtAddress);
        }
    }

    private bool HasBleMac(string? mac)
    {
        if (mac is null)
            return false;
        foreach (Connection c in _bleConnections.Values)
        {
            if (!c.IsClosed && c.Handshaken && c.BtMac != null
                && string.Equals(mac, c.BtMac, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private bool RecentlyDiscoveredBle(string? mac)
    {
        if (mac is null)
            return false;
        long now = NowMillis();
        foreach (SeenPeer p in _seen.Values)
        {
            if (p.BtMac != null
                && string.Equals(p.BtMac, mac, StringComparison.OrdinalIgnoreCase)
                && now - p.LastSeen < 10 * 60_000L)
                return true;
        }
        return false;
    }

    private string? ContactIdForTag(int tag)
    {
        if (tag == 0)
            return null;
        foreach (DataContact ct in _db.GetContacts())
        {
            if (ct.Accepted() && IBleTransport.TagOf(ct.Id) == tag)
                return ct.Id;
        }
        return null;
    }

    private void OnIncomingLan(Connection c)
    {
        AttachConnection(c);
    }

    private void AttachConnection(Connection c)
    {
        c.EcoMode = _prefs.Eco();
        c.OnHandshake += OnHandshake;
        c.OnFrame += OnFrame;
        c.OnClosed += OnClosed;
    }

    private int _lastReady = -1;

    private void KeepaliveLoop(CancellationToken ct)
    {
        while (_running && !ct.IsCancellationRequested)
        {
            try
            {
                if (ct.WaitHandle.WaitOne(_prefs.Eco() ? 60_000 : 30_000))
                    return;
            }
            catch
            {
                return;
            }
            if (!_running)
                return;

            lock (_settingsGate)
            {
                if (_prefs.LanEnabled() && _discovery == null)
                    StartDiscoveryLocked();
                if (_prefs.BtEnabled())
                    StartBluetoothLocked();
            }

            // Síť nebo Bluetooth mohl vypnout systém: ikony v menu se mají přebarvit.
            int ready = (LanReady() ? 1 : 0) + (BtReady() ? 2 : 0);
            if (ready != _lastReady)
            {
                _lastReady = ready;
                Bus.Post(Bus.CONNECTION, null);
            }

            long now = Connection.Clock();
            long silentLimit = _prefs.Eco() ? 240_000L : 100_000L;
            var all = new List<Connection>(_connections.Values);
            foreach (Connection c in _bleConnections.Values)
            {
                if (!all.Contains(c))
                    all.Add(c);
            }
            foreach (Connection c in all)
            {
                if (c.IsClosed || !c.Handshaken)
                    continue;
                if (now - c.LastActivity > silentLimit)
                {
                    LogStore.Log(TAG, "spojení " + c.Transport + " mlčí "
                        + ((now - c.LastActivity) / 1000) + " s"
                        + " peer=" + NetInfo.ShortId(c.PeerId)
                        + " → uzavírám, data převezme druhá cesta");
                    try { c.Close(new IOException("peer dlouho neodpovídá")); }
                    catch { }
                    continue;
                }
                try { c.Ping(); }
                catch { }
            }

            try
            {
                foreach (DataContact contact in _db.GetContacts())
                {
                    if (!contact.Accepted())
                        continue;
                    EnsureConnected(contact.Id);
                }
            }
            catch (Exception t)
            {
                LogStore.Warn(TAG, "keepalive kontakty", t);
            }

            foreach (Connection c in _connections.Values)
            {
                if (c.IsClosed || !c.Handshaken)
                    continue;
                if (IsBtTransport(c.Transport) && c.PeerId != null)
                {
                    try { TryLanUpgrade(c.PeerId); }
                    catch (Exception t) { LogStore.Warn(TAG, "LAN upgrade", t); }
                }
            }
        }
    }

    private Hello CreateHello(int flags)
    {
        IdentityStore.Identity id = EnsureIdentity();
        return new Hello(id.Pub, _prefs.Name(), _port,
            Crypto.Random(16), flags);
    }

    private LanTransport EnsureLan()
    {
        lock (_lanGate)
        {
            if (_lan != null)
                return _lan;
            var lan = new LanTransport(ConnIdentity, _prefs.Name(), _port);
            lan.IncomingConnection += OnIncomingLan;
            _lan = lan;
            return lan;
        }
    }

    private IdentityStore.Identity EnsureIdentity()
    {
        if (_identity != null)
            return _identity;
        lock (_lanGate)
        {
            if (_identity != null)
                return _identity;
            IdentityStore.Identity id = IdentityStore.Get(_prefs);
            _identity = id;
            _connIdentity = new ConnectionIdentity(id.Id, id.Pub, id.Priv);
            return id;
        }
    }

    private ConnectionIdentity ConnIdentity => EnsureIdentity() is { } _
        ? _connIdentity!
        : throw new InvalidOperationException();

    // ------------------------------------------------------------------ Connection.Host

    private const long SimultaneousMs = 15_000;
    private const long BleSilentMs = 75_000;

    /// <summary>
    /// Má nové spojení nahradit dosavadní? Při současném navázání z obou stran rozhoduje směr.
    /// Jinak druhé zařízení volá proto, že staré spojení už nemá (restart, změna sítě) – u nás
    /// by přitom ještě minuty vypadalo živě.
    /// </summary>
    private static bool Replaces(Connection old, Connection c, string selfId, string pid)
    {
        if (old.IsClosed)
            return true;
        if (c.Initiator == (string.CompareOrdinal(selfId, pid) < 0))
            return true;
        if (IsBtTransport(c.Transport))
            return Connection.Clock() - old.LastActivity > BleSilentMs;
        return !c.Initiator && NowMillis() - old.ConnectedAt > SimultaneousMs;
    }

    public void OnHandshake(Connection c, Hello hello)
    {
        if (!_running)
        {
            c.Close(null);
            return;
        }
        string? pid = c.PeerId;
        if (pid == null)
        {
            c.Close(null);
            return;
        }
        IdentityStore.Identity id = EnsureIdentity();
        bool newBt = IsBtTransport(c.Transport);
        if (newBt)
        {
            Connection? oldBt = _bleConnections.TryGetValue(pid, out Connection? ob) ? ob : null;
            bool oldWasPrimary = oldBt != null
                && _connections.TryGetValue(pid, out Connection? pc) && ReferenceEquals(pc, oldBt);
            if (oldBt != null && !ReferenceEquals(oldBt, c))
            {
                bool keepNew = Replaces(oldBt, c, id.Id, pid);
                if (!keepNew)
                {
                    LogStore.Log(TAG, "duplicitní BLE spojení uzavřeno peer="
                        + NetInfo.ShortId(pid) + " mac=" + c.BtMac
                        + " | důvod: BLE spojení už existuje,"
                        + " rozhodl směr (initiator=" + c.Initiator + ")");
                    c.Close(new IOException("duplicitní BLE spojení"));
                    return;
                }
                _bleConnections[pid] = c;
                if (oldWasPrimary)
                    _connections[pid] = c;
                LogStore.Log(TAG, "BLE spojení nahrazeno peer="
                    + NetInfo.ShortId(pid) + " mac=" + c.BtMac
                    + " | důvod: novější socket od stejného zařízení");
                try { oldBt.Close(new IOException("nahrazeno novějším BLE spojením")); }
                catch { }
            }
            else
            {
                _bleConnections[pid] = c;
            }
            if (!_connections.TryGetValue(pid, out Connection? primary) || primary.IsClosed)
                _connections[pid] = c;
        }
        else
        {
            Connection? existing = _connections.TryGetValue(pid, out Connection? ex) ? ex : null;
            if (existing != null && !ReferenceEquals(existing, c)
                && IsLanTransport(existing.Transport))
            {
                bool keepNew = Replaces(existing, c, id.Id, pid);
                if (!keepNew)
                {
                    LogStore.Log(TAG, "LAN duplicitní spojení uzavřeno peer="
                        + NetInfo.ShortId(pid) + " host=" + c.RemoteHost
                        + " | důvod: už existuje LAN spojení, rozhodl směr"
                        + " (initiator=" + c.Initiator + ")");
                    c.Close(new IOException("duplicitní spojení"));
                    return;
                }
                _connections[pid] = c;
                LogStore.Log(TAG, "LAN spojení nahrazeno novějším peer="
                    + NetInfo.ShortId(pid) + " host=" + c.RemoteHost
                    + " | důvod: novější TCP socket od stejného zařízení");
                try { existing.Close(new IOException("nahrazeno lepším spojením")); }
                catch { }
            }
            else
            {
                _connections[pid] = c;
            }
        }

        if (c.IsClosed)
        {
            // Zavřelo se během handshaku, OnClosed ho tu ještě nenašlo.
            _bleConnections.TryRemove(new KeyValuePair<string, Connection>(pid, c));
            _connections.TryRemove(new KeyValuePair<string, Connection>(pid, c));
            return;
        }
        bool primaryNow = _connections.TryGetValue(pid, out Connection? primaryConn)
            && ReferenceEquals(primaryConn, c);
        string usedForData = primaryNow ? "přes toto spojení"
            : (primaryConn == null ? "žádné" : "přes " + primaryConn.Transport);
        LogStore.Log(TAG, c.Transport + " spojení navázáno"
            + " peer=" + NetInfo.ShortId(pid)
            + " name=" + hello.Name
            + " transport=" + c.Transport
            + (c.RemoteHost == null ? "" : " host=" + c.RemoteHost)
            + (c.BtMac == null ? "" : " mac=" + c.BtMac)
            + " | LAN: " + LanState(pid)
            + " | Bluetooth: " + BtState(pid)
            + " | data: " + usedForData
            + " | důvod: " + TransportReason(pid));

        var sp = new SeenPeer(pid, hello.Name, hello.Pub, c.RemoteHost, hello.TcpPort,
            c.BtMac, c.Transport, NowMillis());
        if (_seen.TryGetValue(pid, out SeenPeer? oldSeen))
            _seen[pid] = oldSeen.Merge(sp);
        else
            _seen[pid] = sp;

        var endpoints = new List<string>();
        SeenPeer? advertised = _seen.TryGetValue(pid, out SeenPeer? adv) ? adv : null;
        if (advertised != null)
            endpoints.AddRange(advertised.Addresses);
        if (c.RemoteHost != null && hello.TcpPort > 0)
        {
            string observed = NetInfo.FormatHostPort(c.RemoteHost, hello.TcpPort);
            if (!endpoints.Contains(observed))
                endpoints.Add(observed);
        }

        DataContact? ct = _db.GetContact(pid);
        if (ct == null)
        {
            bool wasNearby = _nearbyIntent.TryRemove(pid, out _);
            bool wasManual = c.RemoteHost != null && _manualHosts.TryRemove(c.RemoteHost, out _);
            if (wasNearby || wasManual)
            {
                _db.AddContact(pid, hello.Name, hello.Pub, Protocol.ContactPending,
                    endpoints, c.BtMac);
                ct = _db.GetContact(pid);
            }
        }

        if (c.RemoteHost != null
            && _pairings.TryRemove("host:" + c.RemoteHost, out Pairing? hostPair))
        {
            hostPair.PeerId = pid;
            _pairings[pid] = hostPair;
        }
        if (_pairings.TryGetValue(pid, out Pairing? pair)
            && pair.Initiator && pair.State == Pairing.Connecting)
        {
            BeginPairing(c, pair);
        }

        if (ct != null)
        {
            _db.MergeContactEndpoints(pid, endpoints, c.BtMac);
            _db.TouchContact(pid, hello.Name);
            if (primaryNow && ct.Status == Protocol.ContactPending)
                SendContactRequest(c);
            else if (primaryNow && ct.Status == Protocol.ContactAccepted)
                AcceptedConnected(c);
            else if (ct.Status == Protocol.ContactAccepted)
                ResendUndelivered(c);
        }

        NotifyConnections();
        if (c.BtMac != null)
            _bleUnknownFail.TryRemove(c.BtMac.ToUpperInvariant(), out _);
        LogStore.Log(TAG, "handshake " + c.Transport + " peer=" + NetInfo.ShortId(pid)
            + " name=" + hello.Name);
        Bus.Post(Bus.CONNECTION, null);
        Bus.Post(Bus.REFRESH, null);
    }

    public void OnFrame(Connection c, int type, byte[] payload)
    {
        try
        {
            if (NeedsContact(type))
                NoticeIfRemoved(c);
            switch (type)
            {
                case Protocol.Ping:
                    c.Send(Protocol.Pong, payload);
                    break;
                case Protocol.Pong:
                    break;
                case Protocol.Profile:
                    HandleProfile(c, payload);
                    break;
                case Protocol.ContactRequest:
                    HandleContactRequest(c, payload);
                    break;
                case Protocol.ContactAccept:
                    HandleContactAccept(c, payload);
                    break;
                case Protocol.ContactDecline:
                    HandleContactDecline(c, payload);
                    break;
                case Protocol.PairCommit:
                    HandlePairCommit(c, payload);
                    break;
                case Protocol.PairNonce:
                    HandlePairNonce(c, payload);
                    break;
                case Protocol.PairReveal:
                    HandlePairReveal(c, payload);
                    break;
                case Protocol.PairCancel:
                    HandlePairCancel(c);
                    break;
                case Protocol.PairConfirm:
                    HandlePairConfirm(c);
                    break;
                case Protocol.ContactRemovedFrame:
                    HandleContactRemoved(c);
                    break;
                case Protocol.Text:
                    HandleText(c, payload);
                    break;
                case Protocol.Receipt:
                    HandleReceipt(c, payload);
                    break;
                case Protocol.GroupInvite:
                    HandleGroupInvite(c, payload);
                    break;
                case Protocol.GroupPost:
                    HandleGroupPost(c, payload);
                    break;
                case Protocol.GroupAccept:
                    HandleGroupAccept(c, payload);
                    break;
                case Protocol.GroupMembers:
                    HandleGroupMembers(c, payload);
                    break;
                case Protocol.GroupKick:
                    HandleGroupKick(c, payload);
                    break;
                case Protocol.MessageDelete:
                    HandleMessageDelete(c, payload);
                    break;
                case Protocol.GroupLeave:
                    HandleGroupLeave(c, payload);
                    break;
                case Protocol.GroupHistoryBegin:
                    HandleHistoryBegin(c, payload);
                    break;
                case Protocol.GroupHistoryEnd:
                    HandleHistoryEnd(c, payload);
                    break;
                case Protocol.SyncRequest:
                    HandleSyncRequest(c, payload);
                    break;
                case Protocol.AppInfo:
                    HandleAppInfo(c, payload);
                    break;
                case Protocol.NoteData:
                    HandleNoteData(c, payload);
                    break;
                case Protocol.NoteSyncRequest:
                    HandleNoteSyncRequest(c, payload);
                    break;
                case Protocol.NoteFileRequest:
                    HandleNoteFileRequest(c, payload);
                    break;
                case Protocol.NoteFileChunk:
                    HandleNoteFileChunk(c, payload);
                    break;
                case Protocol.NoteFileEnd:
                    HandleNoteFileEnd(c, payload);
                    break;
                case Protocol.NoteFileError:
                    HandleNoteFileError(c, payload);
                    break;
                case Protocol.FileRequest:
                    HandleFileRequest(c, payload);
                    break;
                case Protocol.FileChunk:
                    HandleFileChunk(c, payload);
                    break;
                case Protocol.FileEnd:
                    HandleFileEnd(c, payload);
                    break;
                case Protocol.FileError:
                    HandleFileError(c, payload);
                    break;
                case Protocol.PluginData:
                    HandlePluginData(c, payload);
                    break;
                case Protocol.PluginSyncRequest:
                    HandlePluginSync(c, payload);
                    break;
                case Protocol.PluginVersions:
                    HandlePluginVersions(c, payload);
                    break;
                case Protocol.PluginWant:
                    HandlePluginWant(c, payload);
                    break;
                case Protocol.TagState:
                    HandleTagState(c, payload);
                    break;
                case Protocol.TagData:
                    HandleTagData(c, payload);
                    break;
                case Protocol.MyDevice:
                    HandleMyDevice(c, payload);
                    break;
                case Protocol.DeviceSets:
                    HandleDeviceSets(c, payload);
                    break;
                case Protocol.SetRoster:
                    HandleSetRoster(c, payload);
                    break;
                default:
                    LogStore.Log(TAG, "Neznámý rámec " + type);
                    break;
            }
        }
        catch (Exception t)
        {
            LogStore.Warn(TAG, "Frame " + type + " od " + c.PeerId, t);
        }
    }

    public void OnClosed(Connection c, Exception? error)
    {
        string? pid = c.PeerId;
        if (pid == null && IsBtTransport(c.Transport) && c.BtMac != null && error?.Message != null
            && error.Message.Contains("handshake", StringComparison.Ordinal))
        {
            NoteUnknownBleFailure(c.BtMac);
        }
        bool wasPrimary = false;
        if (pid != null)
        {
            if (IsBtTransport(c.Transport))
                _bleConnections.TryRemove(pid, out _);
            if (_connections.TryGetValue(pid, out Connection? cur) && ReferenceEquals(cur, c))
            {
                _connections.TryRemove(pid, out _);
                wasPrimary = true;
            }
            if (wasPrimary)
            {
                Connection? alt = FallbackConnection(pid, c);
                if (alt != null)
                {
                    _connections[pid] = alt;
                    LogStore.Log(TAG, "výpadek " + c.Transport
                        + " → data přebírá " + alt.Transport
                        + " peer=" + NetInfo.ShortId(pid)
                        + (alt.BtMac == null ? "" : " mac=" + alt.BtMac)
                        + " | důvod: spojení skončilo, náhradní cesta byla připravená");
                    DataContact? ct = _db.GetContact(pid);
                    if (ct != null && ct.Accepted())
                        AcceptedConnected(alt);
                }
            }
            string prefix = pid + ":";
            foreach (string k in _historyIncoming.Keys)
            {
                if (k.StartsWith(prefix, StringComparison.Ordinal))
                    _historyIncoming.TryRemove(k, out _);
            }
        }
        bool replaced = false;
        if (error?.Message != null)
        {
            string msg = error.Message;
            replaced = msg.Contains("duplicitní", StringComparison.Ordinal)
                || msg.Contains("nahrazeno", StringComparison.Ordinal);
        }
        bool btLink = IsBtTransport(c.Transport);
        Connection? nowPrimary = pid == null ? null
            : (_connections.TryGetValue(pid, out Connection? np) ? np : null);
        string next;
        if (nowPrimary != null && !ReferenceEquals(nowPrimary, c) && !nowPrimary.IsClosed)
            next = "data přebírá " + nowPrimary.Transport;
        else if (btLink)
            next = "BLE se zkusí znovu navázat";
        else
            next = HasBleConnection(pid)
                ? "zkusí se LAN znovu; BLE zůstává připravené"
                : "zkusí se LAN i BLE znovu";
        string state = "peer=" + NetInfo.ShortId(pid)
            + " transport=" + c.Transport
            + " | LAN: " + LanState(pid)
            + " | Bluetooth: " + BtState(pid)
            + " | další krok: " + next
            + " | důvod: " + (replaced ? "spojení nahrazeno jiným"
                : error == null ? "spojení ukončeno" : error.Message);
        if (error != null && !replaced)
            LogStore.Warn(TAG, "spojení uzavřeno " + state, error);
        else
            LogStore.Log(TAG, "spojení uzavřeno " + state);

        if (_running && pid != null && !replaced)
        {
            DataContact? ct = _db.GetContact(pid);
            if (ct != null && ct.Accepted())
            {
                if (btLink)
                {
                    if (!string.IsNullOrEmpty(ct.BtAddress) && !HasBleConnection(pid))
                        ReconnectBluetooth(pid, ct);
                }
                else
                {
                    EnsureConnected(pid);
                }
            }
        }
        NotifyConnections();
        Bus.Post(Bus.CONNECTION, null);
        Bus.Post(Bus.REFRESH, null);
    }

    private void NotifyConnections()
    {
        int count = _connections.Count;
        try { StateListener?.Invoke(count); }
        catch { }
        try { ConnectionsChanged?.Invoke(count); }
        catch { }
    }

    // ------------------------------------------------------------------ diagnostika spojení

    private string LanState(string? peerId)
    {
        Connection? c = peerId == null ? null
            : (_connections.TryGetValue(peerId, out Connection? x) ? x : null);
        if (c != null && IsLanTransport(c.Transport) && c.Handshaken && !c.IsClosed)
        {
            return "navázáno (" + c.Transport
                + (c.RemoteHost == null ? "" : " " + c.RemoteHost) + ")";
        }
        return "není navázáno";
    }

    private string BtState(string? peerId)
    {
        if (_ble == null)
            return "vypnuto v nastavení";
        Connection? c = peerId == null ? null
            : (_bleConnections.TryGetValue(peerId, out Connection? x) ? x : null);
        if (c == null)
        {
            DataContact? ct = peerId == null ? null : _db.GetContact(peerId);
            if (ct != null && ct.Accepted() && string.IsNullOrEmpty(ct.BtAddress))
                return "bez Bluetooth adresy kontaktu";
            return "žádné spojení";
        }
        if (c.IsClosed)
            return "zavírá se";
        string s = c.Handshaken ? "navázáno" : "čeká handshake";
        if (c.BtMac != null)
            s += " (" + c.BtMac + ")";
        return s;
    }

    private string TransportReason(string? peerId)
    {
        Connection? primary = peerId == null ? null
            : (_connections.TryGetValue(peerId, out Connection? x) ? x : null);
        bool lan = primary != null && IsLanTransport(primary.Transport)
            && primary.Handshaken && !primary.IsClosed;
        bool bleOk = HasBleConnection(peerId);
        if (lan)
        {
            return "LAN má přednost; zprávy jdou i přes BLE"
                + " (BLE=" + (bleOk ? "navázáno" : "chybí") + ")";
        }
        if (bleOk)
            return "LAN není dostupná; data jdou přes BLE";
        return "není dostupné žádné datové spojení";
    }

    public int LanConnectionCount()
    {
        int n = 0;
        foreach (Connection c in _connections.Values)
        {
            if (IsLanTransport(c.Transport) && c.Handshaken && !c.IsClosed)
                n++;
        }
        return n;
    }

    public int BtConnectionCount() => BleConnectionCount();

    public int BleConnectionCount()
    {
        int n = 0;
        foreach (Connection c in _bleConnections.Values)
        {
            if (c.Handshaken && !c.IsClosed)
                n++;
        }
        return n;
    }

    public string NetworkSummary() =>
        "LAN aktivních=" + LanConnectionCount()
        + " BLE aktivních=" + BleConnectionCount()
        + " primárních=" + _connections.Count;

    // ------------------------------------------------------------------ připojení

    public bool IsOnline(string? peerId)
    {
        if (peerId == null)
            return false;
        return _connections.TryGetValue(peerId, out Connection? c)
            && !c.IsClosed && c.Handshaken;
    }

    public int ConnectionCount() => _connections.Count;

    /// <summary>LAN je na tomto počítači zapnutá a použitelná: naslouchá se a je síťová adresa.</summary>
    public bool LanReady() => _running && _prefs.LanEnabled() && _lan is { IsRunning: true }
        && NetInfo.InterfaceAddresses().Count > 0;

    /// <summary>Bluetooth je na tomto počítači zapnuté a připravené přijímat spojení.</summary>
    public bool BtReady() => _running && _prefs.BtEnabled() && _bleStarted && _ble is { IsReady: true };

    public bool HasBleConnection(string? peerId)
    {
        if (peerId == null)
            return false;
        return _bleConnections.TryGetValue(peerId, out Connection? c)
            && c.Handshaken && !c.IsClosed;
    }

    public Connection? ConnectionFor(string? peerId)
    {
        if (peerId == null)
            return null;
        return _connections.TryGetValue(peerId, out Connection? c) ? c : null;
    }

    /// <summary>Zařízení viděná v posledních 5 minutách (starší zmizí ze seznamu „Zařízení v okolí“).</summary>
    public List<SeenPeer> SeenPeers()
    {
        long since = NowMillis() - SeenTtlMs;
        var output = new List<SeenPeer>();
        foreach (SeenPeer p in _seen.Values)
            if (p.LastSeen >= since)
                output.Add(p);
        return output;
    }

    public void EnsureConnected(string peerId)
    {
        DataContact? ct = _db.GetContact(peerId);
        if (ct == null || ct.Removed())
            return;
        Connection? primary = _connections.TryGetValue(peerId, out Connection? p) ? p : null;
        bool lanOk = primary != null && IsLanTransport(primary.Transport)
            && primary.Handshaken && !primary.IsClosed;
        bool btOk = HasBleConnection(peerId);
        bool wantBt = _ble != null && !string.IsNullOrEmpty(ct.BtAddress);
        if (lanOk && (btOk || !wantBt))
            return;
        long now = NowMillis();
        if (_connectAttempts.TryGetValue(peerId, out long last) && now - last < 10_000)
            return;
        if (!_connecting.TryAdd(peerId, true))
            return;
        _connectAttempts[peerId] = now;
        LogStore.Log(TAG, "plán připojení peer=" + NetInfo.ShortId(peerId)
            + " LAN=" + (lanOk ? "navázáno" : "chybí")
            + " Bluetooth: " + BtState(peerId)
            + " → " + (lanOk ? "LAN ponecháno" : "zkusit LAN adresy")
            + (wantBt && !btOk ? " + připojit Bluetooth" : "")
            + " | důvod: " + (lanOk
                ? "LAN aktivní, doplňuje se trvalé Bluetooth jako záloha"
                : "LAN není dostupná, Bluetooth je náhradní cesta"));
        _ = Task.Run(() =>
        {
            try
            {
                if (!lanOk)
                {
                    foreach (string a in CandidateAddresses(peerId, ct))
                    {
                        HostPort? hp = NetInfo.ParseHostPort(a, _port);
                        if (hp == null)
                            continue;
                        if (ConnectHost(hp, peerId))
                            break;
                    }
                }
                if (wantBt && !HasBleConnection(peerId))
                    ReconnectBluetooth(peerId, ct);
            }
            catch (Exception t)
            {
                LogStore.Warn(TAG, "ensureConnected", t);
            }
            finally
            {
                _connecting.TryRemove(peerId, out _);
            }
        });
    }

    private void ReconnectBluetooth(string peerId, DataContact? ct)
    {
        if (ct == null || string.IsNullOrEmpty(ct.BtAddress) || _ble == null)
            return;
        if (HasBleConnection(peerId))
            return;
        lock (_settingsGate)
        {
            if (!_bledReadyLocked())
                return;
            _ble.ResetAttempt(ct.BtAddress);
            _ble.ConnectTo(ct.BtAddress);
        }
    }

    private bool _bledReadyLocked() => _bleStarted;

    private List<string> CandidateAddresses(string peerId, DataContact? ct)
    {
        var addresses = new List<string>();
        void Add(string? a)
        {
            if (a is null)
                return;
            string s = a.Trim();
            if (s.Length != 0 && !addresses.Contains(s))
                addresses.Add(s);
        }

        if (ct != null)
        {
            foreach (string a in ct.Saved)
                Add(a);
        }
        if (_seen.TryGetValue(peerId, out SeenPeer? sp))
        {
            foreach (string a in sp.Addresses)
                Add(a);
        }
        if (ct != null && ct.Addresses != null)
        {
            foreach (string a in ct.Addresses)
                Add(a);
        }
        if (sp != null && sp.Host != null && sp.Port > 0)
            Add(NetInfo.FormatHostPort(sp.Host, sp.Port));
        return addresses;
    }

    private static bool IsLanTransport(string transport) =>
        transport == "LAN" || transport == "Tailscale";

    private static bool IsBtTransport(string? transport) => transport == "BLE";

    private void TryLanUpgrade(string peerId)
    {
        Connection? c = _connections.TryGetValue(peerId, out Connection? x) ? x : null;
        if (c == null || c.IsClosed || !IsBtTransport(c.Transport))
            return;
        long now = NowMillis();
        long min = _prefs.Eco() ? 180_000L : 60_000L;
        if (_lanUpgrades.TryGetValue(peerId, out long last) && now - last < min)
            return;
        _lanUpgrades[peerId] = now;
        DataContact? ct = _db.GetContact(peerId);
        if (ct == null)
            return;
        _ = Task.Run(() =>
        {
            try
            {
                foreach (string a in CandidateAddresses(peerId, ct))
                {
                    HostPort? hp = NetInfo.ParseHostPort(a, _port);
                    if (hp == null)
                        continue;
                    if (ConnectHost(hp, peerId))
                        return;
                }
            }
            catch (Exception t)
            {
                LogStore.Warn(TAG, "LAN upgrade", t);
            }
        });
    }

    /// <summary>Připojí se na ruční adresu a po handshaku pošle žádost o kontakt.</summary>
    public void AddManualContact(string rawAddress)
    {
        HostPort? hp = NetInfo.ParseHostPort(rawAddress, _port);
        if (hp == null)
            return;
        _manualHosts[hp.Host] = 1;
        _ = Task.Run(() => ConnectHost(hp, null));
    }

    /// <summary>Přidá zařízení z okolí; po handshaku vznikne čekající kontakt.</summary>
    public void AddNearby(SeenPeer? peer)
    {
        if (peer == null || peer.Id == null)
            return;
        DataContact? ct = _db.GetContact(peer.Id);
        if (ct == null && peer.Pub != null)
        {
            _db.AddContact(peer.Id, peer.Name, peer.Pub, Protocol.ContactPending,
                peer.Addresses.ToList(), peer.BtMac);
            ct = _db.GetContact(peer.Id);
            LogStore.Log(TAG, "přidávám zařízení z okolí peer="
                + NetInfo.ShortId(peer.Id) + " transport=" + peer.Transport);
        }
        _nearbyIntent[peer.Id] = peer;
        bool connecting = false;
        if (peer.Host != null && peer.Port > 0)
        {
            var hp = new HostPort(peer.Host, peer.Port);
            _ = Task.Run(() => ConnectHost(hp, null));
            connecting = true;
        }
        else if (peer.BtMac != null && _ble != null)
        {
            if (HasBleConnection(peer.Id))
            {
                Connection? c = _bleConnections.TryGetValue(peer.Id, out Connection? bc) ? bc : null;
                if (c != null && ct != null)
                    SendContactRequest(c);
            }
            else
            {
                lock (_settingsGate)
                {
                    if (_bleStarted)
                        _ble.ConnectTo(peer.BtMac);
                }
            }
            connecting = true;
        }
        ct = _db.GetContact(peer.Id);
        if (!connecting && ct != null && ct.Status == Protocol.ContactPending)
            EnsureConnected(peer.Id);
    }

    private bool ConnectHost(HostPort hp, string? expectPeer)
    {
        long started = NowMillis();
        try
        {
            LanTransport lan = EnsureLan();
            lan.ConnectAsync(hp.Host, hp.Port, AttachConnection).GetAwaiter().GetResult();
            LogStore.Log(TAG, "TCP spojení otevřeno " + hp.Host + ":" + hp.Port
                + " za " + (NowMillis() - started) + " ms"
                + " → čeká handshake");
            _hostResults[hp.Host] = NowMillis();
            return true;
        }
        catch (Exception t)
        {
            _hostResults[hp.Host] = -NowMillis();
            LogStore.Log(TAG, "TCP spojení selhalo " + hp.Host + ":" + hp.Port
                + " za " + (NowMillis() - started) + " ms"
                + " | důvod: " + t.Message);
            return false;
        }
    }

    // ------------------------------------------------------------------ stav pro přehled zařízení

    public string? IpTransport(string? peerId)
    {
        if (peerId == null)
            return null;
        foreach (Connection c in _connections.Values)
        {
            if (peerId == c.PeerId && IsLanTransport(c.Transport) && c.Handshaken
                && !c.IsClosed)
            {
                return NetInfo.IsTailscaleIp(c.RemoteHost) ? "Tailscale" : c.Transport;
            }
        }
        return null;
    }

    /// <summary>Stav uložené adresy zařízení: spojeno / zkouší se / nedostupná.</summary>
    public int AddressState(string? peerId, string address)
    {
        HostPort? hp = NetInfo.ParseHostPort(address, _port);
        if (hp == null)
            return AddrFailed;
        Connection? c = peerId == null ? null
            : (_connections.TryGetValue(peerId, out Connection? x) ? x : null);
        if (c != null && c.Handshaken && !c.IsClosed && c.RemoteHost != null
            && string.Equals(hp.Host, c.RemoteHost, StringComparison.OrdinalIgnoreCase))
            return AddrConnected;
        if (_hostResults.TryGetValue(hp.Host, out long r) && r < 0
            && NowMillis() + r < 5 * 60_000L)
            return AddrFailed;
        return AddrTrying;
    }

    /// <summary>Uloží adresy zařízení zadané uživatelem a hned je zkusí.</summary>
    public void SetSavedAddresses(string peerId, List<string>? addresses)
    {
        _db.SetSavedAddresses(peerId, addresses);
        _connectAttempts.TryRemove(peerId, out _);
        EnsureConnected(peerId);
        Bus.Post(Bus.REFRESH, null);
    }

    public void SearchNow()
    {
        Discovery? d;
        lock (_settingsGate)
            d = _discovery;
        if (d != null)
            _ = Task.Run(() => { try { d.AnnounceNow(); } catch { } });
    }

    /// <summary>Převod starých globálních „Vlastních adres“ k zařízením.</summary>
    public void MigrateCustomAddresses()
    {
        if (_prefs.CustomAddressesMigrated())
            return;
        var left = new List<string>();
        List<string> own = NetInfo.InterfaceAddresses();
        foreach (string a in _prefs.CustomAddresses())
        {
            HostPort? hp = NetInfo.ParseHostPort(a, _port);
            DataContact? owner = null;
            if (hp != null && !own.Contains(hp.Host))
            {
                foreach (DataContact ct in _db.GetContacts())
                {
                    if (ct.Addresses == null)
                        continue;
                    foreach (string x in ct.Addresses)
                    {
                        HostPort? xp = NetInfo.ParseHostPort(x, _port);
                        if (xp != null
                            && string.Equals(xp.Host, hp.Host, StringComparison.OrdinalIgnoreCase))
                            owner = ct;
                    }
                }
            }
            if (owner == null)
            {
                left.Add(a);
                continue;
            }
            var saved = new List<string>(owner.Saved);
            if (!saved.Contains(a))
                saved.Add(a);
            _db.SetSavedAddresses(owner.Id, saved);
            LogStore.Log(TAG, "vlastní adresa " + a + " převedena k zařízení "
                + NetInfo.ShortId(owner.Id));
        }
        _prefs.SetCustomAddresses(left);
        _prefs.SetCustomAddressesMigrated();
    }

    // ------------------------------------------------------------------ pozvánky a kontakty

    private List<string> LocalAddresses() =>
        NetInfo.LocalAddresses(_prefs.CustomAddresses());

    private List<string> AdvertisedAddresses() =>
        NetInfo.AdvertisedAddresses(null, _prefs.CustomAddresses());

    public string CreateInvite()
    {
        try
        {
            IdentityStore.Identity id = EnsureIdentity();
            byte[] token = Crypto.Random(16);
            _db.AddInvite(token, _prefs.Name());
            Invite inv = Invite.Create(id.Pub, _prefs.Name(), _port,
                LocalAddresses(), token);
            return inv.Encode();
        }
        catch (Exception t)
        {
            throw new InvalidOperationException(Lang.T("Pozvánku nelze vytvořit"), t);
        }
    }

    /// <summary>Druhá polovina výměny: náš QR s klíčem a tokenem pozvánky protějšku.</summary>
    public string CreateResponseInvite(byte[] inviteToken)
    {
        if (inviteToken == null || inviteToken.Length != 16)
            throw new ArgumentException(Lang.T("Neplatný token pozvánky"), nameof(inviteToken));
        try
        {
            IdentityStore.Identity id = EnsureIdentity();
            Invite inv = Invite.Create(id.Pub, _prefs.Name(), _port,
                LocalAddresses(), null, inviteToken);
            return inv.Encode();
        }
        catch (Exception t)
        {
            throw new InvalidOperationException(Lang.T("Odpověď na pozvánku nelze vytvořit"), t);
        }
    }

    public Invite AddContactFromInvite(string text)
    {
        Invite inv = Invite.Parse(text);
        IdentityStore.Identity id = EnsureIdentity();
        if (string.Equals(inv.PeerId, id.Id, StringComparison.Ordinal))
            throw new ArgumentException("self");
        if (inv.IsResponse())
        {
            bool known = inv.ReplyToken != null && _db.HasInvite(inv.ReplyToken);
            LogStore.Log(TAG, "contact response from " + NetInfo.ShortId(inv.PeerId)
                + " knownToken=" + known);
            if (!known)
                throw new ArgumentException("invite-token");
            DataContact? existing = _db.GetContact(inv.PeerId);
            if (existing == null)
            {
                _db.AddContact(inv.PeerId, inv.Name, inv.Pub, Protocol.ContactAccepted,
                    inv.Addresses, null, null);
            }
            else
            {
                _db.AcceptContact(inv.PeerId, inv.Name, inv.Addresses, null);
            }
            _db.RemovePendingRequest(inv.PeerId);
            if (inv.ReplyToken != null)
                _db.RemoveInvite(inv.ReplyToken);
            if (_connections.TryGetValue(inv.PeerId, out Connection? c) && c.Handshaken)
            {
                SendContactAccept(c);
                AcceptedConnected(c);
            }
            EnsureConnected(inv.PeerId);
            Bus.Toast(Lang.T("Zařízení přidáno"));
            Bus.Post(Bus.REFRESH, null);
            return inv;
        }
        DataContact? existingInv = _db.GetContact(inv.PeerId);
        if (existingInv == null)
        {
            _db.AddContact(inv.PeerId, inv.Name, inv.Pub, Protocol.ContactPending,
                inv.Addresses, null, inv.Token);
        }
        else if (existingInv.Status == Protocol.ContactPending && inv.Token != null)
        {
            _db.UpdateContactToken(inv.PeerId, inv.Token);
        }
        LogStore.Log(TAG, "contact invite scanned from " + NetInfo.ShortId(inv.PeerId)
            + ", waiting for response QR");
        EnsureConnected(inv.PeerId);
        Bus.Post(Bus.REFRESH, null);
        return inv;
    }

    public void AcceptRequest(string peerId)
    {
        DataPendingRequest? r = _db.GetPendingRequest(peerId);
        DataContact? ct = _db.GetContact(peerId);
        if (r != null)
        {
            if (r.Pub == null || !string.Equals(Crypto.PeerId(r.Pub), peerId, StringComparison.Ordinal))
            {
                _db.RemovePendingRequest(peerId);
                return;
            }
            List<string> addrs = DataDb.Split(r.Addresses);
            if (ct == null)
            {
                _db.AddContact(peerId, r.Name ?? "", r.Pub, Protocol.ContactAccepted,
                    addrs, null);
            }
            else
            {
                _db.AcceptContact(peerId, r.Name, addrs, null);
            }
            _db.RemovePendingRequest(peerId);
        }
        else if (ct != null)
        {
            _db.SetContactStatus(peerId, Protocol.ContactAccepted);
        }
        Connection? c = _connections.TryGetValue(peerId, out Connection? x) ? x : null;
        if (c != null)
        {
            SendContactAccept(c);
            AcceptedConnected(c);
        }
        Bus.Toast(Lang.T("Zařízení přidáno"));
        Bus.Post(Bus.REFRESH, null);
    }

    public void DeclineRequest(string peerId)
    {
        _db.RemovePendingRequest(peerId);
        DataContact? ct = _db.GetContact(peerId);
        if (ct != null && ct.Status == Protocol.ContactPending)
            _db.DeleteContact(peerId);
        Connection? c = _connections.TryGetValue(peerId, out Connection? x) ? x : null;
        c?.Send(Protocol.ContactDecline, Payloads.EncodeContactDecline());
        Bus.Post(Bus.REFRESH, null);
    }

    public void DeleteContact(string peerId)
    {
        string selfId = EnsureIdentity().Id;
        int kicked = 0;
        RemoveFromSets(peerId);
        foreach (DataGroup g in _db.GetGroups())
        {
            DataMember? me = _db.GetMember(g.Id, selfId);
            DataMember? target = _db.GetMember(g.Id, peerId);
            if (me == null || me.Status != Protocol.MemberJoined || target == null
                || target.Status == Protocol.MemberLeft)
                continue;
            KickFromGroupInternal(g.Id, peerId, false);
            kicked++;
        }
        byte[] removed = Payloads.EncodeContactRemoved();
        foreach (Connection x in AllConnections(peerId))
            x.Send(Protocol.ContactRemovedFrame, removed);
        LogStore.Log(TAG, "zařízení odebráno peer=" + NetInfo.ShortId(peerId)
            + " | odebráno ze skupin/sešitů: " + kicked);
        Connection? c = _connections.TryGetValue(peerId, out Connection? conn) ? conn : null;
        c?.Close(null);
        _db.DeleteContact(peerId);
        Bus.Post(Bus.REFRESH, null);
    }

    private void SendContactRequest(Connection c)
    {
        DataContact? ct = c.PeerId == null ? null : _db.GetContact(c.PeerId);
        byte[]? token = ct?.Token;
        byte[] payload = Payloads.EncodeContactRequest(token, _prefs.Name(),
            _port, LocalAddresses());
        c.Send(Protocol.ContactRequest, payload);
    }

    private void HandleContactRequest(Connection c, byte[] payload)
    {
        ContactRequestData d = Payloads.DecodeContactRequest(payload);
        var addrs = new List<string>();
        if (c.RemoteHost != null && d.Port > 0)
            addrs.Add(NetInfo.FormatHostPort(c.RemoteHost, d.Port));
        addrs.AddRange(d.Addresses);

        string? pid = c.PeerId;
        if (pid == null)
            return;
        DataContact? ct = _db.GetContact(pid);
        if (ct != null && ct.Status == Protocol.ContactAccepted)
        {
            _db.MergeContactEndpoints(pid, addrs, c.BtMac);
            SendContactAccept(c);
            AcceptedConnected(c);
            LogStore.Log(TAG, "contact request from known " + NetInfo.ShortId(pid));
            return;
        }
        if (ct != null && ct.Status == Protocol.ContactPending)
        {
            _db.AcceptContact(pid, d.Name, addrs, c.BtMac);
            SendContactAccept(c);
            AcceptedConnected(c);
            Bus.Post(Bus.REFRESH, null);
            return;
        }
        if (_db.GetPendingRequest(pid) == null)
        {
            _db.AddPendingRequest(pid, d.Name, c.PeerPub, string.Join("\n", addrs));
            try { _notifier?.Request(pid, d.Name); }
            catch { }
            Bus.Post(Bus.REQUEST, pid);
            Bus.Post(Bus.REFRESH, null);
        }
    }

    private void SendContactAccept(Connection c)
    {
        if (c.PeerId == null || _db.GetContact(c.PeerId) == null)
            return;
        byte[] payload = Payloads.EncodeContactAccept(_prefs.Name(),
            _port, LocalAddresses());
        c.Send(Protocol.ContactAccept, payload);
    }

    private void HandleContactAccept(Connection c, byte[] payload)
    {
        ContactAcceptData d = Payloads.DecodeContactAccept(payload);
        var addrs = new List<string>();
        if (c.RemoteHost != null && d.Port > 0)
            addrs.Add(NetInfo.FormatHostPort(c.RemoteHost, d.Port));
        addrs.AddRange(d.Addresses);
        string? pid = c.PeerId;
        if (pid == null)
            return;
        if (_pairings.TryGetValue(pid, out Pairing? pair))
            Bus.Post(Bus.PAIR, pair);
        DataContact? ct = _db.GetContact(pid);
        if (ct == null)
        {
            LogStore.Warn(TAG, "CONTACT_ACCEPT bez čekajícího kontaktu", null);
            return;
        }
        if (ct.Pub == null || c.PeerPub == null || !Crypto.Same(ct.Pub, c.PeerPub))
        {
            LogStore.Warn(TAG, "CONTACT_ACCEPT s jiným klíčem", null);
            return;
        }
        _db.AcceptContact(pid, d.Name, addrs, c.BtMac);
        _db.TouchContact(pid, d.Name);
        LogStore.Log(TAG, "contact accepted " + NetInfo.ShortId(pid));
        if (pair == null)
            Bus.Toast(Lang.T("Zařízení přidáno"));
        AcceptedConnected(c);
        Bus.Post(Bus.REFRESH, null);
    }

    private void HandleContactDecline(Connection c, byte[] payload)
    {
        if (c.PeerId == null)
            return;
        string pid = c.PeerId;
        _db.RemovePendingRequest(pid);
        DataContact? ct = _db.GetContact(pid);
        if (ct != null && ct.Status == Protocol.ContactPending)
            _db.DeleteContact(pid);
        Bus.Toast(Lang.T("Druhé zařízení přidání odmítlo."));
        Bus.Post(Bus.REFRESH, null);
    }

    private void HandleProfile(Connection c, byte[] payload)
    {
        string name = Payloads.DecodeProfile(payload);
        if (name.Length == 0 || c.PeerId == null)
            return;
        _db.TouchContact(c.PeerId, name);
        Bus.Post(Bus.REFRESH, null);
    }

    public void RenameSelf(string? name)
    {
        name = name == null ? "" : name.Trim();
        if (name.Length == 0 || name.Length > Protocol.MaxName)
            return;
        _prefs.SetName(name);
        byte[] p = Payloads.EncodeProfile(name);
        foreach (Connection c in _connections.Values)
            c.Send(Protocol.Profile, p);
        lock (_settingsGate)
        {
            if (_discovery != null)
            {
                _discovery.Update(name, _port);
                _discovery.SetExtraAddresses(_prefs.CustomAddresses());
            }
        }
        Bus.Post(Bus.REFRESH, null);
    }

    private void AcceptedConnected(Connection c)
    {
        string? peerId = c.PeerId;
        if (peerId == null)
            return;
        try
        {
            foreach (DataMessage m in _db.GetOutgoingMessages(peerId, 100))
            {
                byte[] payload = TextPayload(m);
                bool any = false;
                foreach (Connection x in AllConnections(peerId))
                {
                    if (x.Send(Protocol.Text, payload))
                        any = true;
                }
                if (any)
                {
                    _db.UpdateMessageState(m.Id, Protocol.StateSent);
                    ScheduleReceiptRetry(m.Id);
                }
            }
        }
        catch (Exception t)
        {
            LogStore.Warn(TAG, "fronta zpráv", t);
        }
        SendOwedHistory(c);
        FlushQueuedGroupPosts(c);
        SendGroupInvitesFor(c);
        SyncGroups(c);
        SendMembersFor(c);
        SyncNotes(c);
        SyncPlugins(c);
        SendAppInfo(c);
        RequestMissingDirect(c);
        ResendDeletes(peerId);
    }

    private void ResendUndelivered(Connection conn)
    {
        string? peerId = conn?.PeerId;
        if (peerId == null)
            return;
        try
        {
            foreach (DataMessage m in _db.GetOutgoingMessages(peerId, 100))
            {
                byte[] payload = TextPayload(m);
                bool any = false;
                foreach (Connection x in AllConnections(peerId))
                {
                    if (x.Send(Protocol.Text, payload))
                        any = true;
                }
                if (any)
                {
                    _db.UpdateMessageState(m.Id, Protocol.StateSent);
                    ScheduleReceiptRetry(m.Id);
                }
            }
            string selfId = EnsureIdentity().Id;
            foreach (DataGroup g in _db.GetGroups(0))
            {
                DataMember? member = _db.GetMember(g.Id, peerId);
                if (member == null || member.Status != Protocol.MemberJoined)
                    continue;
                foreach (DataMessage post in _db.GetQueuedGroupPosts(g.Id, selfId, 50))
                {
                    if (SendEverywhere(peerId, Protocol.GroupPost, EncodePostPayload(post)))
                    {
                        _db.UpdateMessageState(post.Id, Protocol.StateSent);
                        ScheduleReceiptRetry(post.Id);
                    }
                }
                foreach (DataMessage post in _db.GetAwaitingGroupPosts(g.Id, selfId, 50))
                {
                    if (_db.HasPostReceipt(post.Id, peerId))
                        continue;
                    SendEverywhere(peerId, Protocol.GroupPost, EncodePostPayload(post));
                }
            }
            if (conn != null)
                RequestMissingDirect(conn);
        }
        catch (Exception t)
        {
            LogStore.Warn(TAG, "opakované doručení", t);
        }
    }

    private void FlushQueuedGroupPosts(Connection c)
    {
        string? peerId = c.PeerId;
        if (peerId == null)
            return;
        try
        {
            string selfId = EnsureIdentity().Id;
            foreach (DataGroup g in _db.GetGroups(0))
            {
                DataMember? member = _db.GetMember(g.Id, peerId);
                if (member == null || member.Status != Protocol.MemberJoined)
                    continue;
                foreach (DataMessage post in _db.GetQueuedGroupPosts(g.Id, selfId, 200))
                {
                    if (SendEverywhere(peerId, Protocol.GroupPost, EncodePostPayload(post)))
                    {
                        _db.UpdateMessageState(post.Id, Protocol.StateSent);
                        ScheduleReceiptRetry(post.Id);
                    }
                    else
                    {
                        break;
                    }
                }
            }
        }
        catch (Exception t)
        {
            LogStore.Warn(TAG, "fronta skupin", t);
        }
    }

    private void RequestMissingDirect(Connection c)
    {
        if (c.PeerId == null)
            return;
        try
        {
            foreach (DataMessage m in _db.GetMissingDirectAttachments(c.PeerId, 20))
                RequestAttachmentFrom(m, c.PeerId);
        }
        catch (Exception t)
        {
            LogStore.Warn(TAG, "chybějící přílohy", t);
        }
    }

    // ------------------------------------------------------------------ přímé zprávy

    public DataMessage? SendText(string peerId, string? text, string? replyTo = null,
        PreparedAttachment? att = null)
    {
        DataContact? ct = _db.GetContact(peerId);
        if (ct == null || !ct.Accepted())
            throw new InvalidOperationException(Lang.T("Zařízení není přidané"));
        if (text != null && text.Length > Protocol.MaxText)
            throw new ArgumentException(Lang.T("Zpráva je příliš dlouhá (max. 8 000 znaků)."));
        string id = RandomId();
        string? attId = null, attName = null, attMime = null, attPath = null;
        long attSize = 0;
        if (att != null)
        {
            attId = RandomId();
            try
            {
                AttachmentStore.MoveIntoPlace(attId, att.FilePath);
            }
            catch (Exception e)
            {
                throw new InvalidOperationException(Lang.T("Přílohu nelze uložit"), e);
            }
            attName = att.Name;
            attMime = att.Mime;
            attSize = att.Size;
            attPath = "local";
        }
        long now = NowMillis();
        IdentityStore.Identity idInfo = EnsureIdentity();
        var m = new DataMessage(id, false, peerId, null, idInfo.Id, _prefs.Name(),
            text ?? "", attId, attName, attSize, attMime, attPath, now, replyTo, null,
            Protocol.StateQueued, false);
        _db.InsertMessage(m);
        bool sent = SendEverywhere(peerId, Protocol.Text, TextPayload(m));
        if (sent)
        {
            _db.UpdateMessageState(id, Protocol.StateSent);
            m = _db.GetMessage(id) ?? m;
        }
        else
        {
            EnsureConnected(peerId);
        }
        ScheduleReceiptRetry(id);
        Bus.Post(Bus.REFRESH, null);
        return m;
    }

    public void RetryMessage(string id)
    {
        DataMessage? m = _db.GetMessage(id);
        if (m == null || m.Incoming)
            return;
        _db.UpdateMessageState(id, Protocol.StateQueued);
        bool sent = false;
        if (m.Group)
        {
            string selfId = EnsureIdentity().Id;
            try
            {
                byte[] payload = EncodePostPayload(m);
                foreach (DataMember mem in _db.GetMembers(m.GroupId!))
                {
                    if (mem.Status != Protocol.MemberJoined
                        || string.Equals(mem.PeerId, selfId, StringComparison.Ordinal))
                        continue;
                    if (_db.HasPostReceipt(id, mem.PeerId))
                        continue;
                    if (SendEverywhere(mem.PeerId, Protocol.GroupPost, payload))
                        sent = true;
                }
            }
            catch (Exception e)
            {
                LogStore.Warn(TAG, "retry skupiny", e);
            }
        }
        else
        {
            string? peerId = m.PeerId;
            if (peerId != null)
            {
                byte[] payload = TextPayload(m);
                bool any = false;
                foreach (Connection c in AllConnections(peerId))
                {
                    if (c.Send(Protocol.Text, payload))
                        any = true;
                }
                sent = any;
                if (!sent)
                    EnsureConnected(peerId);
            }
        }
        if (sent)
            _db.UpdateMessageState(id, Protocol.StateSent);
        ScheduleReceiptRetry(id);
        Bus.Post(Bus.REFRESH, null);
    }

    private byte[] TextPayload(DataMessage m) => Payloads.EncodeText(ToCodecMessage(m));

    private static CodecMessage ToCodecMessage(DataMessage m) =>
        new(m.Id, m.Group, m.PeerId, m.GroupId, m.AuthorId, m.AuthorName, m.Text,
            m.AttachmentId, m.AttachmentName, m.AttachmentSize, m.AttachmentMime, m.AttachmentPath,
            m.Timestamp, m.ReplyTo, m.Signature, m.State, m.Incoming);

    private static DataMessage FromCodecMessage(CodecMessage m, int state, bool incoming,
        string? attachmentPath = null) =>
        new(m.Id, m.Group, m.PeerId, m.GroupId, m.AuthorId, m.AuthorName, m.Text,
            m.AttachmentId, m.AttachmentName, m.AttachmentSize, m.AttachmentMime,
            attachmentPath, m.Timestamp, m.ReplyTo, m.Signature, state, incoming);

    private List<Connection> AllConnections(string? peerId)
    {
        var output = new List<Connection>(2);
        if (peerId == null)
            return output;
        Connection? primary = _connections.TryGetValue(peerId, out Connection? p) ? p : null;
        if (primary != null && primary.Handshaken && !primary.IsClosed)
            output.Add(primary);
        Connection? bleConn = _bleConnections.TryGetValue(peerId, out Connection? b) ? b : null;
        if (bleConn != null && !ReferenceEquals(bleConn, primary)
            && bleConn.Handshaken && !bleConn.IsClosed)
            output.Add(bleConn);
        return output;
    }

    private Connection? FallbackConnection(string peerId, Connection except)
    {
        Connection? bleC = _bleConnections.TryGetValue(peerId, out Connection? b) ? b : null;
        if (bleC != null && !ReferenceEquals(bleC, except) && bleC.Handshaken && !bleC.IsClosed)
            return bleC;
        return null;
    }

    /// <summary>Nejživější datové spojení pro přenosy, které musí jít jednou cestou.</summary>
    private Connection? BestConnection(string? peerId)
    {
        if (peerId == null)
            return null;
        List<Connection> list = AllConnections(peerId);
        if (list.Count == 0)
            return null;
        long now = Connection.Clock();
        long stale = _prefs.Eco() ? 150_000L : 90_000L;
        Connection? primary = _connections.TryGetValue(peerId, out Connection? p) ? p : null;
        if (primary != null && list.Contains(primary)
            && now - primary.LastActivity < stale)
            return primary;
        Connection best = list[0];
        foreach (Connection c in list)
        {
            if (c.LastActivity > best.LastActivity)
                best = c;
        }
        return best;
    }

    private bool SendEverywhere(string? peerId, int type, byte[] payload)
    {
        bool any = false;
        foreach (Connection c in AllConnections(peerId))
        {
            if (c.Send(type, payload))
                any = true;
        }
        return any;
    }

    private void ScheduleReceiptRetry(string? messageId)
    {
        if (!_running || messageId == null)
            return;
        long due = NowMillis() + 5_000L;
        _receiptRetries.TryAdd(messageId, new[] { due, 0L });
    }

    private void ClearReceiptRetry(string? messageId)
    {
        if (messageId != null)
            _receiptRetries.TryRemove(messageId, out _);
    }

    private void ReceiptRetryLoop(CancellationToken ct)
    {
        while (_running && !ct.IsCancellationRequested)
        {
            try
            {
                if (ct.WaitHandle.WaitOne(1_500))
                    return;
            }
            catch
            {
                return;
            }
            if (!_running)
                return;
            try
            {
                RetryPendingReceipts();
            }
            catch (Exception t)
            {
                LogStore.Warn(TAG, "opakování potvrzení", t);
            }
            try
            {
                SweepQueue();
            }
            catch (Exception t)
            {
                LogStore.Warn(TAG, "průchod frontou", t);
            }
        }
    }

    /// <summary>Co je potřeba udělat, aby zpráva z Fronty odešla (pravděpodobná příčina); jako QueueRows.hint na Androidu.</summary>
    public string? QueueHint(DataMessage m)
    {
        if (m.Incoming || (m.State != Protocol.StateQueued && m.State != Protocol.StateFailed))
            return null;
        if (m.Group)
        {
            if (m.GroupId == null)
                return null;
            string selfId = EnsureIdentity().Id;
            var invited = new List<string>();
            var offline = new List<string>();
            int joined = 0, online = 0;
            foreach (DataMember mem in _db.GetMembers(m.GroupId))
            {
                if (string.Equals(mem.PeerId, selfId, StringComparison.Ordinal))
                    continue;
                if (mem.Status == Protocol.MemberInvited)
                    invited.Add(HintName(mem.PeerId));
                else if (mem.Status == Protocol.MemberJoined)
                {
                    joined++;
                    if (IsOnline(mem.PeerId) || HasBleConnection(mem.PeerId))
                        online++;
                    else
                        offline.Add(HintName(mem.PeerId));
                }
            }
            if (joined == 0 && invited.Count > 0)
                return Lang.T("Čeká, až {0} přijme pozvánku do skupiny (na druhém zařízení v chatu nebo v doplňku). Pak odejde sama.", string.Join(", ", invited));
            if (joined == 0)
                return Lang.T("Ve skupině zatím není nikdo další – pozvi člena nebo počkej, až pozvánku přijme.");
            if (online == 0)
                return Lang.T("{0} teď není spojeno (Wi-Fi/LAN ani Bluetooth). Zpráva odejde sama, až bude zařízení v dosahu a s otevřenou aplikací.", string.Join(", ", offline));
            return QueueHintAuto;
        }
        var c = m.PeerId == null ? null : _db.GetContact(m.PeerId);
        if (c == null || c.Removed())
            return Lang.T("Kontakt byl odebrán – zprávu už nelze doručit, můžeš ji smazat.");
        if (!c.Accepted())
            return Lang.T("{0} ještě nepřijal(a) žádost o kontakt. Po přijetí zpráva odejde sama.", c.Name);
        if (!IsOnline(m.PeerId) && !HasBleConnection(m.PeerId))
        {
            if (!LanReady() && !BtReady())
                return Lang.T("Na tomto počítači je vypnutá Wi-Fi/LAN i Bluetooth. Zapni aspoň jedno, zpráva pak odejde sama.");
            return Lang.T("{0} teď není spojeno (Wi-Fi/LAN ani Bluetooth). Zpráva odejde sama, až bude zařízení v dosahu a s otevřenou aplikací.", c.Name);
        }
        return QueueHintAuto;
    }

    private static string QueueHintAuto => Lang.T("Spojení je, odesílá se automaticky (každých 15 s). Pokud zůstává, druhé zařízení zprávu nepotvrdilo – zkontroluj na něm aplikaci.");

    private string HintName(string peerId)
    {
        var c = _db.GetContact(peerId);
        return c == null ? NetInfo.ShortId(peerId) : c.Name;
    }

    private long _lastQueueSweep;
    private int _queueSweepRound;

    /// <summary>
    /// Každých 15 s projde Frontu (čeká / selhalo) a zprávy bez běžícího opakování
    /// zkusí odeslat po otevřených spojeních; jednou za minutu naplánuje připojení.
    /// Dřív čekaly až na nové navázání spojení nebo ruční „Znovu odeslat“.
    /// </summary>
    private void SweepQueue()
    {
        long now = NowMillis();
        if (now - _lastQueueSweep < 15_000L)
            return;
        _lastQueueSweep = now;
        bool connect = (_queueSweepRound++ % 4) == 0;
        List<DataMessage> queued = _db.GetOutgoingQueueAll(200);
        if (queued.Count == 0)
            return;
        string selfId = EnsureIdentity().Id;
        int sentCount = 0;
        for (int i = queued.Count - 1; i >= 0; i--)
        {
            DataMessage m = queued[i];
            if (_receiptRetries.ContainsKey(m.Id))
                continue;
            bool sent = false;
            if (m.Group)
            {
                if (m.GroupId == null)
                    continue;
                byte[] payload = EncodePostPayload(m);
                foreach (DataMember mem in _db.GetMembers(m.GroupId))
                {
                    if (mem.Status != Protocol.MemberJoined
                        || string.Equals(mem.PeerId, selfId, StringComparison.Ordinal))
                        continue;
                    if (_db.HasPostReceipt(m.Id, mem.PeerId))
                        continue;
                    if (SendEverywhere(mem.PeerId, Protocol.GroupPost, payload))
                        sent = true;
                    else if (connect)
                        EnsureConnected(mem.PeerId);
                }
            }
            else
            {
                if (m.PeerId == null)
                    continue;
                var ct = _db.GetContact(m.PeerId);
                if (ct == null || !ct.Accepted())
                    continue;
                sent = SendEverywhere(m.PeerId, Protocol.Text, TextPayload(m));
                if (!sent && connect)
                    EnsureConnected(m.PeerId);
            }
            if (sent)
            {
                DataMessage? cur = _db.GetMessage(m.Id);
                if (cur != null && (cur.State == Protocol.StateQueued
                    || cur.State == Protocol.StateFailed))
                    _db.UpdateMessageState(m.Id, Protocol.StateSent);
                ScheduleReceiptRetry(m.Id);
                sentCount++;
            }
        }
        if (sentCount > 0)
        {
            LogStore.Log(TAG, "fronta: automaticky odesláno " + sentCount + " z " + queued.Count);
            Bus.Post(Bus.REFRESH, null);
        }
    }

    private void RetryPendingReceipts()
    {
        if (_receiptRetries.IsEmpty)
            return;
        long now = NowMillis();
        foreach (KeyValuePair<string, long[]> e in _receiptRetries)
        {
            string id = e.Key;
            long[]? st = e.Value;
            if (st == null || now < st[0])
                continue;
            DataMessage? m = _db.GetMessage(id);
            if (m == null || m.Incoming)
            {
                _receiptRetries.TryRemove(new KeyValuePair<string, long[]>(id, st));
                continue;
            }
            bool done;
            bool sent = false;
            if (m.Group)
            {
                done = m.State == Protocol.StateDelivered;
                if (!done)
                {
                    string selfId = EnsureIdentity().Id;
                    try
                    {
                        byte[] payload = EncodePostPayload(m);
                        foreach (DataMember mem in _db.GetMembers(m.GroupId!))
                        {
                            if (mem.Status != Protocol.MemberJoined
                                || string.Equals(mem.PeerId, selfId, StringComparison.Ordinal))
                                continue;
                            if (_db.HasPostReceipt(id, mem.PeerId))
                                continue;
                            if (SendEverywhere(mem.PeerId, Protocol.GroupPost, payload))
                                sent = true;
                        }
                    }
                    catch (Exception t)
                    {
                        LogStore.Warn(TAG, "opakování skupinového příspěvku", t);
                    }
                }
            }
            else
            {
                done = m.State == Protocol.StateDelivered
                    || m.State == Protocol.StateDeliveredBt;
                if (!done && m.PeerId != null)
                {
                    EnsureConnected(m.PeerId);
                    sent = SendEverywhere(m.PeerId, Protocol.Text, TextPayload(m));
                }
            }
            if (done)
            {
                _receiptRetries.TryRemove(new KeyValuePair<string, long[]>(id, st));
                continue;
            }
            if (sent)
            {
                DataMessage? cur = _db.GetMessage(id);
                if (cur != null && (cur.State == Protocol.StateQueued
                    || cur.State == Protocol.StateFailed))
                {
                    _db.UpdateMessageState(id, Protocol.StateSent);
                    Bus.Post(Bus.REFRESH, null);
                }
            }
            int attempt = (int)st[1] + 1;
            if (attempt >= 16)
            {
                LogStore.Log(TAG, "zpráva stále bez potvrzení, přestávám opakovat id="
                    + NetInfo.ShortId(id));
                _receiptRetries.TryRemove(new KeyValuePair<string, long[]>(id, st));
                continue;
            }
            long delay = Math.Min(60_000L, 5_000L * (1L << Math.Min(attempt - 1, 3)));
            st[0] = now + delay;
            st[1] = attempt;
        }
    }

    private void HandleText(Connection c, byte[] payload)
    {
        string? pid = c.PeerId;
        if (pid == null)
            return;
        DataContact? ct = _db.GetContact(pid);
        if (ct == null || !ct.Accepted())
            return;
        TextData d = Payloads.DecodeText(payload);
        if (_db.IsMessageDeleted(d.Id))
            return;
        var m = new DataMessage(d.Id, false, pid, null, pid, ct.Name, d.Text,
            d.AttachmentId.Length == 0 ? null : d.AttachmentId, d.AttachmentName,
            d.AttachmentSize, d.AttachmentMime, null, d.Timestamp,
            d.ReplyTo, null, Protocol.StateIncoming, true);
        bool added = _db.InsertMessage(m);
        _db.TouchContact(pid, c.PeerName);
        c.Send(Protocol.Receipt, Payloads.EncodeReceipt(d.Id, c.Transport));
        if (added)
        {
            DeliverNotification(m);
            if (m.HasAttachment())
                RequestAttachment(m);
            Bus.Post(Bus.MESSAGE, m.ConversationKey());
            Bus.Post(Bus.REFRESH, null);
        }
    }

    private void HandleReceipt(Connection c, byte[] payload)
    {
        ReceiptData d = Payloads.DecodeReceipt(payload);
        DataMessage? m = _db.GetMessage(d.Id);
        if (m == null)
            return;
        if (m.Group)
        {
            if (m.Incoming || c.PeerId == null)
                return;
            DataMember? member = _db.GetMember(m.GroupId!, c.PeerId);
            if (member == null || member.Status != Protocol.MemberJoined)
                return;
            _db.AddPostReceipt(d.Id, c.PeerId);
            string selfId = EnsureIdentity().Id;
            int expected = 0;
            int got = 0;
            foreach (DataMember x in _db.GetMembers(m.GroupId!))
            {
                if (x.Status != Protocol.MemberJoined
                    || string.Equals(x.PeerId, selfId, StringComparison.Ordinal))
                    continue;
                expected++;
                if (_db.HasPostReceipt(d.Id, x.PeerId))
                    got++;
            }
            if (expected > 0 && got >= expected)
            {
                _db.UpdateMessageState(d.Id, Protocol.StateDelivered);
                ClearReceiptRetry(d.Id);
                LogStore.Log(TAG, "skupinový příspěvek doručen všem id="
                    + NetInfo.ShortId(d.Id) + " (" + got + "/" + expected + ")");
            }
            else if (m.State == Protocol.StateDelivered)
            {
                _db.UpdateMessageState(d.Id, Protocol.StateSent);
                LogStore.Log(TAG, "skupinový příspěvek čeká na další potvrzení id="
                    + NetInfo.ShortId(d.Id) + " (" + got + "/" + expected + ")");
            }
            Bus.Post(Bus.REFRESH, null);
            return;
        }
        if (m.Incoming || m.PeerId == null || c.PeerId == null
            || !string.Equals(c.PeerId, m.PeerId, StringComparison.Ordinal))
            return;
        if (m.State == Protocol.StateDelivered || m.State == Protocol.StateDeliveredBt)
            return;
        bool viaBt = (d.Flag & Protocol.FlagBt) != 0;
        _db.UpdateMessageState(d.Id,
            viaBt ? Protocol.StateDeliveredBt : Protocol.StateDelivered);
        ClearReceiptRetry(d.Id);
        if (viaBt)
        {
            LogStore.Log(TAG, "zpráva doručena přes " + c.Transport
                + " peer=" + NetInfo.ShortId(c.PeerId) + " id=" + NetInfo.ShortId(d.Id)
                + " | důvod: potvrzení přišlo po Bluetooth, LAN už není potřeba");
        }
        Bus.Post(Bus.REFRESH, null);
    }

    // ------------------------------------------------------------------ pomocné

    private void DeliverNotification(DataMessage m)
    {
        string title;
        string body;
        if (m.Group)
        {
            DataGroup? g = m.GroupId == null ? null : _db.GetGroup(m.GroupId);
            title = g == null ? Lang.T("Skupiny") : g.Name;
            body = (m.AuthorName == null ? "" : m.AuthorName + ": ") + DataDb.Preview(m);
        }
        else
        {
            DataContact? ct = m.PeerId == null ? null : _db.GetContact(m.PeerId);
            title = ct == null ? (m.AuthorName ?? "") : ct.Name;
            body = DataDb.Preview(m);
        }
        try { _notifier?.Message(m.ConversationKey(), m.Group, title, body); }
        catch { }
    }

    public static string RandomId() => Crypto.Hex(Crypto.Random(16));

    private static byte[] DropType(byte[]? withType)
    {
        if (withType == null || withType.Length < 1)
            return Array.Empty<byte>();
        byte[] output = new byte[withType.Length - 1];
        Buffer.BlockCopy(withType, 1, output, 0, output.Length);
        return output;
    }

    public void ReconnectAll()
    {
        foreach (DataContact c in _db.GetContacts())
            EnsureConnected(c.Id);
    }

    private static long NowMillis() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}
