namespace NotesOtuTom.Core.Engine;

/// <summary>
/// Rozdělaná práce v okně štítků (0.9.33): mění se jen v paměti, do databáze ji zapíše až Hotovo, Zahodit ji zapomene.
/// Totéž v Javě (core/TagEdit.java), společné případy v windows/vectors/tag-edit.json.
/// </summary>
public sealed class TagEdit
{
    /// <summary>Zápis do databáze, volá se při Hotovo ve stejném pořadí, jak uživatel klikal.</summary>
    public interface ITarget
    {
        void Create(string name);
        void Set(string name, bool on);
        void Replace(string name, string? to);
    }

    private enum Kind { Create, On, Off, Replace }

    private readonly bool _filter;
    private readonly int _max;
    private readonly List<List<string>> _items, _before;
    private readonly List<(Kind Kind, string Name, string? To)> _ops = new();
    private bool _list; // změnil se sám seznam štítků

    /// <summary>items = štítky jednotlivých zpráv (poznámek); u filtru a neuložené poznámky jediný seznam vybraných.</summary>
    public TagEdit(IEnumerable<TagList.Entry> all, IEnumerable<IEnumerable<string>> items, bool filter, int max)
    {
        _filter = filter;
        _max = max;
        _items = items.Select(l => l.ToList()).ToList();
        _before = _items.Select(l => l.ToList()).ToList();
        All = TagList.Merge(all.Concat(_items.SelectMany(l => l).Where(t => t != TagList.None).Select(t => new TagList.Entry(t, 0))));
    }

    public List<TagList.Entry> All { get; private set; }

    public List<string> Item(int i) => _items[i];

    public bool On(string name) => _items.Count > 0 && _items.All(l => TagList.Has(l, name));

    /// <summary>false = někde už je štítků nejvyšší počet.</summary>
    public bool Set(string name, bool on)
    {
        if (_filter)
        {
            TagList.Toggle(_items[0], name, on);
            return true;
        }
        bool fits = true;
        int n = 0;
        foreach (List<string> l in _items)
        {
            if (TagList.Has(l, name) == on) continue;
            if (on && l.Count >= _max)
            {
                fits = false;
                continue;
            }
            TagList.Toggle(l, name, on);
            n++;
        }
        _ops.Add((on ? Kind.On : Kind.Off, name, null));
        Count(name, on ? n : -n);
        return fits;
    }

    public void Create(string name)
    {
        _ops.Add((Kind.Create, name, null));
        _list = true;
        Count(name, 0);
    }

    /// <summary>Přejmenuje nebo sloučí; to = null smaže.</summary>
    public void Replace(string name, string? to)
    {
        _ops.Add((Kind.Replace, name, to));
        _list = true;
        int n = All.Where(e => TagList.Same(e.Name, name)).Sum(e => e.Count);
        All = All.Where(e => !TagList.Same(e.Name, name)).ToList();
        foreach (List<string> l in _items.Where(l => TagList.Has(l, name)))
        {
            TagList.Toggle(l, name, false);
            if (to != null && !TagList.Has(l, to)) l.Add(to);
        }
        if (to != null) Count(to, n);
    }

    private void Count(string name, int add)
    {
        List<TagList.Entry> next = All.Select(e => TagList.Same(e.Name, name) ? e with { Count = Math.Max(0, e.Count + add) } : e).ToList();
        if (!next.Any(e => TagList.Same(e.Name, name))) next.Add(new TagList.Entry(name, Math.Max(0, add)));
        All = TagList.Merge(next);
    }

    /// <summary>Je co ztratit? Samotný výběr filtru se neptá, zaškrtnuté a zase odškrtnuté také ne.</summary>
    public bool Changed() => _list || !_filter && _items.Zip(_before).Any(x =>
        x.First.Count != x.Second.Count || x.First.Any(t => !TagList.Has(x.Second, t)));

    public void Save(ITarget t)
    {
        foreach ((Kind kind, string name, string? to) in _ops)
        {
            if (kind == Kind.Create) t.Create(name);
            else if (kind == Kind.Replace) t.Replace(name, to);
            else t.Set(name, kind == Kind.On);
        }
        _ops.Clear();
    }
}
