using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NotesOtuTom.App.Views;

namespace NotesOtuTom.App.Views.Notes;

/// <summary>Jednotlivé barvy a jednoduché prvky pro obrazovky poznámek.</summary>
internal static class NoteUi
{
    // Barvy se berou z prostředků aplikace, aby fungovaly světlý i tmavý vzhled.
    public static Brush Bg => UiHelpers.Brush("BgBrush");
    public static Brush Card => UiHelpers.Brush("CardBrush");
    public static Brush Text => UiHelpers.Brush("TextBrush");
    public static Brush Text2 => UiHelpers.Brush("Text2Brush");
    public static Brush Divider => UiHelpers.Brush("DividerBrush");
    public static Brush InputBg => UiHelpers.Brush("InputBgBrush");
    public static Brush Green => UiHelpers.Brush("AccentBrush");
    public static Brush GreenDark => UiHelpers.Brush("GreenDarkBrush");
    public static Brush Danger => UiHelpers.Brush("DangerBrush");
    public static Brush Warn => UiHelpers.Brush("WarnBrush");
    public static Brush AccentBg => UiHelpers.Brush("GreenLightBrush");

    public static TextBlock Label(string text, double size = 16, bool bold = false,
        Brush? foreground = null)
    {
        return new TextBlock
        {
            Text = text,
            FontSize = size,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = foreground ?? Text,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
    }

    public static Button Button(string text, bool primary = false, Brush? foreground = null)
    {
        var b = new Button
        {
            Content = text,
            Style = (Style)Application.Current.FindResource(primary ? "PrimaryButton" : "OutlineButton"),
            Margin = new Thickness(0, 0, 6, 0)
        };
        if (foreground != null)
            b.Foreground = foreground;
        return b;
    }

    public static Button ToolButton(string text, string tooltip, Action action)
        => ToolButton((object)text, tooltip, action);

    public static Button ToolButton(object content, string tooltip, Action action)
    {
        var b = new Button
        {
            Content = content,
            ToolTip = tooltip,
            Style = (Style)Application.Current.FindResource("ToolbarButton"),
            Margin = new Thickness(0, 0, 2, 0)
        };
        System.Windows.Automation.AutomationProperties.SetName(b, tooltip);
        b.Click += (_, _) => action();
        return b;
    }

    /// <summary>Písmeno jako ikona formátu (B tučně, I kurzívou, S přeškrtnuté…).</summary>
    public static TextBlock Glyph(string text, FontWeight? weight = null, FontStyle? style = null,
        bool strike = false, double size = 16)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = size,
            FontWeight = weight ?? FontWeights.Normal,
            FontStyle = style ?? FontStyles.Normal,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (strike) tb.TextDecorations = TextDecorations.Strikethrough;
        return tb;
    }

    /// <summary>Systémová ikona Windows a volitelně popisek vedle ní.</summary>
    public static FrameworkElement IconLabel(string glyph, string? label = null)
    {
        var icon = new TextBlock
        {
            Text = glyph,
            FontFamily = UiHelpers.IconFont,
            FontSize = 16,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (label == null) return icon;
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(icon);
        panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        return panel;
    }

    public static Border CardBorder(UIElement child)
    {
        return new Border
        {
            Background = Card,
            BorderBrush = Divider,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 12, 14, 12),
            Child = child
        };
    }

    public static string ListTime(long ts)
    {
        if (ts <= 0) return "";
        DateTime then = DateTimeOffset.FromUnixTimeMilliseconds(ts).LocalDateTime;
        DateTime now = DateTime.Now;
        TimeSpan diff = now - then;
        if (diff.TotalMilliseconds >= 0 && diff.TotalMilliseconds < 60_000) return Lang.T("nyní");
        if (now.Date == then.Date && diff.TotalHours < 6)
        {
            long min = (long)(diff.TotalMinutes);
            if (min < 60) return Lang.T("{0} min", min);
            return then.ToString("HH:mm");
        }
        return then.ToString("dd.MM.yyyy HH:mm");
    }
}
