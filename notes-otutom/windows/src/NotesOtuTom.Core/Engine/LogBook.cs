using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace NotesOtuTom.Core.Engine;

/// <summary>
/// Jednotný systém logů (od 0.9.42), stejně LogBook.java. Průběžný log leží uvnitř aplikace (soubor na den); do složky se připíše nejvýš
/// jednou za 30 minut a jen když něco přibylo, hned jen při chybě, po pádu a na pokyn. Ve složce jsou soubory „Zařízení RRRR-MM-DD.log.txt“,
/// jeden za den provozu, a po zápisu nového dne se nejstarší nad nastavený počet smažou. Není vláknově bezpečný, zamyká LogStore.
/// </summary>
public sealed class LogBook
{
    public const int DayMax = 2 * 1024 * 1024, Days = 7;
    public static readonly TimeSpan Period = TimeSpan.FromMinutes(30), ErrorGap = TimeSpan.FromMinutes(1);
    private const int Reserve = 256 * 1024, First = 3, Longest = 16_000, Templates = 2000;
    private static readonly Regex Masked = new(@"\b(?:[0-9A-Fa-f]{2}:){5}[0-9A-Fa-f]{2}\b|\b[0-9a-fA-F]{8,}\b|[0-9]+", RegexOptions.CultureInvariant);

    /// <summary>Cílová složka aplikace.</summary>
    public interface IFolder
    {
        IReadOnlyList<string> Names();
        void Append(string name, byte[] data);
        void Delete(string name);
    }

    private sealed class Repeat
    {
        public DateTime From;
        public int Count;
        public string Last = "";
    }

    private readonly string _dir;
    private readonly Dictionary<string, Repeat> _repeats = new();
    private readonly Dictionary<string, DateTime> _errors = new();
    private readonly StringBuilder _buffer = new();
    private string _bufferDay = "", _day = "";
    private DateTime _published;
    private int _bytes;
    private bool _urgent, _crashed, _full;

    private string State => Path.Combine(_dir, "stav");

    public LogBook(string dir)
    {
        _dir = dir;
        try
        {
            string[] s = File.ReadAllText(State).Split('\n');
            _published = new DateTime(long.Parse(s[0], CultureInfo.InvariantCulture));
            _day = s[1];
            _bytes = int.Parse(s[2], CultureInfo.InvariantCulture);
            _crashed = _urgent = s[3] == "1";
        }
        catch (Exception)
        {
            // První spuštění, nebo poškozený stav: začne se znovu.
        }
    }

    /// <summary>Hláška; opakované (lišící se jen čísly a adresami) se po třetí za půl hodiny jen počítají.</summary>
    public void Add(DateTime now, char level, string tag, string message, string? trace = null)
    {
        string key = tag + '|' + Masked.Replace(message, "#");
        if (_repeats.TryGetValue(key, out Repeat? r) && (now - r.From >= Period || now < r.From))
        {
            Summary(now, r);
            r = null;
        }
        if (r is null)
        {
            if (_repeats.Count >= Templates) Sweep(now, true);
            _repeats[key] = r = new Repeat { From = now };
        }
        string text = level + "/" + tag + ": " + Short(message);
        r.Last = text;
        if (++r.Count > First && level != 'E') return;
        Line(now, level != 'I', text + (string.IsNullOrEmpty(trace) ? "" : "\n" + Short(trace)));
    }

    private static string Short(string s) => s.Length > Longest ? s[..Longest] + " …" : s;

    /// <summary>Chyba: do složky hned, stejná nejvýš jednou za 30 minut.</summary>
    public void Error(DateTime now, string key)
    {
        if (_errors.TryGetValue(key, out DateTime last) && now >= last && now - last < Period) return;
        if (_errors.Count >= Templates) _errors.Clear();
        _errors[key] = now;
        _urgent = true;
    }

    /// <summary>Pád: uloží se uvnitř aplikace a do složky se dostane hned při dalším startu.</summary>
    public void Crash(DateTime now, string text)
    {
        Line(now, true, "E/Crash: " + text);
        _crashed = _urgent = true;
        Save(now);
    }

    private void Summary(DateTime now, Repeat r)
    {
        if (r.Count > First)
            Line(now, false, "opakováno ještě " + (r.Count - First) + "× od " + r.From.ToString("HH:mm", CultureInfo.InvariantCulture) + ", naposledy " + r.Last);
    }

    private void Sweep(DateTime now, bool all)
    {
        foreach ((string key, Repeat r) in _repeats.ToArray())
        {
            if (!all && now >= r.From && now - r.From < Period) continue;
            Summary(now, r);
            _repeats.Remove(key);
        }
    }

