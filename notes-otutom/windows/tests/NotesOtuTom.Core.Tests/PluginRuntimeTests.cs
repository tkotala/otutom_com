using System.IO.Compression;
using System.Text;
using System.Text.Json;
using NotesOtuTom.Core.Engine;
using NotesOtuTom.Core.Plugins;
using Xunit;

namespace NotesOtuTom.Core.Tests;

/// <summary>Běh doplňku v Jint; stejný scénář jako tests/doplnky-runtime.js.</summary>
public sealed class PluginRuntimeTests
{
    private sealed class Memory : IPluginData
    {
        public readonly SortedDictionary<string, string> Rows = new(StringComparer.Ordinal);
        public IEnumerable<PluginEntry> All(string c) => Rows.Select(r => new PluginEntry(r.Key, r.Value, 1, "A"));
        public string? Get(string c, string key) => Rows.GetValueOrDefault(key);
        public void Put(string c, string key, string? json) { if (json == null) Rows.Remove(key); else Rows[key] = json; }
        public readonly SortedDictionary<string, List<string>> TagMap = new(StringComparer.Ordinal);
        public IReadOnlyDictionary<string, List<string>> Tags(string c) => TagMap;
        public IReadOnlyList<TagList.Entry> TagEntries(string c) => TagList.Merge(TagMap.Values.SelectMany(l => l).Select(t => new TagList.Entry(t, 1)));
        public bool SetTag(string c, IReadOnlyList<string> keys, string tag, bool on)
        {
            foreach (string k in keys)
            {
                if (!TagMap.TryGetValue(k, out List<string>? l)) TagMap[k] = l = new();
                TagList.Toggle(l, tag, on);
                if (l.Count == 0) TagMap.Remove(k);
            }
            return true;
        }
        public void RenameTag(string from, string to)
        {
            foreach (List<string> l in TagMap.Values.Where(l => TagList.Has(l, from))) { TagList.Toggle(l, from, false); TagList.Toggle(l, to, true); }
        }
        public void AdoptTags(string c, IReadOnlyDictionary<string, List<string>> tags, IReadOnlyList<string> names)
        {
            foreach ((string k, List<string> l) in tags) foreach (string t in l) SetTag(c, new[] { k }, t, true);
        }
        public string Device() => "Zkouška";
        public readonly Dictionary<string, string> Locals = new();
        public string? Local(string key) => Locals.GetValueOrDefault(key);
        public void SetLocal(string key, string? json) { if (json == null) Locals.Remove(key); else Locals[key] = json; }
    }

    private static PluginPackage Package(string code, string permissions = "\"data\"", string collection = "")
    {
        var o = new MemoryStream();
        using (var z = new ZipArchive(o, ZipArchiveMode.Create))
            foreach ((string name, string text) in new[] { ("main.js", code), ("doplnek.json",
                """{"id":"jan.lide","nazev":"L","verze":"1","autor":"A","minAplikace":"0.9.10","platformy":["windows"],"opravneni":["""
                + permissions + """],"vstup":"main.js","kolekce":[{"nazev":"Osoby","id":"osoby" """ + collection + "}]}") })
            {
                using Stream s = z.CreateEntry(name).Open();
                s.Write(Encoding.UTF8.GetBytes(text));
            }
        return PluginPackage.Read(o.ToArray());
    }

    private static JsonElement Body(JsonElement r, int i) => r.GetProperty("obrazovka").GetProperty("obsah")[i];
    private static int Fn(JsonElement e, string name) => e.GetProperty(name).GetProperty("$f").GetInt32();
    private static string? Error(JsonElement r) => r.TryGetProperty("chyba", out JsonElement e) ? e.GetString() : null;

    private sealed class OverviewMemory(params InstalledPlugin[] plugins) : IPluginOverview
    {
        public readonly Memory Rows = new();
        public IReadOnlyList<InstalledPlugin> Plugins() => plugins;
        public IPluginData Data(InstalledPlugin p) => Rows;
        public string Revision() => string.Join(",", Rows.Rows.Values);
    }

    /// <summary>Doplněk zná jazyk aplikace (od 0.9.53) a pomocný údaj hostitele nevidí.</summary>
    [Fact]
    public void Plugin_Knows_Language()
    {
        var r = new PluginRuntime(Package("notes.section(function () { return { nazev: notes.jazyk + ' ' + typeof __jazyk, obsah: [] }; });"), new Memory());
        Assert.Equal(Lang.Code + " undefined", r.Render().GetProperty("obrazovka").GetProperty("nazev").GetString());
    }

