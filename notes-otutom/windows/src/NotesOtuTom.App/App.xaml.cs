using System.Threading;
using System.Windows;
using System.Windows.Threading;
using NotesOtuTom.Core.Engine;
using NotesOtuTom.App.Views;
using WinForms = System.Windows.Forms;

namespace NotesOtuTom.App;

public partial class App : Application
{
    private const string MutexName = "NotesOtuTom_Windows_SingleInstance";
    private const string ShowEventName = "NotesOtuTom_Windows_ShowWindow";

    private Mutex? _instanceMutex;
    private EventWaitHandle? _showEvent;
    private Thread? _showWaiter;
    private volatile bool _stopping;
    private WinForms.NotifyIcon? _tray;
    private System.Drawing.Icon? _appIcon;
    private Notifier? _notifier;

    public static new App Current => (App)Application.Current;
    public Engine Engine { get; private set; } = null!;
    public Prefs Prefs { get; private set; } = null!;
    public MainWindow? MainWin { get; private set; }
    public bool IsExiting { get; private set; }

    private static readonly Style ButtonTextStyle = CreateButtonTextStyle();

    private static Style CreateButtonTextStyle()
    {
        var s = new Style(typeof(System.Windows.Controls.TextBlock));
        s.Setters.Add(new Setter(System.Windows.Controls.TextBlock.TextWrappingProperty, TextWrapping.NoWrap));
        s.Seal();
        return s;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Globální styl TextBlock (barva TextBrush) by jinak přebil barvu písma
        // tlačítek – bílý text na zelené byl tmavý. Uvnitř tlačítek proto platí
        // prázdný styl a TextBlock dědí Foreground a velikost písma z tlačítka.
        UiHelpers.InstallSystemIcons();
        EventManager.RegisterClassHandler(typeof(System.Windows.Controls.Button), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((s, _) =>
            {
                if (s is System.Windows.Controls.Button b && !b.Resources.Contains(typeof(System.Windows.Controls.TextBlock)))
                    b.Resources[typeof(System.Windows.Controls.TextBlock)] = ButtonTextStyle;
            }));

        _instanceMutex = new Mutex(true, MutexName, out bool createdNew);
        if (!createdNew)
        {
            try
            {
                using EventWaitHandle existing = EventWaitHandle.OpenExisting(ShowEventName);
                existing.Set();
            }
            catch
            {
                // Starší instance nemusí mít pojmenovanou událost.
            }
            Shutdown();
            return;
        }

        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Dispatcher.UnhandledException += (_, args) =>
        {
            LogStore.Warn("App", "nezachycená výjimka UI", args.Exception);
            args.Handled = true;
            ShowToast("Chyba: " + args.Exception.Message);
        };

        LogStore.Init(AppInfo.DataDir);
        Bus.Initialize(new DispatcherSynchronizationContext(Dispatcher));
        Prefs = new Prefs(AppInfo.DataDir);
        Theme.Apply(Prefs);

        _tray = CreateTrayIcon();
        _notifier = new Notifier(() => _tray, Dispatcher);

        if (!Prefs.Onboarded())
        {
            var onboarding = new OnboardingWindow();
            bool ok = onboarding.ShowDialog() == true;
            if (!ok)
            {
                Shutdown();
                return;
            }
            try
            {
                Prefs.SetName(onboarding.PersonName);
                IdentityStore.Get(Prefs);
                Prefs.SetOnboarded(true);
            }
            catch (Exception ex)
            {
                Dialogs.Message(MainWin, "Chyba: " + ex.Message, "Notes OtuTom", true);
                Shutdown();
                return;
            }
        }

        IBleTransport? ble = null;
        try { ble = new NotesOtuTom.Ble.WinBleTransport(); }
        catch (Exception bleErr) { LogStore.Warn("App", "Bluetooth nelze spustit: " + bleErr.Message); }
        Engine = new Engine(AppInfo.DataDir, ble, _notifier);
        Engine.StateListener = state => { };
        Engine.ConnectionsChanged += count =>
        {
            Dispatcher.BeginInvoke(() => _notifier?.Foreground(count));
        };
        Engine.Start();
        _notifier.Foreground(Engine.ConnectionCount());

        MainWin = new MainWindow(this, Engine, Prefs);
        MainWin.Show();
        StartShowWaiter();
    }

