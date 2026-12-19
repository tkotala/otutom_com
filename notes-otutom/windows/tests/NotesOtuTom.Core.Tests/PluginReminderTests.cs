using System.Globalization;
using System.Text.Json;
using NotesOtuTom.Core.Plugins;
using Xunit;

namespace NotesOtuTom.Core.Tests;

/// <summary>Denní upozornění doplňků; stejné případy jako tests/PluginReminderTest.java (vectors/plugin-reminder.json).</summary>
public sealed class PluginReminderTests
{
    private static readonly JsonElement V = JsonDocument.Parse(File.ReadAllText(PluginStoreTests.VectorFile("plugin-reminder.json"))).RootElement;

    private static DateTime When(string s) => DateTime.Parse(s, CultureInfo.InvariantCulture);
    private static PluginReminder R(string cas) => PluginReminder.Parse("{\"cas\":\"" + cas + "\",\"kolekce\":\"c\"}")!;

    [Fact]
    public void Parse()
    {
        foreach (JsonElement c in V.GetProperty("parse").EnumerateArray())
        {
            PluginReminder? r = PluginReminder.Parse(c.GetProperty("json").GetString());
            if (c.GetProperty("cas").ValueKind == JsonValueKind.Null) { Assert.Null(r); continue; }
            Assert.NotNull(r);
            Assert.Equal(c.GetProperty("cas").GetString(), r!.TimeText);
            Assert.Equal(c.GetProperty("nazev").GetString(), r.Title);
            Assert.Equal(c.GetProperty("kolekce").GetString(), r.Collection);
        }
    }

    [Fact]
    public void NextAndDue()
    {
        foreach (JsonElement c in V.GetProperty("next").EnumerateArray())
            Assert.Equal(When(c.GetProperty("next").GetString()!), R(c.GetProperty("cas").GetString()!).NextAfter(When(c.GetProperty("t").GetString()!)));
        foreach (JsonElement c in V.GetProperty("due").EnumerateArray())
        {
            DateTime? d = R(c.GetProperty("cas").GetString()!).DueBetween(When(c.GetProperty("last").GetString()!), When(c.GetProperty("now").GetString()!));
            JsonElement want = c.GetProperty("due");
            Assert.Equal(want.ValueKind == JsonValueKind.Null ? null : When(want.GetString()!), d);
        }
    }

    [Fact]
    public void Done()
    {
        foreach (JsonElement c in V.GetProperty("done").EnumerateArray())
        {
            var rows = c.GetProperty("zaznamy").EnumerateArray().Select(x => x.GetString()!).ToList();
            Assert.Equal(c.GetProperty("hotovo").GetBoolean(), PluginReminder.DoneOn(rows, DateOnly.Parse(c.GetProperty("den").GetString()!, CultureInfo.InvariantCulture)));
        }
    }
}
