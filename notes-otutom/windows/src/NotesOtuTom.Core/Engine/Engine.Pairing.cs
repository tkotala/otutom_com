using System.Collections.Concurrent;
using System.IO;
using System.Threading.Tasks;
using NotesOtuTom.Core.Net;
using DataContact = NotesOtuTom.Core.Data.Contact;

namespace NotesOtuTom.Core.Engine;

// Párování dvou zařízení s ověřovacím kódem (Engine.java, sekce pairing).
public sealed partial class Engine
{
    /// <summary>
    /// Stav párování s jedním zařízením. Iniciátor pošle závazek
    /// H(svůj klíč, nonce), druhá strana odpoví svou nonce, pak iniciátor
    /// nonce odkryje. Kód vzniká z obou klíčů a obou nonce.
    /// </summary>
    public sealed class Pairing
    {
        public const int Connecting = 0;
        public const int Waiting = 1;
        public const int Codes = 2;
        public const int Done = 3;
        public const int Failed = 4;

        public const int CONNECTING = Connecting;
        public const int WAITING = Waiting;
        public const int CODES = Codes;
        public const int DONE = Done;
        public const int FAILED = Failed;

        public string? PeerId { get; set; }
        public string? Name { get; set; }
        public byte[]? Pub { get; set; }
        public bool Initiator { get; }
        public string? Host { get; }
        public int State { get; set; }
        public string? MyCode { get; set; }
        public string? PeerCode { get; set; }
        public bool PeerConfirmed { get; set; }
        /// <summary>Kód z druhého zařízení zadán správně (zatím nepotvrzeno).</summary>
        public bool CodeOk { get; set; }
        /// <summary>Uživatel stiskl Párovat.</summary>
        public bool LocalConfirmed { get; set; }
        public int Wrong { get; set; }
        public string? Error { get; set; }
        public List<string> Addresses { get; } = new();
        internal long Started { get; } = NowMillis();
        internal byte[]? MyNonce { get; set; }
        internal byte[]? PeerCommit { get; set; }

        internal Pairing(string? peerId, string? name, bool initiator, string? host)
        {
            PeerId = peerId;
            Name = name;
            Initiator = initiator;
            Host = host;
        }

        public bool Active() => State != Done && State != Failed;

        // Aliasy jmen z Java (Pairing.active()).
        public bool active() => Active();
    }

    public Pairing? GetPairing(string? peerId) =>
        peerId == null ? null : (_pairings.TryGetValue(peerId, out Pairing? p) ? p : null);

    private void AddPairAddress(Pairing p, string? address)
    {
        if (string.IsNullOrWhiteSpace(address))
            return;
        string a = address.Trim();
        if (a.Length == 0)
            return;
        lock (p.Addresses)
        {
            if (!p.Addresses.Contains(a))
                p.Addresses.Add(a);
        }
    }

    private void RememberAddresses(Pairing p, SeenPeer? sp)
    {
        if (sp == null)
            return;
        if (sp.Host != null && sp.Port > 0)
            AddPairAddress(p, NetInfo.FormatHostPort(sp.Host, sp.Port));
        foreach (string a in sp.Addresses)
            AddPairAddress(p, a);
    }

    /// <summary>Spáruje zařízení z okolí (LAN nebo BLE).</summary>
    public Pairing StartPairing(SeenPeer peer)
    {
        ArgumentNullException.ThrowIfNull(peer);
        if (_pairings.TryGetValue(peer.Id, out Pairing? old)
            && old.Active() && !old.Initiator)
        {
            // Druhá strana už párování zahájila – pokračujeme v její výměně.
            return old;
        }

        var p = new Pairing(peer.Id, peer.Name, true, null)
        {
            Pub = peer.Pub
        };
        RememberAddresses(p, peer);
        _pairings[peer.Id] = p;

        LogStore.Log(TAG, "párování: start peer=" + NetInfo.ShortId(peer.Id)
            + " host=" + peer.Host + " mac=" + peer.BtMac);
        Connection? c = AnyConnection(peer.Id);
        if (c != null)
        {
            BeginPairing(c, p);
        }
        else if (peer.Host != null && peer.Port > 0)
        {
            var hp = new HostPort(peer.Host, peer.Port);
            _ = Task.Run(() =>
            {
                if (!ConnectHost(hp, peer.Id))
                    FailPairing(p, Lang.T("Zařízení se nepodařilo spojit."));
            });
        }
        else if (peer.BtMac != null && _ble != null)
        {
            lock (_settingsGate)
            {
                if (_bleStarted)
                {
                    _ble.ResetAttempt(peer.BtMac);
                    _ble.ConnectTo(peer.BtMac);
                }
            }
        }
        else
        {
            FailPairing(p, Lang.T("Zařízení se nepodařilo spojit."));
        }
        SchedulePairTimeout(p);
        Bus.Post(Bus.PAIR, p);
        return p;
    }