    private WinForms.NotifyIcon CreateTrayIcon()
    {
        var menu = new WinForms.ContextMenuStrip();
        var open = new WinForms.ToolStripMenuItem("Otevřít Notes OtuTom");
        open.Click += (_, _) => Dispatcher.BeginInvoke(ShowMainWindow);
        var exit = new WinForms.ToolStripMenuItem("Konec");
        exit.Click += (_, _) => Dispatcher.BeginInvoke(ExitApplication);
        menu.Items.Add(open);
        var logs = new WinForms.ToolStripMenuItem("Složka pro logy…");
        logs.Click += (_, _) =>
        {
            using var dlg = new WinForms.FolderBrowserDialog
            {
                Description = "Kam ukládat logy Notes OtuTom (např. složka Quick Share/Notes OtuTom/Logy)",
                SelectedPath = LogStore.DirectoryPath,
                UseDescriptionForTitle = true
            };
            if (dlg.ShowDialog() == WinForms.DialogResult.OK)
            {
                LogStore.SetCustomDirectory(dlg.SelectedPath);
                LogStore.Log("App", "logy se ukládají do " + dlg.SelectedPath);
            }
        };
        var openLogs = new WinForms.ToolStripMenuItem("Otevřít složku logů");
        openLogs.Click += (_, _) =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(LogStore.DirectoryPath) { UseShellExecute = true }); }
            catch { }
        };
        menu.Items.Add(logs);
        menu.Items.Add(openLogs);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(exit);

        _appIcon = LoadAppIcon();
        var tray = new WinForms.NotifyIcon
        {
            Icon = _appIcon ?? System.Drawing.SystemIcons.Application,
            Text = AppInfo.VersionLabel,
            Visible = true,
            ContextMenuStrip = menu
        };
        tray.DoubleClick += (_, _) => Dispatcher.BeginInvoke(ShowMainWindow);
        return tray;
    }

    private static System.Drawing.Icon? LoadAppIcon()
    {
        try
        {
            var res = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/notesotutom.ico"));
            if (res?.Stream != null)
                return new System.Drawing.Icon(res.Stream);
        }
        catch
        {
            // Zkusíme ikonu svázanou s EXE.
        }
        try
        {
            string? exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
                return System.Drawing.Icon.ExtractAssociatedIcon(exe);
        }
        catch
        {
            // Zůstane systémová ikona.
        }
        return null;
    }

    private void StartShowWaiter()
    {
        try
        {
            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        }
        catch
        {
            return;
        }

        _showWaiter = new Thread(() =>
        {
            try
            {
                while (!_stopping)
                {
                    if (!_showEvent.WaitOne(500)) continue;
                    if (_stopping) break;
                    try { Dispatcher.BeginInvoke(ShowMainWindow); }
                    catch { break; }
                }
            }
            catch
            {
                // Ukončení aplikace.
            }
        })
        { IsBackground = true, Name = "NotesOtuTom-show-waiter" };
        _showWaiter.Start();
    }

    public void ShowMainWindow()
    {
        if (MainWin is null) return;
        if (!MainWin.IsVisible) MainWin.Show();
        if (MainWin.WindowState == WindowState.Minimized)
            MainWin.WindowState = WindowState.Normal;
        MainWin.Activate();
        MainWin.Topmost = true;
        MainWin.Topmost = false;
        MainWin.Focus();
        Bus.SetAppVisible(true);
    }

    public void ShowToast(string text)
    {
        if (Dispatcher.CheckAccess())
            MainWin?.ShowToast(text);
        else
            Dispatcher.BeginInvoke(() => MainWin?.ShowToast(text));
    }

    public void ExitApplication()
    {
        if (IsExiting) return;
        IsExiting = true;
        try { _tray!.Visible = false; _tray.Dispose(); } catch { }
        try { _appIcon?.Dispose(); _appIcon = null; } catch { }
        try { Engine?.Stop(); } catch { }
        _stopping = true;
        try { _showEvent?.Set(); } catch { }
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _tray?.Dispose(); } catch { }
        try { _instanceMutex?.ReleaseMutex(); } catch { }
        try { _instanceMutex?.Dispose(); } catch { }
        try { _showEvent?.Dispose(); } catch { }
        base.OnExit(e);
    }
}
