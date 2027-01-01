using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using NotesOtuTom.Core.Plugins;
using Xunit;

namespace NotesOtuTom.Core.Tests;

/// <summary>JwPub a JsonFeed shodně s Javou (tests/JwPubTest.java): windows/vectors/jwpub.json.</summary>
public class JwPubTests
{
    private static MemoryStream Zip(params string[] files)
    {
        var b = new MemoryStream();
        using (var z = new ZipArchive(b, ZipArchiveMode.Create, true))
        {
            for (int i = 0; i < files.Length; i += 2)
            {
                using Stream s = z.CreateEntry(files[i]).Open();
                s.Write(Encoding.UTF8.GetBytes(files[i + 1]));
            }
        }
        return new MemoryStream(b.ToArray());
    }

    private static void Same(string name, string got, JsonNode? want) =>
        Assert.True(JsonNode.DeepEquals(want, JsonNode.Parse(got)), name + ": " + got);

    [Fact]
    public void ManifestsMatchJava()
    {
        foreach (JsonNode? c in JsonNode.Parse(File.ReadAllText(PluginStoreTests.VectorFile("jwpub.json")))!.AsArray())
        {
            Same((string)c!["nazev"]!, JwPub.Read(Zip("contents", "x", "manifest.json", (string)c["manifest"]!)), c["vysledek"]);
        }
        JsonNode bad = JsonNode.Parse("""{"ok":false,"chyba":"Soubor není publikace .jwpub."}""")!;
        Same("bez manifestu", JwPub.Read(Zip("contents", "x")), bad);
        Same("není zip", JwPub.Read(new MemoryStream(new byte[] { 1, 2, 3 })), bad);
        Same("velký manifest", JwPub.Read(Zip("manifest.json", new string(' ', JwPub.MaxManifest + 1))), bad);
    }

    [Fact]
    public void ArticlesComeFromDatabase()
    {
        JsonArray want = JsonNode.Parse(File.ReadAllText(PluginStoreTests.VectorFile("jwpub-clanky.json")))!["vysledek"]!.AsArray();
        JsonNode got = JsonNode.Parse(JwPub.Read(File.OpenRead(PluginStoreTests.VectorFile("jwpub-vzor.jwpub"))))!;
        Assert.Equal("fg", (string)got["symbol"]!);
        Assert.True(JsonNode.DeepEquals(want, got["clanky"]), got.ToJsonString());
        foreach (JsonNode? x in want) x!.AsObject().Remove("d"); // starší soubory sloupec ContextTitle nemají
        got = JsonNode.Parse(JwPub.Read(File.OpenRead(PluginStoreTests.VectorFile("jwpub-vzor-stary.jwpub"))))!;
        Assert.True(JsonNode.DeepEquals(want, got["clanky"]), got.ToJsonString());
    }

    /// <summary>Server publikací čte tutéž databázi: bez obálky a tiráže, otisk bez rejstříku je z obsahu.</summary>
    [Fact]
    public void ServerReadsArticles()
    {
        string db = Path.GetTempFileName();
        try
        {
            foreach (string name in new[] { "jwpub-vzor.jwpub", "jwpub-vzor-stary.jwpub" })
            {
                File.Delete(db);
                using (Stream s = File.OpenRead(PluginStoreTests.VectorFile(name))) Assert.StartsWith("{\"ok\":true", JwPub.Read(s, db));
                using (var k = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + db + ";Pooling=False")) // vzor sloupec s obsahem nemá, skutečné soubory ano
                {
                    k.Open();
                    using var c = k.CreateCommand();
                    c.CommandText = "ALTER TABLE Document ADD COLUMN Content BLOB";
                    c.ExecuteNonQuery();
                }
                List<JwServer.Article> l = JwServerWork.Articles(db);
                Assert.Equal(new long[] { 1102012152, 1102012153 }, l.Select(a => a.Id));
                Assert.Equal("Lekce 1 Co je dobrá zpráva?", l[0].Title);
                Assert.All(l, a => Assert.Matches("^[or][0-9a-f]{16,}$", a.Print));
            }
        }
        finally { File.Delete(db); }
    }

    [Fact]
    public void JsonFeedChecksText()
    {
        Same("json", JsonFeed.Parse(Encoding.UTF8.GetBytes("\uFEFF{\"a\":[1,\"ž\"]}")), JsonNode.Parse("""{"ok":true,"data":{"a":[1,"ž"]}}"""));
        foreach (byte[] x in new[] { Array.Empty<byte>(), "<html>"u8.ToArray(), new byte[] { (byte)'"', 0xff, (byte)'"' } })
        {
            Same("neplatný json", JsonFeed.Parse(x), JsonNode.Parse("""{"ok":false,"chyba":"Odpověď není platný JSON."}"""));
        }
    }
}
