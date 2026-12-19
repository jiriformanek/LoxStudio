using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using LoxoneStudio.Loxone;
using static LoxoneStudio.Editor.Palette;

namespace LoxoneStudio.Editor;

// Coordinates are in a fixed drawing space, scaled by the enclosing Viewbox.
// The outline can change without moving any symbol relative to its wall.
internal sealed class RoomSketch : FrameworkElement
{
    internal const string Accent = "70E4C5";
    private readonly Geometry motionWaves = Geometry.Parse("M 7,-9 Q 14,-2 7,5 M 12,-14 Q 24,-2 12,10");
    internal static readonly Dictionary<string, string> Symbols = new()
    {
        ["Windows"] = "Window", ["Lights"] = "Light", ["Buttons"] = "Button",
        ["Heat"] = "Heating source", ["Audio"] = "Speaker",
        [RoomAsset.Temperature] = "Temperature sensor", [RoomAsset.Motion] = "Motion sensor"
    };
    internal static string ColorFor(string kind) => kind switch
    {
        "Windows" => "82C9FF", "Lights" => "FFCF76", "Buttons" => "C1ADFF",
        RoomAsset.Temperature => "FF92A0", RoomAsset.Motion => "8EDFA3",
        "Heat" => "FF9972", "Audio" => "5FDFD3", _ => Accent
    };
    internal readonly List<RoomItem> Items;
    internal Rect Room { get; private set; }
    internal decimal PlanBearing { get; set; }
    internal string? Selected { get; private set; }
    internal HashSet<string>? Highlight;
    internal string? Tool { get; private set; }
    internal Action? Changed;
    internal Action<RoomItem>? ToggleMember;
    internal Func<RoomItem, string?>? BindingIssue;
    internal Func<RoomItem, RoomLiveValue>? LiveReading;
    internal Func<RoomItem, bool>? HasShade;
    private RoomItem? pending;
    private Point? corner;
    private Vector? offset;
    private Rect? drawing;
    private string? hover;

    internal RoomSketch(List<RoomItem> items, RoomOutline? outline, decimal planBearing = 0)
    {
        Width = 900;
        Height = 640;
        Focusable = true;
        ClipToBounds = true;
        Items = items;
        PlanBearing = planBearing;
        Room = outline is { Width: >= 220, Height: >= 180, Left: >= 40, Top: >= 60 } &&
            outline.Left + outline.Width <= 860 && outline.Top + outline.Height <= 600
            ? new(outline.Left, outline.Top, outline.Width, outline.Height) : new(100, 100, 700, 440);
        if (outline == null)
        {
            // Give the first visit a useful starting sketch without guessing I/O.
            foreach (var kind in Symbols.Keys)
            {
                var slots = items.Where(i => i.Kind == kind).ToArray();
                for (int n = 0; n < slots.Length; n++)
                {
                    int columns = Math.Min(4, slots.Length);
                    double fraction = (n % columns + 1.0) / (columns + 1);
                    var pos = kind switch
                    {
                        "Windows" => n < 4 ? new NodePosition(fraction, 0) : new NodePosition(fraction, 1),
                        "Buttons" => new NodePosition(.08, (n + 1.0) / (slots.Length + 1)),
                        "Heat" => new NodePosition(fraction, .81),
                        "Audio" => new NodePosition(fraction, .19),
                        RoomAsset.Temperature => new NodePosition(.88, .6 + .3 * (n + 1) / (slots.Length + 1)),
                        RoomAsset.Motion => new NodePosition(.88, .1 + .3 * (n + 1) / (slots.Length + 1)),
                        _ => new NodePosition(fraction, (n / columns + 1.0) / (Math.Ceiling((double)slots.Length / columns) + 1))
                    };
                    if (kind != "Windows" || n < 8) items[items.IndexOf(slots[n])] = slots[n] with { Symbol = pos };
                }
            }
        }
        MouseLeftButtonDown += (_, e) => { Focus(); CaptureMouse(); Begin(e.GetPosition(this)); e.Handled = true; };
        MouseMove += (_, e) => MoveTo(e.GetPosition(this));
        MouseLeftButtonUp += (_, e) => { if (IsMouseCaptured) { Finish(e.GetPosition(this)); ReleaseMouseCapture(); } };
        LostMouseCapture += (_, _) => { drawing = null; corner = null; offset = null; InvalidateVisual(); };
        MouseLeave += (_, _) => { hover = null; ToolTip = null; InvalidateVisual(); };
        MouseRightButtonDown += (_, _) => Select(null);
    }

