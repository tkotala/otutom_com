using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace NotesOtuTom.Core.Engine;

/// <summary>
/// Trvalé protokoly aplikace (obdoba LogStore.java). Na Windows se ve výchozím
/// stavu ukládají do &lt;Stažené soubory&gt;\Quick Share\Notes Otu Tom\Logy\
/// notesotutom-&lt;Zařízení&gt;-RRRR-MM-DD.log.txt. Soubory se rotují po dnech
/// a při překročení velikosti; staré se průběžně uklízejí.
/// </summary>
public static class LogStore
{
    private const string Tag = "NotesOtuTomLog";
    private const string FolderName = "Logy";
    private const int FlushIntervalMs = 3000;
    private const int MaxBufferBytes = 64 * 1024;
    private const long MaxFileBytes = 2 * 1024 * 1024;
    private const int MaxFiles = 30;

    private static readonly object Gate = new();
    private static readonly StringBuilder Buffer = new();
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    private static readonly Guid DownloadsFolderId = new("374DE290-123F-4565-9164-39C4925E467B");

    private static string? _dir;
    private static string? _currentFile;
    private static DateOnly _currentDay;
    private static string _currentDevice = "";
    private static Prefs? _prefs;
    private static System.Threading.Timer? _timer;
    private static bool _started;
    private static volatile bool _enabled = true;

    public static bool Enabled => _enabled;

    /// <summary>Složka s logy (vytvoří se při prvním použití).</summary>
    public static string DirectoryPath
    {
        get
        {
            lock (Gate)
                return GetDirectoryLocked();
        }
    }

    private static string CustomDirFile => Path.Combine(AppInfo.DataDir, "log-slozka.txt");

    /// <summary>Nastaví vlastní složku pro logy (prázdné = výchozí); platí hned i po restartu.</summary>
    public static void SetCustomDirectory(string? path)
    {
        lock (Gate)
        {
            string p = (path ?? "").Trim();
            if (p.Length == 0)
            {
                if (File.Exists(CustomDirFile))
                    File.Delete(CustomDirFile);
                _dir = GetDefaultDirectory();
            }
            else
            {
                Directory.CreateDirectory(p);
                File.WriteAllText(CustomDirFile, p);
                _dir = p;
            }
            Directory.CreateDirectory(_dir);
            _currentFile = null;
            _currentDevice = "";
        }
    }

    /// <summary>
    /// Inicializace po startu aplikace. Opakované volání nic nedělá.
    /// </summary>
    public static void Init(string? dataDir = null)
    {
        lock (Gate)
        {
            if (_started)
                return;

            string root = string.IsNullOrWhiteSpace(dataDir) ? AppInfo.DataDir : dataDir!;
            _prefs = new Prefs(root);
            _dir = GetDefaultDirectory();
            try
            {
                string custom = File.Exists(CustomDirFile) ? File.ReadAllText(CustomDirFile).Trim() : "";
                if (custom.Length > 0) { Directory.CreateDirectory(custom); _dir = custom; }
            }
            catch (Exception e) { Debug.WriteLine(Tag + ": vlastní složka logů: " + e.Message); }
            Directory.CreateDirectory(_dir);

            try
            {
                _enabled = new Prefs(root).DiagnosticsEnabled();
            }
            catch (Exception e)
            {
                Debug.WriteLine(Tag + ": načtení nastavení diagnostiky: " + e.Message);
            }

            _started = true;
            EnsureTimerLocked();
        }

        Log("App", "start " + AppInfo.VersionLabel
            + ", Windows " + Environment.OSVersion.VersionString);
    }

    public static void Log(string? tag, string? message)
    {
        string text = message ?? "";
        string safe = SafeTag(tag);
        Debug.WriteLine("NotesOtuTom/" + safe + ": " + text);

        if (!_enabled)
            return;

        EnsureTimer();
        lock (Gate)
        {
            Buffer.Append(Now())
                .Append(" I/").Append(safe).Append(": ")
                .Append(text).Append('\n');
        }
        MaybeFlush(false);
    }

