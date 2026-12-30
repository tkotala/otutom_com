using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NotesOtuTom.Core;
using NotesOtuTom.Core.Data;
using NotesOtuTom.Core.Engine;
using NotesOtuTom.Core.Net;
using NotesOtuTom.Core.Plugins;
using NotesOtuTom.Core.Tasks;
using DataGroup = NotesOtuTom.Core.Data.Group;

namespace NotesOtuTom.App.Views.Chat;

/// <summary>Společné pro detail zařízení, detail sady a členy (ui/ShareItems.java): co jde sdílet, řádek se zaškrtávátkem a dotazy před změnou.</summary>
internal static class ShareItems
{
    public static string Uninstalled => Lang.T("Odinstalované doplňky");
    public static string UninstalledSub => Lang.T("doplněk tu není nainstalovaný");
    public static string WaitText => Lang.T("Čeká se, až druhé zařízení označí za své i toto.");

    /// <summary>Jednotné číslo druhu položky podle nadpisu oddílu.</summary>
    public static string Kind(string head) => head == Lang.T("Skupiny") ? Lang.T("skupina") : head == Lang.T("Sešity poznámek") ? Lang.T("sešit")
        : head == Lang.T("Úkoly") ? Lang.T("úkoly") : head == Uninstalled ? UninstalledSub : Lang.T("doplněk");

