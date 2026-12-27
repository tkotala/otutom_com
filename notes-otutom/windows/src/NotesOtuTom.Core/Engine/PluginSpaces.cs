namespace NotesOtuTom.Core.Engine;

/// <summary>
/// Které sdílené prostory doplňku patří do jednoho: mezi mými zařízeními všechny (0.9.43), s ostatními ty, které mají přesně
/// stejné členy (0.9.45). Vzor: core/PluginSpaces.java, společné případy vectors/plugin-spaces.json, popis spec/05-doplnky.md.
/// </summary>
public static class PluginSpaces
{
    /// <summary>Jiný člen prostoru: už přijal, je to moje zařízení (označené oboustranně), slučuje moje prostory (0.9.43), slučuje i ostatní (0.9.45).</summary>
    public sealed record Peer(string Id, bool Joined, bool Mine, bool Ready, bool Any);

    /// <summary>Sdílený prostor s daty doplňku a jeho členy kromě tohoto zařízení (bez odebraných).</summary>
    public sealed record Space(string Id, IReadOnlyList<Peer> Peers)
    {
        public bool Own => Peers.All(p => p.Mine && (p.Ready || !p.Joined));
        public bool Shared => Peers.Any(p => p.Joined);
        /// <summary>Všichni, kdo přijali, slučují i prostory s ostatními.</summary>
        public bool Any => Peers.All(p => p.Any || !p.Joined);
        public string Members => string.Join(",", Peers.Select(p => p.Id).Distinct().OrderBy(i => i, StringComparer.Ordinal));
    }

    /// <summary>Data ze Sources patří do Target.</summary>
    public sealed record Merge(string Target, List<string> Sources);

    /// <summary>
    /// Cíl = nejmenší ID ze sdílených prostorů skupiny; vyjde na všech zařízeních stejně. current = prostor, který doplněk ukazuje
    /// (null = není nainstalovaný). Dosavadní místní data přejdou samy jen mezi moje zařízení, s ostatními až po souhlasu uživatele.
    /// </summary>
    public static List<Merge> Plan(string? current, IEnumerable<Space> spaces)
    {
        List<Space> all = spaces.ToList();
        var output = new List<Merge>();
        void Add(IEnumerable<string> ids, IEnumerable<Space> group)
        {
            string? target = group.Where(s => s.Shared).Select(s => s.Id).Min(StringComparer.Ordinal);
            if (target == null) return;
            List<string> sources = ids.Where(i => i != target).Distinct().OrderBy(i => i, StringComparer.Ordinal).ToList();
            if (sources.Count > 0) output.Add(new Merge(target, sources));
        }
        List<Space> own = all.Where(s => s.Own && s.Shared).ToList();
        IEnumerable<string> ownIds = own.Select(s => s.Id);
        if (current != null && !all.Any(s => s.Id == current && !s.Own)) ownIds = ownIds.Append(current);
        Add(ownIds, own);
        foreach (var g in all.Where(s => !s.Own && s.Any).GroupBy(s => s.Members)) Add(g.Select(s => s.Id), g);
        return output.OrderBy(m => m.Target, StringComparer.Ordinal).ToList();
    }
}
