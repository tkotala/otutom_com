using System.Text.Json;
using NotesOtuTom.Core.Engine;
using Xunit;

namespace NotesOtuTom.Core.Tests;

/// <summary>Menu a úvodní obrazovka; stejné případy jako tests/MenuLayoutTest.java (vectors/menu-layout.json).</summary>
public sealed class MenuLayoutTests
{
    private static readonly JsonElement V = JsonDocument.Parse(File.ReadAllText(PluginStoreTests.VectorFile("menu-layout.json"))).RootElement;

    private static List<string> Strings(JsonElement e) => e.EnumerateArray().Select(x => x.GetString()!).ToList();

    [Fact]
    public void Resolve()
    {
        foreach (JsonElement c in V.GetProperty("resolve").EnumerateArray())
        {
            var r = MenuLayout.Resolve(c.GetProperty("poradi").GetString(), c.GetProperty("skryte").GetString(), Strings(c.GetProperty("doplnky")));
            Assert.Equal(Strings(c.GetProperty("vysledek")), r.Select(e => e.Key).ToList());
            Assert.Equal(Strings(c.GetProperty("skryto")), r.Where(e => e.Hidden).Select(e => e.Key).ToList());
        }
    }

    [Fact]
    public void MoveHideStart()
    {
        foreach (JsonElement c in V.GetProperty("move").EnumerateArray())
        {
            var r = MenuLayout.Resolve(c.GetProperty("poradi").GetString(), "", Strings(c.GetProperty("doplnky")));
            Assert.Equal(c.GetProperty("vysledek").GetString(), MenuLayout.Move(r, c.GetProperty("klic").GetString()!, c.GetProperty("o").GetInt32()));
        }
        foreach (JsonElement c in V.GetProperty("hide").EnumerateArray())
            Assert.Equal(c.GetProperty("vysledek").GetString(),
                MenuLayout.SetHidden(c.GetProperty("skryte").GetString(), c.GetProperty("klic").GetString()!, c.GetProperty("skryt").GetBoolean()));
        foreach (JsonElement c in V.GetProperty("start").EnumerateArray())
        {
            var r = MenuLayout.Resolve(c.GetProperty("poradi").GetString(), c.GetProperty("skryte").GetString(), Strings(c.GetProperty("doplnky")));
            Assert.Equal(c.GetProperty("vysledek").GetString(), MenuLayout.Start(r, c.GetProperty("uvod").GetString(), c.GetProperty("posledni").GetString()));
        }
    }
}