    public static void Warn(string? tag, string? message, Exception? error = null)
    {
        string text = message ?? "";
        string safe = SafeTag(tag);
        Debug.WriteLine("NotesOtuTom/" + safe + " W: " + text
            + (error is null ? "" : "\n" + error));

        if (!_enabled)
            return;

        EnsureTimer();
        lock (Gate)
        {
            Buffer.Append(Now())
                .Append(" W/").Append(safe).Append(": ")
                .Append(text).Append('\n');
            if (error is not null)
                Buffer.Append(error).Append('\n');
        }
        MaybeFlush(false);
    }

    /// <summary>Zavolá se z odchytávače nezachycených výjimek.</summary>
    public static void Crash(Thread? thread, Exception error)
    {
        Debug.WriteLine(Tag + ": nezpracovaná výjimka\n" + error);

        if (!_enabled)
            return;

        EnsureTimer();
        try
        {
            lock (Gate)
            {
                Buffer.Append(Now())
                    .Append(" E/Crash: nezpracovaná výjimka ve vlákně ")
                    .Append(thread?.Name ?? "?")
                    .Append('\n').Append(error).Append('\n');
            }
        }
        catch
        {
            // Log nesmí shodit aplikaci.
        }
        Flush();
    }

    public static void Crash(Exception error) => Crash(Thread.CurrentThread, error);

    public static void MaybeFlush(bool force)
    {
        if (!_enabled)
            return;

        bool due;
        lock (Gate)
            due = force || Buffer.Length >= MaxBufferBytes;

        if (due)
            Flush();
    }

    public static void Flush()
    {
        lock (Gate)
        {
            if (!_enabled)
            {
                Buffer.Clear();
                return;
            }
            if (Buffer.Length == 0)
                return;

            string text = Buffer.ToString();
            Buffer.Clear();
            try
            {
                EnsureTargetLocked();
                if (_currentFile is null)
                    return;
                File.AppendAllText(_currentFile, text, Utf8NoBom);
            }
            catch (Exception e)
            {
                // Log nesmí shodit aplikaci. Necháme alespoň Debug výstup.
                Debug.WriteLine(Tag + ": zápis protokolu: " + e);
            }
        }
    }

    /// <summary>Po změně složky v nastavení se příští zápis přepne na nový cíl.</summary>
    public static void ResetTarget()
    {
        lock (Gate)
        {
            _currentFile = null;
            _currentDay = default;
            _currentDevice = "";
        }
    }

    /// <summary>Zapnutí/vypnutí trvalých diagnostických logů v Nastavení.</summary>
    public static void OnDiagnosticsChanged(bool on)
    {
        lock (Gate)
        {
            _enabled = on;
            Buffer.Clear();
            _currentFile = null;
            _currentDay = default;
            _currentDevice = "";
        }

        if (on)
            Log("Settings", "diagnostika zapnuta");
    }

    /// <summary>Aktuální log soubor; před vrácením se buffer zapíše na disk.</summary>
    public static string? LatestFile()
    {
        Flush();
        lock (Gate)
        {
            try
            {
                EnsureTargetLocked();
            }
            catch (Exception e)
            {
                Debug.WriteLine(Tag + ": cíl protokolu: " + e.Message);
            }
            return _currentFile;
        }
    }

    /// <summary>Složka s logy pro zobrazení v nastavení.</summary>
    public static string LocationLabel()
    {
        lock (Gate)
            return GetDirectoryLocked();
    }

    // ------------------------------------------------------------------ interní

    private static void EnsureTimer()
    {
        lock (Gate)
            EnsureTimerLocked();
    }

    private static void EnsureTimerLocked()
    {
        _timer ??= new System.Threading.Timer(
            static _ => Flush(),
            null,
            FlushIntervalMs,
            FlushIntervalMs);
    }

    private static string GetDirectoryLocked()
    {
        if (_dir is null)
        {
            _dir = GetDefaultDirectory();
            Directory.CreateDirectory(_dir);
        }
        return _dir;
    }

