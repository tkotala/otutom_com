using System.Windows;
using System.Windows.Media;
using NotesOtuTom.Core.Engine;

namespace NotesOtuTom.App;

/// <summary>
/// Barevná paleta aplikace (obdoba Android Ui.applyTheme). Světlé barvy jsou
/// v App.xaml; tmavý režim přepíše stejné prostředky podle Prefs.Theme.
/// </summary>
public static class Theme
{
    public static bool IsDark { get; private set; }

    public static void Apply(Prefs prefs)
    {
        string theme = prefs.Theme();
        bool dark = theme == Prefs.ThemeDark
            || (theme != Prefs.ThemeLight && IsSystemDark());
        Apply(dark);
    }

    public static void Apply(bool dark)
    {
        IsDark = dark;
        if (dark)
        {
            Set("BgBrush", "#0F161C");
            Set("CardBrush", "#1A242D");
            Set("TextBrush", "#E8EEF3");
            Set("Text2Brush", "#9AA8B4");
            Set("DividerBrush", "#2B3945");
            Set("AccentBrush", "#4E7D2A");
            Set("AccentDarkBrush", "#9CCC65");
            Set("AccentLightBrush", "#25351C");
            Set("SentBrush", "#1976D2");
            Set("SentDarkBrush", "#1565C0");
            Set("OnlineBrush", "#7CB342");
            Set("GreenDarkBrush", "#9CCC65");
            Set("GreenLightBrush", "#25351C");
            Set("DangerBrush", "#EF6B6B");
            Set("DangerFillBrush", "#C62828");
            Set("DangerLightBrush", "#3A2225");
            Set("WarnBrush", "#E0A64B");
            Set("InputBgBrush", "#25313B");
            Set("InputBorderBrush", "#5A6B78");
            Set("ReplyBgBrush", "#243022");
            Set("NavBrush", "#1E2B38");
            Set("PillOffBrush", "#2B3945");
            Set("LinkBrush", "#82C8FF");
            Set("OutgoingText2Brush", "#F2FFFFFF");
        }
        else
        {
            Set("BgBrush", "#F4F6F9");
            Set("CardBrush", "#FFFFFF");
            Set("TextBrush", "#1E252B");
            Set("Text2Brush", "#5F6B74");
            Set("DividerBrush", "#E1E5E8");
            Set("AccentBrush", "#4E7D2A");
            Set("AccentDarkBrush", "#467021");
            Set("AccentLightBrush", "#EDF6E3");
            Set("SentBrush", "#1976D2");
            Set("SentDarkBrush", "#1565C0");
            Set("OnlineBrush", "#7CB342");
            Set("GreenDarkBrush", "#467021");
            Set("GreenLightBrush", "#EDF6E3");
            Set("DangerBrush", "#C62828");
            Set("DangerFillBrush", "#C62828");
            Set("DangerLightBrush", "#FDECEC");
            Set("WarnBrush", "#9A5B00");
            Set("InputBgBrush", "#F1F4F6");
            Set("InputBorderBrush", "#8A96A0");
            Set("ReplyBgBrush", "#EEF4FB");
            Set("NavBrush", "#243447");
            Set("PillOffBrush", "#E1E5E8");
            Set("LinkBrush", "#1565C0");
            Set("OutgoingText2Brush", "#F2FFFFFF");
        }
    }

    private static void Set(string key, string hex)
    {
        Application? app = Application.Current;
        if (app is null) return;
        Color color = (Color)ColorConverter.ConvertFromString(hex);
        if (app.Resources[key] is SolidColorBrush existing)
        {
            if (!existing.IsFrozen)
            {
                existing.Color = color;
                return;
            }
        }
        app.Resources[key] = new SolidColorBrush(color);
    }

    /// <summary>Zjištění tmavého systému Windows (volba „Podle systému“).</summary>
    internal static bool IsSystemDark()
    {
        try
        {
            using Microsoft.Win32.RegistryKey? key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            object? value = key?.GetValue("AppsUseLightTheme");
            if (value is int i) return i == 0;
        }
        catch
        {
            // Mimo Windows nebo klíč není dostupný: světlé.
        }
        return false;
    }
}
