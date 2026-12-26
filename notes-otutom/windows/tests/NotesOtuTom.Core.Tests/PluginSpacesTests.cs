using System.IO;
using System.Text.Json;
using NotesOtuTom.Core.Engine;
using Xunit;

namespace NotesOtuTom.Core.Tests;

/// <summary>Výběr společného prostoru doplňku; stejné případy jako tests/PluginSpacesTest.java.</summary>
public class PluginSpacesTests
{
    [Fact]
    public void VectorsMatchJava()
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(PluginStoreTests.VectorFile("plugin-spaces.json")));
        foreach (JsonElement c in doc.RootElement.EnumerateArray())
        {
            string name = c.GetProperty("co").GetString()!;
            string? now = c.GetProperty("ted").GetString();
            var spaces = c.GetProperty("prostory").EnumerateArray().Select(s => new PluginSpaces.Space(s[0].GetString()!,
                s[1].EnumerateArray().Select(p => p.GetString()!).Select(p => new PluginSpaces.Peer(p.Contains('j'), p.Contains('m'), p.Contains('r'))).ToList())).ToList();
            string? target = PluginSpaces.Target(now, spaces);
            Assert.True(target == c.GetProperty("cil").GetString(), name + ": " + target);
            string[] sources = target == null ? Array.Empty<string>() : PluginSpaces.Sources(now, spaces, target).ToArray();
            Assert.True(sources.SequenceEqual(c.GetProperty("z").EnumerateArray().Select(x => x.GetString()!)), name + ": " + string.Join(",", sources));
        }
    }
}
