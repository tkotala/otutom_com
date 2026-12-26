using System.Text.Json.Nodes;
using Xunit;

namespace NotesOtuTom.Core.Tests;

/// <summary>Links shodně s Javou (tests/LinksTest.java): windows/vectors/links.json.</summary>
public class LinksTests
{
    [Fact]
    public void AddressesMatchJava()
    {
        foreach (JsonNode? c in JsonNode.Parse(File.ReadAllText(PluginStoreTests.VectorFile("links.json")))!.AsArray())
        {
            string t = (string)c!["text"]!;
            Assert.Equal(c["odkazy"]!.AsArray().Select(x => (string)x!), Links.Find(t).Select(f => t[f.Start..f.End]));
        }
    }
}
