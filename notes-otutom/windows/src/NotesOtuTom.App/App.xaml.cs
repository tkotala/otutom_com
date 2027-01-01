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
    private Timer? _reminderTimer;

    public static new App Current => (App)Application.Current;
    public Engine Engine { get; private set; } = null!;
    public Prefs Prefs { get; private set; } = null!;
    public MainWindow? MainWin { get; private set; }
    public bool IsExiting { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Barva textu se dědí z okna: každé okno dostane Foreground = TextBrush (dynamicky,
        // takže přepnutí světlý/tmavý vzhled se projeví hned). Tlačítka mají vlastní Foreground.
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((s, _) =>
            {
                if (s is Window w && w.ReadLocalValue(Window.ForegroundProperty) == DependencyProperty.UnsetValue)
                    w.SetResourceReference(Window.ForegroundProperty, "TextBrush");
                if (s is Window win) ApplyFontScale(win);
            }));

        _instanceMutex = new Mutex(true, MutexName, out bool createdNew);
        if (!createdNew && Array.IndexOf(e.Args, "--restart") >= 0)
        {
            // Restart po „Smazat všechna data“: počkat, až původní instance skončí.
            try { createdNew = _instanceMutex.WaitOne(TimeSpan.FromSeconds(10)); }
            catch (AbandonedMutexException) { createdNew = true; }
        }
        if (!createdNew)
        {
            try
            {
                if (PluginArg(e.Args) is { } shared) System.IO.File.WriteAllText(OpenFile, shared);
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
            ShowToast(Lang.T("Chyba: {0}", args.Exception.Message));
        };

        LogStore.Init(AppInfo.DataDir);
        Bus.Initialize(new DispatcherSynchronizationContext(Dispatcher));
        Prefs = new Prefs(AppInfo.DataDir);
        NotesOtuTom.App.Views.Other.LangSettings.Load(Prefs);
        Theme.Apply(Prefs);

        _tray = CreateTrayIcon();
        _notifier = new Notifier(() => _tray, Dispatcher, () => Prefs.QuietHours());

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
                Dialogs.Message(MainWin, Lang.T("Chyba: {0}", ex.Message), "Notes OtuTom", true);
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

        CreateMainWindow();
        NotesOtuTom.App.Services.AutoStart.Sync(Prefs);
        // Po přihlášení (--background) jen ikona v oznamovací oblasti, okno až na kliknutí.
        bool background = Array.IndexOf(e.Args, NotesOtuTom.App.Services.AutoStart.BackgroundArg) >= 0
            && Prefs.ServiceEnabled();
        if (!background && MainWin is { } win)
        {
            win.Show();
            Dispatcher.BeginInvoke(() => NotesOtuTom.App.Views.Other.LangSettings.Offer(win, Prefs), DispatcherPriority.ApplicationIdle);
        }
        StartShowWaiter();
        Engine.Reminders = new NotesOtuTom.Core.Tasks.TaskReminders(Engine, (p, t) => Dispatcher.BeginInvoke(() =>
            NotesOtuTom.App.Views.Tasks.ReminderWindow.Add(Engine, p, t, (space, id) =>
            {
                ShowMainWindow();
                MainWin?.OpenTask(space, id);
            })));
        Engine.Reminders.ShowPlugin = (p, r) => Dispatcher.BeginInvoke(() =>
            NotesOtuTom.App.Views.Tasks.ReminderWindow.AddPlugin(p, r, id =>
            {
                ShowMainWindow();
                MainWin?.OpenPlugin(id);
            }));
        Engine.Publications = new NotesOtuTom.Core.Plugins.JwServerJob(Engine, AppInfo.DataDir, NotesOtuTom.App.Services.PublicationsWhen.Ready);
        _reminderTimer = new Timer(_ =>
        {
            try
            {
                Engine.Reminders?.Check();
                _notifier?.FlushHeld();
            }
            catch (Exception ex) { LogStore.Warn("Úkoly", "upozornění", ex); }
            try { Engine.Publications?.Check(); }
            catch (Exception ex) { LogStore.Warn("Publikace", "plánování", ex); }
        }, null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10));
        if (PluginArg(e.Args) is { } file)
        {
            ShowMainWindow();
            Dispatcher.BeginInvoke(() => MainWin?.OpenPluginFile(file));
        }
    }

    /// <summary>Ukončí aplikaci a spustí ji znovu; nová instance počká, až tahle skončí.</summary>
    public void Restart()
    {
        string? exe = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(exe))
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, "--restart") { UseShellExecute = true });
        ExitApplication();
    }

    /// <summary>Cesta k souboru doplňku, kterou běžící aplikaci předá její druhé spuštění.</summary>
    private static string OpenFile => System.IO.Path.Combine(AppInfo.DataDir, "otevrit.txt");

    private static string? PluginArg(string[] args)
        => args.FirstOrDefault(NotesOtuTom.App.Views.Plugins.PluginSharing.IsPluginFile) is { } a ? System.IO.Path.GetFullPath(a) : null;

    private void OpenPassedFile()
    {
        try
        {
            if (!System.IO.File.Exists(OpenFile)) return;
            string path = System.IO.File.ReadAllText(OpenFile);
            System.IO.File.Delete(OpenFile);
            MainWin?.OpenPluginFile(path);
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
        {
            LogStore.Warn("App", "předaný soubor", e);
        }
    }

    private WinForms.NotifyIcon CreateTrayIcon()
    {
        var menu = new WinForms.ContextMenuStrip();
        var open = new WinForms.ToolStripMenuItem(Lang.T("Otevřít Notes OtuTom"));
        open.Click += (_, _) => Dispatcher.BeginInvoke(ShowMainWindow);
        var exit = new WinForms.ToolStripMenuItem(Lang.T("Konec"));
        exit.Click += (_, _) => Dispatcher.BeginInvoke(ExitApplication);
        menu.Items.Add(open);
        var logs = new WinForms.ToolStripMenuItem(Lang.T("Složka pro logy…"));
        logs.Click += (_, _) => Dispatcher.BeginInvoke(() => { Views.Other.LogActions.ChooseFolder(); });
        var openLogs = new WinForms.ToolStripMenuItem(Lang.T("Otevřít složku logů"));
        openLogs.Click += (_, _) =>
        {
            try
            {
                System.IO.Directory.CreateDirectory(LogStore.DirectoryPath);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(LogStore.DirectoryPath) { UseShellExecute = true });
            }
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
                    try
                    {
                        Dispatcher.BeginInvoke(() =>
                        {
                            ShowMainWindow();
                            OpenPassedFile();
                        });
                    }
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

    /// <summary>Když okno nejde vytvořit, uživatel se dozví proč; další pokus je při každém otevření z ikony u hodin.</summary>
    private void CreateMainWindow()
    {
        try
        {
            MainWin = new MainWindow(this, Engine, Prefs);
        }
        catch (Exception ex)
        {
            LogStore.Warn("App", "okno nejde vytvořit", ex);
            _tray?.ShowBalloonTip(10000, "Notes OtuTom", Lang.T("Chyba: {0}", ex.Message), WinForms.ToolTipIcon.Error);
        }
    }

    public void ShowMainWindow()
    {
        if (MainWin is null) CreateMainWindow();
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

    /// <summary>Velikost písma z Nastavení (80–200 %) – zvětší obsah okna jako Android fontPercent.</summary>
    public static void ApplyFontScale(Window w)
    {
        if (Current is not App app || app.Prefs is null) return;
        if (w.Content is not FrameworkElement root) return;
        double scale = app.Prefs.FontPercent() / 100.0;
        root.LayoutTransform = Math.Abs(scale - 1) < 0.01
            ? System.Windows.Media.Transform.Identity
            : new System.Windows.Media.ScaleTransform(scale, scale);
    }

    public void ExitApplication()
    {
        if (IsExiting) return;
        IsExiting = true;
        _reminderTimer?.Dispose();
        Engine?.Publications?.Close();
        try { _tray!.Visible = false; _tray.Dispose(); } catch { }
        try { _appIcon?.Dispose(); _appIcon = null; } catch { }
        try { Engine?.Stop(); } catch { }
        _stopping = true;
        try { _showEvent?.Set(); } catch { }
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        LogStore.Close();
        try { _tray?.Dispose(); } catch { }
        try { _instanceMutex?.ReleaseMutex(); } catch { }
        try { _instanceMutex?.Dispose(); } catch { }
        try { _showEvent?.Dispose(); } catch { }
        base.OnExit(e);
    }
}
