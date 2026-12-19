using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using static LoxoneStudio.Editor.Palette;

namespace LoxoneStudio.Editor;

internal static class SectionIcons
{
    // One vector drawing for the room list, section toolbar and zoomable frames.
    private static readonly Dictionary<string, (string Color, string Path)> shapes = new()
    {
        ["Lights"] = ("FFD680", "M9 17 C9 14 5 13 5 9 A7 7 0 1 1 19 9 C19 13 15 14 15 17 Z M10 20 H14 M11 22 H13 M12 17 V12 M10 10 L12 12 14 10"),
        ["Shades"] = ("92BEFF", "M2 3 H22 V6 H2 Z M4 10 H17 M4 14 H17 M4 18 H17 M20 6 V17 M20 17 L18.5 20 H21.5 Z"),
        ["Heat"] = ("FF9F86", "M6 21 C0 15 12 12 6 5 M12 19 C6 13 18 10 12 3 M18 21 C12 15 24 12 18 5"),
        ["Audio"] = ("70E4C5", "M3 9 H7 L12 5 V19 L7 15 H3 Z M16 9 Q19 12 16 15 M19 6 Q25 12 19 18"),
        ["Others"] = ("BFA7EF", "M3 4 H10 V11 H3 Z M14 13 H21 V20 H14 Z M3 15 H9 V21 H3 Z M17 2 L22 7 17 12 12 7 Z"),
        ["All sections"] = ("CAD9ED", "M3 3 H10 V10 H3 Z M14 3 H21 V10 H14 Z M3 14 H10 V21 H3 Z M14 14 H21 V21 H14 Z"),
        [""] = ("A9BDDB", "M2 6 H10 L12 9 H22 V20 H2 Z")
    };
    private static readonly Dictionary<string, DrawingImage> images = [];
    private static string Key(string label) => label == "Heating" ? "Heat" : label;
    internal static string Color(string label) => shapes.GetValueOrDefault(Key(label), shapes[""]).Color;

    internal static DrawingImage Icon(string label)
    {
        label = Key(label);
        if (!shapes.ContainsKey(label)) label = "";
        if (images.TryGetValue(label, out var image)) return image;
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open())
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 24, 24));
            var pen = new Pen(Ink(Color(label)), 2) { StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            dc.DrawGeometry(null, pen, Geometry.Parse(shapes[label].Path));
        }
        image = new DrawingImage(drawing);
        image.Freeze();
        return images[label] = image;
    }

    internal static void Decorate(Button button, string name, double indent = 0)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new Image { Width = 17, Height = 17, Source = Icon(name), Margin = new(indent, 0, 6, 0) });
        row.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
        button.Content = row;
        System.Windows.Automation.AutomationProperties.SetName(button, name);
    }
}
