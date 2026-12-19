using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using LoxoneStudio.Core;
using LoxoneStudio.Loxone;

namespace LoxoneStudio.Editor;

internal static class Palette
{
    private static readonly Dictionary<string, SolidColorBrush> cache = [];
    public static SolidColorBrush Ink(string hex)
    {
        if (!cache.TryGetValue(hex, out var brush))
        {
            brush = new((Color)ColorConverter.ConvertFromString("#" + hex));
            brush.Freeze();
            cache.Add(hex, brush);
        }
        return brush;
    }
}

internal sealed partial class BlueprintCanvas : FrameworkElement
{
    private sealed record Pin(string Path, bool Source, Point At, string Label, double LabelWidth);
    private sealed record Card(string Id, Rect Box, string Name, string Type, string Color, Pin[] Pins, string[] Args)
    {
        internal bool AppVisible { get; init; }
    }
    private readonly List<Card> cards = [];
    private readonly Dictionary<string, Pin> pins = [];
    private readonly Dictionary<string, string> signalColors = [];
    private readonly List<(Wire Wire, Geometry Curve)> lines = [];
    private readonly HashSet<string> linked = [];
    private readonly Typeface regular = new("Segoe UI"), bold = new("Segoe UI Semibold"), code = new("Consolas");
    private BlueprintDocument doc = null!;
    private double scale = 1;
    private Vector offset;
    private Point anchor, cursor;
    private Card? moving;
    private Pin? pending;
    private bool panning;
    private string? hover;
    private string? selectionFunction;
    public HashSet<string> Selection { get; } = [];
    public string? Selected { get; set; }
    public string? SelectedTarget { get; set; }
    public Action<string?> Select = _ => { };
    public Action<string> OpenCall = _ => { };
    public Action<Point> Library = _ => { };
    public Action<Action> Commit = _ => { };
    public Action<string> Hint = _ => { };
    public Action<string> ZoomChanged = _ => { };
    public Action<string>? MonitorPin { get; set; }
    public string? MonitoredPin { get; set; }
    internal bool HasPin(string path) => pins.ContainsKey(path);
    public IReadOnlyDictionary<string, LiveValue> Readings { get; set; } = new Dictionary<string, LiveValue>();
    internal Dictionary<string, string> BlockReadings { get; } = [];
    public NodePosition Center => new((ActualWidth / 2 - offset.X) / scale - 110,
        (ActualHeight / 2 - offset.Y) / scale - 65);
    internal (double Scale, Vector Offset) ViewPosition => (scale, offset);
    internal void RestoreView((double Scale, Vector Offset) view)
    {
        scale = view.Scale;
        offset = view.Offset;
        ZoomChanged($"{scale:P0}");
        InvalidateVisual();
    }

    public BlueprintCanvas()
    {
        helpDelay.Tick += (_, _) => ShowHelp();
        IsVisibleChanged += (_, _) => TrackHelp(null);
        Focusable = true;
        ClipToBounds = true;
        SnapsToDevicePixels = false;
    }

    private static IEnumerable<string> Names(IEnumerable<Field> fields) =>
        fields.SelectMany(f => f.Type is FixedArray a
            ? Enumerable.Range(0, a.Length).Select(i => $"{f.Name}[{i}]") : [f.Name]);

