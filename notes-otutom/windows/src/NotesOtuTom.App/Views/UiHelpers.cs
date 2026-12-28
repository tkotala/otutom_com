using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace NotesOtuTom.App.Views;

public static class UiHelpers
{
    /// <summary>Text s klikacími adresami http(s); bez adresy zůstane, jak je. Emoji.Wpf si kusy textu převede samo.</summary>
    public static void WebLinks(TextBlock t, string text, Brush color)
    {
        var found = Core.Links.Find(text);
        if (found.Count == 0) return;
        t.Inlines.Clear();
        int at = 0;
        void Plain(int to)
        {
            if (to <= at) return;
            var part = new Emoji.Wpf.TextBlock { FontSize = t.FontSize, FontWeight = t.FontWeight, Foreground = t.Foreground, Text = text[at..to] };
            while (part.Inlines.FirstInline is { } i) { part.Inlines.Remove(i); t.Inlines.Add(i); }
        }
        foreach ((int start, int end) in found)
        {
            Plain(start);
            string url = text[start..end];
            var link = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(url)) { Foreground = color, Cursor = Cursors.Hand };
            link.Click += (_, e) => { e.Handled = true; OpenWeb(url); };
            t.Inlines.Add(link);
            at = end;
        }
        Plain(text.Length);
    }

    public static void OpenWeb(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? u) || u.Scheme is not ("http" or "https")) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { NotesOtuTom.Core.Engine.Bus.Toast(Lang.T("Odkaz nemá co otevřít, chybí prohlížeč.")); }
    }

    private static readonly string[] AvatarColors =
    {
        "#455A64", "#795548", "#9C27B0", "#3F51B5", "#00796B",
        "#BF360C", "#546E7A", "#8E24AA", "#3949AB", "#00695C",
        "#D81B60", "#6D4C41", "#5E35B1", "#2E7D32", "#1565C0"
    };

    public static Brush Brush(string key) =>
        Application.Current.TryFindResource(key) as Brush ?? Brushes.Gray;

    public static SolidColorBrush Hex(string hex)
    {
        return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
    }

    public static Color AvatarColor(string? name)
    {
        int hash = 0;
        foreach (char c in name ?? "")
            hash = unchecked(hash * 31 + c);
        int idx = (int)((uint)hash % (uint)AvatarColors.Length);
        return (Color)ColorConverter.ConvertFromString(AvatarColors[idx]);
    }

    public static Color ColorOf(Brush brush) =>
        brush is SolidColorBrush scb ? scb.Color : Colors.Transparent;

    private static double Lum(Color c)
    {
        double[] v = { c.R / 255.0, c.G / 255.0, c.B / 255.0 };
        for (int i = 0; i < 3; i++)
        {
            double x = v[i];
            v[i] = x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * v[0] + 0.7152 * v[1] + 0.0722 * v[2];
    }

    /// <summary>Kontrastní poměr podle WCAG 2.x.</summary>
    public static double Contrast(Color a, Color b)
    {
        double x = Lum(a), y = Lum(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    /// <summary>
    /// Barva textu čitelná na daném pozadí (WCAG AA 4,5:1): podle potřeby ji zesvětlí
    /// (tmavé pozadí) nebo ztmaví (světlé), odstín zůstává. Obdoba Java Ui.readableOn.
    /// </summary>
    public static Color ReadableOn(Color color, Color background)
    {
        Color c = Color.FromRgb(color.R, color.G, color.B);
        bool lighten = Lum(background) < 0.25;
        for (int step = 0; step < 20 && Contrast(c, background) < 4.5; step++)
        {
            int r = c.R, g = c.G, b = c.B;
            if (lighten)
            {
                r += (255 - r) / 6 + 1;
                g += (255 - g) / 6 + 1;
                b += (255 - b) / 6 + 1;
            }
            else
            {
                r = r * 5 / 6;
                g = g * 5 / 6;
                b = b * 5 / 6;
            }
            c = Color.FromRgb((byte)Math.Min(r, 255), (byte)Math.Min(g, 255), (byte)Math.Min(b, 255));
        }
        return c;
    }

    public static Brush ReadableOn(Color color, Brush background) =>
        new SolidColorBrush(ReadableOn(color, ColorOf(background)));

    public static string GroupCode(string? code)
    {
        if (string.IsNullOrEmpty(code)) return "";
        if (code.Length != 6) return code;
        return code[..3] + " " + code[3..];
    }

    /// <summary>Přístupný název a tooltip ikonového tlačítka bez textu.</summary>
    public static void A11y(Button button, string name)
    {
        button.ToolTip = name;
        System.Windows.Automation.AutomationProperties.SetName(button, name);
    }

    /// <summary>Písmo systémových ikon: Windows 11 Segoe Fluent Icons, Windows 10 Segoe MDL2 Assets.</summary>
    public static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    /// <summary>Symboly a emoji použité jako ikony → kód ikony v IconFont (stejné v obou písmech).</summary>
    private static readonly System.Collections.Generic.Dictionary<string, string> IconGlyphs = new()
    {
        ["←"] = "\uE72B", ["✕"] = "\uE711", ["⋯"] = "\uE712", ["📎"] = "\uE723",
        ["⧉"] = "\uE8C8", ["⬇"] = "\uE896", ["📄"] = "\uE8A5", ["⚠"] = "\uE7BA",
        ["−"] = "\uE738", ["🗑"] = "\uE74D", ["🏷"] = "\uE8EC", ["☐"] = "\uE739",
        ["🖼"] = "\uEB9F", ["↻"] = "\uE72C", ["⇄"] = "\uE8AB", ["🔍"] = "\uE721",
        ["▤"] = "\uE772", ["◉"] = "\uE716", ["✎"] = "\uE70F", ["⚙"] = "\uE713",
        ["ⓘ"] = "\uE946",
    };

    /// <summary>
    /// Tlačítka a texty, jejichž obsah je jen jeden symbol (📎, 🗑, 🏷…), vykreslí
    /// systémovou ikonou Windows místo černobílého emoji. Volá se jednou při startu.
    /// </summary>
    public static void InstallSystemIcons()
    {
        EventManager.RegisterClassHandler(typeof(Button), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((s, _) =>
            {
                if (s is Button b && b.Content is string text && IconGlyphs.TryGetValue(text.Trim(), out string? glyph))
                    b.Content = new TextBlock { Text = glyph, FontFamily = IconFont, VerticalAlignment = VerticalAlignment.Center };
            }));
        EventManager.RegisterClassHandler(typeof(TextBlock), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((s, _) =>
            {
                if (s is TextBlock tb && tb.Inlines.Count <= 1 && tb.Text is { Length: > 0 and <= 3 } text
                    && IconGlyphs.TryGetValue(text.Trim(), out string? glyph))
                {
                    tb.FontFamily = IconFont;
                    tb.Text = glyph;
                }
            }));
    }

    public static Border Avatar(string? name, double size)
    {
        string text = Initial(name);
        var border = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size / 2),
            Background = new SolidColorBrush(AvatarColor(name)),
            // Emoji.Wpf: barevné emoji (např. 🛠️ jako první znak názvu skupiny).
            Child = new Emoji.Wpf.TextBlock
            {
                Text = text,
                Foreground = Brushes.White,
                FontWeight = FontWeights.Bold,
                FontSize = Math.Max(11, size * 0.4),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        return border;
    }

    public static string Initial(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "?";
        string s = name.Trim();
        int i = 0;
        if (char.IsHighSurrogate(s[0]) && s.Length > 1) i = 1;
        return s.Substring(0, i + 1).ToUpper(CultureInfo.CurrentCulture);
    }

    public static Border Pill(string label, bool on)
    {
        return new Border
        {
            Background = on ? Brush("AccentBrush") : Brush("PillOffBrush"),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 3, 8, 3),
            Margin = new Thickness(0, 0, 6, 0),
            Child = new TextBlock
            {
                Text = label,
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                Foreground = on ? Brushes.White : Brush("Text2Brush"),
                TextWrapping = TextWrapping.NoWrap
            }
        };
    }

    public static Border PillCustom(string label, Brush bg, Brush fg)
    {
        return new Border
        {
            Background = bg,
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 3, 8, 3),
            Margin = new Thickness(0, 0, 6, 0),
            Child = new TextBlock
            {
                Text = label,
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                Foreground = fg,
                TextWrapping = TextWrapping.NoWrap
            }
        };
    }

    public static TextBlock InfoIcon(string tooltip)
    {
        return new TextBlock
        {
            Text = "ⓘ",
            FontSize = 16,
            Foreground = Brush("Text2Brush"),
            ToolTip = tooltip,
            Cursor = Cursors.Help,
            Margin = new Thickness(5, 0, 5, 0),
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.NoWrap
        };
    }

    public static Button Button(string text, string styleKey, RoutedEventHandler? click = null)
    {
        var b = new Button
        {
            Content = text,
            Style = (Style)Application.Current.FindResource(styleKey)
        };
        if (click != null)
            b.Click += click;
        return b;
    }

    public static DropShadowEffect DialogShadow() => new()
    {
        BlurRadius = 18,
        Opacity = 0.25,
        ShadowDepth = 2,
        Direction = 270,
        Color = Colors.Black
    };

    public static Border DialogCard(UIElement child, Thickness? padding = null, Thickness? margin = null)
    {
        return new Border
        {
            Background = Brush("CardBrush"),
            BorderBrush = Brush("DividerBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = padding ?? new Thickness(22, 20, 22, 18),
            Margin = margin ?? new Thickness(16),
            Effect = DialogShadow(),
            Child = child
        };
    }

    public static bool IsDangerAction(string? text)
    {
        string s = Lang.Source(text ?? "").Trim().ToLowerInvariant();
        return s.StartsWith("smazat") || s.StartsWith("odebrat") || s.StartsWith("odstranit")
            || s.StartsWith("opustit") || s.StartsWith("vyčistit") || s.StartsWith("zahodit");
    }

    public static string ActionButtonStyle(string? text, bool primary = true)
    {
        if (!primary) return "TextButton";
        return IsDangerAction(text) ? "DangerButton" : "PrimaryButton";
    }

    public static Border Card(UIElement child, Thickness? padding = null, Thickness? margin = null)
    {
        return new Border
        {
            Background = Brush("CardBrush"),
            BorderBrush = Brush("DividerBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = padding ?? new Thickness(16, 14, 16, 14),
            Margin = margin ?? new Thickness(0, 0, 0, 12),
            Child = child
        };
    }

    public static string Time(long ts)
    {
        if (ts <= 0) return "";
        DateTime now = DateTime.Now;
        DateTime then = DateTimeOffset.FromUnixTimeMilliseconds(ts).LocalDateTime;
        if (now.Date == then.Date)
            return then.ToString("HH:mm", CultureInfo.InvariantCulture);
        if (now.Date.AddDays(-1) == then.Date)
            return Lang.T("Včera");
        return then.ToString("dd.MM.", CultureInfo.InvariantCulture);
    }

    public static string ListTime(long ts)
    {
        if (ts <= 0) return "";
        DateTime now = DateTime.Now;
        DateTime then = DateTimeOffset.FromUnixTimeMilliseconds(ts).LocalDateTime;
        long diff = (long)(DateTime.Now - then).TotalMilliseconds;
        if (diff >= 0 && diff < 60_000) return Lang.T("nyní");
        if (now.Date == then.Date && diff < 6 * 3600_000L)
        {
            long min = diff / 60_000;
            if (min < 60) return Lang.T("{0} min", min);
            return then.ToString("HH:mm", CultureInfo.InvariantCulture);
        }
        return Time(ts);
    }

    public static string DateTimeText(long ts)
    {
        return DateTimeOffset.FromUnixTimeMilliseconds(ts).LocalDateTime
            .ToString("d. M. yyyy HH:mm", CultureInfo.InvariantCulture);
    }

    public static TextBlock Hint(string text)
    {
        return new TextBlock
        {
            Text = text,
            FontSize = 14,
            Foreground = Brush("Text2Brush"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 6)
        };
    }
}