    /// <summary>Spáruje zařízení podle ručně zadané IP adresy.</summary>
    public Pairing? StartPairingHost(string? rawAddress)
    {
        HostPort? hp = NetInfo.ParseHostPort(rawAddress, _port);
        if (hp == null)
            return null;
        var p = new Pairing(null, hp.Host, true, hp.Host);
        AddPairAddress(p, rawAddress);
        _pairings["host:" + hp.Host] = p;
        _ = Task.Run(() =>
        {
            if (!ConnectHost(hp, null))
                FailPairing(p, Lang.T("Zařízení se nepodařilo spojit."));
        });
        SchedulePairTimeout(p);
        Bus.Post(Bus.PAIR, p);
        return p;
    }

    public void CancelPairing(Pairing? p)
    {
        if (p == null)
            return;
        if (p.Active() && p.PeerId != null)
        {
            SendPair(p.PeerId, Protocol.PairCancel, Payloads.EncodePairCancel());
        }
        p.State = Pairing.Failed;
        RemovePairing(p);
        Bus.Post(Bus.PAIR, p);
    }

    /// <summary>Kontrola kódu z druhého zařízení (bez dokončení).</summary>
    public bool CheckPairCode(Pairing? p, string? entered)
    {
        if (p == null || !p.Initiator || p.State != Pairing.Codes || p.PeerCode == null)
            return false;
        var digits = new System.Text.StringBuilder();
        if (entered != null)
        {
            foreach (char ch in entered)
            {
                if (ch >= '0' && ch <= '9')
                    digits.Append(ch);
            }
        }
        if (digits.ToString() == p.PeerCode)
        {
            p.CodeOk = true;
            return true;
        }
        p.Wrong++;
        LogStore.Log(TAG, "párování: špatný kód peer=" + NetInfo.ShortId(p.PeerId)
            + " pokus=" + p.Wrong);
        if (p.Wrong >= 3)
        {
            if (p.PeerId != null)
                SendPair(p.PeerId, Protocol.PairCancel, Payloads.EncodePairCancel());
            FailPairing(p, Lang.T("Kód třikrát nesouhlasil – párování zrušeno."));
        }
        return false;
    }

    /// <summary>
    /// Potvrzení párování (od 0.9.3 jednostranný kód):
    /// iniciátor – volá se automaticky po správně opsaném kódu druhého zařízení;
    /// druhé zařízení – „Přijmout“: vědomý souhlas; teprve potom ukáže svůj kód.
    /// Dokončí se, až potvrdí obě strany.
    /// </summary>
    public void ConfirmPairing(Pairing? p)
    {
        if (p == null || !p.Active() || p.LocalConfirmed)
            return;
        if (p.Initiator)
        {
            if (p.State != Pairing.Codes || !p.CodeOk)
                return;
        }
        else if (p.State != Pairing.Waiting && p.State != Pairing.Codes)
        {
            return;
        }
        p.LocalConfirmed = true;
        LogStore.Log(TAG, "párování: " + (p.Initiator ? "kód opsán správně" : "přijato zde")
            + " peer=" + NetInfo.ShortId(p.PeerId) + " druhé=" + p.PeerConfirmed);
        // Druhé zařízení, které přijalo ještě před výpočtem kódů, pošle potvrzení až s nimi.
        if (p.State == Pairing.Codes)
            SendPairConfirm(p);
        else
            Bus.Post(Bus.PAIR, p);
    }

    private void SendPairConfirm(Pairing p)
    {
        if (p.PeerId != null)
            SendPair(p.PeerId, Protocol.PairConfirm, Payloads.EncodePairConfirm());
        if (p.PeerConfirmed)
            FinishPairing(p);
        else
            Bus.Post(Bus.PAIR, p);
    }

