using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NotesOtuTom.Core.Engine;

namespace NotesOtuTom.App.Views.Other;

/// <summary>Položky menu (0.9.30): pořadí a skrytí z Nastavení → Menu, názvy a ikony pro menu i seznam v Nastavení (jako SideMenu na Androidu).</summary>
internal static class MenuItems
{
    public static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    public static List<MenuLayout.Entry> Layout(Engine engine)
        => MenuLayout.Resolve(engine.Prefs.MenuOrder(), engine.Prefs.MenuHidden(),
            engine.Plugins.List().Where(p => p.Enabled && p.Package.Section != null).Select(p => p.Package.Id));

    public static string Label(Engine engine, string key) => key switch
    {
        MenuLayout.Devices => Lang.T("Zařízení"),
        MenuLayout.Groups => Lang.T("Skupiny"),
        MenuLayout.Notes => Lang.T("Poznámky"),
        MenuLayout.Tasks => Lang.T("Úkoly"),
        MenuLayout.Plugins => Lang.T("Doplňky"),
        MenuLayout.Font => Lang.T("Velikost písma"),
        MenuLayout.Settings => Lang.T("Nastavení"),
        MenuLayout.Line => Lang.T("Zelená čára"),
        _ => engine.Plugins.Get(key[Math.Min(key.Length, MenuLayout.Plugin.Length)..])?.Package.SectionTitle ?? key
    };

    /// <summary>Systémové ikony Windows 11 (Segoe Fluent Icons), na Windows 10 Segoe MDL2 Assets.</summary>
    public static string Glyph(string key) => key switch
    {
        MenuLayout.Devices => "\uE772",
        MenuLayout.Groups => "\uE8F2",
        MenuLayout.Notes => "\uE70B",
        MenuLayout.Tasks => NotesOtuTom.App.Views.Tasks.TaskUi.Nav,
        MenuLayout.Plugins => "\uEA86",
        MenuLayout.Font => "\uE8D2",
        MenuLayout.Settings => "\uE713",
        _ => "\uE74C"
    };

    /// <summary>Ikona položky; doplněk má vlastní (sekce.svg) nebo vestavěnou, jinak glyf.</summary>
    public static FrameworkElement Icon(Engine engine, string key, Brush brush, double size)
    {
        if (key.StartsWith(MenuLayout.Plugin, StringComparison.Ordinal)
            && engine.Plugins.Get(key[MenuLayout.Plugin.Length..]) is { } p
            && NotesOtuTom.App.Views.Plugins.PluginIcons.Get(p.Package, brush) is { } icon)
        {
            icon.Width = icon.Height = size;
            return icon;
        }
        return new TextBlock { Text = Glyph(key), FontFamily = IconFont, FontSize = size - 2, Foreground = brush, VerticalAlignment = VerticalAlignment.Center };
    }
}
