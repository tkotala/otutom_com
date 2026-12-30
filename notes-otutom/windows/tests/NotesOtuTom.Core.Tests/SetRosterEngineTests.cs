using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using NotesOtuTom.Core.Engine;
using Xunit;
using EngineType = NotesOtuTom.Core.Engine.Engine;
using Item = NotesOtuTom.Core.Engine.SetRoster.Item;
using Pairing = NotesOtuTom.Core.Engine.Engine.Pairing;
using Step = NotesOtuTom.Core.Engine.Engine.SetStep;

namespace NotesOtuTom.Core.Tests;

/// <summary>Společné potvrzení sady mezi 3 až 4 skutečnými jádry; spojené jsou jen dvojice, které se spárovaly.</summary>
public sealed class SetRosterEngineTests : IDisposable
{
    private sealed record Node(string Name, EngineType E, string Id, int Port, string Dir)
    {
        public EngineType.RosterInfo? Roster(string set) => E.GetRosters().FirstOrDefault(r => r.Set == set);

        public bool Has(string group) => E.Db.GetGroup(group) != null;
    }

    private readonly List<Node> _nodes = new();

    private static void Wait(Func<bool> f, string what)
    {
        var w = Stopwatch.StartNew();
        while (w.ElapsedMilliseconds < 20_000)
        {
            if (f()) return;
            Thread.Sleep(25);
        }
        throw new TimeoutException(what);
    }

    private Node New(string name, string version = AppInfo.VersionName)
    {
        string dir = Directory.CreateTempSubdirectory("sestava").FullName;
        var p = new Prefs(dir);
        p.SetName(name);
        p.SetLanEnabled(false);
        p.SetBtEnabled(false);
        p.SetEco(false);
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        var e = new EngineType(p, null, null, null, port) { ReportedVersion = version };
        e.Start();
        var n = new Node(name, e, IdentityStore.Get(p).Id, port, dir);
        _nodes.Add(n);
        return n;
    }

    private static void Pair(Node a, Node b)
    {
        Pairing x = a.E.StartPairingHost("127.0.0.1:" + b.Port)!;
        Wait(() => x.State == Pairing.Codes && x.PeerCode != null && b.E.GetPairing(a.Id) is { MyCode: not null, PeerCode: not null }, "kódy");
        Pairing y = b.E.GetPairing(a.Id)!;
        b.E.ConfirmPairing(y);
        a.E.CheckPairCode(x, y.MyCode);
        a.E.ConfirmPairing(x);
        Wait(() => a.E.Db.GetContact(b.Id)?.Accepted() == true && b.E.Db.GetContact(a.Id)?.Accepted() == true
            && a.E.Db.GetContactAppVersion(b.Id) != null && b.E.Db.GetContactAppVersion(a.Id) != null, "párování");
    }

    private static void Mark(Node a, Node b)
    {
        a.E.SetMyDevice(b.Id, true);
        b.E.SetMyDevice(a.Id, true);
    }

    private string Names(IEnumerable<EngineType.RosterMember>? m) => string.Join("", (m ?? Array.Empty<EngineType.RosterMember>()).Select(x => x.Name).OrderBy(x => x, StringComparer.Ordinal));

    /// <summary>Všechna zařízení vidí tutéž sestavu a tentýž stav.</summary>
    private void Agreed(string set, string names, Step step, params Node[] nodes)
    {
        foreach (Node n in nodes)
            try
            {
                Wait(() => n.Roster(set) is { } r && r.Step == step && Names(r.Members) == names, "");
            }
            catch (TimeoutException)
            {
                EngineType.RosterInfo? r = n.Roster(set);
                throw new TimeoutException($"{n.Name} čeká {names} {step}, má {Names(r?.Members)} {r?.Step}");
            }
    }

    public void Dispose()
    {
        foreach (Node n in _nodes)
        {
            try { n.E.Stop(); } catch { }
            try { Directory.Delete(n.Dir, true); } catch { }
        }
    }

