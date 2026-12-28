using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace NotesOtuTom.Core.Engine;

/// <summary>
/// Logy aplikace (od 0.9.42 jednotné ve všech aplikacích, pravidla v <see cref="LogBook"/>, obdoba LogStore.java). Průběžně jen v datech
/// aplikace (logy), do &lt;složka&gt;\Notes OtuTom se připisují nejvýš jednou za 30 minut. Před Init (testy, Lite) nic neukládá.
/// </summary>
public static class LogStore
{
    public const string App = "Notes OtuTom";
    private const string Tag = "NotesOtuTomLog";
    private const int SaveMs = 5000;

    private static readonly object Gate = new();
    private static readonly Guid DownloadsFolderId = new("374DE290-123F-4565-9164-39C4925E467B");

    private static LogBook? _book;
    private static Prefs? _prefs;
    private static System.Threading.Timer? _timer;
    private static volatile bool _enabled = true;

    /// <summary>Inicializace po startu aplikace. Opakované volání nic nedělá.</summary>
    public static void Init(string? dataDir = null)
    {
        lock (Gate)
        {
            if (_book is not null) return;
            string root = string.IsNullOrWhiteSpace(dataDir) ? AppInfo.DataDir : dataDir;
            _prefs = new Prefs(root);
            _enabled = _prefs.DiagnosticsEnabled();
            _book = new LogBook(Path.Combine(root, "logy"));
            _timer = new System.Threading.Timer(static _ => Tick(), null, 0, SaveMs);
        }
        Log("App", "start " + AppInfo.VersionLabel + ", Windows " + Environment.OSVersion.VersionString);
    }

    private static void Tick()
    {
        lock (Gate)
        {
            if (!_enabled || _book is null) return;
            try
            {
                DateTime now = DateTime.Now;
                _book.Save(now);
                if (_book.Due(now)) PublishLocked(now);
            }
            catch (Exception e)
            {
                // Log nesmí shodit aplikaci.
                Debug.WriteLine(Tag + ": zápis logu: " + e);
            }
        }
    }

    private static void PublishLocked(DateTime now)
    {
        string device = Device();
        _book!.Publish(now, new Disk(DirectoryPath), device, AppInfo.VersionLabel + " · " + device + " · Windows " + Environment.OSVersion.Version, _prefs!.LogDays());
    }

    public static void Log(string? tag, string? message) => Add('I', tag, message, null);

    public static void Warn(string? tag, string? message, Exception? error = null) => Add('W', tag, message, error);

    private static void Add(char level, string? tag, string? message, Exception? error)
    {
        string t = string.IsNullOrEmpty(tag) ? "App" : tag.Length > 24 ? tag[..24] : tag, m = message ?? "";
        Debug.WriteLine("NotesOtuTom/" + t + " " + level + ": " + m + (error is null ? "" : "\n" + error));
        if (!_enabled || _book is null) return;
        lock (Gate)
        {
            DateTime now = DateTime.Now;
            _book.Add(now, level, t, m, error?.ToString());
            if (error is not null and not IOException and not System.Net.Sockets.SocketException and not OperationCanceledException and not TimeoutException)
                _book.Error(now, t + "|" + error.GetType().Name);
        }
    }

    /// <summary>Zavolá se z odchytávače nezachycených výjimek; do složky se pád dostane při dalším startu.</summary>
    public static void Crash(Thread? thread, Exception error)
    {
        if (!_enabled || _book is null) return;
        try
        {
            lock (Gate) _book.Crash(DateTime.Now, "nezpracovaná výjimka ve vlákně " + (thread?.Name ?? "?") + "\n" + error);
        }
        catch (Exception e)
        {
            Debug.WriteLine(Tag + ": pád: " + e);
        }
    }

    public static void Crash(Exception error) => Crash(Thread.CurrentThread, error);

    /// <summary>Před ukončením: uloží zbytek uvnitř aplikace, do složky nic navíc.</summary>
    public static void Close()
    {
        lock (Gate)
        {
            if (!_enabled || _book is null) return;
            try { _book.Save(DateTime.Now); }
            catch (Exception e) { Debug.WriteLine(Tag + ": uložení: " + e.Message); }
        }
    }

