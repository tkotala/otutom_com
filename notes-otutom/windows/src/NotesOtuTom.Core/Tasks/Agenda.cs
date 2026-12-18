namespace NotesOtuTom.Core.Tasks;

/// <summary>Řádek: nadpis (Task null; Day null = Po termínu), nebo úkol. Remind = patří upozornění, jinak termínu.</summary>
public sealed record AgendaRow(DateOnly? Day, TaskItem? Task, bool Remind)
{
    internal TaskTime Time => (Remind ? Task!.Remind : Task!.Due)!;
}

/// <summary>Nesplněné úkoly ze všech projektů po dnech (vzor Agenda.java).</summary>
public static class Agenda
{
    public const int Days = 7;

    /// <summary>Zmeškané upozornění je Po termínu, zmeškaný termín se přenáší na dnešek. Opakované úkoly jsou v každém svém dni.</summary>
    public static List<AgendaRow> Of(IEnumerable<TaskItem> tasks, DateOnly today, int days = Days)
    {
        var late = new List<AgendaRow>();
        var carried = new List<AgendaRow>();
        List<List<AgendaRow>> byDay = Enumerable.Range(0, days).Select(_ => new List<AgendaRow>()).ToList();
        foreach (TaskItem t in tasks)
        {
            if (t.Done) continue;
            foreach (bool remind in new[] { false, true })
            {
                if ((remind ? t.Remind : t.Due) is not { } time) continue;
                bool past = remind ? time.Date < today : DateOnly.FromDateTime(time.Shown(false)) < today;
                // Opakovaný úkol s prošlým termínem je zpožděný (od 0.9.25): splnění ho posune za dnešek.
                if (past) (remind || time.Repeat != null ? late : carried).Add(new AgendaRow(null, t, remind));
                // Opakovaný úkol je v Agendě jen jednou (uživatel 18. 12.): zpožděný Po termínu, jinak v nejbližším dni.
                if (past && time.Repeat != null) continue;
                foreach (DateOnly d in time.Days(remind, today, days))
                {
                    byDay[d.DayNumber - today.DayNumber].Add(new AgendaRow(d, t, remind));
                    if (time.Repeat != null) break;
                }
            }
        }
        // Celodenní se řadí za ty s hodinou téhož dne.
        static TimeOnly InDay(AgendaRow r) => r.Time.Time ?? TimeOnly.MaxValue;
        var o = new List<AgendaRow>();
        if (late.Count > 0)
        {
            o.Add(new AgendaRow(null, null, true));
            o.AddRange(late.OrderBy(r => r.Time.Date).ThenBy(InDay));
        }
        for (int i = 0; i < days; i++)
        {
            o.Add(new AgendaRow(today.AddDays(i), null, false));
            o.AddRange(byDay[i].OrderBy(InDay));
            if (i == 0)
                o.AddRange(carried.Where(r => byDay[0].All(x => !ReferenceEquals(x.Task, r.Task))).OrderBy(InDay).Select(r => r with { Day = today }));
        }
        return o;
    }
}