    /// <summary>notes.jwpub.articles: oprávnění a zkratka se ověří před sítí; skutečné stažení jen s NOTES_SIT=1.</summary>
    [Fact]
    public void Publication_Articles_On_Demand()
    {
        static JsonElement Get(PluginPackage p, string symbol, int issue) => JsonDocument.Parse(JwServerWork.FetchArticles(p, symbol, issue)).RootElement;
        PluginPackage ok = Package("1", "\"data\",\"json\",\"jwpub\"");
        Assert.Contains("oprávnění", Get(Package("1"), "w", 20260100).GetProperty("chyba").GetString());
        foreach (string s in new[] { "", "w&issue=1", "../w", "w\n" }) Assert.False(Get(ok, s, 0).GetProperty("ok").GetBoolean());
        Assert.False(Get(ok, "w", -1).GetProperty("ok").GetBoolean());
        if (Environment.GetEnvironmentVariable("NOTES_SIT") != "1") return;
        foreach ((string symbol, int issue) in new[] { ("w", 20260900), ("lff", 0) })
        {
            JsonElement r = Get(ok, symbol, issue);
            Assert.True(r.GetProperty("ok").GetBoolean(), r.ToString());
            Assert.True(r.GetProperty("clanky").GetArrayLength() > 3, symbol);
        }
        Assert.True(Get(ok, "neexistuje", 0).GetProperty("neni").GetBoolean());
        Assert.Empty(Directory.GetFiles(Path.GetTempPath(), "jwpub-*.jwpub"));
    }

    /// <summary>Server publikací přes hostitele (server_cti, server_uloz) jako tests/doplnky-server.sh: nastavení, sdílený záznam, vypnutí, oprávnění.</summary>
    [Fact]
    public void Publication_Server_Settings()
    {
        static JsonElement Call(PluginHost h, string r) => JsonDocument.Parse(h.Call(r)).RootElement;
        Assert.Contains("oprávnění", Error(Call(new PluginHost(Package("1"), new Memory()), """["server_cti"]""")));
        var data = new Memory();
        var host = new PluginHost(Package("1", "\"data\",\"json\",\"jwpub\""), data);
        JsonElement Settings() => Call(host, """["server_cti"]""").GetProperty("v").GetProperty("nastaveni");
        Assert.Equal(JsonValueKind.Null, Settings().ValueKind);
        static string Save(string time, string collection = "osoby") => JsonSerializer.Serialize(new[] { "server_uloz",
            "{\"cas\":\"" + time + "\",\"wifi\":true,\"nabijecka\":false,\"kolekce\":\"" + collection + "\"}" });
        Assert.Null(Error(Call(host, Save("14:00"))));
        string id = Settings().GetProperty("id").GetString()!;
        Assert.Equal("14:00", Settings().GetProperty("cas").GetString());
        Assert.False(Settings().GetProperty("nabijecka").GetBoolean());
        JsonElement shared = JsonDocument.Parse(data.Rows["server"]).RootElement;
        Assert.Equal("ceka", shared.GetProperty("stav").GetString());
        Assert.Equal("Zkouška", shared.GetProperty("zarizeni").GetString());
        Assert.Contains("HH:MM", Error(Call(host, Save("25:00"))));
        Assert.Contains("kolekci", Error(Call(host, Save("14:00", "jina"))));
        Assert.Contains("objekt", Error(Call(host, """["server_uloz","[]"]""")));
        Assert.Null(Error(Call(host, Save("3:05"))));
        Assert.Equal("03:05", Settings().GetProperty("cas").GetString());
        Assert.Equal(id, Settings().GetProperty("id").GetString()); // změna nastavení není nový server
        Assert.Null(Error(Call(host, """["server_uloz",null]""")));
        Assert.Equal(JsonValueKind.Null, Settings().ValueKind);
        Assert.Empty(data.Rows);
        Assert.Empty(data.Locals);
    }