    internal RoomItem? Current => Items.FirstOrDefault(i => i.Id == Selected);
    internal void Select(string? id, string? tool = null, RoomItem? item = null)
    {
        Selected = id;
        Tool = tool;
        pending = item;
        Highlight = null;
        ToggleMember = null;
        Cursor = tool == null ? Cursors.Arrow : Cursors.Cross;
        Changed?.Invoke();
        InvalidateVisual();
    }

    private Point Center(NodePosition p) => new(Room.X + p.X * Room.Width, Room.Y + p.Y * Room.Height);
    private Point BadgeCenter(RoomItem item)
    {
        var s = item.Symbol!;
        double dx = item.Kind == "Windows" && s.X is 0 or 1 ? s.X == 0 ? 21 : -21 : 23;
        double dy = item.Kind == "Windows" && s.Y == 0 ? 23 : -22;
        return Center(s) + new Vector(dx, dy);
    }
    private static Point Snap(Point at) => new(Math.Clamp(Math.Round(at.X / 10) * 10, 40, 860),
        Math.Clamp(Math.Round(at.Y / 10) * 10, 60, 600));
    internal static string Wall(NodePosition s) =>
        s.Y == 0 ? "North" : s.Y == 1 ? "South" : s.X == 0 ? "West" : "East";
    private NodePosition Position(string kind, Point at)
    {
        var p = Snap(at);
        double x = Math.Clamp(p.X - Room.X, 30, Room.Width - 30);
        double y = Math.Clamp(p.Y - Room.Y, 30, Room.Height - 30);
        if (kind != "Windows") return new(x / Room.Width, y / Room.Height);
        var distances = new[] { Math.Abs(at.Y - Room.Top), Math.Abs(at.X - Room.Right),
            Math.Abs(at.Y - Room.Bottom), Math.Abs(at.X - Room.Left) };
        double u = Math.Clamp(x, 55, Room.Width - 55) / Room.Width;
        double v = Math.Clamp(y, 55, Room.Height - 55) / Room.Height;
        return Array.IndexOf(distances, distances.Min()) switch
        {
            0 => new(u, 0), 1 => new(1, v), 2 => new(u, 1), _ => new(0, v)
        };
    }

    private string? Hit(Point p) => Items.Where(i => i.Symbol != null).Reverse()
        .FirstOrDefault(i =>
        {
            if ((p - BadgeCenter(i)).Length <= 10 && BindingIssue?.Invoke(i) != null) return true;
            var d = p - Center(i.Symbol!);
            if (i.Kind != "Windows") return d.Length <= 26;
            return i.Symbol!.Y is 0 or 1 ? Math.Abs(d.X) < 52 && Math.Abs(d.Y) < 20 :
                Math.Abs(d.Y) < 52 && Math.Abs(d.X) < 20;
        })?.Id;

    private Point? Opposite(Point p)
    {
        foreach (var c in new[] { Room.TopLeft, Room.TopRight, Room.BottomLeft, Room.BottomRight })
            if ((p - c).Length < 16) return new(Room.Left + Room.Right - c.X, Room.Top + Room.Bottom - c.Y);
        return null;
    }

