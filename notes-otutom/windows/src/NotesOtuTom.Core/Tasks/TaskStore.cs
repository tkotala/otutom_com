using System.Globalization;
using System.Text.Json;
using NotesOtuTom.Core.Data;

namespace NotesOtuTom.Core.Tasks;

public sealed record TaskProject(string Space, string Name);

/// <summary>Projekty a úkoly v úložišti doplňků (vzor TaskStore.java): projekt = prostor, sdílí se a synchronizuje stejně jako data doplňku.</summary>
public sealed class TaskStore
{
    private readonly Engine.Engine _engine;

    public TaskStore(Engine.Engine engine) => _engine = engine;

    public List<TaskProject> Projects()
    {
        string self = Engine.IdentityStore.Get(_engine.Prefs).Id;
        return _engine.Db.GetPluginSpaces(TaskItem.Plugin)
            .Where(s => _engine.Db.GetGroup(s) == null || _engine.Db.GetMember(s, self)?.Status == Protocol.MemberJoined)
            .Select(Project).OfType<TaskProject>()
            .OrderBy(p => p.Name, StringComparer.Create(CultureInfo.GetCultureInfo("cs-CZ"), true)).ToList();
    }

    public TaskProject? Project(string space)
    {
        if (_engine.Db.GetPluginRecord(space, TaskItem.Plugin, TaskItem.Projects + "/" + TaskItem.ProjectKey)?.Record is not { Deleted: false } r) return null;
        string name = "";
        try
        {
            using JsonDocument doc = JsonDocument.Parse(r.Json ?? "");
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("nazev", out JsonElement n)
                && n.ValueKind == JsonValueKind.String) name = n.GetString()!;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            // Nečitelný název: projekt se ukáže pod náhradním.
        }
        return new TaskProject(space, name.Length > 0 ? name : Lang.T("Projekt"));
    }

    public string Create(string name)
    {
        string space = NewId();
        Rename(space, name);
        return space;
    }

    public void Rename(string space, string name)
    {
        if (name.Length > Protocol.MaxGroupName) name = name[..Protocol.MaxGroupName];
        _engine.SavePluginRecord(space, TaskItem.Plugin, TaskItem.Projects, TaskItem.ProjectKey,
            JsonSerializer.Serialize(new Dictionary<string, string> { ["nazev"] = name }));
        if (_engine.Db.GetGroup(space) != null) _engine.RenameGroup(space, name);
    }

    public static string NewId() => Convert.ToHexString(Crypto.Random(16)).ToLowerInvariant();

    public TaskTree Tree(string space) => new(All(space));

    public List<TaskItem> All(string space)
        => _engine.Db.GetPluginCollection(space, TaskItem.Plugin, TaskItem.Tasks)
            .Select(r => TaskItem.Read(r.Record.Key, r.Record.Json)).OfType<TaskItem>().ToList();

    public TaskItem? Get(string space, string id)
        => _engine.Db.GetPluginRecord(space, TaskItem.Plugin, TaskItem.Tasks + "/" + id)?.Record is { Deleted: false } r ? TaskItem.Read(id, r.Json) : null;

    public void Save(string space, IEnumerable<TaskItem> tasks) => Write(space, tasks, false);

    public void Delete(string space, IEnumerable<TaskItem> tasks) => Write(space, tasks, true);

    private void Write(string space, IEnumerable<TaskItem> tasks, bool delete)
    {
        _engine.Reminders?.Check();
        foreach (TaskItem t in tasks)
            _engine.SavePluginRecord(space, TaskItem.Plugin, TaskItem.Tasks, t.Id, delete ? null : t.ToJson(), delete);
        _engine.Reminders?.Edited();
    }
}

