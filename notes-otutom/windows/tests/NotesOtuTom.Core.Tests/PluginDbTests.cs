using Microsoft.Data.Sqlite;
using NotesOtuTom.Core;
using NotesOtuTom.Core.Data;
using NotesOtuTom.Core.Engine;
using Xunit;

namespace NotesOtuTom.Core.Tests;

/// <summary>Tabulka plugin_data: pořadí verzí, stránkování, kolekce, mazání a přechod ze starší databáze.</summary>
public sealed class PluginDbTests : IDisposable
{
    private const string Plugin = "otutom.lide";
    private static readonly string Space = new('a', 32);
    private static readonly string Other = new('b', 32);
    private static readonly string Author = new('c', 32);
    private readonly string _dir = Directory.CreateTempSubdirectory("notes-plugin-").FullName;
    private readonly Db _db;

    public PluginDbTests() => _db = new Db(DbPath);

    private string DbPath => Path.Combine(_dir, "test.db");

    public void Dispose()
    {
        _db.Dispose();
        Directory.Delete(_dir, true);
    }

    private static PluginRecord Rec(string collection, string key, string json, long updated,
        bool deleted = false, string? space = null)
        => new(space ?? Space, Plugin, collection, key, json, updated, deleted, Author, "Alice");

    private static bool Put(Db db, PluginRecord r) => db.PutPluginRecord(r, PluginCodec.Digest(r), new byte[] { 1, 2, 3 });

    [Fact]
    public void NewerWinsAndOlderIsIgnored()
    {
        Assert.True(Put(_db, Rec("osoby", "x", "{\"v\":2}", 20)));
        Assert.False(Put(_db, Rec("osoby", "x", "{\"v\":1}", 10)));
        Assert.False(Put(_db, Rec("osoby", "x", "{\"v\":2}", 20)));
        Assert.Equal("{\"v\":2}", _db.GetPluginRecord(Space, Plugin, "osoby/x")!.Record.Json);
        Assert.True(Put(_db, Rec("osoby", "x", "", 30, true)));
        Assert.Empty(_db.GetPluginCollection(Space, Plugin, "osoby"));
        Assert.True(_db.GetPluginRecord(Space, Plugin, "osoby/x")!.Record.Deleted);
        Assert.False(Put(_db, Rec("osoby", "x", "{\"v\":2}", 20)));
    }

    /// <summary>Společné štítky u záznamů (od 0.9.37): počty jen u platných záznamů, přejmenování odjinud, převzetí, starší protějšek.</summary>
    [Fact]
    public void RecordsShareTagsWithMessages()
    {
        foreach (string k in new[] { "a", "b", "c" }) Put(_db, Rec("poznamky", k, "{}", 1));
        Put(_db, Rec("poznamky_osoby", "a", "{}", 1));
        Put(_db, Rec("poznamky", "a", "{}", 1, false, Other));
        string scope = Db.PluginTagScope(Space, Plugin, "poznamky");
        _db.SetTags("zpráva", new List<string> { "Víra" });
        _db.AdoptPluginTags(scope, new Dictionary<string, List<string>> { ["a"] = new() { "víra", "láska" }, ["b"] = new() { "Láska" } }, new[] { "Nepoužitý" });
        Assert.Equal(new[] { new TagList.Entry("Láska", 2), new TagList.Entry("Nepoužitý", 0), new TagList.Entry("Víra", 1) }, _db.TagEntries(scope));
        Assert.Equal(new[] { "Láska", "Víra" }, _db.GetPluginTags(scope)["a"]);
        Assert.Equal(1, _db.CountUntagged(scope));
        // Jiná kolekce ani jiný prostor se do počtů nepletou.
        Assert.Empty(_db.GetPluginTags(Db.PluginTagScope(Space, Plugin, "poznamky_osoby")));
        Assert.Empty(_db.GetPluginTags(Db.PluginTagScope(Other, Plugin, "poznamky")));
        Assert.True(_db.SetTag(Db.PluginTagScope(Other, Plugin, "poznamky"), new[] { "a" }, "Láska", true));
        Assert.Equal((0, 0, 3), _db.TagUse("láska"));

        _db.ReplaceTag("Víra", "Důvěra");
        Assert.Equal(new[] { "Důvěra", "Láska" }, _db.GetPluginTags(scope)["a"]);
        _db.SetTag(scope, new[] { "a", "c" }, "Láska", false);
        _db.AdoptPluginTags(scope, new Dictionary<string, List<string>> { ["a"] = new() { "Láska", "Víra" } }, Array.Empty<string>());
        Assert.Equal(new[] { "Důvěra" }, _db.GetPluginTags(scope)["a"]);
        _db.ReplaceTag("Důvěra", null);
        Assert.Equal(new[] { "b" }, _db.GetPluginTags(scope).Keys);
        // Smazaný záznam z počtů zmizí a po obnovení má štítky zpět.
        Put(_db, Rec("poznamky", "b", "", 2, true));
        Assert.Empty(_db.GetPluginTags(scope));
        Assert.Equal(0, _db.TagEntries(scope)[0].Count);
        Put(_db, Rec("poznamky", "b", "{}", 3));
        Assert.Equal(new[] { "Láska" }, _db.GetPluginTags(scope)["b"]);
        // Protějšek před 0.9.37 o řádcích doplňků neví.
        int all = Enumerable.Range(0, TagSync.Buckets).Sum(b => _db.TagKnown(b).Count), old = Enumerable.Range(0, TagSync.Buckets).Sum(b => _db.TagKnown(b, false).Count);
        Assert.True(old > 0 && old < all);
        Assert.False(_db.TagSums().SequenceEqual(_db.TagSums(false)));
    }

