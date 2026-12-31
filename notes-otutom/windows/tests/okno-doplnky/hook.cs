// Zkouška: doplňky v menu nesmí zabránit otevření okna (chyba 0.9.19–0.9.56). Běží ve skutečné aplikaci přes DOTNET_STARTUP_HOOKS,
// data jen v LOCALAPPDATA zkoušky, registr uživatele přesměrovaný do dočasného klíče, záznamy do složky zkoušky.
// ZK_BALICKY = složka s balíčky; ZK_VADNE=1 přidá vadné doplňky; ZK_START = doplněk otevřený po spuštění. Kód 0 = v pořádku.
using System.IO; using System.IO.Compression; using System.Reflection; using System.Runtime.InteropServices; using System.Text;
using System.Windows; using System.Windows.Controls; using System.Windows.Media; using System.Windows.Media.Imaging; using System.Windows.Threading; using Microsoft.Win32;
using NotesOtuTom.Core.Engine; using NotesOtuTom.Core.Plugins;
internal class StartupHook
{
    [DllImport("advapi32.dll")] static extern int RegOverridePredefKey(IntPtr key, IntPtr to);
    const BindingFlags F = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    static string Out = "", Data = ""; static int Bad;
    static string Env(string n) => Environment.GetEnvironmentVariable(n) ?? "";
    static void Ok(bool ok, string what) { if (!ok) Bad++; Console.WriteLine((ok ? "ok    " : "CHYBA ") + what); }