    /// <summary>A+B jsou moje, A přidá C. B o C neví: musí ho potvrdit, do té doby C nic nedostane.</summary>
    [Fact]
    public void Mine_Third_Device_Needs_Everyone()
    {
        Node a = New("A"), b = New("B"), c = New("C");
        Pair(a, b);
        string g = a.E.CreateGroup("Společné", null)!.Id;
        a.E.SaveDeviceSet(DeviceSets.Mine, null, null, new[] { g }, false);
        Mark(a, b);
        Agreed(DeviceSets.Mine, "AB", Step.Valid, a, b);
        Wait(() => b.Has(g), "B nemá skupinu");
        Pair(a, c);
        Mark(a, c);
        // Ptá se i C, protože neví o B; A si obě zařízení označilo samo.
        Agreed(DeviceSets.Mine, "ABC", Step.NeedsMe, b, c);
        Agreed(DeviceSets.Mine, "ABC", Step.Waiting, a);
        c.E.AnswerSet(DeviceSets.Mine, true);
        Thread.Sleep(2500);
        Assert.False(c.Has(g));
        Assert.True(b.Has(g));
        Assert.Equal(new[] { c.Id }, a.E.GetDeviceSets()[0].Waiting);
        b.E.AnswerSet(DeviceSets.Mine, true);
        Agreed(DeviceSets.Mine, "ABC", Step.Valid, a, b, c);
        Wait(() => c.Has(g), "C nemá skupinu");

        // Vyřazení platí hned, bez potvrzení, a vyřazený se to dozví.
        a.E.SetMyDevice(b.Id, false);
        Agreed(DeviceSets.Mine, "AC", Step.Valid, a, c);
        Wait(() => b.Roster(DeviceSets.Mine) == null && b.E.Db.MyDevice(a.Id) != 1, "B se nedozvěděl o vyřazení");
        Thread.Sleep(2500);
        Assert.Equal("AC", Names(a.Roster(DeviceSets.Mine)!.Members));
        // A zpátky ho vezmou, až ho potvrdí i C; B se ptá znovu taky, mezitím v sadě nebylo.
        Mark(a, b);
        Agreed(DeviceSets.Mine, "ABC", Step.NeedsMe, b, c);
        b.E.AnswerSet(DeviceSets.Mine, true);
        c.E.AnswerSet(DeviceSets.Mine, true);
        Agreed(DeviceSets.Mine, "ABC", Step.Valid, a, b, c);
    }

    /// <summary>Dvě dvojice mých zařízení se spojí v jednu sestavu, až to potvrdí všichni čtyři.</summary>
    [Fact]
    public void Mine_Two_Groups_Join()
    {
        Node a = New("A"), b = New("B"), c = New("C"), d = New("D");
        Pair(a, b);
        Mark(a, b);
        Pair(c, d);
        Mark(c, d);
        Agreed(DeviceSets.Mine, "AB", Step.Valid, a, b);
        Agreed(DeviceSets.Mine, "CD", Step.Valid, c, d);
        Pair(a, c);
        Mark(a, c);
        foreach (Node n in new[] { a, b, c, d }) Wait(() => Names(n.Roster(DeviceSets.Mine)?.Members) == "ABCD", n.Name + " nevidí všechny čtyři");
        foreach (Node n in new[] { a, b, c, d }) n.E.AnswerSet(DeviceSets.Mine, true);
        Agreed(DeviceSets.Mine, "ABCD", Step.Valid, a, b, c, d);
    }

    /// <summary>B a D jsou spojení jen přes A. Souhlasy i seznam členů se k nim dostanou přes něj.</summary>
    [Fact]
    public void Named_Set_Goes_Through_Middleman()
    {
        Node a = New("A"), b = New("B"), d = New("D"), f = New("F");
        Pair(a, b);
        Pair(a, d);
        Pair(a, f);
        string set = EngineType.NewDeviceSetId(), g = a.E.CreateGroup("Rodinné", null)!.Id;
        a.E.SaveDeviceSet(set, "Rodina", new[] { a.Id, b.Id, d.Id }, new[] { g }, false);
        Agreed(set, "ABD", Step.NeedsMe, b, d);
        Agreed(set, "ABD", Step.Waiting, a);
        EngineType.RosterInfo r = d.Roster(set)!;
        Assert.Equal(("Rodina", false, "Rodinné"), (r.Name, r.Own, string.Join(",", r.Shares)));
        d.E.AnswerSet(set, true);
        Wait(() => b.Roster(set)!.Members.Single(m => m.Id == d.Id).Step == EngineType.MemberStep.Confirmed, "B neví o souhlasu D");
        Thread.Sleep(2500);
        Assert.Null(d.E.Db.GetGroupInvite(g));
        b.E.AnswerSet(set, true);
        Agreed(set, "ABD", Step.Valid, a, b, d);
        Wait(() => d.E.Db.GetGroupInvite(g) != null && b.E.Db.GetGroupInvite(g) != null, "pozvánky nedorazily");
        // Sada je jen podepsaná sestava, cizí zařízení řádky mých sad nedostane.
        Assert.Empty(d.E.Db.DeviceSetRows());

        // Další zařízení: dosavadní pracují dál, nové nic nemá, dokud nepotvrdí všichni.
        a.E.SaveDeviceSet(set, null, new[] { a.Id, b.Id, d.Id, f.Id }, null, false);
        Agreed(set, "ABDF", Step.NeedsMe, b, d, f);
        f.E.AnswerSet(set, true);
        b.E.AnswerSet(set, true);
        Agreed(set, "ABDF", Step.NeedsMe, d);
        Thread.Sleep(2000);
        Assert.Null(f.E.Db.GetGroupInvite(g));
        // D odejde: návrh se tím dokončí bez něj a přístup mu zůstane.
        d.E.LeaveSet(set);
        Agreed(set, "ABF", Step.Valid, a, b, f);
        Assert.Null(d.Roster(set));
        Wait(() => f.E.Db.GetGroupInvite(g) != null, "F nemá pozvánku");
        Wait(() => a.E.GetDeviceSets().Single(s => s.Id == set).Devices.Count == 3, "A má D pořád v sadě");
        // Smazaná sada zmizí všem.
        a.E.SaveDeviceSet(set, null, null, null, false, true);
        Wait(() => b.Roster(set) == null && f.Roster(set) == null && a.Roster(set) == null, "smazaná sada zůstala");
        Assert.Single(a.E.GetDeviceSets());
    }