/// <summary>
/// Upozornění úkolů: každých pár vteřin ukáže ta, jejichž čas od poslední kontroly přišel (i po spuštění aplikace).
/// Opakované upozornění (TaskTime ~5m) zní, dokud úkol není splněn. V Nočním klidu se nic neukáže a poslední kontrola
/// se neposune: po jeho konci se ukáže, co mezitím přišlo (jako TaskReminders.java).
/// </summary>
public sealed class TaskReminders
{
    public static readonly TimeSpan SnoozeTime = TimeSpan.FromMinutes(5);
    private readonly Engine.Engine _engine;
    private readonly Action<TaskProject, TaskItem> _show;
    /// <summary>Denní upozornění doplňku (od 0.9.29); zapojí ho okno aplikace.</summary>
    public Action<NotesOtuTom.Core.Plugins.InstalledPlugin, NotesOtuTom.Core.Plugins.PluginReminder>? ShowPlugin { get; set; }
    private readonly Dictionary<(string Space, string Id), DateTime> _snoozed = new();
    private DateTime? _last;

    public TaskReminders(Engine.Engine engine, Action<TaskProject, TaskItem> show)
    {
        _engine = engine;
        _show = show;
    }

    public void Snooze(string space, string id)
    {
        lock (_snoozed) _snoozed[(space, id)] = DateTime.Now + SnoozeTime;
    }

    /// <summary>Úpravu udělal uživatel tady: na právě zadaný minulý čas se neupozorňuje.</summary>
    public void Edited()
    {
        lock (_snoozed) Remember(DateTime.Now, true);
    }

    public void Check() => Check(DateTime.Now);

    /// <summary>Nastavení je soubor, proto se čas ukládá jen občas a po každé změně.</summary>
    private void Remember(DateTime now, bool save)
    {
        _last = now;
        if (!save && _engine.Prefs.TaskReminded() is { } saved && saved <= now && now - saved < TimeSpan.FromMinutes(10)) return;
        _engine.Prefs.SetTaskReminded(now);
    }

    /// <summary>Denní upozornění doplňků (PluginReminder): ukáže to, jehož dnešní čas nastal od last a záznam dnes chybí.</summary>
    private bool Plugins(DateTime last, DateTime now)
    {
        bool shown = false;
        foreach (NotesOtuTom.Core.Plugins.InstalledPlugin p in _engine.Plugins.List())
        {
            if (!p.Enabled || !p.Package.Permissions.Contains("upozorneni")) continue;
            if (NotesOtuTom.Core.Plugins.PluginReminder.Parse(_engine.Plugins.GetLocal(p.Package.Id, NotesOtuTom.Core.Plugins.PluginReminder.LocalKey)) is not { } r) continue;
            try
            {
                if (r.DueBetween(last, now) is not { } due) continue;
                if (NotesOtuTom.Core.Plugins.PluginReminder.DoneOn(_engine.PluginData(p).All(r.Collection).Select(x => x.Json), DateOnly.FromDateTime(due))) continue;
                shown = true;
                ShowPlugin?.Invoke(p, r);
            }
            catch (Exception ex) { NotesOtuTom.Core.Engine.LogStore.Warn("Doplňky", "upozornění " + p.Package.Id, ex); }
        }
        return shown;
    }

    internal void Check(DateTime now)
    {
        lock (_snoozed)
        {
            DateTime last = _last ?? _engine.Prefs.TaskReminded() ?? now;
            if (last > now) last = now;
            if (QuietHours.Parse(_engine.Prefs.QuietHours()).Quiet(now)) return;
            bool shown = false;
            var store = new TaskStore(_engine);
            foreach (TaskProject p in store.Projects())
            {
                foreach (TaskItem t in store.All(p.Space))
                {
                    if (t.Done || t.Remind == null) continue;
                    bool again = _snoozed.TryGetValue((p.Space, t.Id), out DateTime s) && s <= now;
                    if (again) _snoozed.Remove((p.Space, t.Id));
                    if (!again && !(t.Remind.AlarmAfter(last) is { } at && at <= now)) continue;
                    shown = true;
                    _show(p, t);
                }
            }
            shown |= Plugins(last, now);
            Remember(now, shown);
        }
    }
}
