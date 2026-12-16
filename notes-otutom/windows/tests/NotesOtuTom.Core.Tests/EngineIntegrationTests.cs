using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using NotesOtuTom.Core.Engine;
using EngineType = NotesOtuTom.Core.Engine.Engine;
using Pairing = NotesOtuTom.Core.Engine.Engine.Pairing;
using Xunit;

namespace NotesOtuTom.Core.Tests;

/// <summary>
/// Integrační testy dvou enginů v jednom procesu. Každý má vlastní datovou
/// složku, identitu a TCP port; discovery i Bluetooth jsou vypnuté.
/// </summary>
public class EngineIntegrationTests
{
    private const int TimeoutMs = 20_000;

    // ------------------------------------------------------------------ scénáře

    [Fact]
    public void Pairing_With_Code_Accepts_Contact_On_Both_Sides()
    {
        using var h = Harness.Start();
        h.Pair();

        Assert.Equal(Pairing.Done, h.PairingA.State);
        Assert.Equal(Pairing.Done, h.PairingB.State);
        Assert.NotNull(h.PairingA.MyCode);
        Assert.NotNull(h.PairingA.PeerCode);

        var aSeesB = h.A.Db.GetContact(h.IdB);
        var bSeesA = h.B.Db.GetContact(h.IdA);
        Assert.NotNull(aSeesB);
        Assert.NotNull(bSeesA);
        Assert.True(aSeesB!.Accepted(), "A nemá B jako přijatý kontakt");
        Assert.True(bSeesA!.Accepted(), "B nemá A jako přijatý kontakt");
        Assert.True(h.A.IsOnline(h.IdB), "A nemá navázané spojení s B");
        Assert.True(h.B.IsOnline(h.IdA), "B nemá navázané spojení s A");
    }

    [Fact]
    public void Direct_Message_Gets_Receipt_And_Is_Delivered()
    {
        using var h = Harness.Start();
        h.Pair();

        var message = h.A.SendText(h.IdB, "ahoj přes LAN");
        Assert.NotNull(message);

        WaitFor(
            () => h.B.Db.GetMessages(false, h.IdA, 20)
                .Any(m => m.Id == message!.Id && m.Text == "ahoj přes LAN"),
            "B nedostal přímou zprávu");

        WaitFor(
            () => h.A.Db.GetMessage(message!.Id)?.State == Protocol.StateDelivered,
            "A nevidí zprávu jako doručenou (nepřišlo RECEIPT)");

        Assert.Contains(
            h.NotifierB.Snapshot(),
            e => e.Contains("ahoj přes LAN", StringComparison.Ordinal));
    }

    [Fact]
    public void Group_Invite_Post_Leave_And_Kick_Keep_Members_Consistent()
    {
        using var h = Harness.Start();
        h.Pair();

        // --- členství, příspěvek a odchod
        var group = h.A.CreateGroup("Testovací skupina", new List<string> { h.IdB });
        WaitFor(() => h.B.Db.GetGroupInvite(group.Id) != null, "B nedostal pozvánku do skupiny");
        Assert.True(h.B.AnswerGroupInvite(group.Id, true), "B nepřijal pozvánku do skupiny");
        WaitFor(
            () => h.A.Db.GetMember(group.Id, h.IdB)?.Status == Protocol.MemberJoined,
            "A nevidí B jako člena skupiny");

        var post = h.A.SendGroupPost(group.Id, "příspěvek ve skupině", null, null);
        WaitFor(
            () => h.B.Db.GetMessages(true, group.Id, 20).Any(m => m.Id == post.Id),
            "B nedostal skupinový příspěvek");
        // Zpráva se ukládá do DB dřív než se doručí oznámení, takže na něj počkej.
        WaitFor(
            () => h.NotifierB.Snapshot()
                .Any(e => e.Contains("příspěvek ve skupině", StringComparison.Ordinal)),
            "B nedostal oznámení o skupinovém příspěvku");

        h.B.LeaveGroup(group.Id);
        WaitFor(
            () => h.A.Db.GetMember(group.Id, h.IdB)?.Status == Protocol.MemberLeft,
            "A nezaznamenal odchod B ze skupiny");
        Assert.DoesNotContain(
            h.A.Db.GetActiveMembers(group.Id), m => m.PeerId == h.IdB);

        // --- druhá skupina: A odebere B
        var kicked = h.A.CreateGroup("Skupina s odebráním", new List<string> { h.IdB });
        WaitFor(() => h.B.Db.GetGroupInvite(kicked.Id) != null,
            "B nedostal pozvánku do druhé skupiny");
        Assert.True(h.B.AnswerGroupInvite(kicked.Id, true),
            "B nepřijal pozvánku do druhé skupiny");
        WaitFor(
            () => h.A.Db.GetMember(kicked.Id, h.IdB)?.Status == Protocol.MemberJoined,
            "A nevidí B jako člena druhé skupiny");

        h.A.KickFromGroup(kicked.Id, h.IdB);
        WaitFor(
            () => h.A.Db.GetMember(kicked.Id, h.IdB)?.Status == Protocol.MemberLeft,
            "A nezaznamenal odebrání B ze skupiny");
        Assert.DoesNotContain(
            h.A.Db.GetActiveMembers(kicked.Id), m => m.PeerId == h.IdB);
        WaitFor(() => h.B.Db.GetGroup(kicked.Id) == null,
            "B si po odebrání nenechal skupinu smazat");
    }