    public void Refresh(BlueprintDocument document)
    {
        if (doc != document || selectionFunction != document.Active) Selection.Clear();
        selectionFunction = document.Active;
        Selection.IntersectWith(document.Graph.Nodes.Keys);
        doc = document;
        cards.Clear();
        pins.Clear();
        signalColors.Clear();
        linked.Clear();
        var graph = doc.Graph;
        var receivers = doc.WindowReceivers.ToHashSet();
        var mapping = MappingExpansion.Find(graph, false);
        var mappingInput = MappingExpansion.InputOf(graph);
        functionPins = new FunctionPins(doc);
        functionWires = functionPins.Wires;
        BindConnectors(functionWires, graph.Connectors, w => new(w.From, w.To));
        void Add(string id, string name, string type, string color, IEnumerable<string> left,
            IEnumerable<string> right, NodePosition initial, string[] args)
        {
            bool publishedSource = id == "$published";
            var input = id == "in" ? graph : graph.Nodes.GetValueOrDefault(id)?.Call is { } fn ? doc.Program.Functions.GetValueOrDefault(fn) : null;
            var window = input?.InputGroups?.FirstOrDefault(p => p.Value == "Window").Key;
            // In a single-controller wrapper, line the native pins up with their
            // public inputs. Order the raw pins before grouping button contacts.
            if (graph.Nodes.Count == 1 && graph.Nodes.GetValueOrDefault(id)?.Native != null)
            {
                var order = graph.Inputs.Keys.Select((key, index) => (key, index))
                    .ToDictionary(p => "in." + p.key, p => p.index);
                var inputs = graph.Wires.Where(w => order.ContainsKey(w.From)).ToLookup(w => w.To, w => order[w.From]);
                left = left.OrderBy(key => inputs[id + ".in." + key].DefaultIfEmpty(int.MaxValue).Min());
            }
            var a = functionPins.Visible(id == "out" ? "out." : id + ".in.",
                receivers.Contains(id) ? left.Append(RoomAsset.Window) : left).ToArray();
            if (id == "out" && mapping != null && !functionPins.DirectCollapsed)
                a = [.. a, .. functionPins.Visible(mapping.Value.Key + ".in.", mapping.Value.Expansion.Targets)];
            var b = functionPins.Visible(id == "in" || publishedSource ? "in." : id + ".out.",
                id == "in" && (receivers.Count > 0 || window != null) ? right.Append(RoomAsset.Window) : right).ToArray();
            var pos = graph.Layout?.GetValueOrDefault(id) ?? initial;
            double width = publishedSource ? 255 : id == "in" && mappingInput != null ? 215 : id is "in" or "out" ? 156 : type is "AutoJalousie" or "CentralShade" ? 340 :
                type == "MusicPlayer" ? 280 : 224;
            int rows = Math.Max(1, Math.Max(a.Length, b.Length));
            var box = new Rect(pos.X, pos.Y, width, 59 + 29 * rows + (args.Length > 0 ? 13 + 22 * args.Length : 0));
            var ports = new List<Pin>();
            double rightWidth = type is "AutoJalousie" or "CentralShade" ? 143 :
                b.Any(label => label.Length > 6) ? 96 : 56;
            void Side(string[] names, bool source)
            {
                for (int i = 0; i < names.Length; i++)
                {
                    var path = publishedSource ? "in." + names[i] : id == "out" && mapping != null &&
                        (mapping.Value.Expansion.Targets.Contains(names[i]) || functionPins.Groups.ContainsKey(mapping.Value.Key + ".in." + names[i]))
                        ? mapping.Value.Key + ".in." + names[i] : id + (id is "in" or "out" ? "." : source ? ".out." : ".in.") + names[i];
                    double labelWidth = i >= Math.Min(a.Length, b.Length) ? width - 32 :
                        source ? rightWidth : width - rightWidth - 37;
                    var group = functionPins.Groups.GetValueOrDefault(path);
                    string caption = group?.Port.Label ?? (names[i] == MappingExpansion.Port ? "◇ " + (id == "in" ? mappingInput?.Name : mappingInput?.Type) : names[i] == RoomAsset.Window ? "◇ " + (window ?? "Window") :
                        PortGroups.Display(names[i]));
                    if (publishedSource) caption = "↗ " + (doc.Program.PublishedSignals?.GetValueOrDefault(graph.PublishedInputs![names[i]])?.Name ?? caption);
                    if (functionPins.Fields.ContainsKey(path)) caption = "↳ " + caption.Split('.').Last();
                    var pin = new Pin(path, source, new(source ? box.Right : box.Left, box.Top + 64 + 29 * i), caption, labelWidth);
                    ports.Add(pin);
                    pins[path] = pin;
                    signalColors[path] = RoomAsset.IsWindow(path) || MappingExpansion.IsPort(path) ? "F4CA78" : group != null ? "86C9FF" : FunctionExtraction.Kind(doc.Program, graph, path) switch
                    {
                        SignalKind.Number => "FFB663", SignalKind.Text => "DB9CEF", SignalKind.Execution => "EEF4FF", _ => "51D5BA"
                    };
                }
            }
            Side(a, false);
            Side(b, true);
            cards.Add(new(id, box, name, type, color, ports.ToArray(), args));
        }

        int columns = Math.Clamp(graph.Nodes.Count, 1, 3);
        var ordinaryInputs = graph.Inputs.Keys.Where(k => graph.PublishedInputs?.ContainsKey(k) != true &&
            mapping?.Expansion.SourcePins.Contains(k) != true).ToArray();
        if (mappingInput != null) ordinaryInputs = [.. ordinaryInputs, MappingExpansion.Port];
        Add("in", "Inputs", "IN", "50DFBE", [], ordinaryInputs, new(0, 0), []);
        if (graph.PublishedInputs is { Count: > 0 } defaults)
        {
            var inputPosition = graph.Layout?.GetValueOrDefault("in") ?? new(0, 0);
            Add("$published", "Published signals", "House", "50DFBE", [], defaults.Keys,
                new(inputPosition.X - 99, inputPosition.Y + 90 + 29 * (ordinaryInputs.Length + 1)), []);
        }
        var ordinaryOutputs = graph.Outputs.Keys.Where(k => mapping?.Expansion.Targets.Contains(k) != true).ToArray();
        if (!functionPins.DirectCollapsed || ordinaryOutputs.Length > 0)
            Add("out", mapping != null && !functionPins.DirectCollapsed ? "Mapped targets" : "Outputs",
                mapping != null && !functionPins.DirectCollapsed ? "Expand Mapping · output side" : "OUT", mapping != null ? "F4CA78" : "50DFBE",
                ordinaryOutputs, [], new(215 + 284 * columns, 0), []);
        int n = 0;
        foreach (var (key, node) in graph.Nodes)
        {
            if (functionPins.DirectCollapsed && functionPins.Direct?.Expand == key) continue;
            string type = node.Native ?? node.Call ?? "?";
            var initial = new NodePosition(215 + n % columns * 284, n / columns * 262);
            n++;
            string[] args = node.Args.Select(a => a.Key + "   " + a.Value).ToArray();
            if (node.Native == "AutoJalousie" && args.Length > 4)
                args = [.. args.Take(3), $"+ {args.Length - 3} more in Details"];
            if (Primitive.IsVariable(node.Native))
                args = [$"{node.Scope ?? Scope.Local}   {node.Variable ?? key}", .. args];
            if (node.When is { } guard)
                args = [$"{(guard.Value ? "If" : "Else")}  ${guard.Parameter}", .. args];
            if (node.ExposeConfiguration == true && node.ConfigurationEnabled)
                args = [node.ConfigurationLabel is { Length: > 0 } caption
                    ? "Configuration · " + caption : node.Call != null ? "Forwards configuration" : "Configuration exposed", .. args];
            if (node.Call != null && doc.Program.Functions.TryGetValue(node.Call, out var call))
                Add(key, node.Label ?? key, type, "B99AFF", call.Inputs.Keys.Where(input =>
                    !PublishedInputs.IsDefault(call, input, node.PublishedOverrides) || graph.Wires.Any(w => w.To == key + ".in." + input)),
                    call.Outputs.Keys, initial, args);
            else if (node.Native == MappingExpansion.NativeType)
                Add(key, "Expand Mapping", type, "F4CA78", node.Expansion == null ? [] : [MappingExpansion.Port],
                    node.Expansion?.SourcePins ?? [], initial, node.Expansion == null ? ["Choose mapping type in Details"] : [node.Expansion.Type]);
            else if (node.Native == ArrayReduction.NativeType)
                Add(key, "Any True", "Array reduction", "F4CA78", ArrayReduction.Pins(node), ["Q"], initial,
                    [$"Count · {node.Args.GetValueOrDefault("Count")}"]);
            else if (node.Native != null && Primitive.Names.Contains(node.Native))
            {
                var block = Primitive.Get(type).Block;
                string color = type switch
                {
                    _ when Primitive.IsChoice(type) => "F4CA78",
                    "LightController2" or "CentralShade" or "AutoJalousie" => "FFBE62",
                    "Monoflop" or "OnPulseDelay" or "LongClick" or "MultiClick" => "75AEFF", _ => "C99AFF"
                };
                var nativeInputs = Names(block.Inputs);
                if (functionPins.DirectCollapsed && functionPins.Direct?.Controller == key)
                    nativeInputs = nativeInputs.Where(p => !functionPins.Direct.Inputs.Contains(p)).Prepend(MappingExpansion.Port);
                else if (DirectLightingMapping.Supports(doc.Program, graph, key) && (mapping == null ||
                    !graph.Wires.Any(w => !MappingExpansion.IsPort(w.From) && !MappingExpansion.IsPort(w.To) &&
                        (w.From.StartsWith(mapping.Value.Key + ".out.") || w.To.StartsWith(mapping.Value.Key + ".in.")))))
                    nativeInputs = nativeInputs.Prepend(MappingExpansion.Port);
                Add(key, BlockNames.Title(type, key, node.Label), type, color, nativeInputs, Names(block.Outputs), initial, args);
            }
            else Add(key, key, type, "FF767E", [], [], initial, args);
        }
        foreach (var wire in functionWires) { linked.Add(wire.From); linked.Add(wire.To); }
        Rewire();
        InvalidateVisual();
    }

