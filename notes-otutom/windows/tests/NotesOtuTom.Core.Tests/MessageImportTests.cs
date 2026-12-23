using System.Text;
using System.Text.Json;
using NotesOtuTom.Core.Engine;
using Xunit;

namespace NotesOtuTom.Core.Tests;

/// <summary>Import zpráv do skupiny; stejné případy jako tests/MessageImportTest.java (vectors/message-import.json).</summary>
public sealed class MessageImportTests
{
    private static readonly JsonElement V = JsonDocument.Parse(File.ReadAllText(PluginStoreTests.VectorFile("message-import.json"))).RootElement;

    [Fact]
    public void Read()
    {
        foreach (JsonElement c in V.GetProperty("pripady").EnumerateArray())
        {
            string got;
            try { got = "ok " + MessageImport.Read(Encoding.UTF8.GetBytes(c.GetProperty("soubor").GetString()!)).Count; }
            catch (IOException e) { got = e.Message; }
            Assert.Equal(c.GetProperty("nazev").GetString() + ": " + c.GetProperty("vysledek").GetString(), c.GetProperty("nazev").GetString() + ": " + got);
        }
    }

    [Fact]
    public void Id()
    {
        foreach (JsonElement c in V.GetProperty("id").EnumerateArray())
            Assert.Equal(c.GetProperty("id").GetString(), MessageImport.Id(c.GetProperty("skupina").GetString()!,
                c.GetProperty("klic").GetString()!, c.GetProperty("priloha").GetBoolean()));
    }
}