    /// <summary>Složka s logy: hlavní složka z Nastavení a v ní složka aplikace.</summary>
    public static string DirectoryPath => Path.Combine(Root, App);

    public static string Root => (_prefs?.LogRoot() ?? "") is { Length: > 0 } custom ? custom : Path.Combine(GetDownloadsFolder(), "Quick Share", "Logy");

    /// <summary>Hlavní složka logů (prázdné = výchozí Quick Share\Logy). Podsložku aplikace přidá aplikace.</summary>
    public static void SetRoot(string? path)
    {
        string p = (path ?? "").Trim().TrimEnd('\\', '/');
        if (p.Length > 0 && !Path.IsPathFullyQualified(p)) throw new ArgumentException(Lang.T("Zadejte úplnou cestu ke složce."));
        if (p.Length > 0) Directory.CreateDirectory(Path.Combine(p, App));
        _prefs?.SetLogRoot(p);
    }

    /// <summary>Zapíše log hned a vrátí cestu k nejnovějšímu souboru. Vypnuté logy nepřibývají, vrátí se poslední uložený.</summary>
    public static string? Send()
    {
        lock (Gate)
        {
            if (_book is null) return null;
            if (_enabled) PublishLocked(DateTime.Now);
            string? name = LogBook.Own(new Disk(DirectoryPath), Device()).FirstOrDefault();
            return name is null ? null : Path.Combine(DirectoryPath, name);
        }
    }

    /// <summary>Smaže logy tohoto zařízení v nastavené složce i uvnitř aplikace. Vrací počet smazaných souborů.</summary>
    public static int Clear()
    {
        lock (Gate) return _book?.Clear(new Disk(DirectoryPath), Device()) ?? 0;
    }

    /// <summary>Ukládat logy zapnuto/vypnuto; vypnutí nic nemaže.</summary>
    public static void OnDiagnosticsChanged(bool on)
    {
        lock (Gate)
        {
            _enabled = on;
            if (!on) _book?.Drop();
        }
        if (on) Log("Nastavení", "ukládání logů zapnuto");
    }

    // ------------------------------------------------------------------ interní

    private static string Device()
    {
        string n = LogBook.Device(_prefs?.Name());
        if (n.Length == 0) n = LogBook.Device(Environment.MachineName);
        return n.Length == 0 ? "Windows" : n;
    }

    private sealed class Disk(string dir) : LogBook.IFolder
    {
        public IReadOnlyList<string> Names() => !Directory.Exists(dir) ? [] : Directory.GetFiles(dir).Select(f => Path.GetFileName(f)).ToList();

        public void Append(string name, byte[] data)
        {
            Directory.CreateDirectory(dir);
            using var f = new FileStream(Path.Combine(dir, name), FileMode.Append, FileAccess.Write, FileShare.Read);
            f.Write(data);
        }

        public void Delete(string name) => File.Delete(Path.Combine(dir, name));
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHGetKnownFolderPath(
        ref Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);

    private static string GetDownloadsFolder()
    {
        if (OperatingSystem.IsWindows())
        {
            IntPtr pathPtr = IntPtr.Zero;
            try
            {
                Guid id = DownloadsFolderId;
                int hr = SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out pathPtr);
                if (hr == 0 && pathPtr != IntPtr.Zero)
                {
                    string? path = Marshal.PtrToStringUni(pathPtr);
                    if (!string.IsNullOrWhiteSpace(path))
                        return path!;
                }
            }
            catch (Exception e)
            {
                Debug.WriteLine(Tag + ": složka Stažené: " + e.Message);
            }
            finally
            {
                if (pathPtr != IntPtr.Zero)
                {
                    try { Marshal.FreeCoTaskMem(pathPtr); }
                    catch (Exception e) { Debug.WriteLine(Tag + ": uvolnění cesty Stažené: " + e.Message); }
                }
            }
        }
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }
}
