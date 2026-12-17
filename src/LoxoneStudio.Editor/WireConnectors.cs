using System.Globalization;
using System.Windows;
using System.Windows.Media;
using LoxoneStudio.Core;
using LoxoneStudio.Loxone;
using static LoxoneStudio.Editor.Palette;

namespace LoxoneStudio.Editor;

public partial class MainWindow
{
    private void ConnectorButton(BlueprintCanvas canvas, Wire wire)
    {
        var setting = canvas.ConnectorSetting(wire);
        Heading(Inspector, setting == null ? "Display" : $"Connector  {setting.Number:00}");
        Btn(Inspector, setting == null ? "Use connector" : "Show full wire",
            () => UpdateConnector(canvas, wire, null), Mint, "234038");
        if (setting != null && (setting.FromOffset != null || setting.ToOffset != null))
            Btn(Inspector, "Reset positions", () => UpdateConnector(canvas, wire,
                setting with { FromOffset = null, ToOffset = null }));
        Explain(setting == null ? "Replace the line with two matching tags. The signal stays connected." :
            "Drag either tag to move it. Hover to highlight both ends. Double-click to jump to the other end.");
    }

    private void UpdateConnector(BlueprintCanvas canvas, Wire wire, WireConnector? setting)
    {
        if (canvas == NativeSurface)
        {
            if (Scene == null || !Scene.Wires.Contains(wire)) return;
            doc.Change(() => doc.ToggleConnector(Scene.ConnectorKey(wire), true, setting));
            projected = (original, doc, doc.Revision);
            NativeSurface.SetPageConnectors(doc.Program.PageConnectors);
            UpdateTitle();
            SelectEdge(wire);
        }
        else Edit(() => doc.ToggleConnector(wire, false, setting));
    }
}

internal sealed partial class BlueprintCanvas
{
    private sealed record ConnectorTag(Wire Wire, bool Output, Rect Box, int Number);
    private readonly Dictionary<Wire, WireConnector> connectors = [];
    private readonly List<ConnectorTag> tags = [];
    private ConnectorTag? draggingTag;
    internal Action<Wire, WireConnector>? MoveConnector { get; set; }
    internal WireConnector? ConnectorSetting(Wire wire) => connectors.GetValueOrDefault(wire);
    internal int? ConnectorNumber(Wire wire) => ConnectorSetting(wire)?.Number;
    internal IEnumerable<Rect> ConnectorBoxes(Wire wire) => tags.Where(t => t.Wire == wire).Select(t => t.Box);

    private void BindConnectors(IEnumerable<Wire> wires, WireConnector[]? settings, Func<Wire, Wire> key)
    {
        connectors.Clear();
        if (settings is not { Length: > 0 }) return;
        var lookup = new Dictionary<Wire, WireConnector>();
        foreach (var item in settings) lookup[new(item.From, item.To)] = item;
        foreach (var wire in wires)
            if (lookup.TryGetValue(key(wire), out var setting)) connectors[wire] = setting;
    }

    internal void SetPageConnectors(WireConnector[]? settings)
    {
        BindConnectors(pageWires!, settings, DisplayedScene!.ConnectorKey);
        Rewire();
        InvalidateVisual();
    }

    private bool Free(Rect r, ConnectorTag? ignore = null) =>
        !tags.Any(t => t != ignore && t.Box.IntersectsWith(r)) &&
        !cards.Any(c => Rect.Inflate(c.Box, 8, 3).IntersectsWith(r)) &&
        !Frames.Values.Any(f => FrameHeader(f).IntersectsWith(r));

    private void PlaceConnectors()
    {
        tags.Clear();
        if (connectors.Count == 0) return;
        var ordered = connectors.OrderBy(p => p.Value.Number).ToArray();
        // Reserve explicitly positioned tags before assigning automatic slots.
        foreach (bool manual in new[] { true, false })
        foreach (var (wire, setting) in ordered)
        {
            if (!pins.TryGetValue(wire.From, out var from) || !pins.TryGetValue(wire.To, out var to)) continue;
            Place(from.At, true, setting.FromOffset);
            Place(to.At, false, setting.ToOffset);

            void Place(Point pin, bool output, NodePosition? delta)
            {
                if (manual != (delta != null)) return;
                double width = setting.Number < 100 ? 53 : 64;
                double x = delta?.X ?? ((output ? 1 : -1) * (19 + width / 2));
                var box = new Rect(pin.X + x - width / 2, pin.Y + (delta?.Y ?? 0) - 13, width, 26);
                double y = box.Y;
                for (int step = 1; step <= 64 && !Free(box); step++)
                    box.Y = y + (step + 1) / 2 * (step % 2 == 0 ? 28 : -28);
                tags.Add(new(wire, output, box, setting.Number));
            }
        }
        foreach (var pair in tags.GroupBy(t => t.Wire))
            lines.Add((pair.Key, Stubs(pair)));
    }

