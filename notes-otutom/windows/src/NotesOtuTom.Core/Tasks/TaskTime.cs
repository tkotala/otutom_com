using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace NotesOtuTom.Core.Tasks;

/// <summary>
/// Čas úkolu v zápisu Org bez závorek: „2026-12-17 19:39-20:00 .+1w -1d“ (vzor TaskTime.java).
/// Opakovač: + přičte jednou, ++ přičítá do budoucna, .+ počítá ode dneška. „-1d“ = posun zobrazení.
/// </summary>
public sealed class TaskTime
{
    private static readonly Regex Form = new(
        @"\A([0-9]{4})-([0-9]{2})-([0-9]{2})(?: ([0-9]{1,2}):([0-9]{2})(?:-([0-9]{1,2}):([0-9]{2}))?)?"
        + @"(?: (\+\+|\.\+|\+)([0-9]{1,3})([hdwmy]))?(?: -([0-9]{1,3})([hdwmy]))?\z", RegexOptions.CultureInvariant);

    public DateOnly Date { get; }
    /// <summary>null = celý den.</summary>
    public TimeOnly? Time { get; }
    public TimeOnly? End { get; }
    /// <summary>„+“, „++“, „.+“, nebo null = neopakuje se.</summary>
    public string? Repeat { get; }
    public int Every { get; }
    public char EveryUnit { get; }
    /// <summary>0 = bez posunu.</summary>
    public int Shift { get; }
    public char ShiftUnit { get; }

    public TaskTime(DateOnly date, TimeOnly? time = null, TimeOnly? end = null, string? repeat = null, int every = 0, char everyUnit = 'd',
        int shift = 0, char shiftUnit = 'd')
    {
        Date = date;
        Time = time;
        End = time == null ? null : end;
        Repeat = every > 0 ? repeat : null;
        Every = Repeat == null ? 0 : every;
        EveryUnit = Repeat == null ? 'd' : everyUnit;
        Shift = shift;
        ShiftUnit = shift == 0 ? 'd' : shiftUnit;
    }

    /// <summary>null = prázdný nebo neplatný zápis.</summary>
    public static TaskTime? Parse(string? s)
    {
        if (s == null || Form.Match(s) is not { Success: true } m) return null;
        int N(int g) => m.Groups[g].Success ? int.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture) : 0;
        char Unit(int g) => m.Groups[g].Success ? m.Groups[g].Value[0] : 'd';
        try
        {
            return new TaskTime(new DateOnly(N(1), N(2), N(3)),
                m.Groups[4].Success ? new TimeOnly(N(4), N(5)) : null, m.Groups[6].Success ? new TimeOnly(N(6), N(7)) : null,
                m.Groups[8].Success ? m.Groups[8].Value : null, N(9), Unit(10), N(11), Unit(12));
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    public override string ToString()
    {
        var b = new StringBuilder(Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        if (Time is { } t) b.Append(' ').Append(Hm(t));
        if (End is { } e) b.Append('-').Append(Hm(e));
        if (Repeat != null) b.Append(' ').Append(Repeat).Append(Every).Append(EveryUnit);
        if (Shift != 0) b.Append(" -").Append(Shift).Append(ShiftUnit);
        return b.ToString();
    }

    public static string Hm(TimeOnly t) => t.ToString("HH:mm", CultureInfo.InvariantCulture);

    public DateTime Start() => Date.ToDateTime(Time ?? TimeOnly.MinValue);

    internal static DateTime Plus(DateTime t, long n, char unit)
    {
        try
        {
            return unit switch
            {
                'h' => t.AddHours(n),
                'w' => t.AddDays(7 * n),
                'm' => t.AddMonths(checked((int)n)),
                'y' => t.AddYears(checked((int)n)),
                _ => t.AddDays(n)
            };
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or OverflowException)
        {
            return n < 0 ? DateTime.MinValue : DateTime.MaxValue;
        }
    }

    /// <summary>Další výskyt po splnění, null = neopakuje se.</summary>
    public TaskTime? Next(DateTime now)
    {
        if (Repeat == null) return null;
        DateTime t = Start();
        if (Repeat == ".+")
        {
            t = now.Date + t.TimeOfDay;
            if (EveryUnit == 'h') t = t.Date.AddHours(now.Hour).AddMinutes(t.Minute);
            t = Plus(t, Every, EveryUnit);
        }
        else if (Repeat == "+") t = Plus(t, Every, EveryUnit);
        else
        {
            do t = Plus(t, Every, EveryUnit); while (t <= now);
        }
        TimeOnly at = TimeOnly.FromDateTime(t);
        TimeOnly? end = End is { } e && Time is { } s ? e.AddMinutes((at.ToTimeSpan() - s.ToTimeSpan()).TotalMinutes) : null;
        // Hodinový opakovač potřebuje čas i u celodenního úkolu, jinak by se neposunul.
        return new TaskTime(DateOnly.FromDateTime(t), Time == null && EveryUnit != 'h' ? null : at, end, Repeat, Every, EveryUnit, Shift, ShiftUnit);
    }

    /// <summary>Začátek s posunem zobrazení: předstih (early) dřív, zpoždění později.</summary>
    internal DateTime Shown(bool early) => Plus(Start(), early ? -Shift : Shift, ShiftUnit);

    /// <summary>Dny od from (včetně), na které úkol během days dnů připadá.</summary>
    internal List<DateOnly> Days(bool early, DateOnly from, int days)
    {
        var o = new List<DateOnly>();
        DateTime first = Shown(early), a = from.ToDateTime(TimeOnly.MinValue), b = a.AddDays(days);
        if (Repeat == null)
        {
            if (first >= a && first < b) o.Add(DateOnly.FromDateTime(first));
            return o;
        }
        long i = 0;
        if (first < a)
        {
            // Odhad nesmí přestřelit, dřívější výskyty smyčka přeskočí.
            TimeSpan gap = a - first;
            i = EveryUnit switch
            {
                'h' => (long)gap.TotalHours / Every,
                'w' => (long)(gap.TotalDays / 7) / Every,
                'm' => Math.Max(0, (a.Year - first.Year) * 12 + a.Month - first.Month - 1) / Every,
                'y' => Math.Max(0, a.Year - first.Year - 1) / Every,
                _ => (long)gap.TotalDays / Every
            };
        }
        for (; ; i++)
        {
            DateTime t = Plus(first, i * Every, EveryUnit);
            if (t >= b) return o;
            if (t < a) continue;
            DateOnly d = DateOnly.FromDateTime(t);
            if (o.Count == 0 || o[^1] != d) o.Add(d);
        }
    }

    /// <summary>Kdy oznámit: začátek s předstihem, celodenní úkol v 9:00.</summary>
    public DateTime Alarm() => Plus(Date.ToDateTime(Time ?? new TimeOnly(9, 0)), -Shift, ShiftUnit);
}