    /// <summary>Výběr víc položek po druzích; has = co už má a odkud, jen k přečtení.</summary>
    public static List<DataGroup> Pick(Window owner, Engine engine, string title, List<(string Head, DataGroup Group)> offer, List<(string Name, string From)> has)
    {
        var box = new StackPanel();
        var rows = new List<(DataGroup Group, Row Row)>();
        foreach (var section in offer.GroupBy(o => o.Head))
        {
            box.Children.Add(Head(section.Key, box.Children.Count == 0));
            List<DataGroup> groups = section.Select(o => o.Group).ToList();
            foreach (DataGroup g in groups)
            {
                var r = new Row(g.Name, false);
                r.Sub(Who(engine, g, groups), "Text2Brush");
                rows.Add((g, r));
                box.Children.Add(r.Line);
            }
        }
        if (has.Count > 0) box.Children.Add(Head(Lang.T("Už má"), box.Children.Count == 0));
        foreach ((string name, string from) in has)
        {
            box.Children.Add(new Emoji.Wpf.TextBlock { Text = name, FontSize = 16, Foreground = UiHelpers.Brush("Text2Brush"), TextWrapping = TextWrapping.Wrap });
            box.Children.Add(new TextBlock { Text = from, FontSize = 14, Foreground = UiHelpers.Brush("AccentDarkBrush"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        }
        var scroll = new ScrollViewer { Content = box, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 460 };
        if (rows.Count == 0)
        {
            Dialogs.Sheet(owner, title, _ => scroll);
            return new();
        }
        return Dialogs.Form(owner, title, scroll, Lang.T("Přidat")) == 1 ? rows.Where(r => r.Row.Checked).Select(r => r.Group).ToList() : new();
    }

    /// <summary>Řádek se zaškrtávátkem a stavem pod názvem; Line = celý řádek i s případným tlačítkem.</summary>
    public sealed class Row
    {
        public DockPanel Line { get; } = new();
        public CheckBox Box { get; }
        private readonly TextBlock _sub = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };

        public Row(string name, bool isChecked, Action? changed = null)
        {
            var col = new StackPanel();
            col.Children.Add(new Emoji.Wpf.TextBlock { Text = name, FontSize = 16, Foreground = UiHelpers.Brush("TextBrush"), TextWrapping = TextWrapping.Wrap });
            col.Children.Add(_sub);
            Box = new CheckBox
            {
                Content = col,
                IsChecked = isChecked,
                MinHeight = 40,
                Margin = new Thickness(0, 4, 0, 4),
                VerticalContentAlignment = VerticalAlignment.Center
            };
            if (changed != null) Box.Click += (_, _) => changed();
            Line.Children.Add(Box);
        }

        public bool Checked => Box.IsChecked == true;

        public void Sub(string text, string brush)
        {
            _sub.Text = text;
            _sub.Foreground = UiHelpers.Brush(brush);
            _sub.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        public void AddRight(UIElement e)
        {
            DockPanel.SetDock(e, Dock.Right);
            Line.Children.Insert(0, e);
        }
    }

    public static TextBlock Head(string text, bool first) => new()
    {
        Text = text,
        FontSize = 14,
        FontWeight = FontWeights.SemiBold,
        Foreground = UiHelpers.Brush("AccentDarkBrush"),
        Margin = new Thickness(0, first ? 4 : 16, 0, 4)
    };

    /// <summary>Nadpis oddílu a co se v něm dá sdílet. Doplněk, který se zatím s nikým nesdílí, vynechá shared (už sdílenou sadu dat má).
    /// Data odinstalovaného doplňku se nenabízejí; jsou zvlášť v Uninstalled, když o nich used řekne, že se sdílejí.</summary>
    public static List<(string Head, List<DataGroup> Groups)> Sections(Engine engine, Func<string, bool> shared, Func<string, bool> used)
    {
        string selfId = IdentityStore.Get(engine.Prefs).Id;
        var taskSpaces = new HashSet<string>(engine.Db.GetPluginSpaces(TaskItem.Plugin));
        DataGroup Local(string space, string name) => new(space, name, null, selfId, "", 0, null, 0, 0, 0, 0, 2);
        var result = new List<(string, List<DataGroup>)>();
        string[] heads = { Lang.T("Skupiny"), Lang.T("Sešity poznámek"), Lang.T("Doplňky"), Lang.T("Úkoly") };
        var left = new List<DataGroup>();
        for (int kind = 0; kind < heads.Length; kind++)
        {
            List<DataGroup> groups = engine.Db.GetGroups(Math.Min(kind, 2))
                .Where(g => kind < 2 || taskSpaces.Contains(g.Id) == (kind == 3) && !engine.Db.PluginSpaceMerged(g.Id))
                .Where(g => engine.Db.GetMember(g.Id, selfId)?.Status == Protocol.MemberJoined).ToList();
            // Co se zatím nesdílí: skupina vznikne až uložením.
            if (kind == 2)
            {
                left = groups.Where(g => Installed(engine, g) == null && used(g.Id)).Select(g => Local(g.Id, Title(engine, g))).ToList();
                groups = groups.Where(g => Installed(engine, g) != null).Select(g => Local(g.Id, Title(engine, g))).ToList();
                foreach (InstalledPlugin p in engine.Plugins.List())
                {
                    string space = engine.Db.PluginSpace(p.SpaceId);
                    if (p.Package.Permissions.Contains("data") && engine.Db.GetGroup(space) == null && !shared(p.Package.Id))
                        groups.Add(Local(space, p.Package.Name));
                }
            }
            if (kind == 3)
                groups.AddRange(new TaskStore(engine).Projects().Where(p => engine.Db.GetGroup(p.Space) == null).Select(p => Local(p.Space, p.Name)));
            if (groups.Count > 0) result.Add((heads[kind], groups));
        }
        if (left.Count > 0) result.Add((Uninstalled, left));
        return result;
    }

    /// <summary>Nainstalovaný doplněk, kterému prostor patří; null = odinstalovaný. Prázdný prostor (pozvánka bez dat) se pozná podle jména.</summary>
    private static InstalledPlugin? Installed(Engine engine, DataGroup g)
    {
        List<string> ids = engine.Db.GetPluginIds(g.Id);
        return engine.Plugins.List().FirstOrDefault(p => ids.Count == 0
            ? engine.Db.PluginSpace(p.SpaceId) == g.Id || p.Package.Name == g.Name : ids.Contains(p.Package.Id));
    }

    /// <summary>Dnešní jméno: skupina doplňku si drží to, které měl při nasdílení.</summary>
    public static string Title(Engine engine, DataGroup g)
    {
        if (!g.PluginSpace()) return g.Name;
        List<string> ids = engine.Db.GetPluginIds(g.Id);
        if (ids.Contains(TaskItem.Plugin)) return g.Name;
        return Installed(engine, g)?.Package.Title ?? (ids.Contains("otutom.lide") ? Lang.T("Vděčnost") : g.Name);
    }

    /// <summary>Kdo v ní je, když je stejně pojmenovaných víc (doplněk sdílený zvlášť s různými lidmi), jinak prázdné.</summary>
    public static string Who(Engine engine, DataGroup g, List<DataGroup> all)
    {
        if (all.Count(x => x.Name == g.Name) < 2) return "";
        string selfId = IdentityStore.Get(engine.Prefs).Id;
        List<string> names = engine.Db.GetActiveMembers(g.Id).Where(m => m.PeerId != selfId)
            .Select(m => engine.Db.GetContact(m.PeerId) is { } c ? Name(c) : string.IsNullOrEmpty(m.Name) ? NetInfo.ShortId(m.PeerId) : m.Name).ToList();
        return names.Count == 0 ? "" : Lang.T("sdíleno s: {0}", string.Join(", ", names));
    }

    /// <summary>Doplněk (ne projekt úkolů): před sdílením se ptá, protože se s daty posílá i on.</summary>
    public static bool IsPlugin(Engine engine, DataGroup g) => g.PluginSpace() && !engine.Db.GetPluginSpaces(TaskItem.Plugin).Contains(g.Id)
        && (engine.Db.GetGroup(g.Id) != null || engine.Plugins.List().Any(p => engine.Db.PluginSpace(p.SpaceId) == g.Id));

    /// <summary>Prostor, který je zatím jen místní, se začne sdílet, aby do něj šlo zvát.</summary>
    public static void EnsureShared(Engine engine, DataGroup g)
    {
        if (g.PluginSpace() && engine.Db.GetGroup(g.Id) == null) engine.SharePluginSpace(g.Id, g.Name, null);
    }

    public static string Name(Contact c) => string.IsNullOrWhiteSpace(c.Name) ? NetInfo.ShortId(c.Id) : c.Name;

    /// <summary>Zařízení, která jsem označil za své (i ta, která ještě neodpověděla).</summary>
    public static HashSet<string> Marked(Engine engine) => engine.Db.GetContacts().Where(c => engine.Db.MyDevice(c.Id) == 1).Select(c => c.Id).ToHashSet();

    public static bool InSet(Engine engine, Engine.SetInfo s, string peerId) =>
        s.Id == DeviceSets.Mine ? engine.Db.MyDevice(peerId) == 1 : s.Devices.ContainsKey(peerId);

    /// <summary>Přijde-li někdo změnou o přístup, zeptá se: true = odebrat hned, false = přístup nechat, null = zrušeno.</summary>
    public static bool? ConfirmLosses(Window? owner, Engine engine, List<DeviceSets.Pair> losses)
    {
        if (losses.Count == 0) return false;
        string Who(DeviceSets.Pair p) => engine.Db.GetContact(p.Peer) is { } c ? Name(c)
            : engine.Db.GetMember(p.Group, p.Peer)?.Name is { Length: > 0 } n ? n : NetInfo.ShortId(p.Peer);
        string list = string.Join("\n", losses.GroupBy(Who).OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => "• " + g.Key + ": " + string.Join(", ", g.Select(p => engine.Db.GetGroup(p.Group) is { } x ? Title(engine, x) : ""))));
        int answer = Dialogs.Choice(owner, Lang.T("Odebrat přístup?"), Lang.T("Ze sady už se nebude sdílet:\n{0}", list), Lang.T("Odebrat přístup"), Lang.T("Nechat přístup"));
        return answer < 0 ? null : answer == 1;
    }

    public static bool ConfirmPlugins(Window? owner, IReadOnlyCollection<string> plugins, string with) =>
        plugins.Count == 0 || Plugins.PluginSharing.ConfirmShare(owner, string.Join(", ", plugins), with);

    /// <summary>Sada s touto položkou navíc nebo bez ní; false = uživatel to zrušil.</summary>
    public static bool Toggle(Window? owner, Engine engine, Engine.SetInfo set, DataGroup g, bool on)
    {
        HashSet<string> shares = set.Shares.ToHashSet();
        if (on) shares.Add(g.Id);
        else shares.Remove(g.Id);
        if (on && IsPlugin(engine, g) && !ConfirmPlugins(owner, new[] { Title(engine, g) }, set.Name)) return false;
        if (ConfirmLosses(owner, engine, engine.DeviceSetLosses(set.Id, null, shares)) is not { } kick) return false;
        EnsureShared(engine, g);
        engine.SaveDeviceSet(set.Id, null, null, shares, kick);
        return true;
    }
}
