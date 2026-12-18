using System.Globalization;
using System.Text.RegularExpressions;

namespace NotesOtuTom.Core.Tasks;

/// <summary>
/// Noční klid (QuietHours.java, od 0.9.25): období, kdy aplikace pozastaví všechna upozornění; po jeho konci se doručí.
/// Zápis v předvolbách: pravidla oddělená „;“, každé „dny HH:MM-HH:MM“, dny = bity po=1, út=2 … ne=64.
/// Konec před začátkem = přes půlnoc; stejný začátek a konec = celý den.
/// </summary>
public sealed class QuietHours
{
    private static readonly Regex RuleForm = new(@"\A([0-9]{1,3}) ([0-9]{1,2}):([0-9]{2})-([0-9]{1,2}):([0-9]{2})\z", RegexOptions.CultureInvariant);

    public sealed record Rule(int Days, TimeOnly From, TimeOnly To)
    {
        /// <summary>Po = bit 0 … Ne = bit 6.</summary>
        internal bool On(DateOnly d) => (Days & (1 << (((int)d.DayOfWeek + 6) % 7))) != 0;

        public override string ToString() => $"{Days} {TaskTime.Hm(From)}-{TaskTime.Hm(To)}";
    }

    public IReadOnlyList<Rule> Rules { get; }

    public QuietHours(IEnumerable<Rule> rules) => Rules = rules.ToList();

    public static QuietHours Parse(string? s)
    {
        var o = new List<Rule>();
        foreach (string part in (s ?? "").Split(';'))
        {
            if (RuleForm.Match(part.Trim()) is not { Success: true } m) continue;
            int N(int g) => int.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture);
            if (N(2) > 23 || N(4) > 23 || N(3) > 59 || N(5) > 59) continue;
            int days = N(1) & 127;
            if (days != 0) o.Add(new Rule(days, new TimeOnly(N(2), N(3)), new TimeOnly(N(4), N(5))));
        }
        return new QuietHours(o);
    }

    public override string ToString() => string.Join(";", Rules);

    /// <summary>Kdy smí upozornění z času t ven: t mimo klid, jinak konec klidu (navazující období se spojí).</summary>
    public DateTime Release(DateTime t)
    {
        for (int guard = 0; guard < 32; guard++)
        {
            DateTime? end = null;
            foreach (Rule r in Rules)
            {
                for (int back = 1; back >= 0; back--)
                {
                    DateOnly d = DateOnly.FromDateTime(t).AddDays(-back);
                    if (!r.On(d)) continue;
                    DateTime a = d.ToDateTime(r.From), b = r.To > r.From ? d.ToDateTime(r.To) : d.AddDays(1).ToDateTime(r.To);
                    if (t >= a && t < b && (end == null || b > end)) end = b;
                }
            }
            if (end == null) return t;
            t = end.Value;
        }
        return t;
    }

    public bool Quiet(DateTime t) => Release(t) != t;
}
