using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NotesOtuTom.Core.Engine;

public sealed record MessageImportItem(string Key, long Time, string Text, List<string> Tags, byte[]? File, string? FileName, string? FileMime);

/// <summary>Soubor se zprávami do skupiny (MessageImport.java, notes-messages/1, od 0.9.31). Celý se ověří dřív, než se cokoli uloží.</summary>
public static class MessageImport
{
    public const string Format = "notes-messages/1";
    public const int MaxFile = 40_000_000;
    public const int MaxMessages = 5_000;
    public const int MaxTags = 20;
    /// <summary>1. 1. 2100 – pozdější čas je chyba v souboru.</summary>
    private const double MaxTime = 4_102_444_800_000d;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    /// <summary>Stejný soubor dá ve stejné skupině stejná ID, proto se opakovaným importem nic nezdvojí.</summary>
    public static string Id(string groupId, string key, bool attachment)
        => Crypto.Hex(Crypto.Sha256(Encoding.UTF8.GetBytes(Format + "\n" + groupId + "\n" + key + (attachment ? "\nfile" : "")))[..16]);

    public static List<MessageImportItem> Read(byte[] file)
    {
        if (file.Length > MaxFile) throw new IOException(Lang.T("Soubor se zprávami je příliš velký"));
        try
        {
            using JsonDocument d = JsonDocument.Parse(Utf8.GetString(file));
            return Read(d.RootElement);
        }
        // InvalidOperationException = osamocená polovina znaku v textu.
        catch (Exception e) when (e is JsonException or DecoderFallbackException or InvalidOperationException)
        {
            throw new IOException(Lang.T("Soubor neobsahuje zprávy"), e);
        }
    }

    private static List<MessageImportItem> Read(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || Text(root, "format") != Format)
            throw new IOException(Lang.T("Soubor neobsahuje zprávy"));
        if (!root.TryGetProperty("messages", out JsonElement list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() == 0)
            throw new IOException(Lang.T("V souboru nejsou žádné zprávy"));
        if (list.GetArrayLength() > MaxMessages) throw new IOException(Lang.T("Soubor má příliš mnoho zpráv"));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var items = new List<MessageImportItem>();
        foreach (JsonElement m in list.EnumerateArray())
        {
            int no = items.Count + 1;
            if (m.ValueKind != JsonValueKind.Object) throw Bad(no, Lang.T("není objekt"));
            string? k = Text(m, "key"), x = Text(m, "text");
            if (k == null || !Regex.IsMatch(k, @"\A[A-Za-z0-9_.:-]{1,100}\z")) throw Bad(no, Lang.T("neplatný klíč"));
            if (!seen.Add(k)) throw Bad(no, Lang.T("opakovaný klíč"));
            if (!m.TryGetProperty("time", out JsonElement t) || t.ValueKind != JsonValueKind.Number
                || !t.TryGetDouble(out double time) || !(time >= 1 && time <= MaxTime)) throw Bad(no, Lang.T("neplatný čas"));
            if (x == null) throw Bad(no, Lang.T("chybí text"));
            if (x.Length > Protocol.MaxText) throw Bad(no, Lang.T("příliš dlouhý text"));
            var tags = new List<string>();
            if (Has(m, "tags", out JsonElement g))
            {
                if (g.ValueKind != JsonValueKind.Array || g.GetArrayLength() > MaxTags) throw Bad(no, Lang.T("neplatné štítky"));
                foreach (JsonElement s in g.EnumerateArray())
                {
                    if (s.ValueKind != JsonValueKind.String) throw Bad(no, Lang.T("neplatné štítky"));
                    tags.Add(s.GetString()!);
                }
            }
            byte[]? data = null;
            string? name = null, mime = null;
            if (Has(m, "attachment", out JsonElement a))
            {
                bool map = a.ValueKind == JsonValueKind.Object;
                name = map ? Text(a, "name") : null;
                mime = map ? Text(a, "mime") : null;
                string? b64 = map ? Text(a, "data") : null;
                if (string.IsNullOrEmpty(name) || name.Length > Protocol.MaxFileName || mime == null
                    || !Regex.IsMatch(mime, @"\A[a-z0-9.+-]{1,60}/[a-z0-9.+-]{1,60}\z") || b64 == null) throw Bad(no, Lang.T("neplatná příloha"));
                try
                {
                    data = Convert.FromBase64String(b64);
                }
                catch (FormatException)
                {
                    throw Bad(no, Lang.T("neplatná příloha"));
                }
                if (data.Length == 0) throw Bad(no, Lang.T("neplatná příloha"));
            }
            if (string.IsNullOrWhiteSpace(x) && data == null) throw Bad(no, Lang.T("prázdná zpráva"));
            items.Add(new MessageImportItem(k, (long)time, x, tags, data, name, mime));
        }
        return items;
    }

    private static bool Has(JsonElement m, string key, out JsonElement v)
        => m.TryGetProperty(key, out v) && v.ValueKind != JsonValueKind.Null;

    private static string? Text(JsonElement m, string key)
        => m.TryGetProperty(key, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static IOException Bad(int no, string why) => new(Lang.T("Zpráva {0}: {1}", no, why));
}
