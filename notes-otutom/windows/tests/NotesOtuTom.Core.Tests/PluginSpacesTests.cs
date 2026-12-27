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
                s[1].EnumerateArray().Select(p => p.GetString()!).Select(p => p.Split(':'))
                    .Select(p => new PluginSpaces.Peer(p.Length > 1 ? p[1] : "", p[0].Contains('j'), p[0].Contains('m'), p[0].Contains('r'), p[0].Contains('n'))).ToList())).ToList();
            string plan = string.Join(" ", PluginSpaces.Plan(now, spaces).Select(m => m.Target + "<" + string.Join(",", m.Sources)));
            string want = string.Join(" ", c.GetProperty("plan").EnumerateArray()
                .Select(m => m[0].GetString() + "<" + string.Join(",", m[1].EnumerateArray().Select(x => x.GetString()))));
            Assert.True(plan == want, name + ": " + plan);
        }
    }
}