    internal void Begin(Point p)
    {
        if (Tool == "Room") { corner = Snap(p); return; }
        if (Tool != null)
        {
            if (!Rect.Inflate(Room, 25, 25).Contains(p)) return;
            var item = Current ?? pending ?? new RoomItem(Tool, BlueprintDocument.Unique(
                Symbols[Tool], Items.Select(i => i.Name)));
            int n = Items.FindIndex(i => i.Id == item.Id);
            item = item with { Symbol = Position(item.Kind, p) };
            if (n < 0) Items.Add(item);
            else Items[n] = item;
            Select(item.Id);
            offset = new Vector();
            return;
        }
        if (ToggleMember != null)
        {
            if (Hit(p) is string id) ToggleMember(Items.Single(i => i.Id == id));
            return;
        }
        if (Opposite(p) is Point other) { corner = other; return; }
        Select(Hit(p));
        if (Current?.Symbol is { } pos) offset = p - Center(pos);
    }

    internal void MoveTo(Point p)
    {
        if (corner is Point anchor)
            drawing = new Rect(anchor, Snap(p));
        else if (offset is Vector delta && Current is { } item)
            Items[Items.IndexOf(item)] = item with { Symbol = Position(item.Kind, p - delta) };
        else
        {
            var hit = Hit(p);
            Cursor = Tool != null ? Cursors.Cross : Opposite(p) != null ? Cursors.SizeNWSE :
                hit != null ? Cursors.SizeAll : Cursors.Arrow;
            if (hover == hit) return;
            hover = hit;
            ToolTip = Items.FirstOrDefault(i => i.Id == hit) is { } hoveredItem &&
                (BindingIssue != null || LiveReading != null)
                ? string.Join("\n", new[] { hoveredItem.Name, BindingIssue?.Invoke(hoveredItem), LiveReading?.Invoke(hoveredItem).Summary }
                    .OfType<string>()) : null;
        }
        InvalidateVisual();
    }

