using System.Windows.Threading;
using NotesOtuTom.Core.Engine;
using WinForms = System.Windows.Forms;

namespace NotesOtuTom.App;

/// <summary>Windows oznámení přes balón NotifyIcon.</summary>
public sealed class Notifier : INotifier
{
    private readonly Func<WinForms.NotifyIcon?> _tray;
    private readonly Dispatcher _dispatcher;

    public Notifier(Func<WinForms.NotifyIcon?> tray, Dispatcher dispatcher)
    {
        _tray = tray;
        _dispatcher = dispatcher;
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
                ? AppInfo.VersionLabel + " · spojení: " + connections
                : AppInfo.VersionLabel + " · běží";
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
        Balloon("Žádosti o přidání zařízení",
            $"Zařízení {shown} chce přidat toto zařízení.", WinForms.ToolTipIcon.Info);
    }

    public void Pairing(string peerId, string? name)
    {
        string shown = string.IsNullOrWhiteSpace(name) ? NetInfoShort(peerId) : name!;
        Balloon("Párování zařízení",
            $"Zařízení {shown} chce spárovat. Otevřete NotesOtuTom.", WinForms.ToolTipIcon.Info);
    }

    public void Cancel(string? key)
    {
        // Balónová oznámení Windows nelze spolehlivě rušit podle klíče.
    }

    private void Balloon(string title, string text, WinForms.ToolTipIcon icon)
    {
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
