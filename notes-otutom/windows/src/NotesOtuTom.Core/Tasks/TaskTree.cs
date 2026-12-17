using System.Text.RegularExpressions;

namespace NotesOtuTom.Core.Tasks;

public enum TaskMove { UP, DOWN, LEFT, RIGHT }

public sealed record TaskRow(TaskItem Task, int Level, bool Parent);

/// <summary>Osnova projektu (vzor TaskTree.java): pořadí, úrovně a přesuny. Přesuny vracejí jen změněné úkoly k uložení.</summary>
public sealed class TaskTree
{
    private const string Digits = "0123456789abcdefghijklmnopqrstuvwxyz";
    private const int Step = 1000, AppendMax = 36 * 36 * 36 * 36 - Step - 1;

    private readonly Dictionary<string, TaskItem> _byId = new();
    /// <summary>Skutečný rodič: chybějící nebo zacyklený rodič znamená kořen.</summary>
    private readonly Dictionary<string, string> _parents = new();
    private readonly Dictionary<string, List<TaskItem>> _children = new();

    public TaskTree(IEnumerable<TaskItem> tasks)
    {
        List<TaskItem> all = tasks.OrderBy(t => t.Order, StringComparer.Ordinal).ThenBy(t => t.Id, StringComparer.Ordinal).ToList();
        foreach (TaskItem t in all) _byId[t.Id] = t;
        foreach (TaskItem t in all) _parents[t.Id] = _byId.ContainsKey(t.Parent) ? t.Parent : "";
        // Dvě zařízení mohla naráz přesunout úkoly pod sebe navzájem: kruh se rozpojí u nejmenšího id.
        foreach (string id in _byId.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            var seen = new HashSet<string>();
            string p = id;
            while (p.Length > 0 && seen.Add(p)) p = _parents[p];
            if (p == id) _parents[id] = "";
        }
        foreach (TaskItem t in all)
        {
            if (!_children.TryGetValue(_parents[t.Id], out List<TaskItem>? l)) _children[_parents[t.Id]] = l = new();
            l.Add(t);
        }
    }

    public TaskItem? Get(string id) => _byId.GetValueOrDefault(id);

    public string ParentOf(string id) => _parents.GetValueOrDefault(id, "");

    public IReadOnlyList<TaskItem> ChildrenOf(string id) => _children.TryGetValue(id, out List<TaskItem>? l) ? l : Array.Empty<TaskItem>();

    /// <summary>Řádky shora dolů bez obsahu sbalených úkolů.</summary>
    public List<TaskRow> Rows(IReadOnlySet<string>? folded = null)
    {
        var o = new List<TaskRow>();
        void Add(string parent, int level)
        {
            foreach (TaskItem t in ChildrenOf(parent))
            {
                bool has = ChildrenOf(t.Id).Count > 0;
                o.Add(new TaskRow(t, level, has));
                if (has && folded?.Contains(t.Id) != true) Add(t.Id, level + 1);
            }
        }
        Add("", 0);
        return o;
    }

    /// <summary>Úkol a vše pod ním.</summary>
    public List<TaskItem> Subtree(string id)
    {
        var o = new List<TaskItem>();
        if (Get(id) is not { } t) return o;
        o.Add(t);
        foreach (TaskItem c in ChildrenOf(id)) o.AddRange(Subtree(c.Id));
        return o;
    }

    /// <summary>Vybrané úkoly v pořadí osnovy, bez těch, které jsou pod jiným vybraným.</summary>
    public List<TaskItem> Top(IEnumerable<string> ids)
    {
        var set = new HashSet<string>(ids);
        var o = new List<TaskItem>();
        void Walk(string parent)
        {
            foreach (TaskItem t in ChildrenOf(parent))
            {
                if (set.Contains(t.Id)) o.Add(t);
                else Walk(t.Id);
            }
        }
        Walk("");
        return o;
    }

    /// <summary>Přesune vybrané i s podúkoly. Prázdný seznam = není kam.</summary>
    public List<TaskItem> Move(IEnumerable<string> ids, TaskMove how)
    {
        List<TaskItem> sel = Top(ids);
        if (sel.Count == 0) return sel;
        TaskItem first = sel[0], last = sel[^1];
        string up = ParentOf(first.Id);
        switch (how)
        {
            case TaskMove.UP:
                return Sibling(first.Id, -1) is { } above ? Place(sel, up, above.Id, false) : new();
            case TaskMove.DOWN:
                return Sibling(last.Id, 1) is { } below ? Place(sel, ParentOf(last.Id), below.Id, true) : new();
            case TaskMove.LEFT:
                return up.Length == 0 ? new() : Place(sel, ParentOf(up), up, true);
            default:
                return Sibling(first.Id, -1) is { } parent ? Place(sel, parent.Id, null, true) : new();
        }
    }

