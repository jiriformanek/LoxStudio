using System.Windows;
using System.Windows.Media;
using LoxoneStudio.Loxone;
using static LoxoneStudio.Editor.Palette;

namespace LoxoneStudio.Editor;

internal sealed partial class BlueprintCanvas
{
    private Rect map, extent;
    private Dictionary<string, Card>? movingGroup;
    private double ratio;
    private readonly List<(Rect Area, string[] Ids)> groups = [];
    public bool MapEnabled { get; set; } = true;
    public NodePosition ViewCenter => At(new(ActualWidth / 2, ActualHeight / 2));
    public Dictionary<string, NodePosition> Positions => cards.ToDictionary(c => c.Id, c => new NodePosition(c.Box.X, c.Box.Y));
    public void Jump(NodePosition at)
    {
        offset = new(ActualWidth / 2 - at.X * scale, ActualHeight / 2 - at.Y * scale);
        UpdatedView();
    }

    public void Reveal(string id)
    {
        if (cards.FirstOrDefault(c => c.Id == id) is not { } card) return;
        scale = Math.Max(.8, scale);
        Jump(new(card.Box.X + card.Box.Width / 2, card.Box.Y + card.Box.Height / 2));
    }

    public NodePosition WireCenter(string target)
    {
        var line = lines.FirstOrDefault(l => l.Wire.To == target);
        if (line.Curve == null) return Center;
        var point = RouteMiddle(line.Wire, line.Curve).Center;
        return new(point.X - 112, point.Y - 64);
    }

    private void DrawGroups(DrawingContext dc)
    {
        groups.Clear();
        if (doc?.Graph.Comments == null) return;
        var boxes = cards.ToDictionary(c => c.Id, c => c.Box);
        foreach (var (note, ids) in doc.Graph.Comments)
        {
            var bounds = Rect.Empty;
            foreach (var id in ids)
                if (boxes.TryGetValue(id, out var box)) bounds.Union(box);
            if (bounds.IsEmpty) continue;
            bounds.Inflate(18, 18);
            bounds = new(bounds.X, bounds.Y - 34, bounds.Width, bounds.Height + 34);
            dc.DrawRoundedRectangle(Ink("202E8390"), new(Ink("447E8E"), 1.5), bounds, 12, 12);
            var text = new FormattedText(note, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                bold, 16, Ink("8EE6DF"), VisualTreeHelper.GetDpi(this).PixelsPerDip)
                { MaxTextWidth = bounds.Width - 24, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
            dc.DrawText(text, new(bounds.X + 14, bounds.Y + 10));
            groups.Add((new(bounds.X, bounds.Y, bounds.Width, 34), ids));
        }
    }

    private bool SelectGroup(Point p)
    {
        foreach (var (area, ids) in groups)
            if (area.Contains(p))
            {
                Selection.Clear();
                Selection.UnionWith(ids.Where(doc.Graph.Nodes.ContainsKey));
                InvalidateVisual();
                BeginGroupMove();
                Hint("Drag to move the group   ·   Ctrl+C copies it with its internal connections");
                return true;
            }
        return false;
    }

    private void BeginGroupMove()
    {
        if (CaptureMouse()) BeginGroupDrag();
    }

    internal void BeginGroupDrag() =>
        movingGroup = cards.Where(c => Selection.Contains(c.Id)).ToDictionary(c => c.Id);

    internal void FinishGroupDrag()
    {
        if (movingGroup is not { } group) return;
        movingGroup = null;
        ReleaseMouseCapture();
        var moved = cards.Where(c => group.TryGetValue(c.Id, out var old) && old.Box != c.Box).ToArray();
        Rewire();
        InvalidateVisual();
        if (PageEditable)
        {
            if (moved.Length > 0) MovePageGroup?.Invoke(moved.Select(c => c.Id).ToArray());
        }
        else if (moved.Length > 0) Commit(() =>
        {
            foreach (var card in moved) doc.Move(card.Id, new(card.Box.X, card.Box.Y));
        });
    }

    internal void MoveGroup(Vector delta)
    {
        delta = new(Math.Round(delta.X / 8) * 8, Math.Round(delta.Y / 8) * 8);
        for (int i = 0; i < cards.Count; i++)
        {
            if (!movingGroup!.TryGetValue(cards[i].Id, out var original)) continue;
            var bounds = original.Box;
            bounds.Offset(delta);
            var moved = original.Pins.Select(pin => pin with { At = pin.At + delta }).ToArray();
            foreach (var pin in moved) pins[pin.Path] = pin;
            cards[i] = original with { Box = bounds, Pins = moved };
        }
        Rewire();
        InvalidateVisual();
    }

    private void DrawMap(DrawingContext dc)
    {
        map = Rect.Empty;
        if (!MapEnabled || ActualWidth < 420 || ActualHeight < 300 || cards.Count == 0) return;
        extent = new Rect(World(new(0, 0)), World(new(ActualWidth, ActualHeight)));
        var content = cards.Select(c => c.Box).Aggregate(Rect.Union);
        if (extent.Contains(content)) return;
        extent.Union(content);
        extent.Inflate(60, 60);
        ratio = Math.Min(170 / extent.Width, 110 / extent.Height);
        map = new(ActualWidth - 188, 16, extent.Width * ratio, extent.Height * ratio);
        Rect Project(Rect r) => new(map.Left + (r.X - extent.Left) * ratio, map.Top + (r.Y - extent.Top) * ratio,
            Math.Max(1, r.Width * ratio), Math.Max(1, r.Height * ratio));
        dc.DrawRoundedRectangle(Ink("F51A222E"), new(Ink("4F6576"), 1), map, 4, 4);
        foreach (var card in cards)
            dc.DrawRectangle(Ink(Selection.Contains(card.Id) || card.Id == Selected ? "FFCA83" : card.Color),
                null, Project(card.Box));
        dc.DrawRectangle(Ink("2557D3B7"), new(Ink("6BE8CC"), 1),
            Project(new(World(new(0, 0)), World(new(ActualWidth, ActualHeight)))));
    }

    private bool NavigateMap(Point point)
    {
        if (!map.Contains(point)) return false;
        Jump(new(extent.Left + (point.X - map.Left) / ratio, extent.Top + (point.Y - map.Top) / ratio));
        return true;
    }
}