    private void HandlePairConfirm(Connection c)
    {
        if (c.PeerId == null || !_pairings.TryGetValue(c.PeerId, out Pairing? p)
            || p.State != Pairing.Codes || p.PeerConfirmed)
            return;
        if (!p.Initiator && !p.LocalConfirmed)
        {
            // Kód se tady ukáže až po „Přijmout“ – dřívější potvrzení nemůže být opsaným kódem.
            LogStore.Log(TAG, "párování: potvrzení před přijetím ignorováno peer="
                + NetInfo.ShortId(c.PeerId));
            return;
        }
        p.PeerConfirmed = true;
        LogStore.Log(TAG, "párování: druhé zařízení potvrdilo peer="
            + NetInfo.ShortId(c.PeerId));
        if (p.LocalConfirmed)
            FinishPairing(p);
        else
            Bus.Post(Bus.PAIR, p);
    }

    private void FinishPairing(Pairing p)
    {
        string? pid = p.PeerId;
        if (pid == null)
        {
            FailPairing(p, Lang.T("Párování se nepovedlo."));
            return;
        }
        Connection? c = AnyConnection(pid);
        string? bt = null;
        SeenPeer? sp = _seen.TryGetValue(pid, out SeenPeer? s) ? s : null;
        if (sp != null)
            bt = sp.BtMac;
        if (c?.BtMac != null)
            bt = c.BtMac;
        var endpoints = new List<string>(p.Addresses);
        DataContact? ct = _db.GetContact(pid);
        if (ct == null)
        {
            _db.AddContact(pid, p.Name ?? "", p.Pub, Protocol.ContactAccepted, endpoints, bt);
        }
        else
        {
            _db.AcceptContact(pid, p.Name, endpoints, bt);
        }
        _db.RemovePendingRequest(pid);
        p.State = Pairing.Done;
        LogStore.Log(TAG, "párování: kód ověřen, zařízení přidáno peer="
            + NetInfo.ShortId(pid));
        foreach (Connection x in AllConnections(pid))
            SendContactAccept(x);
        Connection? primary = _connections.TryGetValue(pid, out Connection? pc) ? pc : null;
        if (primary != null && primary.Handshaken)
            AcceptedConnected(primary);
        EnsureConnected(pid);
        Bus.Post(Bus.PAIR, p);
        Bus.Post(Bus.REFRESH, null);
    }

    /// <summary>
    /// Všechny známé IP adresy zařízení (inzerované, pozorované, z párování),
    /// bez portu, když je výchozí.
    /// </summary>
    public List<string> KnownAddresses(string peerId)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        var raw = new List<string>();
        DataContact? ct = _db.GetContact(peerId);
        if (ct?.Addresses != null)
            raw.AddRange(ct.Addresses);
        SeenPeer? sp = _seen.TryGetValue(peerId, out SeenPeer? s) ? s : null;
        if (sp != null)
        {
            raw.AddRange(sp.Addresses);
            if (sp.Host != null)
                raw.Add(sp.Host);
        }
        if (_pairings.TryGetValue(peerId, out Pairing? p))
        {
            lock (p.Addresses)
                raw.AddRange(p.Addresses);
        }
        foreach (Connection c in AllConnections(peerId))
        {
            if (c.RemoteHost != null)
                raw.Add(c.RemoteHost);
        }