    /// <summary>Přehled Doplňky (od 0.9.40) v Jint: záznam jen ze zapnutého doplňku, štítek, verš, otevření; cizí doplněk přehled číst nesmí.</summary>
    [Fact]
    public void Overview_Lists_Records_By_Tag_And_Verse()
    {
        const string code = "notes.section(function () { return { obsah: [{ typ: 'tlacitko', onClick: function () { notes.overview.plugins(); } }] }; });";
        PluginPackage pkg = Package(code, "\"data\",\"stitky\"", ",\"vypis\":{\"text\":[\"t\"],\"cas\":\"c\"}");
        InstalledPlugin overview = PluginRuntime.OverviewPlugin();
        Assert.Equal(PluginRuntime.Overview, overview.Package.Id);
        var data = new OverviewMemory(new InstalledPlugin(pkg, true, "a"));
        data.Rows.Rows["k1"] = """{"t":"Úvod\nMt 5:3 text","c":"2026-12-26"}""";
        data.Rows.SetTag("osoby", new[] { "k1" }, "Naděje", true);
        using var rt = new PluginRuntime(overview.Package, new Memory(), null, data);
        JsonElement r = rt.Render();
        Assert.False(r.TryGetProperty("chyba", out _), r.ToString());
        r = rt.Event(Fn(r.GetProperty("obrazovka").GetProperty("nahore")[1], "onChange"), "NADE");
        Assert.Equal("Naděje", Body(r, 0).GetProperty("polozky")[0].GetProperty("text").GetString());
        Assert.Equal("Záznamy: 1", Body(r, 0).GetProperty("polozky")[0].GetProperty("popis").GetString());
        r = rt.Event(Fn(Body(r, 0).GetProperty("polozky")[0], "onClick"));
        r = rt.Event(Fn(Body(r, 0), "onClick"));
        Assert.Equal("k1", r.GetProperty("ucinky")[0].GetProperty("data").GetProperty("klic").GetString());
        r = rt.Event(0);
        r = rt.Event(Fn(r.GetProperty("obrazovka").GetProperty("nahore")[0].GetProperty("polozky")[1], "onClick"));
        Assert.Equal("Matouš", Body(r, 0).GetProperty("polozky")[0].GetProperty("text").GetString());

        using var off = new PluginRuntime(overview.Package, new Memory(), null, new OverviewMemory(new InstalledPlugin(pkg, false, "a")));
        Assert.Equal("prazdno", Body(off.Render(), 0).GetProperty("typ").GetString());

        using var foreign = new PluginRuntime(pkg, new Memory());
        Assert.Contains("přehledu", foreign.Event(Fn(Body(foreign.Render(), 0), "onClick")).GetProperty("chyba").GetString());
    }

    /// <summary>Společné štítky (od 0.9.37); stejný scénář jako tests/doplnky-runtime.js.</summary>
    [Fact]
    public void Tags()
    {
        string code = File.ReadAllText(PluginStoreTests.VectorFile("plugin-tags.js"));
        using (var no = new PluginRuntime(Package(code), new Memory())) Assert.Contains("oprávnění ke štítkům", Error(no.Render()));
        using var rt = new PluginRuntime(Package(code, "\"data\",\"stitky\""), new Memory());
        JsonElement r = rt.Render();
        Assert.Equal("[[],{}]", Body(r, 0).GetProperty("text").GetString());
        r = rt.Event(Fn(Body(r, 1), "onClick"));
        Assert.Equal("""[[{"name":"Naši","count":2}],{"k1":["Naši"],"k2":["Naši"]}]""", Body(r, 0).GetProperty("text").GetString());
        Assert.Contains("klíč", Error(rt.Event(Fn(Body(r, 2), "onClick"))));
        r = rt.Render();
        JsonElement e = rt.Event(Fn(Body(r, 3), "onClick")).GetProperty("ucinky")[0];
        Assert.Equal("stitky", e.GetProperty("druh").GetString());
        Assert.Equal("hotovo", rt.Event(Fn(e.GetProperty("data"), "onHotovo")).GetProperty("ucinky")[0].GetProperty("data").GetString());
        r = rt.Render();
        e = rt.Event(Fn(Body(r, 4), "onClick")).GetProperty("ucinky")[0];
        Assert.Equal(TagList.None, e.GetProperty("data").GetProperty("vybrane")[0].GetString());
        Assert.Equal("A,B", rt.Event(Fn(e.GetProperty("data"), "onHotovo"), new List<string> { "A", "B" }).GetProperty("ucinky")[0].GetProperty("data").GetString());
    }

