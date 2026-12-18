using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NotesOtuTom.Core.Tasks;

/// <summary>Jeden řádek osnovy projektu (vzor Task.java). Neměnný; změna je nový záznam.</summary>
public sealed record TaskItem(string Id, string Title = "", string Text = "", string Parent = "", string Order = "", string State = "",
    string Priority = "", string Tags = "", TaskTime? Due = null, TaskTime? Remind = null, TaskTime? Closed = null)
{
    /// <summary>Id sekce v úložišti doplňků a kolekce záznamů.</summary>
    public const string Plugin = "otutom.ukoly", Projects = "projekt", Tasks = "ukol", ProjectKey = "p";
    public const string StateTodo = "TODO", StateNext = "NEXT", StateDone = "DONE";
    private const string S = @"[ \t\n\x0B\f\r]", NotS = @"[^ \t\n\x0B\f\r:]";
    private static readonly Regex Head = new(
        $@"\A(?:(TODO|NEXT|DONE)(?:{S}+|\z))?(?:\[#([A-Z])\]{S}*)?(.*?)(?:(?:^|{S}+):({NotS}+(?::{NotS}+)*):)?{S}*\z",
        RegexOptions.Singleline | RegexOptions.CultureInvariant);
    private static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public bool Done => State == StateDone;

    /// <summary>První řádek jako v Org: „TODO [#A] Název :štítek1:štítek2:“, další řádky jsou text.</summary>
    public string Source()
        => ((State.Length > 0 ? State + " " : "") + (Priority.Length > 0 ? $"[#{Priority}] " : "") + Title
            + (Tags.Length > 0 ? $" :{Tags}:" : "") + (Text.Length > 0 ? "\n" + Text : "")).Trim();

    /// <summary>Opak Source(). Změna stavu přes zápis se chová stejně jako tlačítko.</summary>
    public TaskItem WithSource(string source, DateTime now)
    {
        string s = source.Replace("\r\n", "\n").Trim();
        int i = s.IndexOf('\n');
        Match m = Head.Match(i < 0 ? s : s[..i]);
        if (!m.Success) return this;
        TaskItem r = this with
        {
            Title = m.Groups[3].Value.Trim(), Text = i < 0 ? "" : s[(i + 1)..].Trim(), Priority = m.Groups[2].Value, Tags = m.Groups[4].Value
        };
        string to = m.Groups[1].Value;
        return to == State ? r : r.WithState(to, now);
    }

    /// <summary>Odložit (vzor Task.postponed): upozornění, jinak termín, o minuty od pozdějšího z jeho času a teď,
    /// nebo o dny od pozdějšího z jeho dne a dneška. Druhý čas stejně, celodenní jen o celé dny. Bez časů vznikne upozornění.</summary>
    public TaskItem Postponed(long minutes, int days, DateTime now)
    {
        DateTime n = new(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0);
        TaskTime? main = Remind ?? Due;
        if (main == null)
        {
            DateTime at = n.AddMinutes(minutes);
            TaskTime r = days > 0 ? new TaskTime(DateOnly.FromDateTime(n).AddDays(days))
                : new TaskTime(DateOnly.FromDateTime(at), TimeOnly.FromDateTime(at));
            return this with { Remind = r };
        }
        DateTime to;
        if (days > 0)
        {
            DateOnly d = main.Date < DateOnly.FromDateTime(n) ? DateOnly.FromDateTime(n) : main.Date;
            to = d.AddDays(days).ToDateTime(TimeOnly.FromDateTime(main.Start()));
        }
        else to = (main.Time == null || main.Start() < n ? n : main.Start()).AddMinutes(minutes);
        long moved = (long)(to - main.Start()).TotalMinutes;
        TaskTime nm = main.PlusMinutes(moved);
        long dayMoved = nm.Date.DayNumber - main.Date.DayNumber;
        if (main != Remind) return this with { Due = nm };
        TaskTime? other = Due == null ? null : Due.Time == null ? Due.PlusMinutes(dayMoved * 1440) : Due.PlusMinutes(moved);
        return this with { Due = other, Remind = nm };
    }

    /// <summary>
    /// Splnění opakovaného úkolu posune jeho časy a stav nechá, jinak se zapíše, kdy byl uzavřen.
    /// Termín bez opakovače vedle opakovaného upozornění se zruší.
    /// </summary>
    public TaskItem WithState(string to, DateTime now)
    {
        if (to != StateDone) return this with { State = to, Closed = null };
        if (!Done)
        {
            TaskTime? d = Due?.Next(now), r = Remind?.Next(now);
            if (d != null || r != null) return this with { Due = d, Remind = r ?? Remind, Closed = null };
        }
        return this with { State = StateDone, Closed = new TaskTime(DateOnly.FromDateTime(now), TimeOnly.FromDateTime(now)) };
    }

    public string ToJson()
    {
        var all = new Dictionary<string, string> { ["n"] = Title };
        void Add(string key, string? value)
        {
            if (!string.IsNullOrEmpty(value)) all[key] = value;
        }
        Add("t", Text);
        Add("r", Parent);
        Add("p", Order);
        Add("s", State);
        Add("pr", Priority);
        Add("ti", Tags);
        Add("pl", Due?.ToString());
        Add("up", Remind?.ToString());
        Add("uz", Closed?.ToString());
        return JsonSerializer.Serialize(all, Plain);
    }

    /// <summary>Záznam přišel i z cizího zařízení: co nevyhovuje, se bere jako nevyplněné. null = není to úkol.</summary>
    public static TaskItem? Read(string id, string? json)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json ?? "");
            JsonElement o = doc.RootElement;
            if (o.ValueKind != JsonValueKind.Object) return null;
            string Str(string key) => o.TryGetProperty(key, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
            string s = Str("s"), pr = Str("pr"), p = Str("p");
            return new TaskItem(id, Str("n"), Str("t"), Str("r"), p.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'z') ? p : "",
                s is StateTodo or StateNext or StateDone ? s : "", pr is [>= 'A' and <= 'Z'] ? pr : "",
                string.Join(':', Str("ti").Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)),
                TaskTime.Parse(Str("pl")), TaskTime.Parse(Str("up")), TaskTime.Parse(Str("uz")));
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return null;
        }
    }
}
