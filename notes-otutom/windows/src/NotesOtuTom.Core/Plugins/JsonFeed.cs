using System.Text;
using System.Text.Json;

namespace NotesOtuTom.Core.Plugins;

/// <summary>Stažený JSON pro doplňky s oprávněním „json“ (od 0.9.38, notes.json.fetch): {ok, data} nebo {ok: false, chyba}. Totéž JsonFeed.java.</summary>
public static class JsonFeed
{
    public static string Parse(byte[] data)
    {
        try
        {
            string t = new UTF8Encoding(false, true).GetString(data);
            if (t.StartsWith('\uFEFF')) t = t[1..];
            JsonDocument.Parse(t).Dispose();
            return "{\"ok\":true,\"data\":" + t + "}";
        }
        catch (Exception e) when (e is JsonException or ArgumentException)
        {
            return RssFeed.Error(Lang.T("Odpověď není platný JSON."));
        }
    }
}
