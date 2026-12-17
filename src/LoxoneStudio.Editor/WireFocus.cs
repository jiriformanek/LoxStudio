using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using LoxoneStudio.Core;
using static LoxoneStudio.Editor.Palette;

namespace LoxoneStudio.Editor;

internal sealed partial class BlueprintCanvas
{
    internal Action<Wire>? PickPageWire { get; set; }
    internal Wire? PageWire { get; set; }
    private Wire? hoveredWire;

    internal Wire? WireAt(Point point)
    {
        if (tags.LastOrDefault(t => t.Box.Contains(point)) is { } tag) return tag.Wire;
        if (cards.Any(c => c.Box.Contains(point))) return null;
        // Use the rendered curve for picking. Resolve crossings from the
        // narrowest stroke outwards, preferring the topmost path at a tie.
        foreach (var width in new[] { 3, 8, 14 })
        {
            var pen = new Pen(Brushes.Black, width / scale);
            for (int i = lines.Count - 1; i >= 0; i--)
            {
                var (wire, geometry) = lines[i];
                var bounds = geometry.Bounds;
                bounds.Inflate(8 / scale, 8 / scale);
                if (bounds.Contains(point) && geometry.StrokeContains(pen, point)) return wire;
            }
        }
        return null;
    }

    private void TraceWire(DrawingContext dc, Wire wire, Geometry geometry, string color)
    {
        double unit = 1 / Math.Clamp(scale, .16, 1.3);
        dc.DrawGeometry(null, new(Ink("ED0A1019"), 10 * unit), geometry);
        dc.DrawGeometry(null, new(Ink("45" + color), 8 * unit), geometry);
        dc.DrawGeometry(null, new(Ink(color), 3.6 * unit), geometry);
        if (connectors.ContainsKey(wire)) return;
        var (center, tangent) = RouteMiddle(wire, geometry);
        var step = tangent * (7 * unit);
        var normal = new Vector(-step.Y, step.X);
        var arrow = new Pen(Ink(color), 3.6 * unit) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.DrawLine(arrow, center - step + normal, center + step);
        dc.DrawLine(arrow, center - step - normal, center + step);
    }

    private void RouteLabel(DrawingContext dc, Wire wire)
    {
        if (ActualWidth < 100 || !pins.ContainsKey(wire.From) || !pins.ContainsKey(wire.To)) return;
        string Endpoint(string path) => cards.First(c => c.Pins.Contains(pins[path])).Name + " · " + pins[path].Label;
        var text = new FormattedText(Endpoint(wire.From) + "     →     " + Endpoint(wire.To),
            CultureInfo.CurrentCulture, FlowDirection.LeftToRight, bold, 14, Ink("FFE4A1"), VisualTreeHelper.GetDpi(this).PixelsPerDip)
            { MaxTextWidth = ActualWidth - 66, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
        var box = new Rect((ActualWidth - text.Width - 28) / 2, ActualHeight - 78, text.Width + 28, 34);
        dc.DrawRoundedRectangle(Ink("FC232834"), new(Ink("A58852"), 1), box, 7, 7);
        dc.DrawText(text, new(box.Left + 14, box.Top + 7));
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        TrackHelp(null);
        hover = null;
        hoveredWire = null;
        InvalidateVisual();
    }
}
