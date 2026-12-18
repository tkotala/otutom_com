using System.Text.Json.Nodes;
using NotesOtuTom.Core.Plugins;
using Xunit;

namespace NotesOtuTom.Core.Tests;

/// <summary>Rozbor RSS/Atom shodně s Javou (tests/RssTest.java): windows/vectors/rss/*.xml → rss.json.</summary>
public class RssFeedTests
{
    [Fact]
    public void FeedsMatchJava()
    {
        string dir = Path.GetDirectoryName(PluginStoreTests.VectorFile("rss/rss.json"))!;
        JsonNode want = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "rss.json")))!;
        foreach (string f in Directory.GetFiles(dir, "*.xml"))
        {
            string name = Path.GetFileName(f);
            JsonNode got = JsonNode.Parse(RssFeed.Parse(File.ReadAllBytes(f)))!;
            Assert.True(JsonNode.DeepEquals(want[name], got), name + ": " + got.ToJsonString());
        }
    }
}