    [Fact]
    public void Declined_Lost_And_Old_Devices_Do_Not_Block()
    {
        Node a = New("A"), b = New("B"), c = New("C"), o = New("O", "0.9.54");
        Pair(a, b);
        Pair(a, c);
        Pair(a, o);
        string set = EngineType.NewDeviceSetId(), g = a.E.CreateGroup("Skupina", null)!.Id;
        a.E.SaveDeviceSet(set, "Sada", new[] { a.Id, b.Id }, new[] { g }, false);
        Agreed(set, "AB", Step.NeedsMe, b);
        b.E.AnswerSet(set, true);
        Agreed(set, "AB", Step.Valid, a, b);
        // Odmítnutí: platí předchozí, autor to vidí a může poslat znovu.
        a.E.SaveDeviceSet(set, null, new[] { a.Id, b.Id, c.Id }, null, false);
        Agreed(set, "ABC", Step.NeedsMe, b, c);
        Assert.True(c.Roster(set) is { Open: true, Inside: false });
        b.E.AnswerSet(set, false);
        Agreed(set, "ABC", Step.Declined, a, b, c);
        // Odmítnutý návrh řeší jen ten, kdo sadu spravuje; B v ní zůstává, C v ní nikdy nebylo.
        Assert.True(a.Roster(set)!.Open);
        Assert.True(b.Roster(set) is { Open: false, Inside: true });
        Assert.True(c.Roster(set) is { Open: false, Inside: false });
        Assert.Equal(new[] { a.Id, b.Id }.OrderBy(x => x, StringComparer.Ordinal), a.E.Db.DeviceSetRows().Where(r => r.Kind == DeviceSets.Device && !r.Deleted).Select(r => r.Id));
        a.E.ProposeSetAgain(set);
        Agreed(set, "ABC", Step.NeedsMe, b, c);
        c.E.AnswerSet(set, true);
        // B je vypnuté: na nikoho dalšího se nečeká a jde ho odebrat bez něj.
        b.E.Stop();
        Agreed(set, "ABC", Step.Waiting, a, c);
        a.E.SaveDeviceSet(set, null, new[] { a.Id, c.Id }, null, true);
        Agreed(set, "AC", Step.Valid, a, c);
        // Starší verze potvrdit neumí; je to vidět a jde ji zase odebrat.
        a.E.SaveDeviceSet(set, null, new[] { a.Id, c.Id, o.Id }, null, false);
        Wait(() => a.Roster(set)!.Members.Single(m => m.Id == o.Id).Step == EngineType.MemberStep.NeedsUpdate, "chybí výzva k aktualizaci");
        c.E.AnswerSet(set, true);
        Thread.Sleep(2000);
        Assert.Null(o.E.Db.GetGroupInvite(g));
        a.E.DropProposal(set);
        Agreed(set, "AC", Step.Valid, a, c);
        Assert.Equal(2, a.E.GetDeviceSets().Single(s => s.Id == set).Devices.Count);
    }

