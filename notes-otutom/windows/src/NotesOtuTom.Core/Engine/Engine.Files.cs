using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using NotesOtuTom.Core.Net;
using DataContact = NotesOtuTom.Core.Data.Contact;
using DataGroup = NotesOtuTom.Core.Data.Group;
using DataMember = NotesOtuTom.Core.Data.Member;
using DataMessage = NotesOtuTom.Core.Data.Message;
using DataNote = NotesOtuTom.Core.Data.Note;

namespace NotesOtuTom.Core.Engine;

/// <summary>
/// Připravená příloha před odesláním (obdoba media/PreparedAttachment.java).
/// Na Windows je to cesta k dočasnému souboru; po odeslání se přesune do
/// AttachmentStore.
/// </summary>
public sealed class PreparedAttachment
{
    public string FilePath { get; }
    public string Name { get; }
    public string Mime { get; }
    public long Size { get; }

    public PreparedAttachment(string filePath, string name, string mime, long size)
    {
        FilePath = filePath ?? throw new ArgumentNullException(nameof(filePath));
        Name = name ?? "";
        Mime = mime ?? "";
        Size = size;
    }
}

/// <summary>
/// Doplňková rozhraní BLE transportu, která platformní IBleTransport zatím
/// nedeklaruje. WinRT vrstva je může implementovat spolu s IBleTransport;
/// Engine se ptá přes pattern matching, takže bez implementace funguje jen
/// LAN/Tailscale. TODO: po doplnění callbacků do platformního IBleTransport
/// lze toto rozhraní odstranit.
/// </summary>
public interface IBleTransportCallbacks
{
    void SetListener(
        Action<Stream, Stream, string?, bool, Action?> onStream,
        Func<string?, bool> isConnected,
        Func<int, bool> isKnownTag,
        Action<string, int, int> onNearby,
        Action onTick);
}

// Soubory příloh, soubory poznámek, verze aplikace a průběh přenosu.
public sealed partial class Engine
{
    /// <summary>Zámek pro příjem bloků souborů (mapy _transfers a _noteTransfers).</summary>
    private readonly object _fileTransferGate = new();

    /// <summary>Průběh přenosu přílohy pro jednu zprávu (obdoba TransferProgress).</summary>
    public sealed class TransferProgress
    {
        public string MessageId { get; }
        public long Done { get; }
        public long Total { get; }
        public bool Incoming { get; }
        public string Transport { get; }
        public long UpdatedAt { get; }
        /// <summary>Zařízení na druhé straně přenosu (u odchozího příjemce).</summary>
        public string? PeerId { get; }

        public TransferProgress(string messageId, long done, long total, bool incoming,
            string transport, long updatedAt, string? peerId = null)
        {
            PeerId = peerId;
            MessageId = messageId;
            Done = done;
            Total = total;
            Incoming = incoming;
            Transport = transport;
            UpdatedAt = updatedAt;
        }

        public int Percent()
        {
            if (Total <= 0)
                return 0;
            long p = Done * 100L / Total;
            return (int)Math.Max(0L, Math.Min(100L, p));
        }

        // Alias jména z Java (percent()).
        public int percent() => Percent();
    }

    /// <summary>Průběh přenosu přílohy, nebo null když se právě nic nepřenáší.</summary>
    public TransferProgress? TransferProgressFor(string? messageId) =>
        messageId == null ? null
            : (_transferProgress.TryGetValue(messageId, out TransferProgress? p) ? p : null);

    // Alias v PascalCase použitelný v UI.
    public TransferProgress? GetTransferProgress(string? messageId) =>
        TransferProgressFor(messageId);

    /// <summary>Kolik bajtů souboru smí čekat ve frontě zápisu (BLE i LAN).</summary>
    private const long StreamWindow = 256 * 1024;

    /// <summary>Odchozí přenosy podle „zpráva:zařízení“ – Fronta ukazuje, komu a kolik.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, TransferProgress>
        _outgoingProgress = new();

    private void PostTransferProgress(DataMessage? m, long done, long total,
        bool incoming, string transport, string? peerId = null)
    {
        if (m == null)
            return;
        var p = new TransferProgress(m.Id, done, total, incoming, transport, NowMillis(), peerId);
        _transferProgress[m.Id] = p;
        if (!incoming && peerId != null)
            _outgoingProgress[m.Id + ":" + peerId] = p;
        Bus.Post(Bus.TRANSFER, m.ConversationKey());
    }

    /// <summary>Běžící odchozí přenosy příloh (pro Frontu).</summary>
    public List<TransferProgress> OutgoingTransfers()
    {
        long now = NowMillis();
        var outList = new List<TransferProgress>();
        foreach (var e in _outgoingProgress)
        {
            // Proud bez zprávy o průběhu přes 2 min = spadlé spojení.
            if (now - e.Value.UpdatedAt > 120_000)
                _outgoingProgress.TryRemove(e.Key, out _);
            else
                outList.Add(e.Value);
        }
        return outList;
    }

