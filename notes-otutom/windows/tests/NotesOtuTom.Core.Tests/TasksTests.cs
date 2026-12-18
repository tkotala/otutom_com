using System.Globalization;
using System.Text.Json;
using NotesOtuTom.Core.Tasks;
using Xunit;

namespace NotesOtuTom.Core.Tests;

/// <summary>Sekce Úkoly; stejné případy jako tests/TasksTest.java (vectors/tasks.json).</summary>
public sealed class TasksTests
{
    private static readonly DateTime Now = new(2026, 12, 17, 19, 39, 0);
    private static readonly JsonElement V = JsonDocument.Parse(File.ReadAllText(PluginStoreTests.VectorFile("tasks.json"))).RootElement;

    private static IEnumerable<JsonElement> Cases(string name)
    {
        List<JsonElement> l = V.GetProperty(name).EnumerateArray().ToList();
        Assert.NotEmpty(l);
        return l;
    }

    private static TaskItem Item(string id, JsonElement json) => TaskItem.Read(id, json.GetRawText())!;
    private static TaskItem Item(string id, string json) => TaskItem.Read(id, json)!;
    private static DateTime When(string s) => DateTime.Parse(s, CultureInfo.InvariantCulture);

    private static List<TaskItem> Outline(string s)
    {
        var o = new List<TaskItem>();
        string parent = "", last = "", order = "";
        var stack = new Stack<string>();
        foreach (char ch in s)
        {
            if (ch == '(') { stack.Push(parent); parent = last; }
            else if (ch == ')') { last = parent; parent = stack.Pop(); }
            else if (ch != ' ')
            {
                order = TaskTree.Between(order, null);
                last = ch.ToString();
                o.Add(new TaskItem(last, last, Parent: parent, Order: order));
            }
        }
        return o;
    }

    private static string Outline(TaskTree t, string parent = "")
        => string.Join(" ", t.ChildrenOf(parent).Select(c => c.Id + (t.ChildrenOf(c.Id).Count == 0 ? "" : $"({Outline(t, c.Id)})")));

    private static TaskTree Apply(List<TaskItem> all, List<TaskItem> changed)
        => new(all.Select(t => changed.FirstOrDefault(c => c.Id == t.Id) ?? t));

    [Fact]
    public void TimesMatchJava()
    {
        foreach (JsonElement c in Cases("cas")) Assert.Equal(c[1].GetString(), TaskTime.Parse(c[0].GetString())?.ToString());
        foreach (JsonElement c in Cases("dalsi")) Assert.Equal(c[2].GetString(), TaskTime.Parse(c[0].GetString())!.Next(When(c[1].GetString()!))?.ToString());
        foreach (JsonElement c in Cases("upozorneni")) Assert.Equal(When(c[1].GetString()!), TaskTime.Parse(c[0].GetString())!.Alarm());
        foreach (JsonElement c in Cases("opakovane"))
            Assert.Equal(c[2].GetString() is { } w ? When(w) : null, TaskTime.Parse(c[0].GetString())!.AlarmAfter(When(c[1].GetString()!)));
        foreach (JsonElement c in Cases("klid"))
            Assert.Equal(When(c[2].GetString()!), QuietHours.Parse(c[0].GetString()).Release(When(c[1].GetString()!)));
    }

    [Fact]
    public void ForeignTimesDoNotThrow()
    {
        TaskTime t = TaskTime.Parse("9999-12-31 ++999y -999y")!;
        t.Next(Now);
        t.Alarm();
        Assert.Empty(t.Days(false, new DateOnly(2026, 12, 17), 7));
        Assert.Equal(7, TaskTime.Parse("0001-01-01 +1h -999y")!.Days(true, new DateOnly(2026, 12, 17), 7).Count);
    }