    internal void Finish(Point p)
    {
        if (corner != null)
        {
            MoveTo(p);
            if (drawing is { Width: >= 220, Height: >= 180 } next) Room = next;
            corner = null;
            drawing = null;
            Select(null);
        }
        if (offset != null)
        {
            offset = null;
            Changed?.Invoke();
        }
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        void Line(double x, double y, double a, double b, string color, double size = 1) =>
            dc.DrawLine(new Pen(Ink(color), size), new(x, y), new(a, b));
        void Box(Rect rect, string color, double radius = 0) =>
            dc.DrawRoundedRectangle(Ink(color), null, rect, radius, radius);
        void Label(string value, double x, double y, string color, double size = 15, double width = 155)
        {
            var text = new FormattedText(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI Semibold"), size, Ink(color), VisualTreeHelper.GetDpi(this).PixelsPerDip)
                { MaxTextWidth = width, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis,
                    TextAlignment = TextAlignment.Center };
            dc.DrawText(text, new(x - width / 2, y - text.Height / 2));
        }
        Box(new(0, 0, Width, Height), "101820");
        for (int i = 10; i < Width; i += 20)
        for (int j = 10; j < Height; j += 20)
            Box(new(i, j, 1.5, 1.5), "35424F");
        Box(Rect.Inflate(Room, 10, 10), "081017", 5);
        Box(Rect.Inflate(Room, 7, 7), "91A6BC", 2);
        Box(Rect.Inflate(Room, -2, -2), "1B2936");
        for (double i = Room.Left + 40; i < Room.Right; i += 40)
            Line(i, Room.Top + 2, i, Room.Bottom - 2, "213241");
        for (double j = Room.Top + 40; j < Room.Bottom; j += 40)
            Line(Room.Left + 2, j, Room.Right - 2, j, "213241");
        foreach (var c in new[] { Room.TopLeft, Room.TopRight, Room.BottomLeft, Room.BottomRight })
            dc.DrawRectangle(Ink("15202C"), new(Ink(Accent), 2), new Rect(c.X - 5, c.Y - 5, 10, 10));
        const double compassX = 854, compassY = 30;
        dc.DrawEllipse(Ink("16242E"), new(Ink("41586A"), 1.5), new Point(compassX, compassY), 17, 17);
        dc.PushTransform(new RotateTransform(-(double)PlanBearing, compassX, compassY));
        Line(compassX, compassY + 10, compassX, compassY - 12, Accent, 2);
        Line(compassX - 6, compassY - 3, compassX, compassY - 12, Accent, 2);
        Line(compassX + 6, compassY - 3, compassX, compassY - 12, Accent, 2);
        dc.Pop();
        double radians = (double)PlanBearing * Math.PI / 180;
        Label("N", compassX - 27 * Math.Sin(radians), compassY - 27 * Math.Cos(radians), Accent, 14, 24);
        foreach (var item in Items.Where(i => i.Symbol != null).OrderBy(i => i.Id == Selected))
        {
            var s = item.Symbol!;
            Point at = Center(s);
            var live = LiveReading?.Invoke(item);
            bool active = item.Id == Selected || Highlight?.Contains(item.Id) == true;
            if (Highlight != null && !active) dc.PushOpacity(.35);
            string color = ColorFor(item.Kind);
            string stroke = active ? Accent : hover == item.Id ? "E8F4FF" : live?.WindowOpen == true ? "70E4C5" : color;
            double x = at.X, y = at.Y + 35;
            dc.PushTransform(new TranslateTransform(at.X, at.Y));
            if (item.Kind == "Windows")
            {
                var wall = Wall(s);
                bool vertical = wall is "West" or "East";
                dc.PushTransform(new RotateTransform(wall switch { "East" => 90, "South" => 180, "West" => 270, _ => 0 }));
                Box(new(-51, -12, 102, 24), "101820", 3);
                dc.DrawRectangle(Ink("284F67"), new(Ink(stroke), active ? 3 : 2), new Rect(-47, -6, 94, 12));
                if (live?.ShadePosition is double position)
                    dc.DrawRectangle(Ink("AA466078"), null, new Rect(-46, -5, position * 92, 10));
                Line(-45, 0, 45, 0, color, 2);
                Line(0, -6, 0, 6, color, 3);
                bool shaded = HasShade?.Invoke(item) ?? (item.Block != null || item.Reference != null || item.DownReference != null);
                if (shaded)
                    for (int i = 0; i < 3; i++) Line(-45, 11 + i * 4, 45, 11 + i * 4, stroke, 2);
                dc.Pop();
                if (vertical) { x += s.X == 0 ? 93 : -93; y = at.Y; }
                else y = at.Y + (s.Y == 0 ? 39 : -39);
            }
            else
            {
                if (active || item.Id == hover) dc.DrawEllipse(Ink("303D5C60"), new(Ink(stroke), 2), new(), 25, 25);
                if (live?.Active == true && item.Kind != "Buttons")
                    dc.DrawEllipse(Ink("3670E4C5"), new(Ink("6CE8B2"), 1.5), new(), 29, 29);
                if (item.Kind == "Lights")
                {
                    dc.DrawEllipse(Ink(live?.Active == true ? "66FFCF76" : live?.Active == false ? "111F2936" : "23FFCF76"), null, new(), 31, 31);
                    dc.DrawEllipse(Ink(live?.Active == true ? "997447" : "453D31"), new(Ink(color), 2), new(), 16, 16);
                    Line(-11, -11, 11, 11, color, 2);
                    Line(11, -11, -11, 11, color, 2);
                }
                else if (item.Kind == "Heat")
                {
                    dc.DrawRoundedRectangle(Ink("462E2C"), new(Ink(color), 1.8), new Rect(-17, -8, 34, 22), 4, 4);
                    for (int i = -10; i <= 10; i += 5) Line(i, -4, i, 10, color, 2);
                    for (int i = -9; i <= 9; i += 9)
                    {
                        Line(i, -11, i + 2, -15, color, 1.6);
                        Line(i + 2, -15, i, -19, color, 1.6);
                    }
                }
                else if (item.Kind == RoomAsset.Temperature)
                {
                    var rim = new Pen(Ink(color), 2);
                    dc.DrawRoundedRectangle(Ink("462B38"), rim, new Rect(-6, -19, 12, 31), 6, 6);
                    dc.DrawEllipse(Ink("462B38"), rim, new(0, 10), 9, 9);
                    Line(0, -6, 0, 11, color, 3);
                    dc.DrawEllipse(Ink(color), null, new(0, 10), 5, 5);
                    for (int i = -14; i <= -2; i += 6) Line(10, i, 15, i, color, 2);
                }
                else if (item.Kind == RoomAsset.Motion)
                {
                    dc.DrawEllipse(Ink(color), null, new(-4, -14), 3.6, 3.6);
                    Line(-4, -8, -8, 4, color, 3);
                    Line(-5, -7, -13, -4, color, 2.5);
                    Line(-13, -4, -16, 2, color, 2.5);
                    Line(-4, -7, 0, -1, color, 2.5);
                    Line(0, -1, 5, -1, color, 2.5);
                    Line(-8, 3, -16, 15, color, 3);
                    Line(-8, 3, 0, 8, color, 3);
                    Line(0, 8, 0, 17, color, 3);
                    dc.DrawGeometry(null, new(Ink(color), 2), motionWaves);
                }
                else if (item.Kind == "Audio")
                {
                    dc.DrawRoundedRectangle(Ink("183938"), new(Ink(color), 2), new Rect(-13, -18, 26, 36), 4, 4);
                    dc.DrawEllipse(Ink(color), null, new(0, -10), 3, 3);
                    dc.DrawEllipse(Ink("122628"), new(Ink(color), 1.6), new(0, 5), 8, 8);
                    dc.DrawEllipse(Ink(color), null, new(0, 5), 3, 3);
                }
                else
                {
                    dc.DrawRoundedRectangle(Ink("362F4F"), new(Ink(color), 2), new Rect(-15, -16, 30, 32), 5, 5);
                    int columns = item.ContactCount == 4 || item.ContactCount == 2 && item.SideBySide == true ? 2 : 1;
                    int rows = (item.ContactCount ?? 1) / columns;
                    for (int i = 0; i < columns * rows; i++)
                    {
                        double w = 24.0 / columns, h = 26.0 / rows;
                        string fill = live?.Contacts is { } readings && i < readings.Length ? readings[i] switch
                        { true => "60F6C8", false => color, null => "67748B" } : color;
                        Box(new(-11 + i % columns * w, -12 + i / columns * h, w - 2, h - 2), fill, 1.5);
                        if (rows * columns > 1) Label((i + 1).ToString(), -12 + (i % columns + .5) * w,
                            -13 + (i / columns + .5) * h, "241B3B", 9, 10);
                    }
                }
                if (at.Y + 50 > Room.Bottom) y = at.Y - 38;
            }
            dc.Pop();
            if (BindingIssue?.Invoke(item) != null)
            {
                var badge = BadgeCenter(item);
                dc.DrawEllipse(Ink("D74A55"), new Pen(Ink("101820"), 2), badge, 10, 10);
                Label("!", badge.X, badge.Y, "FFFFFF", 13, 20);
            }
            x = Math.Clamp(x, Room.Left + 76, Room.Right - 76);
            Label(item.Name, x, y, active ? Accent : "D9E7F5", 15, 138);
            if (live != null)
            {
                double lineY = item.Kind == "Windows" && s.Y == 1 || item.Kind != "Windows" && y < at.Y ? y - 18 : y + 18;
                Label(live.Summary, x, lineY, live.Active == true ? "83F3CA" : "B5C9E1", 12, 210);
            }
            if (Highlight != null && !active) dc.Pop();
        }
        if (drawing is Rect box)
            dc.DrawRectangle(Ink("2370E4C5"), new(Ink(box.Width < 220 || box.Height < 180 ? "FF9384" : Accent), 3), box);
    }
}