    private void ClearOutgoingProgress(string messageId, string? peerId)
    {
        if (peerId != null && _outgoingProgress.TryRemove(messageId + ":" + peerId, out _))
            Bus.Post(Bus.TRANSFER, null);
    }

    private void ClearTransferProgress(string? messageId)
    {
        if (messageId == null)
            return;
        if (_transferProgress.TryRemove(messageId, out _))
        {
            DataMessage? m = _db.GetMessage(messageId);
            Bus.Post(Bus.TRANSFER, m == null ? null : m.ConversationKey());
        }
    }

    internal sealed class Transfer : IDisposable
    {
        public string? TempPath { get; set; }
        public FileStream? Out { get; set; }
        public long Size { get; set; }
        public long Expected { get; set; }
        public string? AttachmentId { get; set; }
        public IncrementalHash? Digest { get; set; }
        public long LastProgress { get; set; }
        /// <summary>Odesílatel proudu – bloky od jiného zařízení se do souboru nemíchají.</summary>
        public string? Peer { get; set; }
        public int NextSeq { get; set; }
        public long LastChunk;

        public void CloseOutput()
        {
            try { Out?.Flush(); } catch { }
            try { Out?.Dispose(); } catch { }
            Out = null;
        }

        public void Dispose()
        {
            CloseOutput();
            try { Digest?.Dispose(); } catch { }
            Digest = null;
            if (TempPath != null)
            {
                try { if (File.Exists(TempPath)) File.Delete(TempPath); } catch { }
            }
        }
    }

    /// <summary>Přenos, který před chvílí dostal blok, ještě běží (BLE: 1 MB ~ minuta).</summary>
    private static bool TransferActive(Transfer? t) =>
        t != null && NowMillis() - Interlocked.Read(ref t.LastChunk) < 30_000;

