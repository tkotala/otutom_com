using System.IO.Compression;
using System.Text;
using System.Text.Json;
using NotesOtuTom.Core.Plugins;
using Xunit;

namespace NotesOtuTom.Core.Tests;

/// <summary>Balíčky a správa doplňků; stejné případy jako tests/PluginStoreTest.java.</summary>
public sealed class PluginStoreTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("notes-store-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    internal static byte[] Zip(params (string Name, string Text)[] files)
    {
        var o = new MemoryStream();
        using (var z = new ZipArchive(o, ZipArchiveMode.Create))
            foreach ((string name, string text) in files)
            {
                using Stream s = z.CreateEntry(name).Open();
                s.Write(Encoding.UTF8.GetBytes(text));
            }
        return o.ToArray();
    }

    private static string Manifest(string version, string min = "0.9.10", string platform = "windows")
        => $$"""{"id":"con","nazev":"Test","verze":"{{version}}","autor":"A","minAplikace":"{{min}}","platformy":["{{platform}}"],"vstup":"main.js"}""";

    internal static byte[] Pkg(string version, string min = "0.9.10", string platform = "windows")
        => Zip(("doplnek.json", Manifest(version, min, platform)), ("main.js", "// " + version));

    private static void Fails(string part, Action a) => Assert.Contains(part, Assert.ThrowsAny<IOException>(a).Message);

    internal static string VectorFile(string name)
    {
        for (DirectoryInfo? d = new(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            string f = Path.Combine(d.FullName, "vectors", name);
            if (File.Exists(f)) return f;
        }
        throw new FileNotFoundException(name);
    }

    [Fact]
    public void ManifestsMatchJava()
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(VectorFile("plugin-manifests.json")));
        var wrong = new List<string>();
        foreach (JsonElement m in doc.RootElement.EnumerateArray())
        {
            bool ok = true;
            try { PluginPackage.Read(Zip(("doplnek.json", m.GetProperty("manifest").GetString()!), ("main.js", ""))); }
            catch (IOException) { ok = false; }
            if (ok != m.GetProperty("ok").GetBoolean()) wrong.Add(m.GetProperty("nazev").GetString()!);
        }
        Assert.Empty(wrong);
    }

    [Fact]
    public void AuthorSignatureMatchesJava()
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(VectorFile("plugin-signed.json")));
        string key = doc.RootElement.GetProperty("klic").GetString()!;
        JsonElement list = doc.RootElement.GetProperty("balicky");
        foreach (JsonElement m in list.EnumerateArray())
        {
            string got;
            try { got = PluginPackage.Read(m.GetProperty("zip").GetBytesFromBase64(), key).ByAuthor ? "autor" : "cizi"; }
            catch (IOException) { got = "chyba"; }
            Assert.Equal((m.GetProperty("nazev").GetString(), m.GetProperty("stav").GetString()), (m.GetProperty("nazev").GetString(), got));
        }
        Fails("nesouhlasí", () => PluginPackage.Read(list[0].GetProperty("zip").GetBytesFromBase64()));
    }

    [Fact]
    public void ImportsMatchJava()
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(VectorFile("plugin-imports.json")));
        PluginPackage p = PluginPackage.Read(Zip(("doplnek.json", doc.RootElement.GetProperty("manifest").GetString()!), ("main.js", "")));
        foreach (JsonElement m in doc.RootElement.GetProperty("pripady").EnumerateArray())
        {
            string got;
            try { got = "ok " + PluginImport.Read(Encoding.UTF8.GetBytes(m.GetProperty("soubor").GetString()!), p).Count; }
            catch (IOException e) { got = e.Message; }
            Assert.Equal((m.GetProperty("nazev").GetString(), m.GetProperty("vysledek").GetString()), (m.GetProperty("nazev").GetString(), got));
        }
        Fails("velká", () => PluginImport.Read(Encoding.UTF8.GetBytes("{\"format\":\"notes-plugin-data/1\",\"plugin\":\"jan.lide\",\"records\":"
            + "[{\"collection\":\"osoby\",\"key\":\"a\",\"json\":\"" + new string('1', 180_001) + "\"}]}"), p));
        Fails("velký", () => PluginImport.Read(new byte[PluginImport.MaxFile + 1], p));
    }

    [Fact]
    public void RejectsBadPackages()
    {
        foreach (string n in new[] { "../x", "/x", "a//b", "a\\b", "A.js", "a/../b", ".x", "c:x" })
            Fails("název", () => PluginPackage.Read(Zip(("doplnek.json", Manifest("1")), ("main.js", ""), (n, ""))));
        Fails("chybí", () => PluginPackage.Read(new byte[] { 1, 2, 3 }));
        Fails("velký", () => PluginPackage.Read(Zip(("doplnek.json", Manifest("1")), ("main.js", new string('a', 10_000_001)))));
        Fails("mnoho", () => PluginPackage.Read(Zip(Enumerable.Range(0, 202).Select(i => ("f" + i, "")).ToArray())));
        Fails("dvakrát", () => PluginPackage.Read(Zip(("doplnek.json", Manifest("1")), ("main.js", ""), ("main.js", ""))));
        Assert.True(PluginPackage.CompareVersions("0.9.10", "0.9.9") > 0);
        Assert.Equal(0, PluginPackage.CompareVersions("1.0", "1"));
        Assert.Equal(0, PluginPackage.CompareVersions("0.9.10-lite", "0.9.10"));
    }

    [Fact]
    public void InstallUpdateUninstall()
    {
        string dir = Path.Combine(_dir, "doplnky");
        var s = new PluginStore(dir, "0.9.10", "windows");
        Assert.Empty(s.List());
        Fails("zařízení", () => s.Install(Pkg("1", platform: "android")));
        Fails("0.9.11", () => s.Install(Pkg("1", "0.9.11")));
        Assert.Empty(s.List());
        InstalledPlugin p = s.Install(Pkg("1.9"));
        Assert.True(p.Enabled);
        Assert.Matches("^[0-9a-f]{32}$", p.SpaceId);
        s.SetEnabled("con", false);
        Assert.Equal(p.SpaceId, s.Install(Pkg("1.10")).SpaceId);
        InstalledPlugin q = Assert.Single(new PluginStore(dir, "0.9.10", "windows").List());
        Assert.False(q.Enabled);
        Assert.Equal("1.10", q.Package.Version);
        Assert.Equal("// 1.10", Encoding.UTF8.GetString(q.Package.File("main.js")!));
        Fails("novější", () => s.Install(Pkg("1.9")));
        s.SetLocal("con", "k", "\"ž\"");
        s.SetLocal("con", "x", "1");
        s.SetLocal("con", "x", null);
        s.Uninstall("con", false);
        Assert.Equal("\"ž\"", s.GetLocal("con", "k"));
        Assert.Null(s.GetLocal("con", "x"));
        Assert.Null(s.Get("con"));
        Fails("není", () => s.SetEnabled("con", true));
        p = s.Install(Pkg("1.9"));
        Assert.True(p.Enabled);
        Assert.Equal(q.SpaceId, p.SpaceId);
        string shared = string.Concat(Enumerable.Repeat("ab", 16));
        s.SetSpace("con", shared);
        Assert.Equal(shared, s.Get("con")!.SpaceId);
        Fails("prostor", () => s.SetSpace("con", "x"));
        string state = Path.Combine(dir, "p-con.json");
        byte[] saved = File.ReadAllBytes(state);
        File.WriteAllBytes(state, Array.Empty<byte>());
        Assert.Null(s.Get("con"));
        Fails("stav", () => s.Install(Pkg("2")));
        File.WriteAllBytes(state, saved);
        s.Uninstall("con", true);
        Assert.Null(s.GetLocal("con", "k"));
        Assert.Empty(Directory.GetFiles(dir));
        Assert.NotEqual(shared, s.Install(Pkg("1")).SpaceId);
    }
}