    [Fact]
    public void SourceAndStateMatchJava()
    {
        foreach (JsonElement c in Cases("zapis"))
        {
            TaskItem t = new TaskItem("x").WithSource(c[0].GetString()!, Now);
            Assert.Equal(Item("x", c[1]).ToJson(), t.ToJson());
            Assert.Equal(c[0].GetString(), t.Source());
        }
        foreach (JsonElement c in Cases("stav"))
            Assert.Equal(Item("x", c[2]).ToJson(), Item("x", c[0]).WithState(c[1].GetString()!, Now).ToJson());
    }

    [Fact]
    public void PostponeMatchesJava()
    {
        foreach (JsonElement c in Cases("odlozeni"))
            Assert.Equal(Item("x", c[4]).ToJson(), Item("x", c[0]).Postponed(c[1].GetInt32(), c[2].GetInt32(), When(c[3].GetString()!)).ToJson());
    }

    [Fact]
    public void MovesMatchJava()
    {
        foreach (JsonElement c in Cases("presuny"))
        {
            List<TaskItem> all = Outline(c[0].GetString()!);
            List<TaskItem> ch = new TaskTree(all).Move(c[1].GetString()!.Split(' '), Enum.Parse<TaskMove>(c[2].GetString()!));
            Assert.Equal(c[3].GetString(), ch.Count == 0 ? null : Outline(Apply(all, ch)));
        }
    }

    [Fact]
    public void AgendaMatchesJava()
    {
        JsonElement a = V.GetProperty("agenda");
        IEnumerable<TaskItem> tasks = a.GetProperty("ukoly").EnumerateObject().Select(p => Item(p.Name, p.Value)).ToList();
        Assert.Equal(a.GetProperty("radky").EnumerateArray().Select(r => r.GetString()),
            Agenda.Of(tasks, DateOnly.Parse(a.GetProperty("dnes").GetString()!, CultureInfo.InvariantCulture)).Select(r =>
                r.Task != null ? r.Task.Id + (r.Remind ? "!" : "") : r.Day?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "Po termínu"));
    }

    [Fact]
    public void OrderAlwaysHasRoom()
    {
        var rnd = new Random(5);
        var keys = new List<string>();
        for (int i = 0; i < 4000; i++)
        {
            int at = i < 1500 ? keys.Count : i < 2000 ? 0 : i < 2200 ? keys.Count / 2 : rnd.Next(keys.Count + 1);
            keys.Insert(at, TaskTree.Between(at == 0 ? "" : keys[at - 1], at == keys.Count ? null : keys[at]));
        }
        for (int i = 0; i < keys.Count; i++)
        {
            Assert.False(keys[i].EndsWith('0'));
            if (i > 0) Assert.True(string.CompareOrdinal(keys[i - 1], keys[i]) < 0);
        }
    }

    [Fact]
    public void DamagedTreesStayReadable()
    {
        List<TaskItem> same = new[] { "a", "b", "c" }.Select(id => new TaskItem(id, id, Order: "5")).ToList();
        Assert.Equal("b a c", Outline(Apply(same, new TaskTree(same).Move(new[] { "b" }, TaskMove.UP))));
        Assert.Equal("a(b) c", Outline(new TaskTree(new[] { new TaskItem("a", Parent: "b", Order: "1"), new TaskItem("b", Parent: "a", Order: "1"), new TaskItem("c", Parent: "x", Order: "2") })));
        var p = new TaskTree(new[] { Item("a", "{\"n\":\"Dům [/] [%]\"}"), Item("b", "{\"r\":\"a\",\"s\":\"DONE\"}"), Item("c", "{\"r\":\"a\",\"s\":\"TODO\"}"),
            Item("d", "{\"r\":\"a\",\"s\":\"TODO\"}"), Item("e", "{\"r\":\"a\"}") });
        Assert.Equal("Dům [1/3] [33%]", p.ShownTitle(p.Get("a")!));
        Assert.Equal(2, p.Toggle(new[] { "b", "c", "d" }, Now).Count);
        Assert.Equal("TODO", p.Toggle(new[] { "b" }, Now)[0].State);
        Assert.Null(TaskItem.Read("x", "[1]"));
        Assert.Null(TaskItem.Read("x", null));
    }
}