    private Geometry Stubs(IEnumerable<ConnectorTag> pair)
    {
        var path = new GeometryGroup();
        foreach (var tag in pair)
        {
            var pin = pins[tag.Output ? tag.Wire.From : tag.Wire.To].At;
            var end = new Point(tag.Output ? tag.Box.Left : tag.Box.Right, tag.Box.Top + tag.Box.Height / 2);
            var (a, b) = tag.Output ? (pin, end) : (end, pin);
            Geometry stub;
            if (b.X >= a.X && b.X - a.X < 44)
            {
                double x = (a.X + b.X) / 2;
                stub = a.Y == b.Y ? new LineGeometry(a, b) :
                    WireRouter.Rounded([a, new(x, a.Y), new(x, b.Y), b]);
            }
            else if (draggingTag != null || moving != null || movingGroup != null) stub = Curve(a, b);
            else
            {
                var area = Rect.Inflate(new Rect(a, b), 120, 140);
                var boxes = cards.Select(c => c.Box).Concat(Frames.Values.Select(FrameHeader))
                    .Concat(tags.Select(t => t.Box)).Where(area.IntersectsWith);
                var router = new WireRouter(boxes, [a, b]);
                stub = router.Route(a, b) is { } route ? WireRouter.Rounded(route) : Curve(a, b);
            }
            path.Children.Add(stub);
        }
        path.Freeze();
        return path;
    }

    internal bool BeginConnectorMove(Point point)
    {
        if (MoveConnector == null) return false;
        draggingTag = tags.LastOrDefault(t => t.Box.Contains(point));
        anchor = point;
        return draggingTag != null;
    }

    internal void DragConnector(Point point)
    {
        if (draggingTag is not { } start) return;
        var delta = point - anchor;
        var box = start.Box;
        if (delta.Length * scale >= 4) box.Offset(Math.Round(delta.X), Math.Round(delta.Y));
        int index = tags.FindIndex(t => t.Wire == start.Wire && t.Output == start.Output);
        if (index < 0 || tags[index].Box == box) return;
        tags[index] = start with { Box = box };
        int line = lines.FindIndex(l => l.Wire == start.Wire);
        lines[line] = (start.Wire, Stubs(tags.Where(t => t.Wire == start.Wire)));
        InvalidateVisual();
    }

    internal void EndConnectorMove(bool cancel)
    {
        if (draggingTag is not { } start) return;
        draggingTag = null;
        ReleaseMouseCapture();
        var tag = tags.FirstOrDefault(t => t.Wire == start.Wire && t.Output == start.Output);
        if (tag == null || tag.Box == start.Box)
        {
            InvalidateVisual();
            return;
        }
        if (cancel || !Free(tag.Box, tag))
        {
            Rewire();
            InvalidateVisual();
            if (!cancel) Hint("Drop the connector in an empty space.");
            return;
        }
        var pin = pins[tag.Output ? tag.Wire.From : tag.Wire.To].At;
        var delta = new NodePosition(tag.Box.Left + tag.Box.Width / 2 - pin.X, tag.Box.Top + tag.Box.Height / 2 - pin.Y);
        var setting = connectors[tag.Wire];
        MoveConnector?.Invoke(tag.Wire, tag.Output ? setting with { FromOffset = delta } : setting with { ToOffset = delta });
    }

    // A golden-angle hue step keeps consecutive pairs distinct without storing colors.
    internal static string PairColor(int number)
    {
        double angle = number * 2.39996323;
        int Channel(double phase) => (int)Math.Round(191 + 56 * Math.Cos(angle - phase));
        return $"{Channel(0):X2}{Channel(Math.Tau / 3):X2}{Channel(2 * Math.Tau / 3):X2}";
    }

    private void DrawConnectors(DrawingContext dc, Wire? active)
    {
        foreach (var tag in tags)
        {
            var r = tag.Box;
            var wire = tag.Wire;
            bool selected = active == wire || hover == wire.From || hover == wire.To;
            string color = PairColor(tag.Number);
            bool invalid = draggingTag is { } drag && drag.Wire == wire && drag.Output == tag.Output && !Free(r, tag);
            var fill = Ink(invalid ? "FF929C" : color);
            var border = new Pen(Ink(selected ? "FFFFFF" : color), selected ? 2.6 : 1) { LineJoin = PenLineJoin.Round };
            var shape = new StreamGeometry();
            using (var ctx = shape.Open())
            {
                ctx.BeginFigure(new(r.Left, r.Top), true, true);
                ctx.LineTo(new(r.Right - 8, r.Top), true, false);
                ctx.LineTo(new(r.Right, r.Top + r.Height / 2), true, false);
                ctx.LineTo(new(r.Right - 8, r.Bottom), true, false);
                ctx.LineTo(new(r.Left, r.Bottom), true, false);
                ctx.LineTo(new(r.Left + 6, r.Top + r.Height / 2), true, false);
            }
            if (selected)
            {
                double halo = 8 / Math.Clamp(scale, .23, 1.3);
                dc.DrawGeometry(null, new Pen(Ink("70" + color), halo) { LineJoin = PenLineJoin.Round }, shape);
            }
            dc.DrawGeometry(fill, border, shape);
            var label = new FormattedText(tag.Number.ToString("00", CultureInfo.InvariantCulture),
                CultureInfo.InvariantCulture, FlowDirection.LeftToRight, bold, 20, Ink("101319"),
                VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(label, new(r.Left + (r.Width - label.Width) / 2 - 1, r.Top + (r.Height - label.Height) / 2));
        }
    }

    internal bool PickConnector(Point point, bool jump)
    {
        if (tags.LastOrDefault(t => t.Box.Contains(point)) is not { } tag) return false;
        if (jump)
        {
            var other = tags.First(t => t.Wire == tag.Wire && t.Output != tag.Output).Box;
            scale = Math.Max(.85, scale);
            Jump(new(other.Left + other.Width / 2, other.Top + other.Height / 2));
        }
        if (PageEditable) PickPageWire?.Invoke(tag.Wire);
        else
        {
            Selection.Clear();
            SelectedTarget = tag.Wire.To;
            Select(null);
        }
        return true;
    }
}