    public static void Initialize()
    {
        Out = Env("ZK_OUT"); Data = Env("LOCALAPPDATA"); Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true });
        if (!Data.Contains("Claude-prace") || Mutex.TryOpenExisting("NotesOtuTom_Windows_SingleInstance", out _)) { Console.WriteLine("STOP: cizí data nebo běžící aplikace"); Environment.Exit(9); }
        RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\NotesOtuTomZkouska", true, RegistryOptions.Volatile);
        if (RegOverridePredefKey(new IntPtr(unchecked((int)0x80000001)), k.Handle.DangerousGetHandle()) != 0) { Console.WriteLine("STOP: registr"); Environment.Exit(9); }
        var p = new Prefs(AppInfo.DataDir); p.SetName("Zkouška"); p.SetOnboarded(true); p.SetLanEnabled(false); p.SetBtEnabled(false); p.SetServiceEnabled(false);
        p.SetLanguage("cs"); p.SetTheme(Env("ZK_THEME") is { Length: > 0 } th ? th : "light"); p.SetLogRoot(Path.Combine(Data, "logy-ven"));
        string dir = Path.Combine(AppInfo.DataDir, "doplnky"); var st = new PluginStore(dir, "9.9.9", "windows"); int n = 0;
        foreach (string f in Directory.GetFiles(Env("ZK_BALICKY"), "*.notesplugin")) { st.Install(File.ReadAllBytes(f)); n++; }
        if (Env("ZK_VADNE") == "1")
        {
            const string js = "throw new Error('vadný doplněk');", good = "M0 0L10 0L10 10Z";
            st.Install(Zip("cizi.program", "Vadný program", "0 0 10 10", good, js));
            st.Install(Zip("cizi.cesta", "Vadná cesta", "0 0 10 10", "MzE,,L", js));
            st.Install(Zip("cizi.nekonecno", "Nekonečná ikona", "0 0 1e-30 1e38", "M0 0L1e999 1e999Z", js));
            st.Install(Zip("cizi.balicek", "Poškozený balíček", "0 0 10 10", good, js)); File.WriteAllText(Path.Combine(dir, "p-cizi.balicek.notesplugin"), "není zip");
            st.Install(Zip("cizi.stav", "Poškozený stav", "0 0 10 10", good, js)); File.WriteAllText(Path.Combine(dir, "p-cizi.stav.json"), "{");
            st.Install(Zip("cizi.prazdny", "Prázdný balíček", "0 0 10 10", good, js)); File.WriteAllBytes(Path.Combine(dir, "p-cizi.prazdny.notesplugin"), Array.Empty<byte>());
        }
        if (Env("ZK_START") is { Length: > 0 } s) p.SetStartKey(MenuLayout.Plugin + s);
        Console.WriteLine($"{AppInfo.VersionLabel}: doplňků {n}, v seznamu {st.List().Count}");
        new Thread(() => { try { Drive(); } catch (Exception e) { Ok(false, e.ToString()); } Environment.Exit(Bad == 0 ? 0 : 1); }) { IsBackground = true }.Start();
        new Thread(() => { Thread.Sleep(45000); Console.WriteLine("STOP: 45 s"); Environment.Exit(8); }) { IsBackground = true }.Start();
    }

    static byte[] Zip(string id, string name, string box, string path, string js)
    {
        var m = new MemoryStream();
        using (var z = new ZipArchive(m, ZipArchiveMode.Create, true))
            foreach ((string f, string t) in new[] { ("doplnek.json", "{\"id\":\"" + id + "\",\"nazev\":\"" + name + "\",\"verze\":\"1.0.0\",\"autor\":\"Zkouška\",\"minAplikace\":\"0.9.30\",\"platformy\":[\"windows\"],\"opravneni\":[],\"vstup\":\"a.js\",\"sekce\":{\"nazev\":\"" + name + "\",\"svg\":\"i.svg\"}}"),
                ("a.js", js), ("i.svg", "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"" + box + "\"><path d=\"" + path + "\"/></svg>") })
                using (var w = new StreamWriter(z.CreateEntry(f).Open(), new UTF8Encoding(false))) w.Write(t);
        return m.ToArray();
    }

    static T Ui<T>(Func<T> f) => Application.Current.Dispatcher.Invoke(f, DispatcherPriority.Background);
    static void Klid() { for (int i = 0; i < 2; i++) { Application.Current.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); Thread.Sleep(80); } }

    static void Drive()
    {
        while (Application.Current == null) Thread.Sleep(50);
        NotesOtuTom.App.MainWindow? w = null;
        for (int i = 0; i < 80 && w == null; i++)
        {
            Thread.Sleep(150);
            Ui(() =>
            {
                // Zkušební data nemají identitu, proto se napřed ukáže první spuštění.
                if (Application.Current.Windows.OfType<NotesOtuTom.App.Views.OnboardingWindow>().FirstOrDefault(x => x.IsLoaded) is not { } o) return 0;
                typeof(NotesOtuTom.App.Views.OnboardingWindow).GetProperty("PersonName")!.SetValue(o, "Zkouška"); o.DialogResult = true; return 0;
            });
            w = Ui(() => Application.Current.Windows.OfType<NotesOtuTom.App.MainWindow>().FirstOrDefault(x => x.IsLoaded && x.IsVisible));
        }
        Ok(w != null, "okno se po spuštění otevřelo"); if (w == null) { Log(); return; }
        Type t = w.GetType(); var app = (NotesOtuTom.App.App)Application.Current; Klid(); Thread.Sleep(1500);
        string Key() => (string)t.GetMethod("CurrentKey", F)!.Invoke(w, null)!;
        if (Env("ZK_START") is { Length: > 0 } s) { string k = Ui(Key); Console.WriteLine("úvodní obrazovka " + k); if (Env("ZK_VADNE") != "1") Ok(k == MenuLayout.Plugin + s, "po spuštění je otevřený zvolený doplněk"); }
        Menu("po spuštění");
        Ui(() => { w.PluginsChanged(); return 0; }); Klid(); Menu("po změně doplňků");
        foreach (string id in Ui(() => app.Engine.Plugins.List().Select(x => x.Package.Id).ToList()))
        {
            Ui(() => { w.OpenPlugin(id); return 0; }); Klid(); Thread.Sleep(700);
            bool cizi = id.StartsWith("cizi."); string k = Ui(Key);
            Ok(w.Dispatcher.Invoke(() => w.IsVisible) && (cizi || k == MenuLayout.Plugin + id), "otevřít " + id + " → " + k);
        }
        Ui(() => { t.GetMethod("OpenDrawer", F)!.Invoke(w, null); return 0; }); Klid(); Thread.Sleep(400); Ui(() => { Shot("menu", w); return 0; });
        // Zavřít a znovu otevřít jako z ikony u hodin.
        Ui(() => { w.Hide(); app.ShowMainWindow(); return 0; }); Klid(); Ok(Ui(() => w.IsVisible), "okno jde znovu otevřít z ikony u hodin");
        Log();

        void Menu(string kdy) => Ui(() =>
        {
            var nav = (System.Collections.IEnumerable)t.GetField("_navItems", F)!.GetValue(w)!; int icons = 0, glyphs = 0;
            foreach (object o in nav)
            {
                var (key, b) = ((string, Button))o; if (!key.StartsWith(MenuLayout.Plugin)) continue;
                if (((StackPanel)b.Content).Children[0] is Viewbox) icons++; else glyphs++;
                if (((StackPanel)b.Content).Children.Count != 2) Ok(false, key + " nemá ikonu a název");
            }
            int all = app.Engine.Plugins.List().Count, own = app.Engine.Plugins.List().Count(x => x.Package.ByAuthor);
            Ok(icons + glyphs == all && icons >= own && (all > 0 || Env("ZK_NIC") == "1"), $"menu {kdy}: doplňků {all}, vlastní ikona {icons}, obecná {glyphs}"); return 0;
        });
    }

    static void Log()
    {
        Thread.Sleep(5500); string[] all = new[] { Path.Combine(AppInfo.DataDir, "logy"), Path.Combine(Data, "logy-ven") }.Where(Directory.Exists).SelectMany(d => Directory.GetFiles(d, "*.txt", SearchOption.AllDirectories)).ToArray();
        Ok(all.Length > 0, "záznam existuje"); foreach (string f in all)
        {
            using var r = new StreamReader(new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)); string[] l = r.ReadToEnd().Split('\n');
            for (int i = 0; i < l.Length; i++) if (l[i].Contains(" W/") || l[i].Contains(" E/")) Console.WriteLine("záznam: " + l[i].Trim() + " | " + (i + 1 < l.Length ? l[i + 1].Trim() : ""));
            Ok(!l.Any(x => x.Contains("nezachycená výjimka UI")), "v záznamu není nezachycená výjimka");
        }
    }

    static void Shot(string name, Window w)
    {
        var c = (FrameworkElement)w.Content; c.UpdateLayout();
        var b = new RenderTargetBitmap((int)Math.Max(1, c.ActualWidth), (int)Math.Max(1, c.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        var bg = new DrawingVisual(); using (DrawingContext d = bg.RenderOpen()) d.DrawRectangle(w.Background ?? Brushes.White, null, new Rect(0, 0, c.ActualWidth, c.ActualHeight));
        b.Render(bg); b.Render(c); var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(b)); using var f = File.Create(Path.Combine(Out, name + ".png")); e.Save(f);
    }
}