        var ordered = new List<string>();
        foreach (string a in raw)
        {
            string? h = DisplayAddress(a);
            if (h != null && set.Add(h))
                ordered.Add(h);
        }
        var v4 = new List<string>();
        var other = new List<string>();
        foreach (string a in ordered)
        {
            if (a.Contains(':') && !a.Contains('.'))
                other.Add(a);
            else
                v4.Add(a);
        }
        v4.AddRange(other);
        return v4;
    }

    /// <summary>host:port → host, když je port výchozí; neplatné → null.</summary>
    public static string? DisplayAddress(string? a)
    {
        if (string.IsNullOrWhiteSpace(a))
            return null;
        string trimmed = a.Trim();
        HostPort? hp = NetInfo.ParseHostPort(trimmed, NetInfo.DefaultPort);
        if (hp == null || string.IsNullOrEmpty(hp.Host))
            return null;
        return hp.Port == NetInfo.DefaultPort ? hp.Host : trimmed;
    }

    private Connection? AnyConnection(string? pid)
    {
        if (pid == null)
            return null;
        Connection? c = _connections.TryGetValue(pid, out Connection? x) ? x : null;
        if (c != null && c.Handshaken && !c.IsClosed)
            return c;
        c = _bleConnections.TryGetValue(pid, out Connection? b) ? b : null;
        if (c != null && c.Handshaken && !c.IsClosed)
            return c;
        return null;
    }

    private bool SendPair(string pid, int type, byte[] payload)
    {
        Connection? c = AnyConnection(pid);
        return c != null && c.Send(type, payload);
    }

    private void BeginPairing(Connection c, Pairing p)
    {
        if (c.PeerPub != null)
            p.Pub = c.PeerPub;
        if (!string.IsNullOrEmpty(c.PeerName))
            p.Name = c.PeerName;
        RememberAddresses(p, _seen.TryGetValue(c.PeerId ?? "", out SeenPeer? sp) ? sp : null);
        if (c.RemoteHost != null && c.PeerPort > 0)
            AddPairAddress(p, NetInfo.FormatHostPort(c.RemoteHost, c.PeerPort));
        p.MyNonce = Crypto.Random(32);
        IdentityStore.Identity id = EnsureIdentity();
        byte[] commit = PairCodes.Commit(id.Pub, p.MyNonce);
        p.State = Pairing.Waiting;
        c.Send(Protocol.PairCommit,
            Payloads.EncodePairCommit(commit, AdvertisedAddresses()));
        LogStore.Log(TAG, "párování: závazek odeslán peer=" + NetInfo.ShortId(c.PeerId)
            + " přes " + c.Transport);
        Bus.Post(Bus.PAIR, p);
    }

    private void HandlePairCommit(Connection c, byte[] payload)
    {
        PairCommitData d = Payloads.DecodePairCommit(payload);
        string? pid = c.PeerId;
        if (pid == null)
            return;
        if (_pairings.TryGetValue(pid, out Pairing? mine)
            && mine.Initiator && mine.State == Pairing.Waiting)
        {
            IdentityStore.Identity self = EnsureIdentity();
            // Oba začali současně: iniciátorem zůstane menší ID.
            if (string.CompareOrdinal(self.Id, pid) < 0)
                return;
        }

        var p = new Pairing(pid, c.PeerName, false, null)
        {
            Pub = c.PeerPub,
            PeerCommit = d.Commit,
            MyNonce = Crypto.Random(32),
            State = Pairing.Waiting
        };
        RememberAddresses(p, _seen.TryGetValue(pid, out SeenPeer? sp) ? sp : null);
        if (c.RemoteHost != null && c.PeerPort > 0)
            AddPairAddress(p, NetInfo.FormatHostPort(c.RemoteHost, c.PeerPort));
        foreach (string a in d.Addresses)
            AddPairAddress(p, a);
        _pairings[pid] = p;
        c.Send(Protocol.PairNonce,
            Payloads.EncodePairNonce(p.MyNonce, AdvertisedAddresses()));
        LogStore.Log(TAG, "párování: žádost od peer=" + NetInfo.ShortId(pid)
            + " přes " + c.Transport);
        SchedulePairTimeout(p);
        Bus.Post(Bus.PAIR, p);
        ShowIncomingPairing(p);
    }

    private void HandlePairNonce(Connection c, byte[] payload)
    {
        PairNonceData d = Payloads.DecodePairNonce(payload);
        if (c.PeerId == null || c.PeerPub == null
            || !_pairings.TryGetValue(c.PeerId, out Pairing? p)
            || !p.Initiator || p.State != Pairing.Waiting)
            return;
        foreach (string a in d.Addresses)
            AddPairAddress(p, a);
        if (p.MyNonce == null)
            return;
        c.Send(Protocol.PairReveal, Payloads.EncodePairReveal(p.MyNonce));
        IdentityStore.Identity self = EnsureIdentity();
        ComputePairCodes(p, self.Pub, c.PeerPub, p.MyNonce, d.Nonce);
    }

    private void HandlePairReveal(Connection c, byte[] payload)
    {
        PairRevealData d = Payloads.DecodePairReveal(payload);
        if (c.PeerId == null || c.PeerPub == null
            || !_pairings.TryGetValue(c.PeerId, out Pairing? p)
            || p.Initiator || p.State != Pairing.Waiting)
            return;
        if (!PairCodes.VerifyCommit(c.PeerPub, d.Nonce, p.PeerCommit))
        {
            LogStore.Log(TAG, "párování: závazek nesouhlasí peer="
                + NetInfo.ShortId(c.PeerId));
            FailPairing(p, Lang.T("Párování se nepovedlo."));
            return;
        }
        if (p.MyNonce == null)
            return;
        IdentityStore.Identity self = EnsureIdentity();
        ComputePairCodes(p, c.PeerPub, self.Pub, d.Nonce, p.MyNonce);
    }

    private void HandlePairCancel(Connection c)
    {
        if (c.PeerId == null || !_pairings.TryGetValue(c.PeerId, out Pairing? p)
            || !p.Active())
            return;
        FailPairing(p, Lang.T("Druhé zařízení párování zrušilo."));
    }

    private void ComputePairCodes(Pairing p, byte[] pubI, byte[] pubR,
        byte[] nI, byte[] nR)
    {
        PairCodesResult result = PairCodes.Compute(pubI, pubR, nI, nR, p.Initiator);
        p.MyCode = result.MyCode;
        p.PeerCode = result.PeerCode;
        p.State = Pairing.Codes;
        LogStore.Log(TAG, "párování: kódy připravené peer=" + NetInfo.ShortId(p.PeerId));
        if (!p.Initiator && p.LocalConfirmed)
            SendPairConfirm(p);
        else
            Bus.Post(Bus.PAIR, p);
    }

    private static readonly byte[] QrCheckLabel = Crypto.Utf8("NotesOtuTom-qr-code");

    /// <summary>
    /// Kontrolní kód párování přes QR: ukáže ho zařízení, které QR naskenovalo, i to,
    /// které přidání potvrzuje (pozvánka je už ověřená tajným tokenem z QR).
    /// </summary>
    public static string? QrCheckCode(byte[]? inviterPub, byte[]? scannerPub)
    {
        if (inviterPub == null || scannerPub == null)
            return null;
        return PairCodes.SixDigits(
            Crypto.Sha256(Wire.Concat(QrCheckLabel, inviterPub, scannerPub)), 0);
    }

    private void FailPairing(Pairing? p, string why)
    {
        if (p == null || !p.Active())
            return;
        p.State = Pairing.Failed;
        p.Error = why;
        LogStore.Log(TAG, "párování: konec peer=" + NetInfo.ShortId(p.PeerId)
            + " | důvod: " + why);
        Bus.Post(Bus.PAIR, p);
        RemovePairing(p);
    }

    private void RemovePairing(Pairing p)
    {
        if (p.PeerId != null)
            RemovePairingKey(p.PeerId, p);
        if (p.Host != null)
            RemovePairingKey("host:" + p.Host, p);
    }

    private void RemovePairingKey(string key, Pairing p)
    {
        if (_pairings.TryGetValue(key, out Pairing? cur) && ReferenceEquals(cur, p))
            _pairings.TryRemove(key, out _);
    }

    private void SchedulePairTimeout(Pairing p)
    {
        // Na opsání kódu je dost času; bez odezvy druhé strany párování skončí.
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(45_000).ConfigureAwait(false);
                if (p.State == Pairing.Connecting || p.State == Pairing.Waiting)
                    FailPairing(p, Lang.T("Druhé zařízení neodpovídá."));
                await Task.Delay(10 * 60_000 - 45_000).ConfigureAwait(false);
                if (p.Active())
                    FailPairing(p, Lang.T("Druhé zařízení neodpovídá."));
            }
            catch
            {
                // Časovač nesmí shodit engine.
            }
        });
    }

    /// <summary>Příchozí párování: otevřít průvodce, nebo upozornit notifikací.</summary>
    private void ShowIncomingPairing(Pairing p)
    {
        // Windows: navigaci na obrazovku párování zajišťuje UI podle události
        // Bus.PAIR (Android zde spouštěl AddContactActivity).
        if (Bus.PairScreenOpen())
            return;
        if (Bus.IsAppVisible())
        {
            Bus.Post(Bus.PAIR, p);
            return;
        }
        try { _notifier?.Pairing(p.PeerId ?? "", p.Name); }
        catch (Exception t) { LogStore.Warn(TAG, "oznámení párování", t); }
    }
}