    [Fact]
    public void SameTimeConvergesRegardlessOfOrder()
    {
        PluginRecord a = Rec("osoby", "x", "{\"v\":\"a\"}", 5), b = Rec("osoby", "x", "{\"v\":\"b\"}", 5);
        PluginRecord a2 = Rec("osoby", "x", a.Json, 5, false, Other), b2 = Rec("osoby", "x", b.Json, 5, false, Other);
        // Stejná dvojice ve dvou prostorech a opačném pořadí; otisk prostor zahrnuje, proto se porovnává uvnitř prostoru.
        Put(_db, a); Put(_db, b);
        string first = _db.GetPluginRecord(Space, Plugin, "osoby/x")!.Record.Json;
        Put(_db, a2); Put(_db, b2);
        string third = _db.GetPluginRecord(Other, Plugin, "osoby/x")!.Record.Json;
        _db.DeleteGroup(Space); _db.DeleteGroup(Other);
        Put(_db, b); Put(_db, a);
        Assert.Equal(first, _db.GetPluginRecord(Space, Plugin, "osoby/x")!.Record.Json);
        Put(_db, b2); Put(_db, a2);
        Assert.Equal(third, _db.GetPluginRecord(Other, Plugin, "osoby/x")!.Record.Json);
    }

    [Fact]
    public void PagesAndCollectionsUseAsciiOrder()
    {
        foreach (string key in new[] { "a", "Z", "b", "_", "0" }) Put(_db, Rec("osoby", key, "{}", 1));
        Put(_db, Rec("osoby2", "a", "{}", 1));
        Put(_db, Rec("osoby_x", "a", "{}", 1));
        string[] expected = { "osoby/0", "osoby/Z", "osoby/_", "osoby/a", "osoby/b", "osoby2/a", "osoby_x/a" };
        Assert.Equal(expected, expected.OrderBy(x => x, StringComparer.Ordinal));
        Assert.Equal(expected.Take(5), _db.GetPluginCollection(Space, Plugin, "osoby").Select(x => x.Record.Position));
        var all = new List<string>();
        string after = "";
        while (_db.GetPluginPage(Space, Plugin, after, 2) is { Count: > 0 } page)
        {
            all.AddRange(page.Select(x => x.Record.Position));
            after = all[^1];
        }
        Assert.Equal(expected, all);
        Assert.Equal(new[] { Plugin }, _db.GetPluginIds(Space));
    }

    [Fact]
    public void DeletingSpaceKeepsOthers()
    {
        Put(_db, Rec("osoby", "x", "{}", 1));
        Put(_db, Rec("osoby", "x", "{}", 1, false, Other));
        _db.DeleteGroup(Space);
        Assert.Empty(_db.GetPluginIds(Space));
        Assert.Single(_db.GetPluginIds(Other));
        _db.ClearAll();
        Assert.Empty(_db.GetPluginIds(Other));
    }

    [Fact]
    public void UpgradesVersion8()
    {
        _db.SetContactAppVersion("peer", "0.9.9");
        _db.Dispose();
        using (var c = new SqliteConnection($"Data Source={DbPath};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "DROP TABLE plugin_data; PRAGMA user_version=8";
            cmd.ExecuteNonQuery();
        }
        using var db = new Db(DbPath);
        Assert.True(Put(db, Rec("osoby", "x", "{}", 1)));
        Assert.Equal("0.9.9", db.GetContactAppVersion("peer"));
    }
}
