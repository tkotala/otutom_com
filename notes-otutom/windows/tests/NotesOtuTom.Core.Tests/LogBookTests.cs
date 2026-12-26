using System.Text;
using NotesOtuTom.Core.Engine;
using Xunit;

namespace NotesOtuTom.Core.Tests;

/// <summary>Jednotné logy, stejné případy jako tests/LogBookTest.java (body 13–15 pravidel).</summary>
public sealed class LogBookTests : IDisposable
{
    private const string Dev = "TK Tablet", Today = "TK Tablet 2026-12-01.log.txt";
    private readonly string _root = Directory.CreateTempSubdirectory("logy").FullName;
    private static readonly DateTime T = new(2026, 12, 1, 8, 0, 0);

    public void Dispose() => Directory.Delete(_root, true);

    private sealed class Mem : LogBook.IFolder
    {
        public readonly SortedDictionary<string, string> Files = new(StringComparer.Ordinal);
        public int Writes;
        public bool Broken;

        public IReadOnlyList<string> Names() => Files.Keys.ToList();

        public void Append(string name, byte[] data)
        {
            if (Broken) throw new IOException("nejde");
            Writes++;
            Files[name] = Files.GetValueOrDefault(name, "") + Encoding.UTF8.GetString(data);
        }

        public void Delete(string name) => Files.Remove(name);
    }

    private static void Tick(LogBook b, DateTime now, Mem to)
    {
        b.Save(now);
        if (b.Due(now)) b.Publish(now, to, Dev, "Notes OtuTom 1", 7);
    }

    private static string Letters(int i) => "" + (char)('a' + i % 26) + (char)('a' + i / 26 % 26) + (char)('a' + i / 676);

    [Fact]
    public void Ten_Minutes_Write_Once_Errors_And_Crash_At_Once()
    {
        var to = new Mem();
        var b = new LogBook(Path.Combine(_root, "a"));
        for (int s = 0; s < 600; s++)
        {
            b.Add(T.AddSeconds(s), 'I', "Síť", "hláška " + Letters(s));
            if (s % 5 == 0) Tick(b, T.AddSeconds(s), to);
        }
        Assert.Equal(1, to.Writes);
        b.Save(T.AddMinutes(10));
        b = new LogBook(Path.Combine(_root, "a"));
        Tick(b, T.AddMinutes(20), to);
        Assert.Equal(1, to.Writes);
        Tick(b, T.AddMinutes(30), to);
        Tick(b, T.AddHours(2), to);
        Assert.Equal(2, to.Writes);
        Assert.StartsWith("Notes OtuTom 1\n2026-12-01 08:00:00.000 I/Síť: hláška aaa\n", to.Files[Today]);
        Assert.Equal(602, to.Files[Today].Split('\n').Length);

        DateTime e = T.AddHours(3);
        b.Add(e, 'W', "Db", "chyba", "X");
        b.Error(e, "Db");
        Tick(b, e, to);
        Assert.Equal(3, to.Writes);
        b.Add(e.AddSeconds(5), 'W', "Db", "jiná");
        b.Error(e.AddSeconds(5), "Db");
        Tick(b, e.AddSeconds(90), to);
        Assert.Equal(3, to.Writes);
        b.Crash(e.AddSeconds(95), "pád");
        Assert.Equal(3, to.Writes);
        b = new LogBook(Path.Combine(_root, "a"));
        Tick(b, e.AddSeconds(96), to);
        Assert.Equal(4, to.Writes);
        Assert.Contains("E/Crash: pád", to.Files[Today]);
    }