    private void Line(DateTime now, bool important, string text)
    {
        string t = now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture), d = t[..10];
        if (d != _day)
        {
            _day = d;
            _bytes = 0;
            _full = false;
        }
        if (d != _bufferDay)
        {
            try { Flush(); }
            catch (IOException) { _buffer.Clear(); }
            _bufferDay = d;
        }
        string s = t + " " + text + "\n";
        int n = Encoding.UTF8.GetByteCount(s);
        if (_bytes + n > DayMax - 1024 - (important ? 0 : Reserve))
        {
            if (_full) return;
            _full = true;
            s = t + " I/Log: denní limit 2 MB, dál jen varování a chyby, dokud se vejdou\n";
            n = Encoding.UTF8.GetByteCount(s);
            if (_bytes + n > DayMax - 512) return;
        }
        _buffer.Append(s);
        _bytes += n;
    }

    private void Flush()
    {
        if (_buffer.Length == 0) return;
        Directory.CreateDirectory(_dir);
        File.AppendAllText(Path.Combine(_dir, _bufferDay + ".txt"), _buffer.ToString());
        _buffer.Clear();
    }

    /// <summary>Uloží hlášky uvnitř aplikace.</summary>
    public void Save(DateTime now)
    {
        Sweep(now, false);
        if (_buffer.Length == 0) return;
        Flush();
        SaveState();
    }

    private void SaveState()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(State, string.Create(CultureInfo.InvariantCulture, $"{_published.Ticks}\n{_day}\n{_bytes}\n{(_crashed ? 1 : 0)}\n"));
    }

    /// <summary>Má se teď psát do složky?</summary>
    public bool Due(DateTime now)
    {
        if (_buffer.Length == 0 && Waiting().Count == 0) return false;
        return _crashed || now < _published || now - _published >= (_urgent ? ErrorGap : Period);
    }

    /// <summary>Připíše vše uložené do složky. Vrací název posledního souboru, null = nebylo co psát.</summary>
    public string? Publish(DateTime now, IFolder to, string device, string header, int keep)
    {
        Save(now);
        string? last = null;
        // Neúspěšný zápis se zkusí až za 30 minut, text zůstává uvnitř aplikace.
        _published = now;
        _urgent = _crashed = false;
        SaveState();
        foreach (string f in Waiting())
        {
            string name = Name(device, Path.GetFileNameWithoutExtension(f));
            bool fresh = !to.Names().Contains(name);
            byte[] text = File.ReadAllBytes(f);
            to.Append(name, fresh ? [.. Encoding.UTF8.GetBytes(header + "\n"), .. text] : text);
            File.Delete(f);
            last = name;
            if (fresh) foreach (string old in Own(to, device).Skip(Math.Max(1, keep))) to.Delete(old);
        }
        return last;
    }

    /// <summary>Logy tohoto zařízení přesného tvaru názvu, nejnovější první.</summary>
    public static List<string> Own(IFolder to, string device)
    {
        var p = new Regex("^" + Regex.Escape(device) + @" [0-9]{4}-[0-9]{2}-[0-9]{2}\.log\.txt\z", RegexOptions.CultureInvariant);
        return to.Names().Where(n => p.IsMatch(n)).OrderByDescending(n => n, StringComparer.Ordinal).ToList();
    }

    /// <summary>Smaže logy tohoto zařízení ve složce i uvnitř aplikace. Vrací počet souborů ve složce.</summary>
    public int Clear(IFolder to, string device)
    {
        Drop();
        _crashed = false;
        foreach (string f in Waiting()) File.Delete(f);
        List<string> own = Own(to, device);
        foreach (string n in own) to.Delete(n);
        return own.Count;
    }

    /// <summary>Vypnutí: co se ještě neuložilo, se zahodí; uložené soubory zůstanou.</summary>
    public void Drop()
    {
        _buffer.Clear();
        _repeats.Clear();
        _urgent = false;
    }

    private List<string> Waiting() => !Directory.Exists(_dir) ? []
        : Directory.GetFiles(_dir, "????-??-??.txt").OrderBy(f => f, StringComparer.Ordinal).ToList();

    public static string Name(string device, string day) => device + " " + day + ".log.txt";

    /// <summary>Název zařízení pro název souboru: bez znaků, které Windows nebo Android v názvu nedovolí.</summary>
    public static string Device(string? name)
    {
        string n = Regex.Replace(name ?? "", "[\\\\/:*?\"<>|\\p{Cc}]+", " ");
        n = Regex.Replace(n, @"\s+", " ").Trim();
        if (n.Length > 40) n = n[..40];
        return n.Trim('.', ' ');
    }
}
