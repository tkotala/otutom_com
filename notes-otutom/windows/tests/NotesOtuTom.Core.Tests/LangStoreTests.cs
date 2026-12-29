using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using NotesOtuTom.Core.Plugins;
using Xunit;

namespace NotesOtuTom.Core.Tests;

/// <summary>Jazyky; stejné případy jako tests/LangTest.java a tests/LangStoreTest.java.</summary>
public sealed class LangStoreTests : IDisposable
{
    private const string De = "{\"kod\":\"de\",\"nazev\":\"Deutsch\",\"verze\":\"0.9.49\",\"texty\":{\"Zpět\":\"Zurück\"}}";
    private readonly string _dir = Directory.CreateTempSubdirectory("notes-jazyky-").FullName;
    private readonly ECDsa _key = Crypto.GenerateKeyPair();

    public void Dispose()
    {
        Lang.Load(null);
        _key.Dispose();
        Directory.Delete(_dir, true);
    }

    private PluginPackage Pack(string id, string json)
    {
        var files = new Dictionary<string, byte[]>
        {
            ["doplnek.json"] = Encoding.UTF8.GetBytes($$"""{"id":"{{id}}","nazev":"Deutsch","verze":"0.9.49","autor":"A","minAplikace":"0.9.49","platformy":["android","windows"],"jazyk":"de","vstup":"jazyk.json"}"""),
            ["jazyk.json"] = Encoding.UTF8.GetBytes(json)
        };
        files["podpis"] = Crypto.Sign(_key, PluginPackage.SignedData(files));
        var o = new MemoryStream();
        using (var z = new ZipArchive(o, ZipArchiveMode.Create))
            foreach (var f in files)
            {
                using Stream s = z.CreateEntry(f.Key).Open();
                s.Write(f.Value);
            }
        return PluginPackage.Read(o.ToArray(), Crypto.Hex(Crypto.EncodePublic(_key)));
    }

    [Fact]
    public void Assets_Are_Translated()
    {
        Lang.Load("{\"kod\":\"fr\",\"texty\":{\"Zpět\":\"l'a\\\\b\\nc\",\"Dál\":\"<&\"}}");
        Assert.Equal("x(tr('l\\'a\\\\b\\nc'), 'Zpět')", Lang.Asset("a.js", "x(tr('Zpět'), 'Zpět')"));
        Assert.Equal("<html lang=\"fr\"><b data-t>&lt;&amp;</b>", Lang.Asset("a.html", "<html lang=\"cs\"><b data-t>Dál</b>"));
        Assert.Equal("tr('Zpět')", Lang.Asset("a.css", "tr('Zpět')"));
    }

    /// <summary>Překlad názvu doplňku (od 0.9.53): jazyk aplikace, pak angličtina, pak původní; Name se nemění, porovnává se s ním mezi zařízeními.</summary>
    [Fact]
    public void Plugin_Title_Follows_Language()
    {
        var o = new MemoryStream();
        using (var z = new ZipArchive(o, ZipArchiveMode.Create))
            foreach (var (name, text) in new[] { ("main.js", ""), ("doplnek.json", """{"id":"con","nazev":"Test","verze":"1","autor":"A","minAplikace":"0.9.10","platformy":["windows"],"vstup":"main.js","sekce":{"nazev":"Sekce"},"preklady":{"en":{"nazev":"Exam","sekce":"Section"},"de":{"nazev":"Probe"}}}""") })
            {
                using Stream s = z.CreateEntry(name).Open();
                s.Write(Encoding.UTF8.GetBytes(text));
            }
        PluginPackage p = PluginPackage.Read(o.ToArray());
        Assert.Equal(("Test", "Sekce"), (p.Title, p.SectionTitle));
        Lang.Load("{\"kod\":\"de\",\"texty\":{}}");
        Assert.Equal(("Probe", "Section", "Test"), (p.Title, p.SectionTitle, p.Name));
        Lang.Load("{\"kod\":\"pl\",\"texty\":{}}");
        Assert.Equal("Exam", p.Title);
    }

    [Fact]
    public void Language_Is_Resolved_Installed_And_Survives_Damage()
    {
        var s = new LangStore(Path.Combine(_dir, "j"));
        Assert.Equal(new[] { "cs", "cs", "en", "cs", "en" }, new[] { s.Resolve("", "cs-CZ"), s.Resolve("", "sk-SK"), s.Resolve("", "de-AT"), s.Resolve("de", "cs"), s.Resolve("en", "cs") });
        Assert.Equal(new[] { "no", "pt", "" }, new[] { LangStore.SystemCode("nb-NO"), LangStore.SystemCode("pt_BR"), LangStore.SystemCode(null) });
        Assert.Equal(new[] { "da", "de", "es", "fr", "it", "nl", "no", "pl", "pt", "ro", "sk", "fi", "sv" }, LangStore.Web.Select(w => w.Code));
        Assert.Equal("Svenska", LangStore.Name("sv"));
        PluginPackage p = Pack("otutom.jazyk.de", De);
        Assert.Contains("0.9.49", Assert.ThrowsAny<IOException>(() => s.Install(p, "0.9.48-win")).Message);
        Assert.Equal("de", s.Install(p, "0.9.49-win"));
        Assert.Equal(new[] { "de" }, s.Installed());
        Assert.Equal("0.9.49", s.Version("de"));
        Assert.Equal("de", s.Resolve("", "de-AT"));
        Assert.Null(s.Apply("de"));
        Assert.Equal(new[] { "Zurück", "Close" }, new[] { Lang.T("Zpět"), Lang.T("Zavřít") });
        Assert.ThrowsAny<IOException>(() => s.Install(Pack("otutom.jazyk.de", De.Replace("\"de\"", "\"fr\"")), "0.9.49"));
        Assert.ThrowsAny<IOException>(() => Pack("otutom.neco", De));
        File.WriteAllText(Path.Combine(_dir, "j", "de.json"), "{");
        Assert.NotNull(s.Apply("de"));
        Assert.Equal(new[] { "en", "Close" }, new[] { Lang.Code, Lang.T("Zavřít") });
        Assert.Null(s.Version("de"));
        Assert.Null(s.Apply("cs"));
        Assert.Equal("Zavřít", Lang.T("Zavřít"));
    }
}