    internal FunctionPins? functionPins;
    private IReadOnlyList<Wire> functionWires = [];
    private void Rewire()
    {
        TrackHelp(null);
        hoveredWire = null;
        lines.Clear();
        PlaceConnectors();
        var wires = pageWires ?? functionWires;
        if (wires.Count > 0 && (pageWires == null || PageEditable) && moving == null && movingGroup == null)
        {
            RouteWires(wires);
            return;
        }
        foreach (var wire in wires)
            if (!connectors.ContainsKey(wire) && pins.TryGetValue(wire.From, out var from) && pins.TryGetValue(wire.To, out var to))
                lines.Add((wire, Curve(from.At, to.At)));
    }

    private static double Bend(Point a, Point b) => Math.Clamp((b.X - a.X) * .55, 36, 200);

    private (Point Center, Vector Direction) RouteMiddle(Wire wire, Geometry curve)
    {
        var route = PathGeometry.CreateFromGeometry(curve);
        route.GetPointAtFractionLength(.5, out var center, out var tangent);
        return (center, new(tangent.X, tangent.Y));
    }

    private Geometry Curve(Point a, Point b)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(a, false, false);
            double bend = Bend(a, b);
            if (b.X > a.X + 28)
                ctx.BezierTo(new(a.X + bend, a.Y), new(b.X - bend, b.Y), b, true, true);
            else
            {
                double y = Math.Abs(a.Y - b.Y) < 150 ? Math.Max(a.Y, b.Y) + 128 : (a.Y + b.Y) / 2;
                // Find a clear horizontal lane for a feedback wire.
                double middle = y;
                for (int step = 0; step < 32; step++)
                {
                    y = middle + (step % 2 == 0 ? 1 : -1) * ((step + 1) / 2) * 16;
                    if (!cards.Any(c => c.Box.Right >= b.X - 20 && c.Box.Left <= a.X + 20 &&
                        y > c.Box.Top - 26 && y < c.Box.Bottom + 26)) break;
                }
                ctx.BezierTo(new(a.X + 85, a.Y), new(a.X + 85, y), new(a.X, y), true, true);
                ctx.LineTo(new(b.X, y), true, true);
                ctx.BezierTo(new(b.X - 85, y), new(b.X - 85, b.Y), b, true, true);
            }
        }
        g.Freeze();
        return g;
    }

    public void Fit()
    {
        if (cards.Count == 0 && Frames.Count == 0 || ActualWidth < 1 || ActualHeight < 1) return;
        var bounds = cards.Select(c => c.Box).Concat(lines.Select(l => l.Curve.Bounds)).Concat(Frames.Values).Aggregate(Rect.Union);
        foreach (var tag in tags) bounds.Union(tag.Box);
        scale = Math.Clamp(Math.Min((ActualWidth - 68) / bounds.Width, (ActualHeight - 100) / bounds.Height), .025, 1.22);
        offset = new((ActualWidth - bounds.Width * scale) / 2 - bounds.Left * scale,
            (ActualHeight - bounds.Height * scale) / 2 - bounds.Top * scale);
        UpdatedView();
    }

    public void Zoom(double factor, Point? at = null)
    {
        var p = at ?? new Point(ActualWidth / 2, ActualHeight / 2);
        var before = World(p);
        scale = Math.Clamp(scale * factor, .025, 2.5);
        offset = p - new Point(before.X * scale, before.Y * scale);
        UpdatedView();
    }

    private void UpdatedView()
    {
        TrackHelp(null);
        ZoomChanged($"{scale:P0}");
        InvalidateVisual();
    }

    private Point World(Point p) => new((p.X - offset.X) / scale, (p.Y - offset.Y) / scale);
    private Pin? HitPin(Point p) => pins.Values.FirstOrDefault(pin => (pin.At - p).Length < 12 / Math.Min(1, scale));

    protected override void OnRender(DrawingContext dc)
    {
        Brush Ink(string hex) => Palette.Ink(hex);
        dc.DrawRectangle(Ink("101319"), null, new Rect(RenderSize));
        double spacing = 24 * scale;
        while (spacing < 14) spacing *= 2;
        for (double y = offset.Y % spacing; y < ActualHeight; y += spacing)
            for (double x = offset.X % spacing; x < ActualWidth; x += spacing)
                dc.DrawEllipse(Ink("313743"), null, new(x, y), 1, 1);

        dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, offset.X, offset.Y));
        void Text(string value, double x, double y, string color, double size, Typeface face,
            double width, bool right = false)
        {
            var text = new FormattedText(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                face, size, Ink(color), VisualTreeHelper.GetDpi(this).PixelsPerDip)
                { MaxTextWidth = width, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis,
                  TextAlignment = right ? TextAlignment.Right : TextAlignment.Left };
            dc.DrawText(text, new(x, y));
        }
        DrawSections(dc);
        DrawGroups(dc);
        string Signal(string path) => signalColors[path];
        var activeWire = draggingTag?.Wire ?? hoveredWire ?? (hover == null ? PageWire ??
            (SelectedTarget == null ? null : lines.FirstOrDefault(l => l.Wire.To == SelectedTarget).Wire) : null);
        var emphasis = new Dictionary<string, string>();
        var lit = new List<(Wire Wire, Geometry Path, string Color)>();
        bool tracing = activeWire != null || hover != null || Selected != null;
        foreach (var (wire, path) in lines)
        {
            if (MonitorPin != null && activeWire != wire && hover != wire.From && hover != wire.To)
            {
                bool active = Readings.TryGetValue(wire.From, out var value) && value.Active;
                bool selectedWire = MonitoredPin == wire.From || MonitoredPin == wire.To;
                if (selectedWire) dc.DrawGeometry(null, new(Ink("FFCE78"), 7), path);
                dc.DrawGeometry(null, new(Ink(active ? "5CE8B2" : value.Number.HasValue ? "7193BA" : "465366"),
                    active ? 4 : 2.5), path);
                continue;
            }
            bool hot = activeWire == wire || hover == wire.From || hover == wire.To;
            bool focus = activeWire == null && hover == null && Selected != null &&
                (wire.From.StartsWith(Selected + ".", StringComparison.Ordinal) || wire.To.StartsWith(Selected + ".", StringComparison.Ordinal));
            if (hot || focus)
            {
                string color = hot && ConnectorNumber(wire) is int pair ? PairColor(pair) :
                    hot || RoomAsset.IsWindow(wire.From) || MappingExpansion.IsPort(wire.From) ? "FFDA79" :
                    wire.From.StartsWith(Selected + ".", StringComparison.Ordinal) ? "70F3CC" : "9AC3FF";
                lit.Add((wire, path, color));
                emphasis[wire.From] = emphasis[wire.To] = color;
                continue;
            }
            dc.DrawGeometry(null, new(Ink("101319"), 7), path);
            dc.DrawGeometry(null, new(Ink(ConnectorNumber(wire) is int number ? PairColor(number) : tracing ? "394656" : Signal(wire.From)), 2.6), path);
        }
        foreach (var (wire, path, color) in lit) TraceWire(dc, wire, path, color);
        foreach (var card in cards)
        {
            var r = card.Box;
            double x = r.X, y = r.Y, w = r.Width;
            if (x + w < -offset.X / scale || x > (ActualWidth - offset.X) / scale ||
                r.Bottom < -offset.Y / scale || y > (ActualHeight - offset.Y) / scale) continue;
            bool selected = Selection.Count > 0 ? Selection.Contains(card.Id) : card.Id == Selected;
            dc.DrawRoundedRectangle(Ink("8207080D"), null, new Rect(x + 2, y + 6, w, r.Height), 10, 10);
            dc.DrawRoundedRectangle(Ink("202630"), null, r, 9, 9);
            dc.DrawRoundedRectangle(Ink("22" + card.Color), null, new Rect(x, y, w, 44), 9, 9);
            dc.DrawRoundedRectangle(null, new(Ink(selected ? "69F3CF" : "4A5363"), selected ? 2.6 : 1.2), r, 9, 9);
            dc.DrawRoundedRectangle(Ink(card.Color), null, new Rect(x + 12, y + 12, 4, 20), 2, 2);
            double headerWidth = w - (card.AppVisible ? 62 : 35);
            if (card.AppVisible) AppEye.Draw(dc, r.Right - 29, y + 13);
            if (card.Type is "IN" or "OUT")
                Text(card.Name, x + 26, y + 10, card.Color, 17, bold, headerWidth);
            else
            {
                Text(card.Name, x + 25, y + 2, "F8FAFF", 16, bold, headerWidth);
                if (MonitorPin != null && BlockReadings.TryGetValue(card.Id, out var summary))
                    Text(summary, x + 25, y + 22, "84F1D1", 13, bold, w - 35);
                else Text(BlockNames.Display(card.Type), x + 25, y + 22, card.Color, 13, regular, w - 35);
            }
            foreach (var pin in card.Pins)
            {
                bool hot = hover == pin.Path || pending == pin;
                if (MonitorPin != null)
                {
                    Readings.TryGetValue(pin.Path, out var reading);
                    string color = reading.Active ? "5CE8B2" : reading == default ? "8795AA" : "A6C9FA";
                    bool marked = MonitoredPin == pin.Path;
                    double widthLive = pin.LabelWidth;
                    double left = pin.Source ? r.Right - 16 - widthLive : x + 16;
                    dc.DrawEllipse(Ink(color), new(Ink(marked ? "FFCE78" : hot ? "FFFFFF" : "171C25"),
                        marked ? 3 : 1.5), pin.At, 7, 7);
                    Text(pin.Label, left, pin.At.Y - 16, "E5EAF3", 12, regular, widthLive, pin.Source);
                    Text(reading.Display, left, pin.At.Y - 2, color, 13, bold, widthLive, pin.Source);
                    continue;
                }
                bool published = DisplayedScene?.Ports.GetValueOrDefault(pin.Path)?.Publication != null;
                string? mark = emphasis.GetValueOrDefault(pin.Path);
                if (mark != null)
                {
                    double radius = Math.Clamp(6 / scale, 8, 15);
                    dc.DrawEllipse(Ink(mark), new(Ink("101319"), 2), pin.At, radius, radius);
                }
                else dc.DrawEllipse(Ink(hot || published || linked.Contains(pin.Path) ? Signal(pin.Path) : "19202B"),
                    new(Ink(hot ? "FFFFFF" : Signal(pin.Path)), 2), pin.At, hot ? 8 : 6, hot ? 8 : 6);
                double width = pin.LabelWidth;
                Text(pin.Label, pin.Source ? r.Right - 16 - width : x + 16, pin.At.Y - 10,
                    mark ?? (published ? Signal(pin.Path) : "E5EAF3"), 15, mark == null && !published ? regular : bold, width, pin.Source);
            }
            if (card.Pins.Length == 0) Text(InspectNative == null ? "Add pins  +" : "No connections",
                x + 16, y + 54, "9FACBC", 14, regular, w - 32);
            double line = r.Bottom - 22 * card.Args.Length - 12;
            if (card.Args.Length > 0) dc.DrawLine(new(Ink("3B424F"), 1), new(x, line), new(r.Right, line));
            foreach (string arg in card.Args)
            {
                Text(arg, x + 14, line + 6, "B4C7E4", 14, code, w - 25);
                line += 22;
            }
        }
        DrawConnectors(dc, activeWire);
        DrawSelectionBox(dc);
        if (pending != null)
            dc.DrawGeometry(null, new(Ink("ABFFEB"), 3), pending.Source ? Curve(pending.At, cursor) : Curve(cursor, pending.At));
        dc.Pop();
        DrawMap(dc);
        if (activeWire != null) RouteLabel(dc, activeWire);
        DrawHelp(dc);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e) => Zoom(e.Delta > 0 ? 1.13 : 1 / 1.13, e.GetPosition(this));

    public void Cancel()
    {
        EndConnectorMove(true);
        if (movingGroup != null) MoveGroup(default);
        movingGroup = null;
        beforeBox = null;
        selectionBox = Rect.Empty;
        Selection.Clear();
        pending = null;
        panning = false;
        moving = null;
        ReleaseMouseCapture();
        Cursor = Cursors.Arrow;
        if (InspectNative == null) Refresh(doc);
        else InvalidateVisual();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (beforeBox != null || draggingTag != null || moving != null || panning || pending != null || movingGroup != null) Cancel();
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        TrackHelp(null);
        Focus();
        var p = e.GetPosition(this);
        if (IsMouseCaptured) return;
        anchor = World(p);
        if (e.ChangedButton == MouseButton.Middle ||
            e.ChangedButton == MouseButton.Left && Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
        {
            panning = CaptureMouse();
            if (panning) Cursor = Cursors.Hand;
            return;
        }
        if (NavigateMap(p)) return;
        bool additive = (Keyboard.Modifiers & (ModifierKeys.Shift | ModifierKeys.Control)) != 0;
        if (e.ChangedButton == MouseButton.Left && PickConnector(anchor, e.ClickCount == 2))
        {
            if (e.ClickCount == 1 && BeginConnectorMove(anchor))
            {
                if (!CaptureMouse()) EndConnectorMove(true);
                else Cursor = Cursors.SizeAll;
            }
            return;
        }
        var pin = tags.Any(t => t.Box.Contains(anchor)) ? null : HitPin(anchor);
        if (e.ChangedButton == MouseButton.Left && Frames.Count > 0 && pin == null &&
            Frames.FirstOrDefault(p => FrameHeader(p.Value).Contains(anchor)).Key is { } section)
        {
            ZoomSection?.Invoke(section);
            return;
        }
        if (MonitorPin != null && pin != null && e.ChangedButton == MouseButton.Left &&
            InspectNative != null && !PageEditable)
        {
            MonitorPin(pin.Path);
            return;
        }
        if (InspectNative != null)
        {
            var hit = cards.LastOrDefault(c => c.Box.Contains(anchor) || pin != null && c.Pins.Contains(pin));
            if (PageEditable)
            {
                if (e.ChangedButton == MouseButton.Left && pin == null && e.ClickCount == 1 &&
                    SelectBlocks(anchor, hit, additive)) return;
                if (e.ChangedButton == MouseButton.Left && hit == null && WireAt(anchor) is { } connection)
                {
                    PickPageWire?.Invoke(connection);
                    return;
                }
                if (e.ChangedButton == MouseButton.Right && pin is { Source: false })
                { WirePage?.Invoke(null, pin.Path); return; }
                if (e.ChangedButton == MouseButton.Right && pin is { Source: true } && PublishPort != null)
                { PublishPort(pin.Path); return; }
                if (e.ChangedButton == MouseButton.Right) { Library(p); return; }
                if (e.ChangedButton == MouseButton.Left && pin != null)
                {
                    pending = pin;
                    cursor = pin.At;
                    CaptureMouse();
                    return;
                }
                if (e.ChangedButton == MouseButton.Left && hit != null)
                {
                    if (e.ClickCount == 2) { OpenCall(hit.Id); return; }
                    InspectNative(hit.Id);
                    moving = cards.FirstOrDefault(c => c.Id == hit.Id);
                    if (moving != null) CaptureMouse();
                    return;
                }
            }
            if (e.ChangedButton == MouseButton.Left) InspectNative(hit?.Id);
            if (hit == null || e.ChangedButton != MouseButton.Left)
            {
                panning = true;
                Cursor = Cursors.Hand;
                CaptureMouse();
            }
            return;
        }
        var card = cards.LastOrDefault(c => c.Box.Contains(anchor));
        if (pin != null && functionPins?.Direct is { } direct && (pin.Path == direct.Port || pin.Path == direct.DetailPort) &&
            (e.ChangedButton == MouseButton.Right || e.ChangedButton == MouseButton.Left && e.ClickCount == 2))
        {
            Commit(() => doc.ToggleDirectMapping(direct.Port));
            return;
        }
        if (pin != null && functionPins?.Groups.ContainsKey(pin.Path) == true &&
            (e.ChangedButton == MouseButton.Right || e.ChangedButton == MouseButton.Left && e.ClickCount == 2))
        {
            Commit(() => doc.ToggleSplit(pin.Path));
            return;
        }
        if (card == null && pin == null && e.ChangedButton == MouseButton.Left && SelectGroup(anchor)) return;
        if (e.ChangedButton == MouseButton.Left && pin == null && e.ClickCount == 1 &&
            SelectBlocks(anchor, card, additive)) return;
        if (e.ChangedButton == MouseButton.Right)
        {
            if (pin != null && !pin.Source) Commit(() => doc.Disconnect(pin.Path));
            else Library(p);
            return;
        }
        if (e.ChangedButton == MouseButton.Left)
        {
            if (pin != null)
            {
                pending = pin;
                cursor = pin.At;
                CaptureMouse();
                return;
            }
            Selection.Clear();
            SelectedTarget = null;
            if (card != null)
            {
                if (e.ClickCount == 2 && doc.Graph.Nodes.GetValueOrDefault(card.Id)?.Call is string function)
                { OpenCall(function); return; }
                moving = card;
                Select(card.Id);
                CaptureMouse();
                return;
            }
            SelectedTarget = WireAt(anchor)?.To;
            Select(null);
            if (SelectedTarget != null) return;
        }
        panning = true;
        Cursor = Cursors.Hand;
        CaptureMouse();
    }

    public NodePosition At(Point p)
    {
        var pos = World(p);
        return new(pos.X, pos.Y);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        cursor = World(p);
        if (beforeBox != null) { UpdateBox(cursor); return; }
        if (draggingTag != null) { DragConnector(cursor); return; }
        if (movingGroup != null)
        {
            MoveGroup(cursor - anchor);
            return;
        }
        if (panning)
        {
            offset = p - new Point(anchor.X * scale, anchor.Y * scale);
            InvalidateVisual();
            return;
        }
        if (moving != null)
        {
            var delta = cursor - anchor;
            delta = new(Math.Round(delta.X / 8) * 8, Math.Round(delta.Y / 8) * 8);
            var box = moving.Box;
            box.Offset(delta);
            var moved = moving.Pins.Select(pin => pin with { At = pin.At + delta }).ToArray();
            foreach (var pin in moved) pins[pin.Path] = pin;
            int index = cards.FindIndex(c => c.Id == moving.Id);
            if (index < 0) { Cancel(); return; }
            cards[index] = moving with { Box = box, Pins = moved };
            Rewire();
            InvalidateVisual();
            return;
        }
        HoverAt(cursor);
    }

    internal void HoverAt(Point point)
    {
        var tag = tags.LastOrDefault(t => t.Box.Contains(point));
        var over = tag != null ? null : HitPin(point);
        TrackHelp(pending != null || tag != null ? null : over ??
            cards.LastOrDefault(c => c.Box.Contains(point))?.Pins.FirstOrDefault(p =>
                Math.Abs(point.Y - p.At.Y) <= 12 && Math.Abs(point.X - p.At.X) <= p.LabelWidth + 16));
        var onWire = over == null && pending == null ? tag?.Wire ?? WireAt(point) : null;
        if (hover != over?.Path || pending != null || hoveredWire != onWire)
        {
            hoveredWire = onWire;
            hover = over?.Path;
            Cursor = tag != null ? Cursors.SizeAll : over != null ? Cursors.Cross :
                onWire != null ? Cursors.Hand : Cursors.Arrow;
            InvalidateVisual();
        }
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (!IsMouseCaptured) return;
        if (beforeBox != null)
        {
            if (e.ChangedButton != MouseButton.Left) return;
            UpdateBox(World(e.GetPosition(this)));
            FinishBox();
            ReleaseMouseCapture();
            Cursor = Cursors.Arrow;
            return;
        }
        if (draggingTag != null)
        {
            if (e.ChangedButton != MouseButton.Left) return;
            DragConnector(World(e.GetPosition(this)));
            EndConnectorMove(false);
            Cursor = Cursors.Hand;
            return;
        }
        if (movingGroup != null)
        {
            if (e.ChangedButton != MouseButton.Left) return;
            MoveGroup(World(e.GetPosition(this)) - anchor);
            FinishGroupDrag();
            return;
        }
        var start = pending;
        var drag = moving;
        moving = null;
        pending = null;
        panning = false;
        ReleaseMouseCapture();
        Cursor = Cursors.Arrow;
        if (start != null)
        {
            var end = HitPin(World(e.GetPosition(this)));
            if (MonitorPin != null && end == start) MonitorPin(start.Path);
            else if (end != null && end.Source != start.Source)
            {
                string from = start.Source ? start.Path : end.Path, to = start.Source ? end.Path : start.Path;
                if (PageEditable) WirePage?.Invoke(from, to);
                else Commit(() => doc.Wire(from, to));
            }
            else Hint("Drag between an output and an input. Right-click an input to disconnect.");
        }
        if (drag != null)
        {
            Rewire();
            if (cards.FirstOrDefault(c => c.Id == drag.Id) is not { } found) return;
            var box = found.Box;
            if (box != drag.Box)
            {
                if (PageEditable) MovePage?.Invoke(drag.Id, new(box.X, box.Y));
                else Commit(() => doc.Move(drag.Id, new(box.X, box.Y)));
            }
        }
        InvalidateVisual();
    }
}
