using System.IO;
using System.Text.Json;
using NotesOtuTom.Core.Engine;
using Xunit;

namespace NotesOtuTom.Core.Tests;

/// <summary>Sady zařízení; stejné případy jako tests/DeviceSetsTest.java. Toto zařízení se v nich jmenuje „ja“.</summary>
public class DeviceSetsTests
{
    private static DeviceSets.Row Row(JsonElement r) => new(r[0].GetString()![0], r[1].GetString()!, r[2].GetString()!, r[3].GetString()!,
        r[4].GetInt64(), r[5].GetInt32() == 1);

    private static List<DeviceSets.Row> Rows(JsonElement c, string name) => c.GetProperty(name).EnumerateArray().Select(Row).ToList();

    private static Dictionary<string, long> Mine(JsonElement c, string name) =>
        c.GetProperty(name).EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetInt64());

    private static Dictionary<string, HashSet<string>> Members(JsonElement c) => c.GetProperty("clenove").EnumerateObject()
        .ToDictionary(p => p.Name, p => p.Value.EnumerateArray().Select(x => x.GetString()!).ToHashSet());

    private static void Check(JsonElement c, string want, List<DeviceSets.Pair> got) => Assert.True(
        string.Join(" ", got.Select(p => p.Group + "/" + p.Peer)) == string.Join(" ", c.GetProperty(want).EnumerateArray().Select(x => x.GetString())),
        c.GetProperty("co").GetString() + ": " + string.Join(" ", got));

    [Fact]
    public void VectorsMatchJava()
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(PluginStoreTests.VectorFile("device-sets.json")));
        foreach (JsonElement c in doc.RootElement.GetProperty("pozvat").EnumerateArray())
        {
            List<DeviceSets.Row> rows = Rows(c, "radky");
            Check(c, "pozvat", DeviceSets.Invites(rows, Mine(c, "moje"), "ja", Members(c)));
            Assert.Equal(rows, DeviceSets.Decode(DeviceSets.EncodeRows(rows)).Rows);
        }
        foreach (JsonElement c in doc.RootElement.GetProperty("ztrati").EnumerateArray())
            Check(c, "ztrati", DeviceSets.Losses(Rows(c, "pred"), Mine(c, "mojePred"), Rows(c, "po"), Mine(c, "mojePo"), "ja", Members(c)));
        JsonElement v = doc.RootElement.GetProperty("platne");
        foreach (JsonElement c in v.GetProperty("radky").EnumerateArray())
            Assert.True(DeviceSets.Valid(Row(c[0]), v.GetProperty("ted").GetInt64()) == (c[1].GetInt32() == 1), c.ToString());
        Assert.Equal(-7, DeviceSets.Decode(DeviceSets.EncodeSum(-7)).Sum);
        // Otisk musí vyjít stejně jako v Javě, jinak by si zařízení posílala řádky při každém spojení.
        Assert.Equal(7226373248252484085, DeviceSets.Sum(Rows(doc.RootElement.GetProperty("ztrati")[0], "pred")));
    }
}
