using System.Text;
using System.Text.Json;
using Jint;
using Jint.Runtime;

namespace NotesOtuTom.Core.Plugins;

/// <summary>
/// Běžící doplněk v interpretu Jint (PluginRuntime.java). Bez přístupu k .NET, jediný most je PluginHost.
/// Není vláknově bezpečný. Když metoda skončí IOException, doplněk neběží a objekt už nelze použít.
/// </summary>
public sealed class PluginRuntime : IDisposable
{
    /// <summary>Přehled Doplňky: součást aplikace, běží jako doplněk (assets/plugin/prehled.js).</summary>
    public const string Overview = "otutom.doplnky";

    /// <summary>Přehled Doplňky jako nainstalovaný doplněk; vlastní data nemá.</summary>
    public static InstalledPlugin OverviewPlugin() => new(PluginPackage.BuiltIn(Asset("prehled.json"), "prehled.js",
        Encoding.UTF8.GetBytes(Lang.Asset("prehled.js", Encoding.UTF8.GetString(Asset("prehled.js"))))), true, "");

    private static byte[] Asset(string name)
    {
        using Stream s = typeof(PluginRuntime).Assembly.GetManifestResourceStream("plugin/" + name)!;
        var o = new MemoryStream();
        s.CopyTo(o);
        return o.ToArray();
    }

    private readonly Jint.Engine _js;

    public PluginRuntime(PluginPackage pkg, IPluginData data, TimeSpan? timeout = null, IPluginOverview? overview = null)
    {
        var host = new PluginHost(pkg, data, overview);
        _js = new Jint.Engine(o => o.TimeoutInterval(timeout ?? TimeSpan.FromSeconds(10))
            .LimitMemory(256_000_000).LimitRecursion(500));
        _js.SetValue("__host", new Func<string, string>(host.Call));
        _js.SetValue("__jazyk", Lang.Code);
        Guard(() =>
        {
            _js.Execute(Encoding.UTF8.GetString(Asset("runtime.js")), "runtime.js");
            _js.Execute(new UTF8Encoding(false, true).GetString(pkg.File(pkg.Entry)!), pkg.Entry);
            return "{}";
        });
    }

    /// <summary>Úvodní vykreslení nebo překreslení (například po příchodu dat z jiného zařízení).</summary>
    public JsonElement Render() => Guard(() => _js.Evaluate("__notes.render()").AsString());

    /// <summary>Událost z obrazovky; id 0 = zpět, hodnota je text, číslo, bool nebo null.</summary>
    /// <summary>Otevře obrazovku nastavení doplňku (notes.settings), pokud ji má.</summary>
    public JsonElement Settings() => Guard(() => _js.Evaluate("__notes.settings()").AsString());

    /// <summary>Ukáže jeden záznam (klepnutí v přehledu Doplňky).</summary>
    public JsonElement Record(string collection, string key)
        => Guard(() => _js.Evaluate($"__notes.record({JsonSerializer.Serialize(collection)},{JsonSerializer.Serialize(key)})").AsString());

    public JsonElement Event(int id, object? value = null)
        => Guard(() => _js.Evaluate($"__notes.event({id},{JsonSerializer.Serialize(value)})").AsString());

    /// <summary>Uloží rozepsanou buňku tabulky bez překreslení.</summary>
    public JsonElement Commit(int id, object? value)
        => Guard(() => _js.Evaluate($"__notes.commit({id},{JsonSerializer.Serialize(value)})").AsString());

    public void Dispose() => _js.Dispose();

    private static JsonElement Guard(Func<string> run)
    {
        try
        {
            using JsonDocument d = JsonDocument.Parse(run());
            return d.RootElement.Clone();
        }
        catch (TimeoutException e) { throw new IOException(Lang.T("Doplněk neodpovídá"), e); }
        catch (JintException e) { throw new IOException(Lang.T("Chyba doplňku: {0}", e.Message), e); }
        catch (Exception e) when (e is JsonException or DecoderFallbackException or ArgumentException)
        {
            throw new IOException(Lang.T("Doplněk vrátil neplatnou odpověď"), e);
        }
    }
}