    [Fact]
    public void Keeps_Seven_Running_Days_And_Foreign_Files()
    {
        var to = new Mem();
        string[] foreign = ["TK 2026-01-01.log.txt", "TK Tablet 2 2026-01-01.log.txt", "TK Tablet 2026-01-01.log (konflikt).txt",
            "notesotutom-Tablet-2026-01-01.log.txt", "Mobil 2026-01-02.log.txt", "poznamka.txt"];
        foreach (string f in foreign) to.Files[f] = "cizí";
        var b = new LogBook(Path.Combine(_root, "b"));
        DateTime[] days = [new(2026, 11, 1), new(2026, 11, 2), new(2026, 11, 3), new(2026, 11, 9), new(2026, 11, 10), new(2026, 11, 20), T.Date, new(2026, 12, 24)];
        foreach (DateTime d in days)
        {
            b.Add(d.AddHours(9), 'I', "App", "běh");
            Tick(b, d.AddHours(9), to);
        }
        List<string> own = LogBook.Own(to, Dev);
        Assert.Equal(7, own.Count);
        Assert.Contains("2026-11-02", own[6]);
        Assert.All(foreign, f => Assert.Equal("cizí", to.Files[f]));
        b.Add(days[7].AddHours(12), 'I', "App", "dál");
        b.Publish(days[7].AddHours(12), to, Dev, "h", 2);
        Assert.Equal(7, LogBook.Own(to, Dev).Count);

        b.Add(days[7].AddHours(13), 'I', "App", "zahodit");
        b.Drop();
        Assert.False(b.Due(days[7].AddDays(2)));

        to.Broken = true;
        b.Add(days[7].AddMinutes(1439), 'I', "App", "večer");
        Assert.Throws<IOException>(() => b.Publish(days[7].AddMinutes(1439), to, Dev, "h", 7));
        to.Broken = false;
        b.Add(days[7].AddMinutes(1441), 'I', "App", "ráno");
        Tick(b, days[7].AddMinutes(1470), to);
        Assert.EndsWith("I/App: večer\n", to.Files["TK Tablet 2026-12-24.log.txt"]);
        Assert.EndsWith("I/App: ráno\n", to.Files["TK Tablet 2026-12-25.log.txt"]);
        Assert.Equal(7, b.Clear(to, Dev));
        Assert.Equal(foreign.Length, to.Files.Count);
    }

    [Fact]
    public void Merges_Repeats_And_Limits_Day()
    {
        var to = new Mem();
        var b = new LogBook(Path.Combine(_root, "c"));
        for (int i = 0; i < 1000; i++) b.Add(T.AddSeconds(i), 'I', "BLE", "připojuji 2C:6D:C1:34:75:" + (10 + i % 80) + " za " + i + " ms");
        b.Publish(T.AddSeconds(1900), to, Dev, "h", 7);
        string[] l = to.Files[Today].Split('\n');
        Assert.Equal(6, l.Length);
        Assert.Contains("opakováno ještě 997× od 08:00, naposledy I/BLE: připojuji", l[4]);
        string big = new('ž', 4000);
        for (int i = 0; i < 1000; i++) b.Add(T.AddSeconds(2000), 'I', "V" + Letters(i), big);
        b.Add(T.AddSeconds(2100), 'W', "Db", "důležité");
        for (int i = 0; i < 1000; i++) b.Add(T.AddSeconds(2200), 'W', "W" + Letters(i), big);
        b.Publish(T.AddSeconds(2300), to, Dev, "h", 7);
        Assert.InRange(Encoding.UTF8.GetByteCount(to.Files[Today]), LogBook.DayMax - 20_000, LogBook.DayMax);
        Assert.Contains("důležité", to.Files[Today]);
        Assert.Equal("TK Tablet 1", LogBook.Device("  TK/Tablet:  1. "));
        Assert.Equal("", LogBook.Device(null));
    }

    /// <summary>Skutečná složka: hlavní z Nastavení a v ní Notes OtuTom; vypnutí nic nepřidá ani nesmaže.</summary>
    [Fact]
    public void Store_Writes_To_App_Folder()
    {
        string data = Path.Combine(_root, "data"), logs = Path.Combine(_root, "Logy");
        var prefs = new Prefs(data);
        prefs.SetName("TK/Asus");
        prefs.SetLogRoot(logs);
        LogStore.Init(data);
        try
        {
            LogStore.Log("Test", "první");
            string file = LogStore.Send()!;
            Assert.Equal(Path.Combine(logs, "Notes OtuTom", "TK Asus " + DateTime.Now.ToString("yyyy-MM-dd") + ".log.txt"), file);
            Assert.Contains("I/Test: první", File.ReadAllText(file));
            LogStore.OnDiagnosticsChanged(false);
            string before = File.ReadAllText(file);
            LogStore.Log("Test", "druhá");
            Assert.Equal(file, LogStore.Send());
            Assert.Equal(before, File.ReadAllText(file));
            Assert.Equal(1, LogStore.Clear());
            Assert.Empty(Directory.GetFiles(Path.Combine(logs, "Notes OtuTom")));
        }
        finally
        {
            LogStore.OnDiagnosticsChanged(false);
        }
    }
}