    /// <summary>Dvě moje zařízení navrhnou změnu naráz: všude platí tentýž návrh, druhý jde poslat znovu.</summary>
    [Fact]
    public void Two_Proposals_At_Once_Settle()
    {
        Node a = New("A"), b = New("B"), c = New("C"), d = New("D");
        Pair(a, b);
        Mark(a, b);
        Agreed(DeviceSets.Mine, "AB", Step.Valid, a, b);
        Pair(a, c);
        Pair(b, d);
        string set = EngineType.NewDeviceSetId();
        a.E.SaveDeviceSet(set, "Sada", new[] { a.Id, b.Id }, null, false);
        Agreed(set, "AB", Step.NeedsMe, b);
        b.E.AnswerSet(set, true);
        Agreed(set, "AB", Step.Valid, a, b);
        Parallel.Invoke(() => a.E.SaveDeviceSet(set, null, new[] { a.Id, b.Id, c.Id }, null, false),
            () => b.E.SaveDeviceSet(set, null, new[] { a.Id, b.Id, d.Id }, null, false));
        Wait(() => Names(a.Roster(set)?.Members) == Names(b.Roster(set)?.Members) && Names(a.Roster(set)?.Members).Length >= 3, "A a B vidí něco jiného");
        bool aWon = a.Roster(set)!.Members.Any(m => m.Id == c.Id);
        foreach (Node n in new[] { a, b, c, d }) n.E.AnswerSet(set, true);
        Node winner = aWon ? a : b, loser = aWon ? b : a;
        string first = aWon ? "ABC" : "ABD";
        if (Names(a.Roster(set)!.Members) == first)
        {
            Agreed(set, first, Step.Valid, winner);
            Agreed(set, first, Step.Lost, loser);
            loser.E.ProposeSetAgain(set);
        }
        foreach (Node n in new[] { a, b, c, d }) Wait(() => Names(n.Roster(set)?.Members) == "ABCD", n.Name + " nevidí všechny");
        foreach (Node n in new[] { a, b, c, d }) n.E.AnswerSet(set, true);
        Agreed(set, "ABCD", Step.Valid, a, b, c, d);
    }

    /// <summary>Sada z 0.9.54 bez sestavy: nikdo o nic nepřijde a nic nového nedostane, dokud ji všichni nepotvrdí.</summary>
    [Fact]
    public void Older_Set_Is_Proposed_And_Loses_Nothing()
    {
        Node a = New("A"), b = New("B"), x = New("X");
        Pair(a, b);
        Pair(a, x);
        string set = EngineType.NewDeviceSetId(), had = a.E.CreateGroup("Měl", new List<string> { b.Id })!.Id, more = a.E.CreateGroup("Nové", null)!.Id;
        Wait(() => b.E.Db.GetGroupInvite(had) != null, "pozvánka");
        b.E.AnswerGroupInvite(had, true);
        Wait(() => a.E.Db.GetMember(had, b.Id)?.Status == Protocol.MemberJoined, "B není člen");
        long t = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 60_000;
        a.E.Db.PutDeviceSetRows(new DeviceSets.Row[]
        {
            new(DeviceSets.Set, set, "", "Stará", t, false), new(DeviceSets.Device, set, a.Id, "A", t, false), new(DeviceSets.Device, set, b.Id, "B", t, false),
            new(DeviceSets.Share, set, had, "Měl", t, false), new(DeviceSets.Share, set, more, "Nové", t, false),
        });
        a.E.ApplyDeviceSets();
        Agreed(set, "AB", Step.NeedsMe, a, b);
        a.E.AnswerSet(set, true);
        Thread.Sleep(2500);
        Assert.True(b.Has(had));
        Assert.Null(b.E.Db.GetGroupInvite(more));
        b.E.AnswerSet(set, true);
        Agreed(set, "AB", Step.Valid, a, b);
        Wait(() => b.E.Db.GetGroupInvite(more) != null, "B nedostal nové");
        Assert.All(a.E.Db.DeviceSetRows().Where(r => r.Kind != DeviceSets.Direct), r => Assert.Equal(t, r.Updated));

        // Podvrh: cizí X podepíše novou sestavu mojí sady i odebrání B. A ani B ho nevezmou.
        IdentityStore.Identity me = IdentityStore.Get(new Prefs(x.Dir));
        Item doc = a.E.Db.RosterItems(set).Single(i => i.Type == SetRoster.Doc);
        Item Sign(Item i) => SetRoster.Signed(i, data => Crypto.Sign(me.Priv, data));
        Item fake = Sign(new Item
        {
            Type = SetRoster.Doc, Set = set, Rev = 9, Base = 1, Name = "Podvrh", At = t, Signer = x.Id, Pub = me.Pub, Owners = new() { x.Id },
            Members = doc.Members.Append(new SetRoster.Device(x.Id, "X", me.Pub, true)).ToList(),
        });
        Item kick = Sign(new Item { Type = SetRoster.Out, Set = set, Rev = 9, Target = b.Id, Signer = x.Id, Pub = me.Pub });
        foreach (Node n in new[] { a, b })
        {
            long sum = SetRoster.Sum(n.E.Db.RosterItems(set));
            Assert.False(n.E.ReceiveRoster(set, new List<Item> { fake, kick }, x.Id, null));
            Assert.Equal(sum, SetRoster.Sum(n.E.Db.RosterItems(set)));
        }
    }
}
