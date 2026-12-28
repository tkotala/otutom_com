using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NotesOtuTom.Core.Tasks;

namespace NotesOtuTom.App.Views.Tasks;

/// <summary>Ikony a texty společné obrazovkám úkolů.</summary>
internal static class TaskUi
{
    public const string Alarm = "M22,5.72l-4.6,-3.86 -1.29,1.53 4.6,3.86L22,5.72zM7.88,3.39L6.6,1.86 2,5.71l1.29,1.53 4.59,-3.85zM12.5,8L11,8v6l4.75,2.85 0.75,-1.23 -4,-2.37L12.5,8z"
        + "M12,4c-4.97,0 -9,4.03 -9,9s4.02,9 9,9c4.97,0 9,-4.03 9,-9s-4.03,-9 -9,-9zM12,20c-3.87,0 -7,-3.13 -7,-7s3.13,-7 7,-7 7,3.13 7,7 -3.13,7 -7,7z";
    public const string Unfold = "M12,5.83L15.17,9l1.41,-1.41L12,3 7.41,7.59 8.83,9 12,5.83zM12,18.17L8.83,15l-1.41,1.41L12,21l4.59,-4.59L15.17,15 12,18.17z";
    public const string Check = "\uE73E", Calendar = "\uE787", Trash = "\uE74D", Add = "\uE710", Edit = "\uE70F", Folder = "\uE8B7", More = "\uE712", Close = "\uE711",
        Up = "\uE74A", Down = "\uE74B", Left = "\uE72B", Right = "\uE72A", Nav = "\uE9D5", Expand = "\uE70D";

    private static string[] DayNames => new[] { Lang.T("ne"), Lang.T("po"), Lang.T("út"), Lang.T("st"), Lang.T("čt"), Lang.T("pá"), Lang.T("so") };

    /// <summary>„čt 17. 12. 19:39 .+1w“; rok jen u jiného než letošního.</summary>
    public static string Format(TaskTime t) => Day(t.Date) + t.ToString()[10..];

    public static string Day(DateOnly d) => $"{DayNames[(int)d.DayOfWeek]} {d.Day}. {d.Month}." + (d.Year == DateTime.Today.Year ? "" : " " + d.Year);

    public static TextBlock Label(string text, double size, string brush, bool bold = false) => new()
    {
        Text = text, FontSize = size, Foreground = UiHelpers.Brush(brush), FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
    };

    /// <summary>Znak písma ikon, nebo tvar (víc znaků).</summary>
    public static FrameworkElement Icon(string glyph, double size, Brush brush) => glyph.Length > 1
        ? new System.Windows.Shapes.Path { Data = Geometry.Parse(glyph), Fill = brush, Width = size, Height = size, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center }
        : new TextBlock { Text = glyph, FontFamily = UiHelpers.IconFont, FontSize = size, Foreground = brush, VerticalAlignment = VerticalAlignment.Center };

    public static Button IconButton(string glyph, string tip, Action run, string brush = "TextBrush")
    {
        var b = new Button
        {
            Style = (Style)Application.Current.FindResource("IconButton"), Content = Icon(glyph, 17, UiHelpers.Brush(brush)), MinWidth = 38, MinHeight = 38,
            VerticalAlignment = VerticalAlignment.Top
        };
        UiHelpers.A11y(b, tip);
        b.Click += (_, e) =>
        {
            e.Handled = true;
            run();
        };
        return b;
    }
}
