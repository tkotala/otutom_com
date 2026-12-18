using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace NotesOtuTom.Core.Tasks;

/// <summary>
/// Čas úkolu v zápisu Org bez závorek: „2026-12-17 19:39-20:00 .+1w -1d ~5m“ (vzor TaskTime.java).
/// Opakovač: + přičte jednou, ++ přičítá do budoucna, .+ počítá ode dneška (od 0.9.25 aplikace zapisuje jen ++).
/// „-1d“ = posun zobrazení. „~5m“ (od 0.9.25, mimo Org) = upozornění se opakuje každých 5 min (s/m/h), dokud úkol není splněn.
/// </summary>
public sealed class TaskTime
{
    private static readonly Regex Form = new(
        @"\A([0-9]{4})-([0-9]{2})-([0-9]{2})(?: ([0-9]{1,2}):([0-9]{2})(?:-([0-9]{1,2}):([0-9]{2}))?)?"
        + @"(?: (\+\+|\.\+|\+)([0-9]{1,3})([hdwmy]))?(?: -([0-9]{1,3})([hdwmy]))?(?: ~([0-9]{1,3})([smh]))?\z", RegexOptions.CultureInvariant);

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
    /// <summary>Opakované upozornění: každých Nag jednotek NagUnit (s, m = minuty, h); 0 = jednou.</summary>
    public int Nag { get; }
    public char NagUnit { get; }

    public TaskTime(DateOnly date, TimeOnly? time = null, TimeOnly? end = null, string? repeat = null, int every = 0, char everyUnit = 'd',
        int shift = 0, char shiftUnit = 'd', int nag = 0, char nagUnit = 'm')
    {
        Nag = nag;
        NagUnit = nag == 0 ? 'm' : nagUnit;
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
                m.Groups[8].Success ? m.Groups[8].Value : null, N(9), Unit(10), N(11), Unit(12), N(13), m.Groups[14].Success ? m.Groups[14].Value[0] : 'm');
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
        if (Nag != 0) b.Append(" ~").Append(Nag).Append(NagUnit);
        return b.ToString();
    }

    public static string Hm(TimeOnly t) => t.ToString("HH:mm", CultureInfo.InvariantCulture);

    public DateTime Start() => Date.ToDateTime(Time ?? TimeOnly.MinValue);

    /// <summary>Posun o minuty; celodenní zůstane celodenní, jen když jde o celé dny.</summary>
    public TaskTime PlusMinutes(long m)
    {
        DateTime t = Start().AddMinutes(m);
        bool timed = Time != null || m % 1440 != 0;
        return new TaskTime(DateOnly.FromDateTime(t), timed ? TimeOnly.FromDateTime(t) : null, End?.AddMinutes(m),
            Repeat, Every, EveryUnit, Shift, ShiftUnit, Nag, NagUnit);
    }

    public TaskTime WithNag(int n, char unit) => new(Date, Time, End, Repeat, Every, EveryUnit, Shift, ShiftUnit, n, unit);

    /// <summary>Délka opakování upozornění v sekundách, nejméně 10 s; 0 = neopakuje se.</summary>
    public long NagSeconds() => Nag == 0 ? 0 : Math.Max(10, Nag * (NagUnit == 'h' ? 3600L : NagUnit == 's' ? 1L : 60L));

    /// <summary>První upozornění po after (výslovně později), s opakováním ~; null = už žádné.</summary>
    public DateTime? AlarmAfter(DateTime after)
    {
        DateTime a = Alarm();
        if (a > after) return a;
        long step = NagSeconds();
        if (step == 0) return null;
        long k = (long)Math.Floor((after - a).TotalSeconds) / step + 1;
        return a.AddSeconds(k * step);
    }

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
        return new TaskTime(DateOnly.FromDateTime(t), Time == null && EveryUnit != 'h' ? null : at, end, Repeat, Every, EveryUnit, Shift, ShiftUnit, Nag, NagUnit);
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