    [Fact]
    public void Notebook_Note_Is_Synchronized_To_Shared_Member()
    {
        using var h = Harness.Start();
        h.Pair();

        var notebook = h.A.CreateNotebook("Sdílený sešit", new List<string> { h.IdB });
        WaitFor(() => h.B.Db.GetGroupInvite(notebook.Id) != null,
            "B nedostal pozvánku do sešitu");
        Assert.True(h.B.AnswerGroupInvite(notebook.Id, true),
            "B nepřijal pozvánku do sešitu");
        WaitFor(
            () => h.A.Db.GetMember(notebook.Id, h.IdB)?.Status == Protocol.MemberJoined,
            "A nevidí B jako člena sešitu");

        var note = h.A.SaveNote(null, notebook.Id, "Název poznámky", "Obsah poznámky");
        WaitFor(
            () => h.B.Db.GetNotes(notebook.Id, null, null, false, 50)
                .Any(n => n.Id == note.Id && n.Title == "Název poznámky"
                    && n.Content == "Obsah poznámky"),
            "B po synchronizaci nemá poznámku ze sešitu");
    }

    [Fact]
    public void Deleting_Contact_Notifies_Peer_And_Marks_It_Removed()
    {
        using var h = Harness.Start();
        h.Pair();

        h.A.DeleteContact(h.IdB);

        Assert.Null(h.A.Db.GetContact(h.IdB));
        WaitFor(
            () => h.B.Db.GetContact(h.IdA)?.Removed() == true,
            "B nedostal CONTACT_REMOVED (kontakt nemá stav odebráno)");
        Assert.True(h.B.Db.GetContact(h.IdA)!.Removed());
    }

    // ------------------------------------------------------------------ pomocníci

