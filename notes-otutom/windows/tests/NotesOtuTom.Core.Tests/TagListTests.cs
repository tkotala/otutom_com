using System.Text.Json;
using NotesOtuTom.Core.Engine;
using Xunit;

namespace NotesOtuTom.Core.Tests;

/// <summary>Okno štítků; stejné případy jako tests/TagListTest.java (vectors/tag-list.json).</summary>
public sealed class TagListTests
{
    [Fact]
    public void Shared_Vectors()
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(PluginStoreTests.VectorFile("tag-list.json")));
        JsonElement v = doc.RootElement;
        foreach (JsonElement c in v.GetProperty("clean").EnumerateArray()) Assert.Equal(c[1].GetString(), TagList.Clean(c[0].GetString()));
        foreach (JsonElement c in v.GetProperty("norm").EnumerateArray()) Assert.Equal(c[1].GetString(), TagList.Norm(c[0].GetString()));
        foreach (JsonElement c in v.GetProperty("merge").EnumerateArray())
            Assert.Equal(Entries(c.GetProperty("vysledek")), TagList.Merge(Entries(c.GetProperty("vstup"))));
        List<TagList.Entry> all = TagList.Merge(Entries(v.GetProperty("seznam")));
        foreach (JsonElement c in v.GetProperty("show").EnumerateArray())
            Assert.Equal(Strings(c.GetProperty("vysledek")),
                TagList.Show(all, c.GetProperty("hledat").GetString(), Strings(c.GetProperty("nahore")), c.GetProperty("jen").GetString()).Select(e => e.Name));
        foreach (JsonElement c in v.GetProperty("find").EnumerateArray())
            Assert.Equal(c[2].GetString(), TagList.Find(all, c[0].GetString()!, c[1].GetString())?.Name);
        foreach (JsonElement c in v.GetProperty("matches").EnumerateArray())
            Assert.Equal(c[2].GetBoolean(), TagList.Matches(Strings(c[0]), Strings(c[1])));
        foreach (JsonElement c in v.GetProperty("toggle").EnumerateArray())
        {
            List<string> l = Strings(c[0]);
            TagList.Toggle(l, c[1].GetString()!, c[2].GetBoolean());
            Assert.Equal(Strings(c[3]), l);
        }
        foreach (JsonElement c in v.GetProperty("count").EnumerateArray())
            Assert.Equal(c[1].GetString(), TagList.Count(c[0].GetInt32(), "zpráva", "zprávy", "zpráv"));
        foreach (JsonElement c in v.GetProperty("preview").EnumerateArray())
            Assert.Equal((c[1].GetString()!, c[2].GetString()!), TagList.Preview(c[0].GetString()!));
    }

    private static List<TagList.Entry> Entries(JsonElement e) =>
        e.EnumerateArray().Select(x => new TagList.Entry(x[0].GetString()!, x[1].GetInt32())).ToList();

    private static List<string> Strings(JsonElement e) => e.EnumerateArray().Select(x => x.GetString()!).ToList();
}
