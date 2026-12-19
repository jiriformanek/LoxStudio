using System.Windows;
using System.Windows.Media;
using static LoxoneStudio.Editor.Palette;

namespace LoxoneStudio.Editor;

internal static class AppEye
{
    private static readonly Geometry outline = Geometry.Parse("M1 8 Q9 -1 17 8 Q9 17 1 8 Z");
    internal static void Draw(DrawingContext dc, double x, double y)
    {
        dc.PushTransform(new TranslateTransform(x, y));
        var pen = new Pen(Ink("A8F0D8"), 1.6) { LineJoin = PenLineJoin.Round };
        dc.DrawGeometry(null, pen, outline);
        dc.DrawEllipse(Ink("A8F0D8"), null, new Point(9, 8), 2.5, 2.5);
        dc.Pop();
    }
}
