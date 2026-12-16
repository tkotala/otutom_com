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
            FontSize = 14,
            Padding = new Thickness(12, 6, 12, 6),
            Margin = new Thickness(0, 0, 6, 0),
            Cursor = Cursors.Hand,
            Background = primary ? Green : Card,
            Foreground = primary ? Brushes.White : foreground ?? Text,
            BorderBrush = primary ? Green : Divider,
            BorderThickness = new Thickness(1),
            MinHeight = 32
        };
        return b;
    }

    public static Button ToolButton(string text, string tooltip, Action action)
    {
        var b = new Button
        {
            Content = text,
            ToolTip = tooltip,
            FontSize = 15,
            MinWidth = 36,
            Height = 34,
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(0, 0, 4, 0),
            Cursor = Cursors.Hand,
            Background = Brushes.Transparent,
            Foreground = Text,
            BorderThickness = new Thickness(0)
        };
        System.Windows.Automation.AutomationProperties.SetName(b, tooltip);
        b.Click += (_, _) => action();
        return b;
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
        if (diff.TotalMilliseconds >= 0 && diff.TotalMilliseconds < 60_000) return "nyní";
        if (now.Date == then.Date && diff.TotalHours < 6)
        {
            long min = (long)(diff.TotalMinutes);
            if (min < 60) return min + " min";
            return then.ToString("HH:mm");
        }
        return then.ToString("dd.MM.yyyy HH:mm");
    }
}
