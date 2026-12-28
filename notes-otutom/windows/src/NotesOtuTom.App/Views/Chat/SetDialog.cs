using System.Windows;
using System.Windows.Controls;
using NotesOtuTom.Core.Data;
using NotesOtuTom.Core.Engine;
using DataGroup = NotesOtuTom.Core.Data.Group;

namespace NotesOtuTom.App.Views.Chat;

/// <summary>Sada zařízení na jedné obrazovce (ui/SetDialog.java): název, která zařízení v ní jsou a co se s nimi sdílí. Platí až po Uložit.</summary>
public static class SetDialog
{
    public static void Create(Window? owner, Engine engine)
    {
        string? name = Dialogs.Prompt(owner, Lang.T("Nová sada"), Lang.T("Název sady"))?.Trim();
        if (!string.IsNullOrEmpty(name)) Show(owner, engine, Engine.NewDeviceSetId(), name);
    }

    /// <summary>newName = sada teprve vzniká.</summary>
    public static void Show(Window? owner, Engine engine, string setId, string? newName = null)
    {
        Engine.SetInfo? set = engine.GetDeviceSets().FirstOrDefault(s => s.Id == setId);
        if (set == null && newName == null) return;
        bool mine = setId == DeviceSets.Mine;
        string selfId = IdentityStore.Get(engine.Prefs).Id, title = set?.Name ?? newName!;
        HashSet<string> inside = mine ? ShareItems.Marked(engine) : set?.Devices.Keys.ToHashSet() ?? new HashSet<string> { selfId };
        IReadOnlyCollection<string> shares = set?.Shares ?? (IReadOnlyCollection<string>)Array.Empty<string>();

        var content = new StackPanel();
        TextBox? name = null;
        if (!mine)
        {
            name = new TextBox { Text = title, FontSize = 16, Padding = new Thickness(8, 6, 8, 6), MaxLength = DeviceSets.MaxName };
            System.Windows.Automation.AutomationProperties.SetName(name, Lang.T("Název sady"));
            content.Children.Add(name);
        }
        var devices = new Dictionary<string, ShareItems.Row>();
        ShareItems.Row Add(ShareItems.Row r)
        {
            content.Children.Add(r.Line);
            return r;
        }
        content.Children.Add(ShareItems.Head(Lang.T("Zařízení"), mine));
        if (!mine) devices[selfId] = Add(new ShareItems.Row(Lang.T("{0} (toto zařízení)", engine.Prefs.Name()), inside.Contains(selfId)));
        foreach (Contact c in engine.Db.GetContacts().Where(c => !c.Removed()))
        {
            ShareItems.Row r = devices[c.Id] = Add(new ShareItems.Row(ShareItems.Name(c), inside.Contains(c.Id)));
            if (mine && inside.Contains(c.Id) && !engine.Db.MarkedByPeer(c.Id)) r.Sub(ShareItems.WaitText, "WarnBrush");
        }
        // Zařízení, které zná jen jiné moje zařízení.
        if (set != null)
            foreach ((string id, string deviceName) in set.Devices.Where(d => !devices.ContainsKey(d.Key)).ToList())
                devices[id] = Add(new ShareItems.Row(deviceName, true));

        HashSet<string> sharedPlugins = shares.Where(g => engine.Db.GetGroup(g) != null).SelectMany(engine.Db.GetPluginIds).ToHashSet();
        var items = new List<(DataGroup Group, ShareItems.Row Row)>();
        foreach ((string head, List<DataGroup> groups) in ShareItems.Sections(engine, sharedPlugins.Contains, id => shares.Contains(id)))
        {
            content.Children.Add(ShareItems.Head(head, false));
            foreach (DataGroup g in groups)
            {
                ShareItems.Row r = Add(new ShareItems.Row(g.Name, shares.Contains(g.Id)));
                r.Sub(head == ShareItems.Uninstalled ? ShareItems.UninstalledSub : ShareItems.Who(engine, g, groups), "Text2Brush");
                items.Add((g, r));
            }
        }

        int answer = Dialogs.Form(owner, title, new ScrollViewer
        {
            Content = content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = 480
        }, Lang.T("Uložit"), mine || set == null ? null : Lang.T("Smazat sadu"));
        if (answer < 0) return;
        if (answer == 0)
        {
            if (!Dialogs.Confirm(owner, Lang.T("Smazat sadu"), Lang.T("Smazat sadu „{0}“? Skupiny, sešity ani data se nesmažou.", title), Lang.T("Smazat"))) return;
            if (ShareItems.ConfirmLosses(owner, engine, engine.DeviceSetLosses(setId, null, null, true)) is { } drop)
                engine.SaveDeviceSet(setId, null, null, null, drop, true);
            return;
        }
        HashSet<string> newDevices = devices.Where(d => d.Value.Checked).Select(d => d.Key).ToHashSet(), newShares = shares.ToHashSet();
        foreach ((DataGroup g, ShareItems.Row r) in items) if (!r.Checked) newShares.Remove(g.Id);
        List<DataGroup> added = items.Where(i => i.Row.Checked && newShares.Add(i.Group.Id)).Select(i => i.Group).ToList();
        if (!ShareItems.ConfirmPlugins(owner, added.Where(g => ShareItems.IsPlugin(engine, g)).Select(g => g.Name).ToList(), title)) return;
        if (ShareItems.ConfirmLosses(owner, engine, engine.DeviceSetLosses(setId, newDevices, newShares)) is not { } kick) return;
        foreach (DataGroup g in added) ShareItems.EnsureShared(engine, g);
        engine.SaveDeviceSet(setId, string.IsNullOrWhiteSpace(name?.Text) ? newName : name.Text, newDevices, newShares, kick);
        Bus.Toast(Lang.T("Sada uložena"));
    }
}
