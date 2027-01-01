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
    public void Imported_Messages_Reach_Member_Silently_And_Only_Once()
    {
        using var h = Harness.Start();
        h.Pair();
        var group = h.A.CreateGroup("Deník", new List<string> { h.IdB });
        WaitFor(() => h.B.Db.GetGroupInvite(group.Id) != null, "B nedostal pozvánku do skupiny");
        Assert.True(h.B.AnswerGroupInvite(group.Id, true));
        WaitFor(() => h.A.Db.GetMember(group.Id, h.IdB)?.Status == Protocol.MemberJoined, "A nevidí B jako člena");

        string tag = "štítek delší než třicet dva znaků – celý";
        // Víc než jedna dávka běžné synchronizace (100).
        var items = Enumerable.Range(1, 150).Select(i => new MessageImportItem("k" + i, 1_700_000_000_000 + i, "stará zpráva " + i,
            new List<string> { tag }, i == 1 ? new byte[] { 1, 2, 3 } : null, i == 1 ? "f.jpg" : null, i == 1 ? "image/jpeg" : null)).ToList();
        Assert.Equal((150, 0, 0), h.A.ImportMessages(group.Id, items));
        WaitFor(() => h.B.Db.GetMessages(true, group.Id, 500).Count == 150, "B nedostal celý import");
        var got = h.B.Db.GetMessages(true, group.Id, 500);
        Assert.Equal(1_700_000_000_001, got[0].Timestamp);
        Assert.Equal("f.jpg", got[0].AttachmentName);
        Assert.DoesNotContain(h.NotifierB.Snapshot(), e => e.Contains("stará zpráva", StringComparison.Ordinal));
        WaitFor(() => h.A.Prefs.HistoryDebts().Count == 0, "dluh historie zůstal");

        // Opakovaně nic nepřibude, smazaná zpráva se nevrátí a druhé zařízení si doplní jen štítky.
        h.A.DeleteMessages(new List<NotesOtuTom.Core.Data.Message> { h.A.Db.GetMessage(MessageImport.Id(group.Id, "k2", false))! }, false);
        WaitFor(() => h.A.Db.IsMessageDeleted(MessageImport.Id(group.Id, "k2", false)), "zpráva se nesmazala");
        Assert.Equal((0, 149, 1), h.A.ImportMessages(group.Id, items));
        Assert.Equal((0, 150, 0), h.B.ImportMessages(group.Id, items));
        Assert.Equal(tag, Assert.Single(h.B.Db.GetTags(MessageImport.Id(group.Id, "k5", false))));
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
    private const string Plugin = "otutom.lide";

    private static string? Json(EngineType e, string space, string key)
        => e.Db.GetPluginRecord(space, Plugin, "osoby/" + key)?.Record.Json;

    [Fact]
    public void Plugin_Space_Merges_Both_Sides_And_Syncs_Live()
    {
        using var h = Harness.Start();
        h.Pair();
        string space = new('5', 32);

        // Obě strany mají data z doby před sdílením, jeden klíč si odporuje.
        h.A.SavePluginRecord(space, Plugin, "osoby", "jenA", "{\"j\":\"A\"}");
        h.A.SavePluginRecord(space, Plugin, "osoby", "spor", "{\"j\":\"stary\"}");
        Thread.Sleep(5); // jiná milisekunda, ať je novější záznam B jednoznačný
        h.B.SavePluginRecord(space, Plugin, "osoby", "spor", "{\"j\":\"novy\"}");
        h.B.SavePluginRecord(space, Plugin, "osoby", "jenB", "{\"j\":\"B\"}");

        var g = h.A.SharePluginSpace(space, "Lidé", new List<string> { h.IdB });
        Assert.True(g.PluginSpace());
        WaitFor(() => h.B.Db.GetGroupInvite(space) != null, "B nedostal pozvánku do prostoru");
        Assert.Equal(2, h.B.Db.GetGroupInvite(space)!.Kind);
        Assert.Null(Json(h.B, space, "jenA")); // před přijetím se nic neposílá
        Assert.True(h.B.AnswerGroupInvite(space, true));

        foreach (var e in new[] { h.A, h.B })
            WaitFor(() => Json(e, space, "jenA") == "{\"j\":\"A\"}" && Json(e, space, "jenB") == "{\"j\":\"B\"}"
                && Json(e, space, "spor") == "{\"j\":\"novy\"}", "prostory se nesloučily");
        Assert.Empty(h.B.Db.GetGroups(0));
        Assert.Empty(h.B.Db.GetGroups(1));

        // Živě oběma směry včetně smazání.
        h.B.SavePluginRecord(space, Plugin, "osoby", "jenA", "{\"j\":\"upraveno B\"}");
        WaitFor(() => Json(h.A, space, "jenA") == "{\"j\":\"upraveno B\"}", "A nedostal živou úpravu");
        h.A.SavePluginRecord(space, Plugin, "osoby", "jenB", null, true);
        WaitFor(() => h.B.Db.GetPluginRecord(space, Plugin, "osoby/jenB")!.Record.Deleted, "B nedostal smazání");
        Assert.Equal(2, h.B.Db.GetPluginCollection(space, Plugin, "osoby").Count);
    }

    [Fact]
    public void Plugin_Invite_Waits_For_Supported_Version()
    {
        using var h = Harness.Start();
        // Verze se hlásí opakovaně, proto ji B musí hlásit starou už od začátku.
        h.B.ReportedVersion = "0.9.9";
        h.Pair();
        WaitFor(() => h.A.Db.GetContactAppVersion(h.IdB) == "0.9.9", "A nezná verzi B");
        string space = new('7', 32);
        h.A.SharePluginSpace(space, "Lidé", new List<string> { h.IdB });

        // Zpráva poslaná po pozvánce dorazí stejným spojením: pozvánka tedy opravdu neodešla.
        var after = h.A.SendText(h.IdB, "po pozvánce");
        WaitFor(() => h.B.Db.GetMessages(false, h.IdA, 20).Any(m => m.Id == after!.Id), "B nedostal zprávu");
        Assert.Null(h.B.Db.GetGroupInvite(space));

        // B se znovu ohlásí s podporovanou verzí.
        h.B.ReportedVersion = AppInfo.VersionName;
        const System.Reflection.BindingFlags priv = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var connections = (System.Collections.IEnumerable)typeof(EngineType).GetMethod("AllConnections", priv)!
            .Invoke(h.B, new object?[] { h.IdA })!;
        foreach (object c in connections)
            typeof(EngineType).GetMethod("SendAppInfo", priv)!.Invoke(h.B, new[] { c });
        // Zpráva se ukládá až po pozvánce.
        WaitFor(() => h.B.Db.GetMessages(false, h.IdA, 20).Any(m => m.Text == "Pozvánka ke sdílení dat „Lidé“"),
            "pozvánka se po aktualizaci neodeslala");
        Assert.NotNull(h.B.Db.GetGroupInvite(space));
    }

    [Fact]
    public void Plugin_Import_Overwrites_Skips_Same_And_Syncs()
    {
        using var h = Harness.Start();
        h.Pair();
        string space = new('5', 32);
        h.A.SavePluginRecord(space, Plugin, "osoby", "a", "{\"j\":\"místní\"}");
        h.A.SavePluginRecord(space, Plugin, "osoby", "jina", "1");
        h.A.SavePluginRecord(space, Plugin, "osoby", "smazana", "1");
        h.A.SavePluginRecord(space, Plugin, "osoby", "smazana", null, true);
        h.A.SharePluginSpace(space, "Lidé", new List<string> { h.IdB });
        WaitFor(() => h.B.Db.GetGroupInvite(space) != null, "B nedostal pozvánku do prostoru");
        Assert.True(h.B.AnswerGroupInvite(space, true));
        WaitFor(() => Json(h.B, space, "a") == "{\"j\":\"místní\"}", "B nemá výchozí data");
        NotesOtuTom.Core.Plugins.PluginImportRow[] rows =
            { new("osoby", "a", "{\"j\":\"soubor\"}"), new("osoby", "b", "2"), new("osoby", "smazana", "3") };
        Assert.Equal(3, h.A.ImportPluginRecords(space, Plugin, rows));
        WaitFor(() => Json(h.B, space, "a") == "{\"j\":\"soubor\"}" && Json(h.B, space, "b") == "2"
            && Json(h.B, space, "smazana") == "3", "načtená data nedorazila k B");
        long before = h.A.Db.GetPluginRecord(space, Plugin, "osoby/a")!.Record.Updated;
        Assert.Equal(0, h.A.ImportPluginRecords(space, Plugin, rows));
        Assert.Equal(before, h.A.Db.GetPluginRecord(space, Plugin, "osoby/a")!.Record.Updated);
        Assert.Equal("1", Json(h.A, space, "jina"));
        Assert.Equal(4, h.A.Db.GetPluginCollection(space, Plugin, "osoby").Count);
    }

    [Fact]
    public void Plugin_Finds_Shared_Space_After_Accepted_Invite()
    {
        using var h = Harness.Start();
        h.Pair();
        string space = new('7', 32), own = new('8', 32);
        h.A.SavePluginRecord(space, Plugin, "osoby", "a", "1");
        h.A.SharePluginSpace(space, "Lidé", new List<string> { h.IdB });
        WaitFor(() => h.B.Db.GetGroupInvite(space) != null, "B nedostal pozvánku do prostoru");
        Assert.Null(h.B.OtherPluginSpace(own, Plugin));
        Assert.True(h.B.AnswerGroupInvite(space, true));
        WaitFor(() => h.B.OtherPluginSpace(own, Plugin)?.Id == space, "B nenašel sdílená data");
        Assert.Null(h.B.OtherPluginSpace(own, "jiny.doplnek"));
        Assert.Null(h.B.OtherPluginSpace(space, Plugin));
        // Vlastní místní data nabídku neruší, o přechodu rozhodne uživatel.
        h.B.SavePluginRecord(own, Plugin, "osoby", "b", "1");
        Assert.Equal(space, h.B.OtherPluginSpace(own, Plugin)?.Id);
        // A svůj prostor sdílí dál, nemá kam přecházet.
        Assert.Null(h.A.OtherPluginSpace(space, Plugin));
    }

    [Fact]
    public void Plugin_Package_Goes_To_Missing_Or_Older_Side_Once()
    {
        using var h = Harness.Start();
        h.Pair();
        string space = new('9', 32);
        string[] Sent(EngineType to, string from) => to.Db.GetMessages(false, from, 50)
            .Where(m => m.AuthorId == from && m.AttachmentName?.EndsWith(".notesplugin") == true)
            .Select(m => m.AttachmentName!).OrderBy(n => n, StringComparer.Ordinal).ToArray();

        h.A.Plugins.Install(PluginStoreTests.Pkg("1.0"));
        h.A.Plugins.SetSpace("con", space);
        h.A.SharePluginSpace(space, "Test", new List<string> { h.IdB });
        WaitFor(() => h.B.Db.GetGroupInvite(space) != null, "B nedostal pozvánku do prostoru");
        Assert.Empty(Sent(h.B, h.IdA)); // před přijetím se nic neposílá
        Assert.True(h.B.AnswerGroupInvite(space, true));
        WaitFor(() => Sent(h.B, h.IdA).SequenceEqual(new[] { "Test 1.0.notesplugin" }), "B nedostal chybějící doplněk");

        // B má novější: pošle ji A, sám nic nedostane.
        h.B.Plugins.Install(PluginStoreTests.Pkg("1.2"));
        h.B.Plugins.SetSpace("con", space);
        h.B.AnnouncePlugins();
        WaitFor(() => Sent(h.A, h.IdB).SequenceEqual(new[] { "Test 1.2.notesplugin" }), "A nedostal novější doplněk");
        h.B.AnnouncePlugins();
        h.A.AnnouncePlugins();
        Thread.Sleep(1500);
        Assert.Single(Sent(h.A, h.IdB));
        Assert.Single(Sent(h.B, h.IdA));
    }

    [Fact]
    public void Declined_Invite_Returns_Only_After_Resend()
    {
        using var h = Harness.Start();
        h.Pair();
        string space = new('a', 32);
        h.A.SharePluginSpace(space, "Test", new List<string> { h.IdB });
        WaitFor(() => h.B.Db.GetGroupInvite(space) != null, "B nedostal pozvánku do prostoru");
        string first = h.B.Db.GetGroupInvite(space)!.MsgId;
        h.B.AnswerGroupInvite(space, false);

        // Samovolné opakování při spojení odmítnutou pozvánku nevrátí.
        typeof(EngineType).GetMethod("SendGroupInvite", System.Reflection.BindingFlags.Instance
            | System.Reflection.BindingFlags.NonPublic)!.Invoke(h.A, new object[] { space, h.IdB });
        var after = h.A.SendText(h.IdB, "po pozvánce");
        WaitFor(() => h.B.Db.GetMessages(false, h.IdA, 20).Any(m => m.Id == after!.Id), "B nedostal zprávu");
        Assert.Equal(first, h.B.Db.GetGroupInvite(space)!.MsgId);

        h.A.ResendInvite(space, h.IdB);
        WaitFor(() => h.B.Db.GetGroupInvite(space)!.MsgId != first, "nová pozvánka nedorazila");
        Assert.True(h.B.AnswerGroupInvite(space, true));
        WaitFor(() => h.A.Db.GetMember(space, h.IdB)?.Status == Protocol.MemberJoined, "B se nepřipojil");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Plugin_Space_Transfers_More_Than_One_Page(bool ownerHasData)
    {
        using var h = Harness.Start();
        h.Pair();
        string space = new('6', 32);
        int count = Protocol.MaxPluginSync + 50;
        // Data má buď zakladatel, nebo jen pozvaný (zakladatel pak nemá co nabídnout).
        EngineType source = ownerHasData ? h.A : h.B, target = ownerHasData ? h.B : h.A;
        for (int i = 0; i < count; i++)
            source.SavePluginRecord(space, Plugin, "osoby", i.ToString("x8"), "{\"i\":" + i + "}");
        h.A.SharePluginSpace(space, "Lidé", new List<string> { h.IdB });
        WaitFor(() => h.B.Db.GetGroupInvite(space) != null, "B nedostal pozvánku do prostoru");
        Assert.True(h.B.AnswerGroupInvite(space, true));
        WaitFor(() => target.Db.GetPluginCollection(space, Plugin, "osoby").Count == count, "nepřenesly se všechny stránky");
    }

    /// <summary>Server publikací: velké seznamy dojdou druhému zařízení celé a další běh beze změny nic neposílá.</summary>
    [Fact]
    public void Publication_Lists_Reach_Other_Device()
    {
        const string jw = "otutom.jw";
        using var h = Harness.Start();
        h.Pair();
        string space = new('7', 32);
        h.A.SharePluginSpace(space, "JW", new List<string> { h.IdB });
        WaitFor(() => h.B.Db.GetGroupInvite(space) != null, "B nedostal pozvánku do prostoru");
        Assert.True(h.B.AnswerGroupInvite(space, true));

        var l = Enumerable.Range(1, 6000).Select(i => new NotesOtuTom.Core.Plugins.JwServer.Article { Id = i, Title = "Článek s delším názvem číslo " + i }).ToList();
        List<KeyValuePair<string, string>> Lists() => NotesOtuTom.Core.Plugins.JwServer.ArticleRecords("it", new Dictionary<string, List<NotesOtuTom.Core.Plugins.JwServer.Article>> { ["it"] = l });
        void Save() => h.A.ImportPluginRecords(space, jw, Lists().Select(x => new NotesOtuTom.Core.Plugins.PluginImportRow("seznamy", x.Key, x.Value)).ToList());
        Dictionary<string, (string? Json, long Updated)> State(EngineType e) => Lists().ToDictionary(x => x.Key,
            x => e.Db.GetPluginRecord(space, jw, "seznamy/" + x.Key) is { } r ? (r.Record.Json, r.Record.Updated) : (null, 0L));
        bool Same() => State(h.B).All(x => x.Value.Json != null && x.Value == State(h.A)[x.Key]);

        Save();
        Assert.True(Lists().Count > 1);
        WaitFor(Same, "B nedostal seznamy článků");
        var before = State(h.A);
        Save();
        Assert.Equal(before, State(h.A)); // beze změny se nic znovu nezapíše

        l[5999].Title = "Nový název";
        Save();
        WaitFor(Same, "B nedostal změněný seznam");
        Assert.Equal(1, State(h.A).Count(x => x.Value.Updated != before[x.Key].Updated)); // jen jeden díl
    }

    private static List<string> TagNames(EngineType e) =>
        e.Db.TagEntries(NotesOtuTom.Core.Data.Db.AllTagScope).Select(x => x.Name).ToList();

    [Fact]
    public void Tags_Merge_And_Sync_Between_My_Devices_Without_Any_Group()
    {
        using var h = Harness.Start();
        h.Pair();
        // Zpráva, kterou mají obě zařízení; žádná skupina ani sešit.
        string id = h.A.SendText(h.IdB, "společná zpráva")!.Id;
        WaitFor(() => h.B.Db.GetMessage(id) != null, "B nedostal zprávu");
        h.A.Db.SetTags(id, new List<string> { "Víra" });
        h.A.Db.AddTagName("Jen v seznamu");
        h.B.Db.SetTags(id, new List<string> { "Láska" });
        h.B.Db.SetNoteTags("poznámka", new List<string> { "Práce" });

        h.A.SetMyDevice(h.IdB, true);
        WaitFor(() => h.B.Db.MarkedByPeer(h.IdA), "B se nedozvěděl o označení");
        h.B.SetMyDevice(h.IdA, true);
        string[] all = { "Jen v seznamu", "Láska", "Práce", "Víra" };
        foreach (EngineType e in new[] { h.A, h.B })
            WaitFor(() => TagNames(e).SequenceEqual(all) && e.Db.GetTags(id).SequenceEqual(new[] { "Láska", "Víra" }), "štítky se nesloučily");
        Assert.Equal(new[] { "Práce" }, h.A.Db.GetNoteTags("poznámka"));

        // Živě: přidání, odebrání, přejmenování a smazání.
        h.A.Db.SetTag(NotesOtuTom.Core.Data.Db.TagScope(false, h.IdB), new[] { id }, "Nový", true);
        WaitFor(() => h.B.Db.GetTags(id).Contains("Nový"), "B nedostal nový štítek");
        h.B.Db.SetTags(id, new List<string> { "Víra", "Nový" });
        WaitFor(() => !h.A.Db.GetTags(id).Contains("Láska"), "A nedostal odebrání");
        h.B.Db.ReplaceTag("Víra", "Důvěra");
        WaitFor(() => h.A.Db.GetTags(id).SequenceEqual(new[] { "Důvěra", "Nový" }) && !TagNames(h.A).Contains("Víra"), "A nedostal přejmenování");
        h.A.Db.ReplaceTag("Nový", null);
        WaitFor(() => h.B.Db.GetTags(id).SequenceEqual(new[] { "Důvěra" }) && !TagNames(h.B).Contains("Nový"), "B nedostal smazání");
        WaitFor(() => h.A.Db.TagSums().SequenceEqual(h.B.Db.TagSums()), "stav štítků není stejný");
    }

    [Fact]
    public void Tags_Of_Plugin_Records_Reach_Only_Devices_That_Know_Them()
    {
        using var h = Harness.Start();
        h.Pair();
        string space = new('5', 32), scope = NotesOtuTom.Core.Data.Db.PluginTagScope(space, Plugin, "osoby");
        foreach (EngineType e in new[] { h.A, h.B }) e.SavePluginRecord(space, Plugin, "osoby", "jan", "{}");
        h.A.SetMyDevice(h.IdB, true);
        h.B.SetMyDevice(h.IdA, true);
        WaitFor(() => h.B.Db.MarkedByPeer(h.IdA) && h.A.Db.MarkedByPeer(h.IdB), "označení nedorazilo");
        h.A.Db.SetTag(scope, new[] { "jan" }, "Rodina", true);
        WaitFor(() => h.B.Db.GetPluginTags(scope).ContainsKey("jan"), "B nedostal štítek záznamu");
        WaitFor(() => h.A.Db.TagSums().SequenceEqual(h.B.Db.TagSums()), "stav štítků není stejný");

        // Protějšek 0.9.36: dostane jen názvy a součty se počítají bez doplňků.
        h.A.Db.SetContactAppVersion(h.IdB, "0.9.36");
        h.A.Db.SetTag(scope, new[] { "jan" }, "Jen tady", true);
        WaitFor(() => TagNames(h.B).Contains("Jen tady"), "B nedostal název");
        Thread.Sleep(300);
        Assert.Equal(new[] { "Rodina" }, h.B.Db.GetPluginTags(scope)["jan"]);
        Assert.True(h.A.Db.TagSums(false).SequenceEqual(h.B.Db.TagSums(false)));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Tags_Stay_Home_Unless_Both_Sides_Agree(bool a, bool b)
    {
        using var h = Harness.Start();
        h.Pair();
        h.A.Db.AddTagName("Soukromý A");
        h.B.Db.AddTagName("Soukromý B");
        h.A.SetMyDevice(h.IdB, a);
        h.B.SetMyDevice(h.IdA, b);
        WaitFor(() => h.B.Db.MarkedByPeer(h.IdA) == a && h.A.Db.MarkedByPeer(h.IdB) == b, "označení nedorazilo");
        h.A.Db.AddTagName("Další A");
        h.B.Db.AddTagName("Další B");
        // Zpráva poslaná až potom už dorazila, štítky by byly před ní.
        var m = h.A.SendText(h.IdB, "po štítcích");
        var n = h.B.SendText(h.IdA, "po štítcích");
        WaitFor(() => h.B.Db.GetMessage(m!.Id) != null && h.A.Db.GetMessage(n!.Id) != null, "zprávy nedorazily");
        Thread.Sleep(500);
        Assert.Equal(new[] { "Další A", "Soukromý A" }, TagNames(h.A));
        Assert.Equal(new[] { "Další B", "Soukromý B" }, TagNames(h.B));
    }

    // ------------------------------------------------------------------ jeden prostor doplňku mezi mými zařízeními (0.9.43)

    private static byte[] DataPkg() => PluginStoreTests.Zip(("main.js", "// 1.0"), ("doplnek.json",
        """{"id":"con","nazev":"Test","verze":"1.0","autor":"A","minAplikace":"0.9.10","platformy":["windows"],"opravneni":["data"],"vstup":"main.js","kolekce":[{"id":"osoby","nazev":"Osoby"}]}"""));

    private static string Value(EngineType e, string key) =>
        e.Db.GetPluginRecord(Space(e), "con", "osoby/" + key)?.Record is { Deleted: false } r ? r.Json : "";

    private static string Space(EngineType e) => e.Plugins.Get("con")!.SpaceId;

    private static string TagScope(EngineType e) => NotesOtuTom.Core.Data.Db.PluginTagScope(Space(e), "con", "osoby");

    /// <summary>Každé zařízení má vlastní prostor se svými daty a sdílí ho druhému (dvojice z verzí do 0.9.42).</summary>
    private static (string A, string B) TwoSpaces(Harness h, bool mine, Action<EngineType, string>? shared = null)
    {
        string a = new('b', 32), b = new('a', 32);
        h.A.Plugins.Install(DataPkg());
        h.B.Plugins.Install(DataPkg());
        h.A.Plugins.SetSpace("con", a);
        h.B.Plugins.SetSpace("con", b);
        h.A.SavePluginRecord(a, "con", "osoby", "jenA", "1");
        h.A.SavePluginRecord(a, "con", "osoby", "oba", "\"starší A\"");
        h.A.SavePluginRecord(a, "con", "osoby", "smazany", "1");
        h.B.SavePluginRecord(b, "con", "osoby", "smazany", "1");
        Thread.Sleep(20);
        h.B.SavePluginRecord(b, "con", "osoby", "oba", "\"novější B\"");
        h.B.SavePluginRecord(b, "con", "osoby", "jenB", "2");
        h.A.SavePluginRecord(a, "con", "osoby", "smazany", null, true);
        h.A.Db.SetTag(NotesOtuTom.Core.Data.Db.PluginTagScope(a, "con", "osoby"), new[] { "jenA" }, "Rodina", true);
        h.A.SharePluginSpace(a, "Test", new List<string> { h.IdB });
        h.B.SharePluginSpace(b, "Test", new List<string> { h.IdA });
        WaitFor(() => h.B.Db.GetGroupInvite(a) != null && h.A.Db.GetGroupInvite(b) != null, "pozvánky nedorazily");
        shared?.Invoke(h.A, a);
        Assert.True(h.B.AnswerGroupInvite(a, true));
        shared?.Invoke(h.B, a);
        Assert.True(h.A.AnswerGroupInvite(b, true));
        WaitFor(() => h.B.Db.HasPluginData(a, "con") && h.A.Db.HasPluginData(b, "con"), "data nedorazila");
        if (mine) MarkMine(h);
        return (a, b);
    }

    private static void MarkMine(Harness h)
    {
        h.A.SetMyDevice(h.IdB, true);
        h.B.SetMyDevice(h.IdA, true);
        WaitFor(() => h.B.Db.MarkedByPeer(h.IdA) && h.A.Db.MarkedByPeer(h.IdB), "označení nedorazilo");
    }

    [Fact]
    public void Plugin_Spaces_Of_My_Devices_Become_One()
    {
        using var h = Harness.Start();
        h.Pair();
        (string a, string b) = TwoSpaces(h, true);
        foreach (EngineType e in new[] { h.A, h.B })
        {
            WaitFor(() => Space(e) == b && Value(e, "jenA") == "1" && Value(e, "jenB") == "2"
                && Value(e, "oba") == "\"novější B\"" && Value(e, "smazany") == "", "data se nesloučila");
            WaitFor(() => e.Db.GetPluginTags(TagScope(e)).TryGetValue("jenA", out List<string>? t) && t.SequenceEqual(new[] { "Rodina" }), "štítek se nepřevedl");
            Assert.True(e.Db.PluginSpaceMerged(a));
            Assert.False(e.Db.PluginSpaceMerged(b));
            Assert.Equal(1, e.Db.TagEntries(TagScope(e)).Single(t => t.Name == "Rodina").Count);
            // Starý prostor zůstal beze změny jako záloha.
            Assert.Equal("\"starší A\"", e.Db.GetPluginRecord(a, "con", "osoby/oba")!.Record.Json);
            Assert.Null(e.OtherPluginSpace(a, "con"));
        }
        // Živě oběma směry; okno otevřené před sloučením zapisuje do starého prostoru.
        h.A.SavePluginRecord(a, "con", "osoby", "novy", "3");
        WaitFor(() => Value(h.B, "novy") == "3", "B nedostal nový záznam");
        h.B.SavePluginRecord(b, "con", "osoby", "novy", "4");
        WaitFor(() => Value(h.A, "novy") == "4", "A nedostal úpravu");
        // Opakování nic nezmění.
        string before = h.A.Db.PluginRevision();
        h.A.MergePluginSpaces();
        Assert.Equal(before, h.A.Db.PluginRevision());
    }

    [Fact]
    public void Plugin_Merge_Backs_Up_Overwritten_Record()
    {
        using var h = Harness.Start();
        h.Pair();
        string shared = new('c', 32), own = new('d', 32);
        h.A.Plugins.Install(DataPkg());
        h.B.Plugins.Install(DataPkg());
        h.A.Plugins.SetSpace("con", shared);
        h.B.Plugins.SetSpace("con", own);
        h.A.SavePluginRecord(shared, "con", "osoby", "x", "\"staré\"");
        Thread.Sleep(20);
        h.B.SavePluginRecord(own, "con", "osoby", "x", "\"nové\"");
        MarkMine(h);
        // Pozvánka od mého zařízení se přijme sama a místní data přejdou do sdílených.
        h.A.SharePluginSpace(shared, "Test", new List<string> { h.IdB });
        WaitFor(() => Space(h.B) == shared && Value(h.B, "x") == "\"nové\"", "B nepřešel na společný prostor");
        WaitFor(() => Value(h.A, "x") == "\"nové\"", "A nedostal novější záznam");
        Assert.DoesNotContain(h.B.Db.GetMessages(false, h.IdA, 50), m => m.Text?.StartsWith("Pozvánka") == true);
        WaitFor(() => h.A.Db.GetMember(shared, h.IdB)?.Status == Protocol.MemberJoined, "A nevidí B jako člena");
        Assert.Equal("\"nové\"", h.B.Db.GetPluginRecord(own, "con", "osoby/x")!.Record.Json);
        // Data ze sdíleného prostoru dorazila dřív, než je B přepsal: starší hodnota je v záloze.
        Assert.Equal(new[] { "\"staré\"" }, h.B.Db.PluginBackups(shared, "con"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Plugin_Spaces_Stay_Apart_For_Other_People_And_Old_Versions(bool old)
    {
        using var h = Harness.Start();
        // Moje zařízení se slučují od 0.9.43, ostatní se stejnými členy od 0.9.45.
        h.B.ReportedVersion = old ? "0.9.42" : "0.9.44";
        h.Pair();
        (string a, string b) = TwoSpaces(h, old);
        Thread.Sleep(2500);
        Assert.Equal(a, Space(h.A));
        Assert.Equal("", Value(h.A, "jenB"));
        Assert.False(h.A.Db.PluginSpaceMerged(a) || h.A.Db.PluginSpaceMerged(b));
        if (old) return;
        // Se zařízením někoho jiného jen na výslovný pokyn.
        h.A.JoinPluginSpace("con", b);
        Assert.Equal(b, Space(h.A));
        Assert.Equal("1", Value(h.A, "jenA"));
        Assert.Equal("2", Value(h.A, "jenB"));
        WaitFor(() => Value(h.B, "jenA") == "1", "B nedostal sloučená data");
    }

    [Fact]
    public void Plugin_Spaces_With_Same_People_Become_One()
    {
        using var h = Harness.Start();
        h.Pair();
        (string a, string b) = TwoSpaces(h, false);
        foreach (EngineType e in new[] { h.A, h.B })
        {
            WaitFor(() => Space(e) == b && Value(e, "jenA") == "1" && Value(e, "jenB") == "2"
                && Value(e, "oba") == "\"novější B\"" && Value(e, "smazany") == "" && e.Db.PluginSpaceMerged(a), "data se nesloučila");
            Assert.Equal("\"starší A\"", e.Db.GetPluginRecord(a, "con", "osoby/oba")!.Record.Json);
            Assert.True(e.PluginSharedWith("con", e == h.A ? h.IdB : h.IdA));
        }
        h.A.SavePluginRecord(a, "con", "osoby", "novy", "3");
        WaitFor(() => Value(h.B, "novy") == "3", "B nedostal nový záznam");
        // Odebrání někým jiným: B přijde o sdílení, ale ne o data, která do společné sady vložil.
        h.A.KickFromGroup(b, h.IdB);
        WaitFor(() => h.B.Db.GetGroup(b) == null && h.B.Db.GetGroup(a) == null, "B zůstal členem");
        Assert.Equal("2", Value(h.B, "jenB"));
        Assert.Null(h.B.Db.GetGroup(Space(h.B)));
        Assert.Equal("1", Value(h.A, "jenA"));
        h.A.SavePluginRecord(b, "con", "osoby", "po", "1");
        Thread.Sleep(500);
        Assert.Equal("", Value(h.B, "po"));

        // Nové pozvání: B vidí sdílenou sadu jako nabídku a svou kopii do ní vloží až po souhlasu.
        h.A.InviteToGroup(b, h.IdB);
        WaitFor(() => h.B.Db.GetGroupInvite(b)?.State == EngineType.InvitePending, "nové pozvání nedorazilo");
        Assert.True(h.B.AnswerGroupInvite(b, true));
        WaitFor(() => h.B.Db.HasPluginData(b, "con"), "data nového sdílení nedorazila");
        Assert.NotEqual(b, Space(h.B));
        Assert.Equal(b, h.B.OtherPluginSpace(Space(h.B), "con")?.Id);
        h.B.SavePluginRecord(Space(h.B), "con", "osoby", "jenKopie", "1");
        h.B.JoinPluginSpace("con", b);
        WaitFor(() => Value(h.B, "po") == "1" && Value(h.A, "jenKopie") == "1", "data se znovu nespojila");
    }

    [Fact]
    public void Plugin_Spaces_Stay_Apart_When_Someone_Else_Would_See_More()
    {
        using var h = Harness.Start();
        h.Pair();
        string third = new('3', 32);
        (string a, string b) = TwoSpaces(h, false, (e, space) => e.Db.UpsertMember(new NotesOtuTom.Core.Data.Member(space, third, "Třetí",
            IdentityStore.Get(h.A.Prefs).Pub, Protocol.MemberInvited, 1)));
        Thread.Sleep(2500);
        Assert.NotNull(h.A.Db.GetMember(a, third));
        Assert.NotNull(h.B.Db.GetMember(a, third));
        Assert.Equal(a, Space(h.A));
        Assert.Equal(b, Space(h.B));
        Assert.False(h.A.Db.PluginSpaceMerged(a) || h.A.Db.PluginSpaceMerged(b) || h.B.Db.PluginSpaceMerged(a) || h.B.Db.PluginSpaceMerged(b));
        Assert.False(h.A.Db.HasPluginData(a, "con") && h.A.Db.GetPluginRecord(a, "con", "osoby/jenB") != null);
    }

    [Fact]
    public void Removed_Own_Device_Keeps_Its_Copy_And_Does_Not_Return()
    {
        using var h = Harness.Start();
        h.Pair();
        (string a, string b) = TwoSpaces(h, true);
        foreach (EngineType e in new[] { h.A, h.B })
            WaitFor(() => Space(e) == b && Value(e, "jenA") == "1" && Value(e, "jenB") == "2", "data se nesloučila");
        WaitFor(() => h.A.Db.PluginSpaceMerged(a) && h.B.Db.PluginSpaceMerged(a), "prostor není označený");
        h.A.KickFromGroup(b, h.IdB);
        WaitFor(() => h.B.Db.GetGroup(b) == null && h.B.Db.GetGroup(a) == null, "B zůstal členem");
        Thread.Sleep(2500);
        Assert.NotEqual(b, Space(h.B));
        Assert.Null(h.B.Db.GetGroup(Space(h.B)));
        foreach (EngineType e in new[] { h.A, h.B })
        {
            Assert.Equal("1", Value(e, "jenA"));
            Assert.Equal("2", Value(e, "jenB"));
        }
        Assert.Equal(b, Space(h.A));
        h.A.SavePluginRecord(b, "con", "osoby", "po", "1");
        h.B.SavePluginRecord(b, "con", "osoby", "poB", "1"); // okno otevřené před odebráním
        Thread.Sleep(500);
        Assert.Equal("", Value(h.B, "po"));
        Assert.Equal("1", Value(h.B, "poB"));
        Assert.Equal("", Value(h.A, "poB"));

        // Nové pozvání data zase spojí.
        h.A.InviteToGroup(b, h.IdB);
        foreach (EngineType e in new[] { h.A, h.B })
            WaitFor(() => Space(e) == b && Value(e, "po") == "1" && Value(e, "poB") == "1", "data se znovu nespojila");
    }

    [Fact]
    public void Deleted_Plugin_Data_Do_Not_Come_Back_From_Merged_Space()
    {
        using var h = Harness.Start();
        h.Pair();
        (string a, string b) = TwoSpaces(h, true);
        foreach (EngineType e in new[] { h.A, h.B })
            WaitFor(() => Space(e) == b && Value(e, "jenA") == "1" && Value(e, "jenB") == "2" && e.Db.PluginSpaceMerged(a), "data se nesloučila");
        h.B.Plugins.Uninstall("con", true);
        h.B.DeletePluginSpace(b);
        h.B.Plugins.Install(DataPkg());
        h.B.AnnouncePlugins();
        Thread.Sleep(2500);
        Assert.Equal("", Value(h.B, "jenA"));
        Assert.False(h.B.Db.HasPluginData(a, "con") || h.B.Db.HasPluginData(b, "con"));
        Assert.Equal("1", Value(h.A, "jenA"));
    }

    // ---------------- sady zařízení ----------------

    /// <summary>B potvrdí sadu a A se to dozví.</summary>
    private static void Confirm(Harness h, string set)
    {
        WaitFor(() => h.B.GetRosters().Any(r => r.Set == set && r.Step == EngineType.SetStep.NeedsMe), "sada na B nečeká");
        h.B.AnswerSet(set, true);
        WaitFor(() => h.A.GetRosters().Any(r => r.Set == set && r.Step == EngineType.SetStep.Valid && r.Members.Count == 2), "sada na A neplatí");
    }

    private static bool Joined(EngineType e, string group, string peer) => e.Db.GetMember(group, peer)?.Status == Protocol.MemberJoined;

    [Fact]
    public void Set_Of_My_Devices_Gives_New_Device_Everything()
    {
        using var h = Harness.Start();
        h.Pair();
        // Sdíleno dřív, než je B moje: skupina, sešit a doplněk.
        string group = h.A.CreateGroup("Skupina", null)!.Id, notebook = h.A.CreateNotebook("Sešit", null)!.Id, space = new('c', 32);
        h.A.Plugins.Install(DataPkg());
        h.A.Plugins.SetSpace("con", space);
        h.A.SavePluginRecord(space, "con", "osoby", "x", "1");
        h.A.SharePluginSpace(space, "Test", null);
        h.A.SaveDeviceSet(DeviceSets.Mine, null, null, new[] { group, notebook, space }, false);
        Thread.Sleep(2500);
        Assert.Null(h.A.Db.GetMember(group, h.IdB));
        MarkMine(h);
        foreach (string g in new[] { group, notebook, space })
            WaitFor(() => Joined(h.B, g, h.IdB) && Joined(h.A, g, h.IdB), "B nedostal " + g[..4]);
        WaitFor(() => h.B.Db.HasPluginData(space, "con"), "data doplňku nedorazila");
        Assert.DoesNotContain(h.B.Db.GetGroupInvitesFor(h.IdA).Values, i => i.State == EngineType.InvitePending);
        Assert.Equal(3, h.B.GetDeviceSets()[0].Shares.Count);

        // Ruční odebrání sada nevrátí, nová změna sady ano.
        h.A.KickFromGroup(group, h.IdB);
        WaitFor(() => h.B.Db.GetGroup(group) == null, "B zůstal ve skupině");
        h.A.ApplyDeviceSets();
        h.B.ApplyDeviceSets();
        Thread.Sleep(2500);
        Assert.Null(h.B.Db.GetGroup(group));
        h.A.SaveDeviceSet(DeviceSets.Mine, null, null, new[] { notebook, space }, true);
        h.A.SaveDeviceSet(DeviceSets.Mine, null, null, new[] { notebook, space, group }, true);
        WaitFor(() => Joined(h.B, group, h.IdB), "nové sdílení B nepozvalo");

        // Odebrání položky ze sady: dotaz ví, kdo přijde o přístup, uložení ho odebere.
        Assert.Equal(new[] { new DeviceSets.Pair(notebook, h.IdB) }, h.A.DeviceSetLosses(DeviceSets.Mine, null, new[] { space, group }));
        h.A.SaveDeviceSet(DeviceSets.Mine, null, null, new[] { space, group }, true);
        WaitFor(() => h.B.Db.GetGroup(notebook) == null, "B zůstal v sešitu");
        // Zařízení, které samo odejde, se nevrátí.
        h.B.LeaveGroup(group);
        WaitFor(() => !Joined(h.A, group, h.IdB), "A neví o odchodu");
        Thread.Sleep(2500);
        Assert.Null(h.B.Db.GetGroup(group));
    }

    [Fact]
    public void Named_Set_Invites_Others_And_Stays_Private()
    {
        using var h = Harness.Start();
        h.Pair();
        string group = h.A.CreateGroup("Skupina", null)!.Id, set = EngineType.NewDeviceSetId();
        h.A.SaveDeviceSet(set, " Rodina ", new[] { h.IdA, h.IdB }, new[] { group }, false);
        // Cizí zařízení sestavu napřed potvrdí, pak dostane jen obyčejnou pozvánku; řádky mých sad nevidí.
        Confirm(h, set);
        WaitFor(() => h.B.Db.GetGroupInvite(group)?.State == EngineType.InvitePending, "pozvánka nedorazila");
        Assert.Empty(h.B.Db.DeviceSetRows());
        Assert.True(h.B.AnswerGroupInvite(group, true));
        WaitFor(() => Joined(h.A, group, h.IdB), "A nevidí B jako člena");
        EngineType.SetInfo info = h.A.GetDeviceSets()[1];
        Assert.Equal(("Rodina", 2, 1), (info.Name, info.Devices.Count, info.Shares.Count));

        // Uložit bez odebrání přístup nechá; smazat sadu s odebráním ho vezme.
        h.A.SaveDeviceSet(set, null, new[] { h.IdA }, null, false);
        Thread.Sleep(500);
        Assert.True(Joined(h.A, group, h.IdB));
        // Nechaný přístup je přímý: nové zařazení a smazání sady už ho nevezme.
        h.A.SaveDeviceSet(set, null, new[] { h.IdA, h.IdB }, null, false);
        Confirm(h, set);
        Assert.Contains(group, h.A.SetMarks(h.IdB, DeviceSets.Direct));
        Assert.Empty(h.A.DeviceSetLosses(set, null, null, true));
        // Vypnout jen jemu: přístup i přímý záznam zmizí a sada ho nevrátí.
        h.A.SetAccess(h.IdB, Array.Empty<string>(), new[] { group });
        WaitFor(() => h.B.Db.GetGroup(group) == null, "B zůstal ve skupině");
        Assert.Contains(group, h.A.SetMarks(h.IdB, DeviceSets.Except));
        Assert.Empty(h.A.SetMarks(h.IdB, DeviceSets.Direct));
        h.A.ApplyDeviceSets();
        Assert.False(h.A.Db.GetMember(group, h.IdB)?.Status is Protocol.MemberInvited or Protocol.MemberJoined);
        // Zapnout zpátky; teď ho má jen ze sady, takže smazání sady ho vezme.
        h.A.SetAccess(h.IdB, new[] { group }, Array.Empty<string>());
        Assert.Empty(h.A.SetMarks(h.IdB, DeviceSets.Except));
        WaitFor(() => h.B.Db.GetGroupInvite(group)?.State == EngineType.InvitePending, "druhá pozvánka nedorazila");
        Assert.True(h.B.AnswerGroupInvite(group, true));
        WaitFor(() => Joined(h.A, group, h.IdB), "A nevidí B zpátky");
        Assert.Single(h.A.DeviceSetLosses(set, null, null, true));
        h.A.SaveDeviceSet(set, null, null, null, true, true);
        WaitFor(() => h.B.Db.GetGroup(group) == null, "B zůstal ve skupině po smazání sady");
        Assert.Single(h.A.GetDeviceSets());
    }

    /// <summary>Co mělo zařízení přímo, než začalo být moje, mu po vyřazení ze sady zůstane; záznam dostane i druhé moje zařízení.</summary>
    [Fact]
    public void Direct_Access_Survives_Being_Mine()
    {
        using var h = Harness.Start();
        h.Pair();
        string own = h.A.CreateGroup("Přímo", new List<string> { h.IdB })!.Id, set = h.A.CreateGroup("Ze sady", null)!.Id;
        WaitFor(() => h.B.Db.GetGroupInvite(own)?.State == EngineType.InvitePending, "pozvánka nedorazila");
        Assert.True(h.B.AnswerGroupInvite(own, true));
        WaitFor(() => Joined(h.A, own, h.IdB), "A nevidí B");
        h.A.SaveDeviceSet(DeviceSets.Mine, null, null, new[] { own, set }, false);
        MarkMine(h);
        WaitFor(() => Joined(h.A, set, h.IdB), "sada nedala");
        Assert.Equal(new[] { own }, h.A.SetMarks(h.IdB, DeviceSets.Direct));
        WaitFor(() => h.B.SetMarks(h.IdB, DeviceSets.Direct).Contains(own), "záznam nedorazil druhému zařízení");
        Assert.Equal(new[] { new DeviceSets.Pair(set, h.IdB) }, h.A.DeviceSetLosses(DeviceSets.Mine, Array.Empty<string>(), null));
    }

    [Fact]
    public void Sets_Sync_Only_Between_My_Devices()
    {
        using var h = Harness.Start();
        h.Pair();
        string a = EngineType.NewDeviceSetId(), b = EngineType.NewDeviceSetId();
        h.A.SaveDeviceSet(a, "Od A", new[] { h.IdA }, null, false);
        h.B.SaveDeviceSet(b, "Od B", new[] { h.IdB }, null, false);
        Thread.Sleep(500);
        Assert.Equal(2, h.A.GetDeviceSets().Count);
        MarkMine(h);
        foreach (EngineType e in new[] { h.A, h.B })
            WaitFor(() => e.GetDeviceSets().Select(s => s.Name).SequenceEqual(new[] { "Moje zařízení", "Od A", "Od B" }), "sady se nesešly");
        h.B.SaveDeviceSet(a, "Nový název", null, null, false);
        WaitFor(() => h.A.GetDeviceSets().Any(s => s.Name == "Nový název"), "přejmenování nedorazilo");
        // Odebraný kontakt zmizí i ze sad.
        h.A.SaveDeviceSet(a, null, new[] { h.IdA, h.IdB }, null, false);
        h.A.DeleteContact(h.IdB);
        Assert.Equal(new[] { h.IdA }, h.A.GetDeviceSets().Single(s => s.Id == a).Devices.Keys);
    }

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
