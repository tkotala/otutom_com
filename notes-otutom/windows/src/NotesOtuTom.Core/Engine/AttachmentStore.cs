using System.Diagnostics;
using System.Globalization;
using System.IO;
using NotesOtuTom.Core;

namespace NotesOtuTom.Core.Engine;

/// <summary>
/// Přílohy (obdoba media/AttachmentStore.java). Android-specifické náhledy,
/// MediaStore a komprese obrázků zde nejsou; soubory se ukládají do
/// %LOCALAPPDATA%\NotesOtuTom\attachments. Otevření, sdílení a uložení mimo
/// aplikaci se předává UI jako C# event.
/// </summary>
public static class AttachmentStore
{
    private const string Tag = "VatraAttachments";
    private const string FolderName = "attachments";

    private static readonly HashSet<string> ImageExtensions =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp",
            ".heic", ".heif", ".avif"
        };

    private static readonly Dictionary<string, string> MimeTypes =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["jpg"] = "image/jpeg",
            ["jpeg"] = "image/jpeg",
            ["png"] = "image/png",
            ["gif"] = "image/gif",
            ["webp"] = "image/webp",
            ["bmp"] = "image/bmp",
            ["heic"] = "image/heic",
            ["heif"] = "image/heif",
            ["avif"] = "image/avif",
            ["pdf"] = "application/pdf",
            ["txt"] = "text/plain",
            ["md"] = "text/markdown",
            ["csv"] = "text/csv",
            ["json"] = "application/json",
            ["xml"] = "application/xml",
            ["html"] = "text/html",
            ["htm"] = "text/html",
            ["mp3"] = "audio/mpeg",
            ["wav"] = "audio/wav",
            ["ogg"] = "audio/ogg",
            ["m4a"] = "audio/mp4",
            ["mp4"] = "video/mp4",
            ["webm"] = "video/webm",
            ["mkv"] = "video/x-matroska",
            ["mov"] = "video/quicktime",
            ["zip"] = "application/zip",
            ["7z"] = "application/x-7z-compressed",
            ["rar"] = "application/vnd.rar",
            ["gz"] = "application/gzip",
            ["doc"] = "application/msword",
            ["docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ["xls"] = "application/vnd.ms-excel",
            ["xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            ["ppt"] = "application/vnd.ms-powerpoint",
            ["pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
            ["odt"] = "application/vnd.oasis.opendocument.text"
        };

    public sealed class TooLargeException : Exception
    {
        public TooLargeException() : base(Lang.T("Příloha je příliš velká")) { }
        public TooLargeException(string message) : base(message) { }
        public TooLargeException(string message, Exception inner) : base(message, inner) { }
    }

    /// <summary>Data pro UI akci s přílohou (otevřít / sdílet / uložit).</summary>
    public sealed class AttachmentAction
    {
        public string AttachmentId { get; }
        public string Name { get; }
        public string Mime { get; }
        public string Path { get; }

        public AttachmentAction(string attachmentId, string name, string mime, string path)
        {
            AttachmentId = attachmentId;
            Name = name;
            Mime = mime;
            Path = path;
        }
    }

    /// <summary>UI má přílohu otevřít (Android Intent.ACTION_VIEW).</summary>
    public static event Action<AttachmentAction>? OpenRequested;

    /// <summary>UI má přílohu sdílet (Android Intent.ACTION_SEND).</summary>
    public static event Action<AttachmentAction>? ShareRequested;

    /// <summary>UI má přílohu uložit mimo aplikaci (Android MediaStore / Downloads).</summary>
    public static event Action<AttachmentAction>? SaveRequested;

    /// <summary>Složka příloh; vytvoří se, pokud neexistuje.</summary>
    public static string AttachmentsDir(string? dataDir = null)
    {
        string root = string.IsNullOrWhiteSpace(dataDir) ? AppInfo.DataDir : dataDir!;
        string dir = Path.Combine(root, FolderName);
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>Cesta k příloze podle jejího ID.</summary>
    public static string FileFor(string attachmentId, string? dataDir = null)
    {
        string id = ValidateId(attachmentId);
        return Path.Combine(AttachmentsDir(dataDir), id);
    }

    public static bool Exists(string? attachmentId, string? dataDir = null)
    {
        if (string.IsNullOrWhiteSpace(attachmentId))
            return false;
        try
        {
            return File.Exists(FileFor(attachmentId, dataDir));
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Přesune dočasný soubor na místo přílohy (i přes různé svazky).</summary>
    public static string MoveIntoPlace(string attachmentId, string tempPath, string? dataDir = null)
    {
        ArgumentNullException.ThrowIfNull(tempPath);

        string destination = FileFor(attachmentId, dataDir);
        string? parent = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);

        if (File.Exists(destination))
            File.Delete(destination);

        try
        {
            File.Move(tempPath, destination);
        }
        catch (IOException)
        {
            File.Copy(tempPath, destination, overwrite: true);
            TryDelete(tempPath);
        }
        return destination;
    }

    /// <summary>
    /// Uloží data ze streamu jako přílohu. Při překročení stropu vyhodí
    /// <see cref="TooLargeException"/> a nedokončený soubor smaže.
    /// </summary>
    public static string Save(
        string attachmentId,
        Stream source,
        long maxBytes = Protocol.MaxAttachment,
        string? dataDir = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (maxBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxBytes));

        string destination = FileFor(attachmentId, dataDir);
        string dir = Path.GetDirectoryName(destination) ?? AttachmentsDir(dataDir);
        string temp = Path.Combine(
            dir,
            "." + Path.GetFileName(destination) + "."
                + Guid.NewGuid().ToString("N") + ".tmp");

        long total = 0;
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                byte[] buffer = new byte[32 * 1024];
                int read;
                while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                {
                    total += read;
                    if (total > maxBytes)
                        throw new TooLargeException();
                    output.Write(buffer, 0, read);
                }
                output.Flush();
            }

            if (total == 0)
                throw new IOException(Lang.T("Prázdná příloha"));

            if (File.Exists(destination))
                File.Delete(destination);
            File.Move(temp, destination);
            return destination;
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    /// <summary>Uloží soubor z disku jako přílohu.</summary>
    public static string SaveFile(
        string attachmentId,
        string sourcePath,
        long maxBytes = Protocol.MaxAttachment,
        string? dataDir = null)
    {
        using var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Save(attachmentId, input, maxBytes, dataDir);
    }

    /// <summary>Uloží bajtové pole jako přílohu.</summary>
    public static string SaveBytes(
        string attachmentId,
        byte[] data,
        long maxBytes = Protocol.MaxAttachment,
        string? dataDir = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        using var input = new MemoryStream(data, writable: false);
        return Save(attachmentId, input, maxBytes, dataDir);
    }

    /// <summary>Smaže přílohu; vrací true, pokud nějaký soubor zmizel.</summary>
    public static bool Delete(string? attachmentId, string? dataDir = null)
    {
        if (string.IsNullOrWhiteSpace(attachmentId))
            return false;
        try
        {
            string file = FileFor(attachmentId, dataDir);
            if (!File.Exists(file))
                return false;
            File.Delete(file);
            return true;
        }
        catch (Exception e)
        {
            Debug.WriteLine(Tag + ": smazání přílohy: " + e.Message);
            return false;
        }
    }

    /// <summary>Požádá UI o otevření přílohy (Android ACTION_VIEW).</summary>
    public static void Open(string attachmentId, string? name = null, string? mime = null)
    {
        string? path = ExistingFile(attachmentId);
        if (path is null)
        {
            Bus.Toast(Lang.T("Příloha chybí"));
            return;
        }
        Raise(OpenRequested, CreateAction(attachmentId, path, name, mime));
    }

    /// <summary>Požádá UI o sdílení přílohy (Android ACTION_SEND).</summary>
    public static void Share(string attachmentId, string? name = null, string? mime = null)
    {
        string? path = ExistingFile(attachmentId);
        if (path is null)
        {
            Bus.Toast(Lang.T("Příloha chybí"));
            return;
        }
        Raise(ShareRequested, CreateAction(attachmentId, path, name, mime));
    }

    /// <summary>Požádá UI o uložení přílohy mimo aplikaci (Stažené / Obrázky).</summary>
    public static void SaveTo(string attachmentId, string? name = null, string? mime = null)
    {
        string? path = ExistingFile(attachmentId);
        if (path is null)
        {
            Bus.Toast(Lang.T("Příloha chybí"));
            return;
        }
        Raise(SaveRequested, CreateAction(attachmentId, path, name, mime));
    }

    public static string MimeFromName(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return "application/octet-stream";

        int dot = name.LastIndexOf('.');
        if (dot < 0 || dot == name.Length - 1)
            return "application/octet-stream";

        string extension = name[(dot + 1)..].ToLowerInvariant();
        return MimeTypes.TryGetValue(extension, out string? mime)
            ? mime
            : "application/octet-stream";
    }

    public static bool IsImage(string? mime, string? name)
    {
        if (!string.IsNullOrEmpty(mime)
            && mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (string.IsNullOrEmpty(name))
            return false;
        return ImageExtensions.Contains(Path.GetExtension(name));
    }

    public static string SanitizeName(string? name)
    {
        if (name is null)
            return "soubor";

        name = name
            .Replace('/', '_')
            .Replace('\\', '_')
            .Replace('\n', ' ')
            .Replace('\r', ' ')
            .Trim();

        if (name.Length == 0)
            name = "soubor";

        if (name.Length > 200)
        {
            string extension = "";
            int dot = name.LastIndexOf('.');
            if (dot > 0 && name.Length - dot < 12)
                extension = name[dot..];
            name = name[..Math.Min(190, name.Length)] + extension;
        }
        return name;
    }

    public static string HumanSize(long bytes)
    {
        if (bytes < 1024)
            return bytes.ToString(CultureInfo.InvariantCulture) + " B";
        if (bytes < 1024 * 1024)
        {
            return (bytes / 1024d).ToString("0.0", CultureInfo.InvariantCulture) + " kB";
        }
        return (bytes / (1024d * 1024d)).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
    }

    /// <summary>Velikost souboru nebo složky v bajtech (rekurzivně).</summary>
    public static long DirSize(string? dir)
    {
        if (string.IsNullOrEmpty(dir))
            return 0;

        try
        {
            if (File.Exists(dir))
                return new FileInfo(dir).Length;
            if (!Directory.Exists(dir))
                return 0;

            long total = 0;
            foreach (string entry in Directory.EnumerateFileSystemEntries(dir))
            {
                try
                {
                    FileAttributes attributes = File.GetAttributes(entry);
                    if ((attributes & FileAttributes.Directory) != 0)
                        total += DirSize(entry);
                    else
                        total += new FileInfo(entry).Length;
                }
                catch
                {
                    // Soubor mohl mezitím zmizet.
                }
            }
            return total;
        }
        catch
        {
            return 0;
        }
    }

    // ------------------------------------------------------------------ interní

    private static string ValidateId(string attachmentId)
    {
        if (string.IsNullOrWhiteSpace(attachmentId))
            throw new ArgumentException(Lang.T("Chybí ID přílohy"), nameof(attachmentId));

        string id = attachmentId.Trim();
        if (id is "." or ".."
            || id.Contains('/')
            || id.Contains('\\')
            || id.Contains(':')
            || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new ArgumentException(Lang.T("Neplatné ID přílohy"), nameof(attachmentId));
        }
        return id;
    }

    private static string? ExistingFile(string? attachmentId)
    {
        if (string.IsNullOrWhiteSpace(attachmentId))
            return null;
        try
        {
            string file = FileFor(attachmentId);
            return File.Exists(file) ? file : null;
        }
        catch
        {
            return null;
        }
    }

    private static AttachmentAction CreateAction(
        string attachmentId,
        string path,
        string? name,
        string? mime)
    {
        string fileName = SanitizeName(
            string.IsNullOrWhiteSpace(name) ? Path.GetFileName(path) : name);
        string type = string.IsNullOrWhiteSpace(mime) ? MimeFromName(fileName) : mime!;
        return new AttachmentAction(attachmentId, fileName, type, path);
    }

    private static void Raise(Action<AttachmentAction>? handlers, AttachmentAction action)
    {
        if (handlers is null)
            return;

        foreach (Delegate item in handlers.GetInvocationList())
        {
            try
            {
                ((Action<AttachmentAction>)item)(action);
            }
            catch (Exception e)
            {
                LogStore.Warn(Tag, "UI událost přílohy", e);
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Úklid dočasného souboru nesmí shodit aplikaci.
        }
    }
}