    [Fact]
    public void ScreensEventsDialogsAndData()
    {
        var data = new Memory();
        using var rt = new PluginRuntime(Package(File.ReadAllText(PluginStoreTests.VectorFile("plugin-runtime.js"))), data);
        JsonElement r = rt.Render();
        Assert.Null(Error(r));
        Assert.Equal("Lidé", r.GetProperty("obrazovka").GetProperty("nazev").GetString());
        Assert.False(r.GetProperty("zpet").GetBoolean());
        Assert.Equal("undefined,undefined,undefined,undefined", Body(r, 7).GetProperty("text").GetString());
        Assert.Equal("seznam", Body(r, 8).GetProperty("typ").GetString());

        r = rt.Event(Fn(Body(r, 2), "onClick"));
        Assert.Equal("Žofie 👩 \"x\"\u2028", Body(r, 8).GetProperty("polozky")[0].GetProperty("text").GetString());
        Assert.Matches("^[0-9a-f]{32}$", Assert.Single(data.Rows).Key);

        Assert.False(rt.Event(Fn(Body(r, 1), "onChange"), "x").TryGetProperty("obrazovka", out _));
        JsonElement f = rt.Event(Fn(Body(r, 0), "onChange"), "nic\u2029'\"");
        Assert.Equal(0, Body(f, 8).GetProperty("polozky").GetArrayLength());
        Assert.Equal("nic\u2029'\"", Body(f, 0).GetProperty("hodnota").GetString());
        r = rt.Event(Fn(Body(f, 0), "onChange"), "");

        foreach ((int i, string part) in new[] { (3, "schválně"), (4, "kolekci jina"), (5, "klíč"), (6, "hodnota") })
        {
            r = rt.Event(Fn(Body(r, i), "onClick"));
            Assert.Contains(part, Error(r));
            Assert.Equal("Lidé", r.GetProperty("obrazovka").GetProperty("nazev").GetString());
        }
        Assert.Single(data.Rows);

        int stale = Fn(Body(r, 2), "onClick");
        r = rt.Event(Fn(Body(r, 8).GetProperty("polozky")[0], "onClick"));
        Assert.True(r.GetProperty("zpet").GetBoolean());
        r = rt.Event(stale);
        Assert.Single(data.Rows);
        r = rt.Event(Fn(Body(r, 0), "onClick"));
        JsonElement d = r.GetProperty("ucinky")[0];
        Assert.Equal("text", d.GetProperty("druh").GetString());
        // Překreslení kvůli datům z jiného zařízení nesmí zneplatnit otevřený dialog.
        rt.Render();
        r = rt.Event(Fn(d.GetProperty("data"), "onAno"), "Eva");
        Assert.Equal("Eva", r.GetProperty("obrazovka").GetProperty("nazev").GetString());
        Assert.Equal("Uloženo", r.GetProperty("ucinky")[0].GetProperty("data").GetString());
        r = rt.Event(Fn(Body(r, 1), "onClick"));
        r = rt.Event(Fn(r.GetProperty("ucinky")[0].GetProperty("data"), "onAno"));
        Assert.Empty(data.Rows);
        Assert.False(r.GetProperty("zpet").GetBoolean());
        Assert.Equal(0, r.GetProperty("ucinky").GetArrayLength());
        Assert.False(rt.Event(0).GetProperty("zpet").GetBoolean());
    }

    [Fact]
    public void ScreenNumbersAndLocalValues()
    {
        var data = new Memory();
        const string code = """
            function druha() { return { nazev: 'B', obsah: [{ typ: 'tlacitko', onClick: function () { notes.ui.replace(druha); } }] }; }
            notes.section(function () { return { nazev: String(notes.local.get('k')), obsah: [
              { typ: 'tlacitko', onClick: function () { notes.ui.open(druha); } },
              { typ: 'tlacitko', onClick: function () { notes.local.put('k', { a: 'ž' }); } },
              { typ: 'tlacitko', onClick: function () { notes.local.put('k', null); } },
              { typ: 'tlacitko', onClick: function () { notes.local.put('a/b', 1); } }] }; });
            """;
        // Místní hodnoty nejsou sdílená data, oprávnění nepotřebují.
        using var rt = new PluginRuntime(Package(code, ""), data);
        int No(JsonElement r) => r.GetProperty("cislo").GetInt32();
        JsonElement first = rt.Render();
        Assert.Equal(No(first), No(first = rt.Render()));
        JsonElement second = rt.Event(Fn(Body(first, 0), "onClick"));
        Assert.NotEqual(No(first), No(second));
        Assert.NotEqual(No(second), No(rt.Event(Fn(Body(second, 0), "onClick"))));
        JsonElement r = rt.Event(0);
        Assert.Equal(No(first), No(r));
        r = rt.Event(Fn(Body(r, 1), "onClick"));
        Assert.Equal("""{"a":"ž"}""", data.Locals["k"]);
        Assert.Equal("[object Object]", r.GetProperty("obrazovka").GetProperty("nazev").GetString());
        r = rt.Event(Fn(Body(r, 2), "onClick"));
        Assert.Empty(data.Locals);
        Assert.Contains("klíč", Error(rt.Event(Fn(Body(r, 3), "onClick"))));
    }

