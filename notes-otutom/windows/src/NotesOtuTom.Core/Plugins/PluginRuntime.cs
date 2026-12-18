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
    private readonly Jint.Engine _js;

    public PluginRuntime(PluginPackage pkg, IPluginData data, TimeSpan? timeout = null)
    {
        var host = new PluginHost(pkg, data);
        _js = new Jint.Engine(o => o.TimeoutInterval(timeout ?? TimeSpan.FromSeconds(10))
            .LimitMemory(256_000_000).LimitRecursion(500));
        _js.SetValue("__host", new Func<string, string>(host.Call));
        Guard(() =>
        {
            using Stream s = typeof(PluginRuntime).Assembly.GetManifestResourceStream("plugin/runtime.js")!;
            _js.Execute(new StreamReader(s, Encoding.UTF8).ReadToEnd(), "runtime.js");
            _js.Execute(new UTF8Encoding(false, true).GetString(pkg.File(pkg.Entry)!), pkg.Entry);
            return "{}";
        });
    }

    /// <summary>Úvodní vykreslení nebo překreslení (například po příchodu dat z jiného zařízení).</summary>
    public JsonElement Render() => Guard(() => _js.Evaluate("__notes.render()").AsString());

    /// <summary>Událost z obrazovky; id 0 = zpět, hodnota je text, číslo, bool nebo null.</summary>
    /// <summary>Otevře obrazovku nastavení doplňku (notes.settings), pokud ji má.</summary>
    public JsonElement Settings() => Guard(() => _js.Evaluate("__notes.settings()").AsString());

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
        catch (TimeoutException e) { throw new IOException("Doplněk neodpovídá", e); }
        catch (JintException e) { throw new IOException("Chyba doplňku: " + e.Message, e); }
        catch (Exception e) when (e is JsonException or DecoderFallbackException or ArgumentException)
        {
            throw new IOException("Doplněk vrátil neplatnou odpověď", e);
        }
    }
}