    private static void EnsureTargetLocked()
    {
        string dir = GetDirectoryLocked();
        Directory.CreateDirectory(dir);

        DateOnly today = DateOnly.FromDateTime(DateTime.Now);
        string device = DeviceTag((_prefs ??= new Prefs()).Name());
        if (_currentFile is not null && _currentDay == today && _currentDevice == device)
        {
            if (File.Exists(_currentFile) && SafeLength(_currentFile) < MaxFileBytes)
                return;
        }

        _currentDay = today;
        _currentDevice = device;
        string day = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string prefix = "notesotutom-" + (device.Length == 0 ? "" : device + "-") + day;
        string baseFile = Path.Combine(dir, prefix + ".log.txt");
        if (!File.Exists(baseFile) || SafeLength(baseFile) < MaxFileBytes)
        {
            _currentFile = baseFile;
        }
        else
        {
            string stamp = DateTime.Now.ToString("HHmmss", CultureInfo.InvariantCulture);
            string candidate = Path.Combine(dir, prefix + "-" + stamp + ".log.txt");
            int index = 1;
            while (File.Exists(candidate) && SafeLength(candidate) >= MaxFileBytes)
            {
                candidate = Path.Combine(
                    dir,
                    prefix + "-" + stamp + "-"
                        + index.ToString(CultureInfo.InvariantCulture) + ".log.txt");
                index++;
            }
            _currentFile = candidate;
        }

        CleanupOldFilesLocked(dir);
    }

    /// <summary>
    /// Výchozí složka logů: &lt;Stažené soubory&gt;\Quick Share\Notes Otu Tom\Logy.
    /// Stažené se na Windows zjistí přes SHGetKnownFolderPath (FOLDERID_Downloads);
    /// jinde nebo při chybě se použije &lt;profil&gt;\Downloads.
    /// </summary>
    public static string DefaultDirectory() =>
        Path.Combine(GetDownloadsFolder(), "Quick Share", "Notes Otu Tom", FolderName);

    private static string GetDefaultDirectory()
    {
        string dir = DefaultDirectory();
        try { Directory.CreateDirectory(dir); }
        catch (Exception e) { Debug.WriteLine(Tag + ": složka logů: " + e.Message); }
        return dir;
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

    /// <summary>Bezpečná podoba názvu zařízení pro název souboru (písmena, číslice, - a _).</summary>
    public static string DeviceTag(string? name)
    {
        string n = name == null ? "" : name.Trim();
        if (n.Length == 0)
            n = Environment.MachineName ?? "";
        var sb = new StringBuilder(n.Length);
        bool lastDash = false;
        foreach (char c in n)
        {
            if (c == '-')
            {
                if (!lastDash) sb.Append('-');
                lastDash = true;
            }
            else if (IsSafeTagChar(c))
            {
                sb.Append(c);
                lastDash = false;
            }
            else if (!lastDash)
            {
                sb.Append('-');
                lastDash = true;
            }
        }
        while (sb.Length > 0 && sb[0] == '-')
            sb.Remove(0, 1);
        while (sb.Length > 0 && sb[^1] == '-')
            sb.Length--;
        if (sb.Length > 40)
            sb.Length = 40;
        return sb.ToString();
    }

    private static bool IsSafeTagChar(char c) =>
        c == '_' || char.IsLetter(c) || char.IsNumber(c);

    private static long SafeLength(string path)
    {
        try
        {
            return File.Exists(path) ? new FileInfo(path).Length : 0;
        }
        catch
        {
            return 0;
        }
    }

    private static void CleanupOldFilesLocked(string dir)
    {
        try
        {
            FileInfo[] files = new DirectoryInfo(dir).GetFiles("notesotutom-*.log.txt");
            if (files.Length <= MaxFiles)
                return;

            Array.Sort(files, static (a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
            for (int i = MaxFiles; i < files.Length; i++)
            {
                try
                {
                    files[i].Delete();
                }
                catch
                {
                    // Soubor může být zrovna otevřený jinde.
                }
            }
        }
        catch (Exception e)
        {
            Debug.WriteLine(Tag + ": úklid protokolů: " + e.Message);
        }
    }

    private static string Now() =>
        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);

    private static string SafeTag(string? tag)
    {
        if (string.IsNullOrEmpty(tag))
            return "App";
        return tag.Length > 24 ? tag[..24] : tag;
    }
}