    private string TempFilePath(string prefix)
    {
        string dir = Path.Combine(Path.GetTempPath(), "Notes OtuTom");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, prefix + Guid.NewGuid().ToString("N") + ".tmp");
    }

    /// <summary>
    /// Přijme blok do přenosu. Proud začíná blokem 0 (nový proud nahradí
    /// starý), bloky musí jít po sobě a jen od jednoho odesílatele.
    /// </summary>
    private Transfer? AcceptChunk(
        ConcurrentDictionary<string, Transfer> map,
        string key,
        string? peer,
        int seq,
        string prefix)
    {
        peer ??= "";
        Transfer? t = map.TryGetValue(key, out Transfer? cur) ? cur : null;
        if (t != null && !string.Equals(peer, t.Peer, StringComparison.Ordinal))
        {
            if (TransferActive(t))
                return null;
            Discard(map, key);
            t = null;
        }
        if (seq == 0)
        {
            if (t != null)
                Discard(map, key);
            t = new Transfer
            {
                Peer = peer,
                Digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256),
                TempPath = TempFilePath(prefix)
            };
            t.Out = new FileStream(t.TempPath, FileMode.CreateNew, FileAccess.Write,
                FileShare.None);
            map[key] = t;
        }
        else if (t == null || seq != t.NextSeq)
        {
            return null;
        }
        t.NextSeq = seq + 1;
        Interlocked.Exchange(ref t.LastChunk, NowMillis());
        return t;
    }

    private static void Discard(ConcurrentDictionary<string, Transfer> map, string key)
    {
        if (map.TryRemove(key, out Transfer? t))
            t.Dispose();
    }

    private static string FinishTemp(Transfer t)
    {
        t.CloseOutput();
        string actual = t.Digest == null ? "" : Crypto.Hex(t.Digest.GetHashAndReset());
        try { t.Digest?.Dispose(); } catch { }
        t.Digest = null;
        return actual;
    }

    // ------------------------------------------------------------------ stahování příloh zpráv

    public void DownloadAttachment(DataMessage? m)
    {
        if (m == null || !m.HasAttachment() || m.AttachmentPath != null)
            return;
        string? peer = m.AuthorId;
        if (!m.Group && m.PeerId != null)
            peer = m.PeerId;
        if (BestConnection(peer) != null)
        {
            RequestAttachmentFrom(m, peer);
            return;
        }
        if (m.Group)
        {
            DataMember? author = m.GroupId == null ? null : _db.GetMember(m.GroupId, m.AuthorId ?? "");
            if (author != null)
                EnsureConnected(peer ?? "");
            if (m.GroupId != null)
            {
                string selfId = EnsureIdentity().Id;
                foreach (DataMember mem in _db.GetMembers(m.GroupId))
                {
                    if (mem.Status == Protocol.MemberJoined && mem.PeerId != selfId
                        && BestConnection(mem.PeerId) != null)
                    {
                        RequestAttachmentFrom(m, mem.PeerId);
                        return;
                    }
                }
            }
            EnsureConnected(peer ?? "");
        }
        else if (peer != null)
        {
            EnsureConnected(peer);
        }
        Bus.Toast(Lang.T("Stahuji přílohu…"));
    }

    private void RequestAttachment(DataMessage m)
    {
        string? peer = m.Group ? m.AuthorId : m.PeerId;
        if (peer == null)
            return;
        if (BestConnection(peer) != null)
            RequestAttachmentFrom(m, peer);
        else if (!m.Group)
            EnsureConnected(peer);
    }

    private void RequestAttachmentFrom(DataMessage? m, string? peer)
    {
        if (m == null || peer == null)
            return;
        Connection? c = BestConnection(peer);
        if (c == null)
            return;
        // Přenos právě běží – nová žádost by spustila druhý souběžný proud.
        if (_transfers.TryGetValue(m.Id, out Transfer? active) && TransferActive(active))
            return;
        string key = m.Id + ":" + peer;
        long now = NowMillis();
        if (_fileRequests.TryGetValue(key, out long last) && now - last < 20_000)
            return;
        _fileRequests[key] = now;
        byte[] payload = Payloads.EncodeFileRequest(m.Id, m.AttachmentId ?? "");
        if (c.Send(Protocol.FileRequest, payload))
        {
            PostTransferProgress(m, 0, Math.Max(0, m.AttachmentSize), true, c.Transport);
            Bus.Toast(Lang.T("Stahuji přílohu…"));
        }
    }

    private bool MayAccess(DataMessage m, string? peerId)
    {
        if (peerId == null)
            return false;
        if (m.Group)
        {
            DataMember? mem = m.GroupId == null ? null : _db.GetMember(m.GroupId, peerId);
            return mem != null && mem.Status == Protocol.MemberJoined;
        }
        return string.Equals(peerId, m.PeerId, StringComparison.Ordinal)
            || string.Equals(peerId, m.AuthorId, StringComparison.Ordinal);
    }

    private void HandleFileRequest(Connection c, byte[] payload)
    {
        FileRequestData d = Payloads.DecodeFileRequest(payload);
        string? cpeer = c.PeerId;
        DataMessage? m = _db.GetMessage(d.MessageId);
        if (m == null || !m.HasAttachment())
        {
            SendFileError(c, d.MessageId, "unknown message");
            return;
        }
        if (!string.Equals(m.AttachmentId, d.AttachmentId, StringComparison.Ordinal))
        {
            SendFileError(c, d.MessageId, "bad attachment");
            return;
        }
        if (!MayAccess(m, cpeer))
        {
            SendFileError(c, d.MessageId, "forbidden");
            return;
        }
        string attId = m.AttachmentId!;
        if (!AttachmentStore.Exists(attId))
        {
            SendFileError(c, d.MessageId, "missing");
            return;
        }
        string streamKey = d.MessageId + ":" + (cpeer ?? "");
        if (!_outgoingStreams.TryAdd(streamKey, 0))
            return; // stejný soubor už posíláme
        string filePath = AttachmentStore.FileFor(attId);
        _ = Task.Run(() =>
        {
            try
            {
                StreamFile(c, m, filePath);
            }
            finally
            {
                _outgoingStreams.TryRemove(streamKey, out _);
            }
        });
    }

    private void StreamFile(Connection c, DataMessage m, string filePath)
    {
        long total = 0;
        long done = 0;
        long lastPost = 0;
        try
        {
            using (FileStream input = new FileStream(filePath, FileMode.Open,
                FileAccess.Read, FileShare.Read))
            using (IncrementalHash digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                total = input.Length;
                PostTransferProgress(m, 0, total, false, c.Transport, c.PeerId);
                byte[] buf = new byte[Protocol.FileChunkSize];
                int seq = 0;
                int n;
                while ((n = input.Read(buf, 0, buf.Length)) > 0)
                {
                    byte[] chunk = new byte[n];
                    Buffer.BlockCopy(buf, 0, chunk, 0, n);
                    digest.AppendData(buf, 0, n);
                    byte[] payload = Payloads.EncodeFileChunk(m.Id, seq++, chunk);
                    if (!c.Send(Protocol.FileChunk, payload)
                        || !c.AwaitWritable(StreamWindow, 60_000))
                    {
                        ClearTransferProgress(m.Id);
                        ClearOutgoingProgress(m.Id, c.PeerId);
                        return;
                    }
                    done += n;
                    long now = NowMillis();
                    if (now - lastPost >= 200 || done >= total)
                    {
                        lastPost = now;
                        PostTransferProgress(m, done, total, false, c.Transport, c.PeerId);
                    }
                }
                string hash = Crypto.Hex(digest.GetHashAndReset());
                c.Send(Protocol.FileEnd, Payloads.EncodeFileEnd(m.Id, hash));
                ClearTransferProgress(m.Id);
                ClearOutgoingProgress(m.Id, c.PeerId);
            }
        }
        catch (Exception t)
        {
            LogStore.Warn(TAG, "odesílání souboru " + NetInfo.ShortId(m.Id), t);
            ClearTransferProgress(m.Id);
            ClearOutgoingProgress(m.Id, c.PeerId);
            SendFileError(c, m.Id, "send failed");
        }
    }

    private void HandleFileChunk(Connection c, byte[] payload)
    {
        FileChunkData d = Payloads.DecodeFileChunk(payload);
        DataMessage? m = _db.GetMessage(d.MessageId);
        if (m == null || !m.HasAttachment() || !MayAccess(m, c.PeerId))
        {
            SendFileError(c, d.MessageId, "forbidden");
            return;
        }
        Transfer? t;
        long size;
        bool tooLarge = false;
        double progress = -1;
        long total = 0;
        string? peer = c.PeerId;
        lock (_fileTransferGate)
        {
            t = AcceptChunk(_transfers, d.MessageId, peer, d.Seq, "vatra-in-");
            if (t == null)
                return;
            t.Expected = m.AttachmentSize;
            t.AttachmentId = m.AttachmentId;
            t.Size += d.Chunk.Length;
            size = t.Size;
            total = t.Expected > 0 ? t.Expected : t.Size;
            if (size > Protocol.MaxAttachment || (t.Expected > 0 && size > t.Expected))
            {
                AbortTransferLocked(d.MessageId);
                tooLarge = true;
            }
            else
            {
                try
                {
                    t.Out!.Write(d.Chunk, 0, d.Chunk.Length);
                    t.Digest!.AppendData(d.Chunk, 0, d.Chunk.Length);
                }
                catch (Exception e)
                {
                    LogStore.Warn(TAG, "zápis přílohy", e);
                    AbortTransferLocked(d.MessageId);
                    SendFileError(c, d.MessageId, "write failed");
                    return;
                }
                long now = NowMillis();
                if (now - t.LastProgress >= 200
                    || (t.Expected > 0 && size >= t.Expected))
                {
                    t.LastProgress = now;
                    progress = size;
                }
            }
        }
        if (tooLarge)
        {
            SendFileError(c, d.MessageId, "too large");
            return;
        }
        if (progress >= 0 && total >= 0)
            PostTransferProgress(m, (long)progress, total, true, c.Transport);
    }

    /// <summary>Aktualizace: porovná SHA-256 ze zprávy se staženým souborem a výsledek připíše.</summary>
    private void VerifyUpdateMessage(DataMessage m, string actual)
    {
        if (m.Text == null || !m.Incoming)
            return;
        const string prefix = "SHA-256: ";
        int i = m.Text.IndexOf(prefix, StringComparison.Ordinal);
        if (i < 0 || m.Text.Contains("\n✓", StringComparison.Ordinal)
            || m.Text.Contains("\n✗", StringComparison.Ordinal))
            return;
        string expected = m.Text[(i + prefix.Length)..].Trim();
        int nl = expected.IndexOf('\n');
        if (nl >= 0)
            expected = expected[..nl].Trim();
        bool ok = string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase);
        string verdict = ok
            ? Lang.T("✓ Soubor ověřen (SHA-256 sedí) – klepněte na přílohu a nainstalujte")
            : Lang.T("✗ Soubor nesouhlasí s kontrolním součtem – neinstalujte");
        _db.UpdateMessageText(m.Id, m.Text + "\n" + verdict);
        LogStore.Log(TAG, "aktualizace " + m.AttachmentName + " ověřena="
            + (ok ? "true" : "false"));
        if (ok)
        {
            try
            {
                _notifier?.Message(m.ConversationKey(), false,
                    Lang.T("Aktualizace připravena k instalaci"), m.AttachmentName ?? "");
            }
            catch (Exception t)
            {
                LogStore.Warn(TAG, "oznámení aktualizace", t);
            }
        }
    }

    private void HandleFileEnd(Connection c, byte[] payload)
    {
        FileEndData d = Payloads.DecodeFileEnd(payload);
        Transfer? t;
        string? peer = c.PeerId;
        lock (_fileTransferGate)
        {
            if (_transfers.TryGetValue(d.MessageId, out Transfer? cur)
                && !string.Equals(peer, cur.Peer, StringComparison.Ordinal))
                return; // konec cizího proudu
            _transfers.TryRemove(d.MessageId, out t);
        }
        if (t == null)
        {
            ClearTransferProgress(d.MessageId);
            return;
        }
        try
        {
            string actual = FinishTemp(t);
            DataMessage? m = _db.GetMessage(d.MessageId);
            if (m == null)
            {
                t.Dispose();
                ClearTransferProgress(d.MessageId);
                return;
            }
            if (!string.Equals(actual, d.Hash, StringComparison.OrdinalIgnoreCase)
                || (t.Expected > 0 && t.Size != t.Expected))
            {
                t.Dispose();
                ClearTransferProgress(d.MessageId);
                SendFileError(c, d.MessageId, "hash mismatch");
                Bus.Toast(Lang.T("Přílohu se nepodařilo přenést."));
                return;
            }
            string temp = t.TempPath!;
            t.TempPath = null; // soubor předáváme AttachmentStore
            AttachmentStore.MoveIntoPlace(m.AttachmentId!, temp);
            _db.UpdateAttachmentPath(d.MessageId, "local");
            ClearTransferProgress(d.MessageId);
            VerifyUpdateMessage(m, actual);
            Bus.Toast(Lang.T("Příloha připravena"));
            Bus.Post(Bus.REFRESH, null);
            Bus.Post(Bus.MESSAGE, m.ConversationKey());
        }
        catch (Exception e)
        {
            LogStore.Warn(TAG, "dokončení přílohy", e);
            t.Dispose();
            ClearTransferProgress(d.MessageId);
            Bus.Toast(Lang.T("Přílohu se nepodařilo přenést."));
        }
    }

    private void HandleFileError(Connection c, byte[] payload)
    {
        FileErrorData d = Payloads.DecodeFileError(payload);
        lock (_fileTransferGate)
        {
            if (_transfers.TryGetValue(d.MessageId, out Transfer? cur)
                && !string.Equals(c.PeerId, cur.Peer, StringComparison.Ordinal))
                return; // chyba od jiného zařízení nesmí zrušit běžící přenos
            Discard(_transfers, d.MessageId);
        }
        ClearTransferProgress(d.MessageId);
        Bus.Toast(Lang.T("Přílohu se nepodařilo přenést."));
    }

    /// <summary>Zruší běžící příjem přílohy zprávy (voláno při zrušení přenosu).</summary>
    public void AbortTransfer(string messageId)
    {
        lock (_fileTransferGate)
            Discard(_transfers, messageId);
        ClearTransferProgress(messageId);
    }

    private void AbortTransferLocked(string mid)
    {
        Discard(_transfers, mid);
        ClearTransferProgress(mid);
    }

    private void SendFileError(Connection c, string? mid, string reason)
    {
        try { c.Send(Protocol.FileError, Payloads.EncodeFileError(mid, reason)); }
        catch (Exception t) { LogStore.Warn(TAG, "file error", t); }
    }

    // ------------------------------------------------------------------ soubory poznámek

    /// <summary>Stáhne soubor vložený do poznámky od kteréhokoli člena sešitu.</summary>
    public void RequestNoteAttachment(string? attachmentId, string? notebookId)
    {
        if (attachmentId == null || AttachmentStore.Exists(attachmentId))
            return;
        DataGroup? g = notebookId == null ? null : _db.GetGroup(notebookId);
        if (g == null || notebookId == null)
            return;
        string selfId = EnsureIdentity().Id;
        long now = NowMillis();
        if (_noteTransfers.TryGetValue(attachmentId, out Transfer? active) && TransferActive(active))
            return;
        // Žádá se jeden člen po druhém: kdyby poslali všichni najednou,
        // bloky by se v souboru smíchaly. Člen, který soubor nemá, se
        // na 10 minut přeskočí (HandleNoteFileError).
        foreach (DataMember m in _db.GetMembers(notebookId))
        {
            if (m.Status != Protocol.MemberJoined || m.PeerId == selfId)
                continue;
            Connection? c = BestConnection(m.PeerId);
            if (c == null)
            {
                EnsureConnected(m.PeerId);
                continue;
            }
            string key = attachmentId + ":" + m.PeerId;
            if (_noteFileRequests.TryGetValue(key, out long last) && now - last < 20_000)
                continue;
            _noteFileRequests[key] = now;
            byte[] payload = Payloads.EncodeNoteFileRequest(attachmentId);
            if (c.Send(Protocol.NoteFileRequest, payload))
                break;
        }
    }

    private void HandleNoteFileRequest(Connection c, byte[] payload)
    {
        NoteFileRequestData d = Payloads.DecodeNoteFileRequest(payload);
        string? cpeer = c.PeerId;
        DataContact? ct = cpeer == null ? null : _db.GetContact(cpeer);
        if (ct == null || !ct.Accepted())
            return;
        // Přílohu poznámky smí stáhnout jen člen společného sešitu, který
        // má poznámku s odkazem na tuto přílohu.
        if (cpeer == null || !NoteAttachmentSharedWith(cpeer, d.AttachmentId))
        {
            SendNoteFileError(c, d.AttachmentId, "denied");
            return;
        }
        if (!AttachmentStore.Exists(d.AttachmentId))
        {
            SendNoteFileError(c, d.AttachmentId, "missing");
            return;
        }
        string attId = d.AttachmentId;
        string streamKey = "n:" + attId + ":" + (cpeer ?? "");
        if (!_outgoingStreams.TryAdd(streamKey, 0))
            return;
        string filePath = AttachmentStore.FileFor(attId);
        _ = Task.Run(() =>
        {
            try
            {
                StreamNoteFile(c, attId, filePath);
            }
            finally
            {
                _outgoingStreams.TryRemove(streamKey, out _);
            }
        });
    }

    private bool NoteAttachmentSharedWith(string peerId, string attId)
    {
        string token = "[[o|" + attId + "|";
        string selfId = EnsureIdentity().Id;
        foreach (DataGroup g in _db.GetGroups(1))
        {
            DataMember? me = _db.GetMember(g.Id, selfId);
            DataMember? peer = _db.GetMember(g.Id, peerId);
            if (me == null || peer == null || me.Status != Protocol.MemberJoined
                || peer.Status != Protocol.MemberJoined)
                continue;
            foreach (DataNote n in _db.GetAllNotes(g.Id, Protocol.MaxNoteSyncIds))
            {
                if (n.Content != null && n.Content.Contains(token, StringComparison.Ordinal))
                    return true;
            }
        }
        return false;
    }

    private void StreamNoteFile(Connection c, string attId, string filePath)
    {
        try
        {
            using (FileStream input = new FileStream(filePath, FileMode.Open,
                FileAccess.Read, FileShare.Read))
            using (IncrementalHash digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                byte[] buf = new byte[Protocol.FileChunkSize];
                int seq = 0;
                int n;
                while ((n = input.Read(buf, 0, buf.Length)) > 0)
                {
                    digest.AppendData(buf, 0, n);
                    byte[] chunk = new byte[n];
                    Buffer.BlockCopy(buf, 0, chunk, 0, n);
                    if (!c.Send(Protocol.NoteFileChunk,
                        Payloads.EncodeNoteFileChunk(attId, seq++, chunk))
                        || !c.AwaitWritable(StreamWindow, 60_000))
                        return;
                }
                string hash = Crypto.Hex(digest.GetHashAndReset());
                c.Send(Protocol.NoteFileEnd, Payloads.EncodeNoteFileEnd(attId, hash));
            }
        }
        catch (Exception t)
        {
            LogStore.Warn(TAG, "odesílání souboru poznámky", t);
            SendNoteFileError(c, attId, "send failed");
        }
    }

    private void HandleNoteFileChunk(Connection c, byte[] payload)
    {
        NoteFileChunkData d = Payloads.DecodeNoteFileChunk(payload);
        string? cpeer = c.PeerId;
        DataContact? ct = cpeer == null ? null : _db.GetContact(cpeer);
        if (ct == null || !ct.Accepted())
            return;
        // Jen soubor, o který jsme si u tohoto zařízení řekli.
        if (!_noteFileRequests.ContainsKey(d.AttachmentId + ":" + (cpeer ?? "")))
            return;
        bool tooLarge = false;
        lock (_fileTransferGate)
        {
            Transfer? t = AcceptChunk(_noteTransfers, d.AttachmentId, cpeer, d.Seq,
                "vatra-note-");
            if (t == null)
                return;
            t.AttachmentId = d.AttachmentId;
            t.Size += d.Chunk.Length;
            if (t.Size > Protocol.MaxAttachment)
            {
                AbortNoteTransferLocked(d.AttachmentId);
                tooLarge = true;
            }
            else
            {
                try
                {
                    t.Out!.Write(d.Chunk, 0, d.Chunk.Length);
                    t.Digest!.AppendData(d.Chunk, 0, d.Chunk.Length);
                }
                catch (Exception e)
                {
                    LogStore.Warn(TAG, "zápis souboru poznámky", e);
                    AbortNoteTransferLocked(d.AttachmentId);
                    SendNoteFileError(c, d.AttachmentId, "write failed");
                    return;
                }
            }
        }
        if (tooLarge)
            SendNoteFileError(c, d.AttachmentId, "too large");
    }

    private void HandleNoteFileEnd(Connection c, byte[] payload)
    {
        NoteFileEndData d = Payloads.DecodeNoteFileEnd(payload);
        Transfer? t;
        string? cpeer = c.PeerId;
        lock (_fileTransferGate)
        {
            if (_noteTransfers.TryGetValue(d.AttachmentId, out Transfer? cur)
                && !string.Equals(cpeer, cur.Peer, StringComparison.Ordinal))
                return;
            _noteTransfers.TryRemove(d.AttachmentId, out t);
        }
        if (t == null)
            return;
        try
        {
            string actual = FinishTemp(t);
            if (!string.Equals(actual, d.Hash, StringComparison.OrdinalIgnoreCase))
            {
                t.Dispose();
                return;
            }
            string temp = t.TempPath!;
            t.TempPath = null;
            AttachmentStore.MoveIntoPlace(d.AttachmentId, temp);
            Bus.Post(Bus.TRANSFER, d.AttachmentId);
            Bus.Post(Bus.REFRESH, null);
            Bus.Toast(Lang.T("Příloha připravena"));
        }
        catch (Exception e)
        {
            LogStore.Warn(TAG, "dokončení souboru poznámky", e);
            t.Dispose();
        }
    }

    private void HandleNoteFileError(Connection c, byte[] payload)
    {
        NoteFileErrorData d = Payloads.DecodeNoteFileError(payload);
        // Tenhle člen soubor nemá (nebo ho nesmí dát): příště zkusit jiného.
        if (d.Reason == "missing" || d.Reason == "denied")
            _noteFileRequests[d.AttachmentId + ":" + (c.PeerId ?? "")] =
                NowMillis() + 10 * 60_000L;
        lock (_fileTransferGate)
        {
            if (_noteTransfers.TryGetValue(d.AttachmentId, out Transfer? cur)
                && !string.Equals(c.PeerId, cur.Peer, StringComparison.Ordinal))
                return;
            AbortNoteTransferLocked(d.AttachmentId);
        }
    }

    private void AbortNoteTransfer(string attId)
    {
        lock (_fileTransferGate)
            Discard(_noteTransfers, attId);
    }

    private void AbortNoteTransferLocked(string attId) => Discard(_noteTransfers, attId);

    private void SendNoteFileError(Connection c, string? attId, string reason)
    {
        try { c.Send(Protocol.NoteFileError, Payloads.EncodeNoteFileError(attId, reason)); }
        catch (Exception t) { LogStore.Warn(TAG, "note file error", t); }
    }

    // ------------------------------------------------------------------ verze aplikace

    /// <summary>Verze hlášená ostatním; testy tu zkouší starší zařízení.</summary>
    internal string ReportedVersion { get; set; } = AppInfo.VersionName;

    private void SendAppInfo(Connection c)
    {
        try
        {
            byte[] payload = Payloads.EncodeAppInfo(ReportedVersion, AppInfo.VersionCode);
            c.Send(Protocol.AppInfo, payload);
        }
        catch (Exception t)
        {
            LogStore.Warn(TAG, "app info", t);
        }
    }

    private void HandleAppInfo(Connection c, byte[] payload)
    {
        AppInfoData? d = Payloads.DecodeAppInfo(payload);
        if (d == null)
            return;
        if (string.IsNullOrEmpty(d.VersionName))
            return;
        string? pid = c.PeerId;
        if (pid == null)
            return;
        bool knewPlugins = SupportsPlugins(pid);
        _db.SetContactAppVersion(pid, d.VersionName);
        if (!knewPlugins && SupportsPlugins(pid))
            SendPluginInvites(pid);
        SendMyDevice(c);
        SchedulePluginMerge();
        AutoSendUpdate(pid, d.VersionName);
        Bus.Post(Bus.REFRESH, null);
    }

    /// <summary>Prefix kontrolního součtu v textu zprávy s aktualizací.</summary>
    public const string ApkHashPrefix = "SHA-256: ";
    public const string APK_HASH_PREFIX = ApkHashPrefix;

    /// <summary>
    /// Windows aplikace není APK; pokud je k dispozici instalační balíček
    /// (proměnná prostředí NOTESOTUTOM_SELF_APK nebo soubor vedle aplikace),
    /// pošle se jako příloha. Jinak vrátí 0.
    /// TODO: napojit na skutečný Windows installer / balíček aktualizací.
    /// </summary>
    public static string? SelfApkPath { get; set; }

    private static string? ResolveSelfApkPath()
    {
        if (!string.IsNullOrWhiteSpace(SelfApkPath) && File.Exists(SelfApkPath))
            return SelfApkPath;
        string? env = Environment.GetEnvironmentVariable("NOTESOTUTOM_SELF_APK");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env))
            return env;
        string fallback = Path.Combine(AppContext.BaseDirectory,
            "NotesOtuTom-" + AppInfo.VersionName + ".apk");
        return File.Exists(fallback) ? fallback : null;
    }

    private static string FileSha256(string path)
    {
        try
        {
            using FileStream input = new FileStream(path, FileMode.Open,
                FileAccess.Read, FileShare.Read);
            using SHA256 sha = SHA256.Create();
            return Crypto.Hex(sha.ComputeHash(input));
        }
        catch (Exception e)
        {
            throw new InvalidOperationException(Lang.T("Soubor nelze přečíst"), e);
        }
    }

    /// <summary>
    /// Druhé zařízení má starší verzi: pošleme mu naši aktualizaci (jednou za
    /// verzi a zařízení). Limity příloh z Nastavení se na ni nevztahují.
    /// </summary>
    /// <summary>Web s instalačními soubory pro všechny platformy.</summary>
    public const string WebUrl = "https://notes.otutom.com/";

    private void AutoSendUpdate(string peerId, string peerVersion)
    {
        // Android si od 0.9.52 na novější verzi upozorní sám, podle toho, odkud je nainstalovaný (web, Obchod Play).
        if (peerVersion != null && !peerVersion.Contains("-win", StringComparison.OrdinalIgnoreCase) && !AppInfo.VersionOlder(peerVersion, "0.9.52")) return;
        // Windows instalační soubory neposílá – jen upozorní na novější verzi odkazem na web
        // (stejně Android → Windows). Platí pro všechny protistrany se starší verzí.
        if (AppInfo.VersionName.EndsWith("-win", StringComparison.Ordinal))
        {
            if (string.IsNullOrEmpty(peerVersion) || !AppInfo.VersionOlder(peerVersion, AppInfo.VersionName)) return;
            DataContact? ctw = _db.GetContact(peerId);
            if (ctw == null || !ctw.Accepted()) return;
            string mineW = AppInfo.VersionName;
            string keyW = "update_note:" + peerId + ":" + mineW;
            if (_prefs.Flag(keyW)) return;
            _prefs.SetFlag(keyW);
            string baseW = mineW.Contains('-') ? mineW[..mineW.IndexOf('-')] : mineW;
            LogStore.Log(TAG, "aktualizace: " + NetInfo.ShortId(peerId) + " má " + peerVersion + ", posílám odkaz na verzi " + baseW);
            _ = Task.Run(() =>
            {
                try { SendText(peerId, Lang.T("Je k dispozici nová verze Notes OtuTom {0} (Windows i Android): {1}", baseW, WebUrl)); }
                catch (Exception e) { LogStore.Warn(TAG, "upozornění na novou verzi: " + e.Message); }
            });
            return;
        }
        string mine = AppInfo.VersionName;
        if (string.IsNullOrEmpty(peerVersion) || !AppInfo.VersionOlder(peerVersion, mine))
            return;
        DataContact? ct = _db.GetContact(peerId);
        if (ct == null || !ct.Accepted())
            return;
        string key = "apk_sent:" + peerId + ":" + mine;
        if (_prefs.Flag(key))
            return;
        _prefs.SetFlag(key);
        LogStore.Log(TAG, "aktualizace: " + NetInfo.ShortId(peerId) + " má " + peerVersion
            + ", posílám " + mine);
        _ = Task.Run(() =>
        {
            try
            {
                SendSelfApk(new List<string> { peerId });
            }
            catch (Exception t)
            {
                LogStore.Warn(TAG, "automatické odeslání aktualizace", t);
            }
        });
    }

    public int SendSelfApk(List<string>? peerIds)
    {
        if (peerIds == null || peerIds.Count == 0)
            return 0;
        string? src = ResolveSelfApkPath();
        if (src == null)
        {
            // TODO(Windows): zdroj instalace/aktualizace není zatím definovaný.
            LogStore.Log(TAG, "aktualizace: zdroj APK/balíčku není k dispozici");
            return 0;
        }
        if (!File.Exists(src))
            throw new InvalidOperationException("APK nenalezeno");
        string name = "NotesOtuTom-" + AppInfo.VersionName + ".apk";
        // Jedna zpráva: soubor + jeho SHA-256; příjemce po stažení ověří shodu.
        string text = Lang.T("Aktualizace Notes OtuTom {0}. Klepnutím na přílohu nainstalujte.\n{1}{2}", AppInfo.VersionName, ApkHashPrefix, FileSha256(src));
        int sent = 0;
        foreach (string peerId in peerIds)
        {
            DataContact? ct = _db.GetContact(peerId);
            if (ct == null || !ct.Accepted())
                continue;
            try
            {
                string tmp = TempFilePath("notesotutom-update-");
                tmp = Path.ChangeExtension(tmp, ".apk");
                long total = 0;
                using (FileStream input = new FileStream(src, FileMode.Open,
                    FileAccess.Read, FileShare.Read))
                using (FileStream output = new FileStream(tmp, FileMode.CreateNew,
                    FileAccess.Write, FileShare.None))
                {
                    byte[] buf = new byte[64 * 1024];
                    int n;
                    while ((n = input.Read(buf, 0, buf.Length)) > 0)
                    {
                        total += n;
                        if (total > Protocol.MaxAttachment)
                            throw new InvalidOperationException(Lang.T("Aktualizace je příliš velká"));
                        output.Write(buf, 0, n);
                    }
                }
                try
                {
                    var att = new PreparedAttachment(tmp, name,
                        "application/vnd.android.package-archive", total);
                    SendText(peerId, text, null, att);
                    sent++;
                }
                catch
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                    throw;
                }
            }
            catch (Exception t)
            {
                LogStore.Warn(TAG, "odeslání APK " + NetInfo.ShortId(peerId), t);
            }
        }
        return sent;
    }
}