    private TaskItem? Sibling(string id, int step)
    {
        List<TaskItem> l = _children[ParentOf(id)];
        int i = l.FindIndex(t => t.Id == id) + step;
        return i < 0 || i >= l.Count ? null : l[i];
    }

    /// <summary>Zařadí úkoly pod rodiče před/za daného sourozence; bez sourozence na konec (after) nebo začátek.</summary>
    public List<TaskItem> Place(IReadOnlyList<TaskItem> tasks, string parent, string? next, bool after)
    {
        var moving = new HashSet<string>(tasks.Select(t => t.Id));
        var rest = new List<TaskItem>();
        int at = -1;
        foreach (TaskItem t in ChildrenOf(parent))
        {
            if (t.Id == next) at = rest.Count + (after && !moving.Contains(t.Id) ? 1 : 0);
            if (!moving.Contains(t.Id)) rest.Add(t);
        }
        if (at < 0) at = after ? rest.Count : 0;
        string a = at == 0 ? "" : rest[at - 1].Order;
        string? b = at == rest.Count ? null : rest[at].Order;
        var o = new List<TaskItem>();
        if (b == null || string.CompareOrdinal(a, b) < 0)
        {
            foreach (TaskItem t in tasks) o.Add(t with { Parent = parent, Order = a = Between(a, b) });
            return o;
        }
        // Sourozenci se stejným pořadím (souběh na dvou zařízeních): očísluje se celá úroveň.
        rest.InsertRange(at, tasks);
        a = "";
        foreach (TaskItem t in rest)
        {
            a = Between(a, null);
            if (moving.Contains(t.Id) || a != t.Order) o.Add(t with { Parent = parent, Order = a });
        }
        return o;
    }

    private static int Digit(string s, int i) => i < s.Length ? Digits.IndexOf(s[i]) : 0;

    /// <summary>Pořadí mezi dvěma řetězci; b null = bez horní meze. Nikdy nekončí nulou, aby šlo vždy vložit před něj.</summary>
    internal static string Between(string a, string? b)
    {
        if (b == null)
        {
            int n = 0;
            for (int i = 0; i < 4; i++) n = n * 36 + Digit(a, i);
            if (n <= AppendMax)
            {
                n += Step;
                if (n % 36 == 0) n++;
                var c = new char[4];
                for (int i = 3; i >= 0; i--, n /= 36) c[i] = Digits[n % 36];
                return new string(c);
            }
        }
        else
        {
            int k = 0;
            while (k < b.Length && (k < a.Length ? a[k] : '0') == b[k]) k++;
            if (k > 0) return b[..k] + Between(k < a.Length ? a[k..] : "", b[k..]);
        }
        int x = Digit(a, 0), y = b == null ? 36 : Digits.IndexOf(b[0]);
        if (y - x > 1) return Digits[(x + y) / 2].ToString();
        if (b is { Length: > 1 }) return b[..1];
        return Digits[x] + After(a.Length == 0 ? "" : a[1..]);
    }

    /// <summary>Něco za a, bez horní meze, po jednom znaku.</summary>
    private static string After(string a)
    {
        int x = Digit(a, 0);
        return x < 35 ? Digits[(x + 37) / 2].ToString() : "z" + After(a[1..]);
    }

    /// <summary>Jsou-li všechny splněné, vrátí je mezi nesplněné, jinak splní zbývající.</summary>
    public List<TaskItem> Toggle(IEnumerable<string> ids, DateTime now)
    {
        List<TaskItem> sel = ids.Distinct().Select(Get).OfType<TaskItem>().ToList();
        return sel.All(t => t.Done)
            ? sel.Select(t => t.WithState(TaskItem.StateTodo, now)).ToList()
            : sel.Where(t => !t.Done).Select(t => t.WithState(TaskItem.StateDone, now)).ToList();
    }

    /// <summary>Název s [/] a [%] doplněnými podle přímých podúkolů, které mají stav.</summary>
    public string ShownTitle(TaskItem t)
    {
        if (!t.Title.Contains('[')) return t.Title;
        List<TaskItem> all = ChildrenOf(t.Id).Where(c => c.State.Length > 0).ToList();
        int done = all.Count(c => c.Done);
        double pct = all.Count == 0 ? 0 : Math.Floor(100.0 * done / all.Count + 0.5);
        return Regex.Replace(Regex.Replace(t.Title, @"\[[0-9]*%\]", $"[{pct}%]"), @"\[[0-9]*/[0-9]*\]", $"[{done}/{all.Count}]");
    }
}
