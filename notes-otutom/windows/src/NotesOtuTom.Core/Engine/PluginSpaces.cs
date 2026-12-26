namespace NotesOtuTom.Core.Engine;

/// <summary>
/// Který prostor má doplněk mezi mými zařízeními používat (0.9.43). Vzor: core/PluginSpaces.java,
/// společné případy vectors/plugin-spaces.json, popis spec/05-doplnky.md.
/// </summary>
public static class PluginSpaces
{
    /// <summary>Jiný člen prostoru: už přijal, je to moje zařízení (označené oboustranně), umí slučování.</summary>
    public sealed record Peer(bool Joined, bool Mine, bool Ready);

    /// <summary>Sdílený prostor s daty doplňku a jeho členy kromě tohoto zařízení (bez odebraných).</summary>
    public sealed record Space(string Id, IReadOnlyList<Peer> Peers)
    {
        public bool Own => Peers.All(p => p.Mine && (p.Ready || !p.Joined));
        public bool Shared => Peers.Any(p => p.Joined);
    }

    /// <summary>
    /// Společný prostor = nejmenší ID ze sdílených jen mezi mými zařízeními; vyjde všude stejně. null = nic neměnit:
    /// není s čím slučovat, nebo doplněk ukazuje prostor, kde je i cizí nebo neaktualizované zařízení.
    /// </summary>
    public static string? Target(string? current, IEnumerable<Space> spaces)
    {
        List<Space> all = spaces.ToList();
        if (all.Any(s => s.Id == current && !s.Own)) return null;
        return all.Where(s => s.Own && s.Shared).Select(s => s.Id).Min(StringComparer.Ordinal);
    }

    /// <summary>Prostory, jejichž data patří do společného.</summary>
    public static List<string> Sources(string? current, IEnumerable<Space> spaces, string target)
    {
        List<string> ids = spaces.Where(s => s.Own && s.Shared).Select(s => s.Id).ToList();
        if (current != null) ids.Add(current);
        return ids.Where(i => i != target).Distinct().OrderBy(i => i, StringComparer.Ordinal).ToList();
    }
}
