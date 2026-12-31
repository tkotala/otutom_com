namespace NotesOtuTom.App.Views.Plugins;

/// <summary>Ikony sekcí doplňků v menu (Material Symbols Outlined, Apache 2.0), stejné jako na Androidu.</summary>
internal static class PluginIcons
{
    private static readonly Dictionary<string, string> Paths = new()
    {
        ["kniha"] = "M560-564v-68q33-14 67.5-21t72.5-7q26 0 51 4t49 10v64q-24-9-48.5-13.5T700-600q-38 0-73 9.5T560-564Zm0 220v-68q33-14 67.5-21t72.5-7q26 0 51 4t49 10v64q-24-9-48.5-13.5T700-380q-38 0-73 9t-67 27Zm0-110v-68q33-14 67.5-21t72.5-7q26 0 51 4t49 10v64q-24-9-48.5-13.5T700-490q-38 0-73 9.5T560-454ZM260-320q47 0 91.5 10.5T440-278v-394q-41-24-87-36t-93-12q-36 0-71.5 7T120-692v396q35-12 69.5-18t70.5-6Zm260 42q44-21 88.5-31.5T700-320q36 0 70.5 6t69.5 18v-396q-33-14-68.5-21t-71.5-7q-47 0-93 12t-87 36v394Zm-40 118q-48-38-104-59t-116-21q-42 0-82.5 11T100-198q-21 11-40.5-1T40-234v-482q0-11 5.5-21T62-752q46-24 96-36t102-12q58 0 113.5 15T480-740q51-30 106.5-45T700-800q52 0 102 12t96 36q11 5 16.5 15t5.5 21v482q0 23-19.5 35t-40.5 1q-37-20-77.5-31T700-240q-60 0-116 21t-104 59ZM280-494Z",
        ["usmev"] = "M80-480A400 400 0 1 0 880-480A400 400 0 1 0 80-480ZM150-480A330 330 0 1 0 810-480A330 330 0 1 0 150-480ZM315-570A45 75 0 1 0 405-570A45 75 0 1 0 315-570ZM555-570A45 75 0 1 0 645-570A45 75 0 1 0 555-570ZM290-440H670A190 190 0 0 1 290-440Z",
        ["ruce"] = "M620-320v-109l-45-81q-7 5-11 13t-4 17v229L663-80h-93l-90-148v-252q0-31 15-57t41-43l-56-99q-20-38-17.5-80.5T495-832l68-68 276 324 41 496h-80l-39-464-203-238-6 6q-10 10-11.5 23t4.5 25l155 278v130h-80Zm-360 0v-130l155-278q6-12 4.5-25T408-776l-6-6-203 238-39 464H80l41-496 276-324 68 68q30 30 32.5 72.5T480-679l-56 99q26 17 41 43t15 57v252L390-80h-93l103-171v-229q0-9-4-17t-11-13l-45 81v109h-80Z",
        ["kalendar"] = "M200-80q-33 0-56.5-23.5T120-160v-560q0-33 23.5-56.5T200-800h40v-80h80v80h320v-80h80v80h40q33 0 56.5 23.5T840-720v560q0 33-23.5 56.5T760-80H200Zm0-80h560v-400H200v400Zm0-480h560v-80H200v80Zm0 0v-80 80Zm280 240q-17 0-28.5-11.5T440-440q0-17 11.5-28.5T480-480q17 0 28.5 11.5T520-440q0 17-11.5 28.5T480-400Zm-188.5-11.5Q280-423 280-440t11.5-28.5Q303-480 320-480t28.5 11.5Q360-457 360-440t-11.5 28.5Q337-400 320-400t-28.5-11.5ZM640-400q-17 0-28.5-11.5T600-440q0-17 11.5-28.5T640-480q17 0 28.5 11.5T680-440q0 17-11.5 28.5T640-400ZM480-240q-17 0-28.5-11.5T440-280q0-17 11.5-28.5T480-320q17 0 28.5 11.5T520-280q0 17-11.5 28.5T480-240Zm-188.5-11.5Q280-263 280-280t11.5-28.5Q303-320 320-320t28.5 11.5Q360-297 360-280t-11.5 28.5Q337-240 320-240t-28.5-11.5ZM640-240q-17 0-28.5-11.5T600-280q0-17 11.5-28.5T640-320q17 0 28.5 11.5T680-280q0 17-11.5 28.5T640-240Z",
        ["film"] = "m160-800 80 160h120l-80-160h80l80 160h120l-80-160h80l80 160h120l-80-160h120q33 0 56.5 23.5T880-720v480q0 33-23.5 56.5T800-160H160q-33 0-56.5-23.5T80-240v-480q0-33 23.5-56.5T160-800Zm0 240v320h640v-320H160Zm0 0v320-320Z",
    };

    /// <summary>Ikona sekce: vlastní SVG z balíčku (sekce.svg, od 0.9.27), jinak vestavěná podle sekce.ikona.</summary>
    public static System.Windows.FrameworkElement? Get(NotesOtuTom.Core.Plugins.PluginPackage p, System.Windows.Media.Brush brush)
    {
        if (p.SectionSvg is not { } svg) return Get(p.SectionIcon, brush);
        try
        {
            // F0/F1 = pravidlo výplně v zápisu WPF (výchozí je tam EvenOdd, v SVG nonzero).
            var group = new System.Windows.Media.GeometryGroup { FillRule = svg.EvenOdd ? System.Windows.Media.FillRule.EvenOdd : System.Windows.Media.FillRule.Nonzero };
            foreach (string d in svg.Paths) group.Children.Add(System.Windows.Media.Geometry.Parse((svg.EvenOdd ? "F0 " : "F1 ") + d));
            // Nekonečné souřadnice (1e999) projdou čtením, ale rozbily by rozvržení okna.
            System.Windows.Rect r = group.Bounds;
            if (!double.IsFinite(r.X + r.Y + r.Width + r.Height)) return Get(p.SectionIcon, brush);
            var path = new System.Windows.Shapes.Path { Data = group, Fill = brush, RenderTransform = new System.Windows.Media.TranslateTransform(-svg.X, -svg.Y) };
            var canvas = new System.Windows.Controls.Canvas { Width = svg.Width, Height = svg.Height, Children = { path } };
            return new System.Windows.Controls.Viewbox { Width = 20, Height = 20, Child = canvas };
        }
        catch (Exception e) when (e is FormatException or InvalidOperationException)
        {
            return Get(p.SectionIcon, brush);
        }
    }

    /// <summary>Ikona 20×20 v barvě textu; null = doplněk vlastní ikonu nemá nebo ji tato verze nezná.</summary>
    public static System.Windows.FrameworkElement? Get(string? name, System.Windows.Media.Brush brush)
    {
        if (name == null || !Paths.TryGetValue(name, out string? d)) return null;
        var path = new System.Windows.Shapes.Path { Data = System.Windows.Media.Geometry.Parse(d), Fill = brush, RenderTransform = new System.Windows.Media.TranslateTransform(0, 960) };
        var canvas = new System.Windows.Controls.Canvas { Width = 960, Height = 960, Children = { path } };
        return new System.Windows.Controls.Viewbox { Width = 20, Height = 20, Child = canvas };
    }
}
