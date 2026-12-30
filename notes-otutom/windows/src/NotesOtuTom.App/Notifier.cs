using System.Windows.Threading;
using NotesOtuTom.Core.Engine;
using WinForms = System.Windows.Forms;

namespace NotesOtuTom.App;

/// <summary>Windows oznámení přes balón NotifyIcon. V Nočním klidu se zadrží a ukážou po jeho konci (FlushHeld).</summary>
public sealed class Notifier : INotifier
{
    private readonly Func<WinForms.NotifyIcon?> _tray;
    private readonly Dispatcher _dispatcher;
    private readonly Func<string> _quiet;
    private readonly List<(string Title, string Text)> _held = new();

    public Notifier(Func<WinForms.NotifyIcon?> tray, Dispatcher dispatcher, Func<string> quiet)
    {
        _tray = tray;
        _dispatcher = dispatcher;
        _quiet = quiet;
    }

    /// <summary>Po konci Nočního klidu: zadržená oznámení ven (balón ukáže jen jedno, víc se sečte).</summary>
    public void FlushHeld()
    {
        List<(string Title, string Text)> held;
        lock (_held)
        {
            if (_held.Count == 0 || NotesOtuTom.Core.Tasks.QuietHours.Parse(_quiet()).Quiet(DateTime.Now)) return;
            held = new(_held);
            _held.Clear();
        }
        if (held.Count == 1) Balloon(held[0].Title, held[0].Text, WinForms.ToolTipIcon.Info, true);
        else Balloon(Lang.T("Během Nočního klidu"), Lang.T("Oznámení: {0} · poslední: {1}", held.Count, held[^1].Title), WinForms.ToolTipIcon.Info, true);
    }

    public void Init()
    {
        LogStore.Log("Notifier", "oznámení připravena");
    }

    public void Foreground(int connections)
    {
        Post(() =>
        {
            WinForms.NotifyIcon? tray = _tray();
            if (tray is null || !tray.Visible) return;
            tray.Text = connections > 0
                ? Lang.T("{0} · spojení: {1}", AppInfo.VersionLabel, connections)
                : Lang.T("{0} · běží", AppInfo.VersionLabel);
        });
    }

    public void Message(string key, bool group, string title, string text)
    {
        if (Bus.IsConversationOpen(key))
            return;
        Balloon(title, text, WinForms.ToolTipIcon.Info);
    }

    public void Request(string peerId, string name)
    {
        string shown = string.IsNullOrWhiteSpace(name) ? NetInfoShort(peerId) : name;
        Balloon(Lang.T("Žádosti o přidání zařízení"),
            Lang.T("Zařízení {0} chce přidat toto zařízení.", shown), WinForms.ToolTipIcon.Info);
    }

    public void Pairing(string peerId, string? name)
    {
        string shown = string.IsNullOrWhiteSpace(name) ? NetInfoShort(peerId) : name!;
        Balloon(Lang.T("Párování zařízení"),
            Lang.T("Zařízení {0} chce spárovat. Otevřete NotesOtuTom.", shown), WinForms.ToolTipIcon.Info, true);
    }

    public void SetStep(string title, string text) => Balloon(title, text, WinForms.ToolTipIcon.Info);

    public void Cancel(string? key)
    {
        // Balónová oznámení Windows nelze spolehlivě rušit podle klíče.
    }

    /// <summary>now = i v Nočním klidu (párování dělá uživatel právě teď).</summary>
    private void Balloon(string title, string text, WinForms.ToolTipIcon icon, bool now = false)
    {
        if (!now && NotesOtuTom.Core.Tasks.QuietHours.Parse(_quiet()).Quiet(DateTime.Now))
        {
            lock (_held) _held.Add((title, text));
            return;
        }
        Post(() =>
        {
            WinForms.NotifyIcon? tray = _tray();
            if (tray is null || !tray.Visible) return;
            tray.ShowBalloonTip(5000, title, text, icon);
        });
    }

    private void Post(Action action)
    {
        if (_dispatcher.CheckAccess())
            action();
        else
            _dispatcher.BeginInvoke(action);
    }

    private static string NetInfoShort(string? id) =>
        string.IsNullOrEmpty(id) ? "" : (id.Length <= 8 ? id : id[..8]);
}