    [Fact]
    public void SettingsScreen()
    {
        var data = new Memory();
        const string code = """
            notes.section(function () { return { nazev: 'A', obsah: [] }; });
            notes.settings(function () { return { nazev: 'Nastavení', obsah: [] }; });
            """;
        using var rt = new PluginRuntime(Package(code, ""), data);
        JsonElement r = rt.Render();
        Assert.True(r.GetProperty("nastaveni").GetBoolean());
        r = rt.Settings();
        Assert.Equal("Nastavení", r.GetProperty("obrazovka").GetProperty("nazev").GetString());
        Assert.False(r.GetProperty("nastaveni").GetBoolean());
        Assert.True(r.GetProperty("zpet").GetBoolean());
        // Podruhé se nastavení nevnoří.
        Assert.True(rt.Settings().GetProperty("zpet").GetBoolean());
        r = rt.Event(0);
        Assert.Equal("A", r.GetProperty("obrazovka").GetProperty("nazev").GetString());
        Assert.True(r.GetProperty("nastaveni").GetBoolean());
        using var bez = new PluginRuntime(Package("notes.section(function(){ return {nazev: 'B', obsah: []} })", ""), data);
        Assert.False(bez.Render().TryGetProperty("nastaveni", out _));
    }

    /// <summary>onZpet (od 0.9.33): Zpět rozhodne obrazovka; chyba v něm uživatele neuvězní.</summary>
    [Fact]
    public void BackAsksScreenFirst()
    {
        var data = new Memory();
        const string code = """
            var zmena = true;
            function form() { return { nazev: 'Formulář', obsah: [], onZpet: function () {
              if (zmena) notes.ui.confirm({ nazev: 'Uložit změny?', onAno: function () { notes.ui.back(); }, onNe: function () { zmena = false; } });
              else notes.ui.back();
            } }; }
            function vada() { return { nazev: 'Vada', obsah: [], onZpet: function () { throw new Error('schválně'); } }; }
            notes.section(function () { return { nazev: 'A', onZpet: function () { throw new Error('úvod'); }, obsah: [
              { typ: 'tlacitko', onClick: function () { notes.ui.open(form); } },
              { typ: 'tlacitko', onClick: function () { notes.ui.open(vada); } }] }; });
            """;
        using var rt = new PluginRuntime(Package(code, ""), data);
        string? Title(JsonElement e) => e.GetProperty("obrazovka").GetProperty("nazev").GetString();
        JsonElement r = rt.Event(0); // úvodní obrazovka se nezavírá, onZpet se nevolá
        Assert.Null(Error(r));
        r = rt.Event(Fn(Body(r, 0), "onClick"));
        r = rt.Event(0);
        Assert.Equal("Formulář", Title(r));
        JsonElement ask = r.GetProperty("ucinky")[0];
        Assert.Equal("Uložit změny?", ask.GetProperty("data").GetProperty("nazev").GetString());
        r = rt.Event(Fn(ask.GetProperty("data"), "onNe"));
        Assert.Equal("Formulář", Title(r));
        r = rt.Event(0);
        Assert.Equal("A", Title(r));
        r = rt.Event(Fn(Body(r, 1), "onClick"));
        Assert.Equal("Vada", Title(r));
        r = rt.Event(0);
        Assert.Equal("A", Title(r));
        Assert.Contains("schválně", Error(r));
    }

    [Fact]
    public void BadPluginsAreContained()
    {
        var data = new Memory();
        Assert.Contains("neodpovídá", Assert.Throws<IOException>(() =>
            new PluginRuntime(Package("for(;;);"), data, TimeSpan.FromMilliseconds(300))).Message);
        Assert.Throws<IOException>(() => new PluginRuntime(Package("tohle není js"), data));
        Assert.Throws<IOException>(() => new PluginRuntime(Package("System.IO.File.Exists('x')"), data));
        using (var rt = new PluginRuntime(Package("var a = 1;"), data))
            Assert.Contains("žádnou obrazovku", Error(rt.Render()));
        using (var rt = new PluginRuntime(Package("function f(){return f()} notes.section(f)"), data))
            Assert.ThrowsAny<IOException>(() => Error(rt.Render()) is { } e ? throw new IOException(e) : 0);
        using (var rt = new PluginRuntime(Package("notes.section(function(){ return {nazev: String(notes.data.all('osoby'))} })", ""), data))
            Assert.Contains("oprávnění", Error(rt.Render()));
    }
}