    private static string NewDir()
    {
        string dir = Path.Combine(
            Path.GetTempPath(), "notesotutom-engine-it-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>Rezervuje volný TCP port na loopbacku a hned ho uvolní.</summary>
    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static void WaitFor(Func<bool> condition, string what, int timeoutMs = TimeoutMs)
    {
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < timeoutMs)
        {
            if (condition())
                return;
            Thread.Sleep(25);
        }
        throw new TimeoutException("Čekání vypršelo: " + what);
    }

    /// <summary>Zapisuje oznámení do seznamu, aby šla v testech ověřit.</summary>
    private sealed class ListNotifier : INotifier
    {
        private readonly object _gate = new();
        private readonly List<string> _events = new();

        private void Add(string text)
        {
            lock (_gate)
                _events.Add(text);
        }

        public IReadOnlyList<string> Snapshot()
        {
            lock (_gate)
                return _events.ToArray();
        }

        public void Init() => Add("init");
        public void Foreground(int connections) => Add("foreground:" + connections);

        public void Message(string key, bool group, string title, string text) =>
            Add("message:" + (group ? "g:" : "d:") + key + ":" + title + ":" + text);

        public void Request(string peerId, string name) =>
            Add("request:" + peerId + ":" + name);

        public void Pairing(string peerId, string? name) =>
            Add("pairing:" + peerId + ":" + (name ?? ""));

        public void Cancel(string? key) => Add("cancel:" + (key ?? ""));
    }

    /// <summary>Dvojice enginů se společným LAN spojením a spárovaným kontaktem.</summary>
    private sealed class Harness : IDisposable
    {
        private readonly string _dirA;
        private readonly string _dirB;

        public EngineType A { get; }
        public EngineType B { get; }
        public ListNotifier NotifierA { get; }
        public ListNotifier NotifierB { get; }
        public string IdA { get; }
        public string IdB { get; }
        public Pairing PairingA { get; private set; } = null!;
        public Pairing PairingB { get; private set; } = null!;

        private Harness(string dirA, string dirB, EngineType a, EngineType b,
            ListNotifier notifierA, ListNotifier notifierB, string idA, string idB)
        {
            _dirA = dirA;
            _dirB = dirB;
            A = a;
            B = b;
            NotifierA = notifierA;
            NotifierB = notifierB;
            IdA = idA;
            IdB = idB;
        }

        public static Harness Start()
        {
            string dirA = NewDir();
            string dirB = NewDir();

            var prefsA = new Prefs(dirA);
            prefsA.SetName("Test A");
            prefsA.SetLanEnabled(false); // discovery vypnuté; TCP server níže běží
            prefsA.SetBtEnabled(false);
            prefsA.SetEco(false);

            var prefsB = new Prefs(dirB);
            prefsB.SetName("Test B");
            prefsB.SetLanEnabled(false);
            prefsB.SetBtEnabled(false);
            prefsB.SetEco(false);

            int portA = FreePort();
            int portB = FreePort();
            while (portB == portA)
                portB = FreePort();

            var notifierA = new ListNotifier();
            var notifierB = new ListNotifier();
            var a = new EngineType(prefsA, null, null, notifierA, portA);
            var b = new EngineType(prefsB, null, null, notifierB, portB);

            // B musí poslouchat dřív, než se na něj A připojí.
            b.Start();
            a.Start();
            Assert.True(a.IsRunning, "Engine A se nepodařilo spustit");
            Assert.True(b.IsRunning, "Engine B se nepodařilo spustit");
            Assert.Equal(portA, a.Port);
            Assert.Equal(portB, b.Port);

            string idA = IdentityStore.Get(prefsA).Id;
            string idB = IdentityStore.Get(prefsB).Id;
            return new Harness(dirA, dirB, a, b, notifierA, notifierB, idA, idB);
        }

        /// <summary>Párování s kódem: A se připojí na B, obě strany ověří kód druhé.</summary>
        public void Pair()
        {
            var pA = A.StartPairingHost("127.0.0.1:" + B.Port);
            Assert.NotNull(pA);

            WaitFor(
                () =>
                {
                    var pB = B.GetPairing(IdA);
                    return pA!.State == Pairing.Codes
                        && pA.MyCode != null && pA.PeerCode != null
                        && pB is { State: Pairing.Codes }
                        && pB.MyCode != null && pB.PeerCode != null;
                },
                "obě strany nemají párovací kódy");

            var pB2 = B.GetPairing(IdA);
            Assert.NotNull(pB2);

            // Obě strany vidí svůj i cizí kód; kódy musí být zrcadlově shodné.
            Assert.Equal(pA!.MyCode, pB2!.PeerCode);
            Assert.Equal(pA.PeerCode, pB2.MyCode);

            // Jednostranný kód (0.9.3): druhá strana nejdřív vědomě přijme
            // („Přijmout“), teprve pak iniciátor opíše její kód a potvrdí.
            B.ConfirmPairing(pB2);
            Assert.True(B.GetPairing(IdA)!.LocalConfirmed, "B nepřijalo párování");

            Assert.True(A.CheckPairCode(pA, pB2.MyCode), "A nepřijal kód z B");
            Assert.False(B.CheckPairCode(pB2, pA.MyCode), "B nemá kontrolovat kód (jen iniciátor)");
            Assert.True(pA.CodeOk);
            Assert.False(pB2.CodeOk);

            A.ConfirmPairing(pA);

            WaitFor(
                () => A.Db.GetContact(IdB)?.Accepted() == true
                    && B.Db.GetContact(IdA)?.Accepted() == true,
                "kontakt není po párování přijatý na obou stranách");

            PairingA = pA;
            PairingB = pB2;
        }

        public void Dispose()
        {
            try { A.Stop(); } catch { }
            try { B.Stop(); } catch { }
            try { A.Db.Dispose(); } catch { }
            try { B.Db.Dispose(); } catch { }
            try { Directory.Delete(_dirA, true); } catch { }
            try { Directory.Delete(_dirB, true); } catch { }
        }
    }
}
