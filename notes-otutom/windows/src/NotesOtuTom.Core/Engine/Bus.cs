using System.Diagnostics;
using System.Threading;

namespace NotesOtuTom.Core.Engine;

/// <summary>
/// Jednoduchá in-process sběrnice událostí (obdoba Bus.java).
/// Odběr je přes C# event; Post událost doručí asynchronně do UI kontextu,
/// pokud je zachycen, jinak na vlákno ThreadPool.
/// </summary>
public static class Bus
{
    public const string REFRESH = "refresh";
    public const string CONNECTION = "connection";
    public const string MESSAGE = "message";
    public const string REQUEST = "request";
    public const string TOAST = "toast";
    public const string TRANSFER = "transfer";
    public const string OPEN_CONVERSATION = "open_conversation";
    /// <summary>Změna stavu párování (data = Engine.Pairing).</summary>
    public const string PAIR = "pair";

    private static readonly object Gate = new();
    private static Action<string, object?>? _handlers;
    private static SynchronizationContext? _context;
    private static volatile bool _appVisible;
    private static int _foreground;
    private static volatile bool _pairScreen;
    private static volatile string? _openConversation;

    /// <summary>
    /// Odběr událostí. Při prvním odběru se zapamatuje aktuální
    /// SynchronizationContext (UI vlákno WPF), aby se handlery volaly v UI.
    /// </summary>
    public static event Action<string, object?>? Event
    {
        add
        {
            if (value is null)
                return;
            lock (Gate)
            {
                _context ??= SynchronizationContext.Current;
                _handlers += value;
            }
        }
        remove
        {
            if (value is null)
                return;
            lock (Gate)
                _handlers -= value;
        }
    }

    /// <summary>Volitelně nastaví UI kontext (např. DispatcherSynchronizationContext).</summary>
    public static void Initialize(SynchronizationContext? context = null)
    {
        lock (Gate)
            _context = context ?? SynchronizationContext.Current;
    }

    /// <summary>Zařadí událost do fronty; handlery se volají až asynchronně.</summary>
    public static void Post(string kind, object? data = null)
    {
        void Dispatch()
        {
            Action<string, object?>? handlers;
            lock (Gate)
                handlers = _handlers;
            if (handlers is null)
                return;

            foreach (Delegate item in handlers.GetInvocationList())
            {
                try
                {
                    ((Action<string, object?>)item)(kind, data);
                }
                catch (Exception e)
                {
                    Debug.WriteLine("Bus: handler události " + kind + ": " + e);
                }
            }
        }

        SynchronizationContext? context;
        lock (Gate)
            context = _context;

        if (context is not null)
        {
            try
            {
                context.Post(_ => Dispatch(), null);
                return;
            }
            catch (Exception e)
            {
                Debug.WriteLine("Bus: doručení do UI kontextu: " + e);
            }
        }

        ThreadPool.QueueUserWorkItem(_ => Dispatch());
    }

    public static void Toast(string text) => Post(TOAST, text);

    public static void SetAppVisible(bool visible) => _appVisible = visible;

    public static void ActivityStarted()
    {
        if (Interlocked.Increment(ref _foreground) > 0)
            _appVisible = true;
    }

    public static void ActivityStopped()
    {
        if (Interlocked.Decrement(ref _foreground) <= 0)
        {
            Interlocked.Exchange(ref _foreground, 0);
            _appVisible = false;
            _openConversation = null;
        }
    }

    /// <summary>Je otevřený průvodce přidáním zařízení (příchozí párování ukáže sám)?</summary>
    public static bool PairScreenOpen() => _pairScreen && _appVisible;

    public static void SetPairScreenOpen(bool open) => _pairScreen = open;

    public static bool IsAppVisible() => _appVisible;

    public static void SetOpenConversation(string? key) => _openConversation = key;

    public static void ClearOpenConversation(string? key)
    {
        if (key is not null && string.Equals(key, _openConversation, StringComparison.Ordinal))
            _openConversation = null;
    }

    public static string? GetOpenConversation() => _openConversation;

    public static bool IsConversationOpen(string? key) =>
        key is not null
        && string.Equals(key, _openConversation, StringComparison.Ordinal)
        && _appVisible;
}
