namespace NotesOtuTom.Core.Engine;

/// <summary>
/// Rozpracované přístupy jednoho zařízení (0.9.54), dokud je uživatel neuloží: zařízení má vše ze svých sad, kromě toho, co se mu
/// vypnulo, a k tomu to, co dostalo přímo. Stejně core/DeviceAccess.java, společné případy vectors/device-access.json.
/// </summary>
public sealed class DeviceAccess
{
    /// <summary>Sada. Gives = opravdu platí (Moje zařízení až po označení na obou stranách), Was/On = je v ní před změnou a teď.</summary>
    public sealed class SetRef(string id, string name, IReadOnlyCollection<string> shares, bool was, bool gives)
    {
        public string Id { get; } = id;
        public string Name { get; } = name;
        public IReadOnlyCollection<string> Shares { get; } = shares;
        public bool Was { get; } = was;
        public bool Gives { get; } = gives;
        public bool On { get; internal set; } = was;
        public bool Changed => On != Was;
    }

    /// <summary>Skupina, sešit, doplněk nebo projekt. Start/Want = zařízení ho má (mít) před změnou a teď.</summary>
    public sealed class Item(string id, bool member, bool direct, bool off, bool start)
    {
        public string Id { get; } = id;
        public bool Member { get; } = member;
        public bool Direct { get; } = direct;
        public bool Off { get; } = off;
        public bool Start { get; } = start;
        public bool Want { get; set; } = start;
        public bool Changed => Want != Start;
    }

    public List<SetRef> Sets { get; }
    public List<Item> Items { get; } = new();

    public DeviceAccess(List<SetRef> sets) => Sets = sets;

    /// <summary>direct = přímý přístup zapsaný vedle sady, off = ze sady vypnutý jen u tohoto zařízení.</summary>
    public Item Add(string id, bool member, bool direct, bool off)
    {
        bool set = Sets.Any(s => s.Was && s.Gives && s.Shares.Contains(id));
        var i = new Item(id, member, member && (direct || !set), off, member || set && !off);
        Items.Add(i);
        return i;
    }

    /// <summary>Sady, ze kterých položku právě dostává.</summary>
    public List<SetRef> From(Item i) => Sets.Where(s => s.On && s.Gives && s.Shares.Contains(i.Id)).ToList();

    /// <summary>Zařadit do sady nebo vyřadit: s novou sadou dostane vše, bez ní mu zůstane, co má přímo nebo z jiné sady.</summary>
    public void Toggle(SetRef s)
    {
        s.On = !s.On;
        if (!s.Gives) return;
        foreach (Item i in Items.Where(i => s.Shares.Contains(i.Id)))
        {
            if (From(i).Count == 0) i.Want = i.Direct;
            else if (s.On) i.Want = !s.Was || i.Start;
        }
    }

    public bool Dirty => Sets.Any(s => s.Changed) || Items.Any(i => i.Changed);

    /// <summary>Co po uložení zapnout. Co přinese nová sada, přijde samo.</summary>
    public List<string> TurnOn() => Items.Where(i => i.Want && !i.Member && !i.Start && !FromNew(i)).Select(i => i.Id).ToList();

    /// <summary>Co po uložení vypnout, i když to zařízení teprve má dostat ze sady.</summary>
    public List<string> TurnOff() => Items.Where(i => !i.Want && (i.Member || From(i).Count > 0 && (i.Start || FromNew(i)))).Select(i => i.Id).ToList();

    private bool FromNew(Item i) => From(i).Any(s => !s.Was);
}
