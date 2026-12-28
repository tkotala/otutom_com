using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using NotesOtuTom.App;
using NotesOtuTom.Core;

namespace NotesOtuTom.Lite;

public partial class App : Application
{
    /// <summary>Spuštění v GitHub Actions: založí kanál, vykreslí okno, načte stránku a skončí s výsledkem.</summary>
    private const string SelfTest = "--samokontrola";
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "NotesOtuTomLite");
    private CastHub? _hub;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool test = e.Args.Contains(SelfTest);
        DispatcherUnhandledException += (_, x) =>
        {
            if (test) return;
            x.Handled = true;
            MessageBox.Show(x.Exception.Message, "Notes OtuTom Lite", MessageBoxButton.OK, MessageBoxImage.Warning);
        };
        // Lite po sobě nic nenechává, takže ani protokol BLE přenosu na disku.
        NotesOtuTom.Core.Engine.LogStore.OnDiagnosticsChanged(false);
        // Lite nemá nastavení ani balíčky: česky v češtině a slovenštině, jinak anglicky.
        var lang = new NotesOtuTom.Core.Plugins.LangStore(Path.Combine(Root, "bez-balicku"));
        lang.Apply(lang.Resolve("", System.Globalization.CultureInfo.CurrentUICulture.Name));
        Theme.Apply(Theme.IsSystemDark());
        CleanOld();
        _hub = new CastHub(Environment.MachineName, "Windows", Path.Combine(Root, Environment.ProcessId.ToString()));
        _hub.SetRadio(new LiteRadio(_hub));
        var window = new MainWindow(_hub);
        window.Show();
        if (test) Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, async () => await Check(window));
    }

    /// <summary>Složky po dřívějších bězích, které nestihly uklidit (pád, vypnutí počítače).</summary>
    private static void CleanOld()
    {
        if (!Directory.Exists(Root)) return;
        foreach (string d in Directory.GetDirectories(Root))
        {
            if (int.TryParse(Path.GetFileName(d), out int pid) && Alive(pid)) continue;
            try { Directory.Delete(d, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* ještě otevřený soubor; příště */ }
        }
    }

    private static bool Alive(int pid)
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            return p.Id != Environment.ProcessId && p.ProcessName.Contains("Lite", StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException) { return false; }
    }

    private async Task Check(MainWindow w)
    {
        try
        {
            await w.OpenChannel("samokontrola heslo");
            CastHub.Channel c = _hub!.Channels().Single();
            _hub.PutText(c, null, "", "text");
            _hub.PutText(c, null, "", "https://example.com/");
            _hub.PutFile(c, "soubor.txt", "text/plain", new MemoryStream(new byte[100_000]));
            using var http = new HttpClient();
            string page = await http.GetStringAsync($"http://127.0.0.1:{_hub.Port}/");
            if (!page.Contains("crypto.js")) throw new InvalidOperationException(Lang.T("stránka"));
            w.Refresh();
            w.UpdateLayout();
            if (w.CardCount != 3) throw new InvalidOperationException("karet " + w.CardCount);
            w.CheckDialogs();
            _hub.Stop();
            Finish(0, "OK");
        }
        catch (Exception e) { Finish(1, e.ToString()); }
    }

    private void Finish(int code, string text)
    {
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "lite-samokontrola.txt"), text);
        Shutdown(code);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_hub is { IsRunning: true })
        {
            _hub.Stop();
            // Ostatní ještě dostanou zprávu, že vysílání skončilo.
            Thread.Sleep(300);
        }
        base.OnExit(e);
    }
}
