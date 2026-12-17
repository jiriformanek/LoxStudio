using System.Globalization;
using System.Windows;
using System.Windows.Media;
using LoxoneStudio.Loxone;
using static LoxoneStudio.Editor.Palette;

namespace LoxoneStudio.Editor;

internal sealed partial class BlueprintCanvas
{
    internal Dictionary<string, Rect> Frames { get; } = [];
    private readonly Dictionary<string, Vector> translations = [];
    private double frameScale;
    internal Action<string>? ZoomSection { get; set; }
    private Rect FrameHeader(Rect frame) => new(frame.X, frame.Y, frame.Width, 52 * frameScale);

    internal Dictionary<string, NodePosition> SectionPositions(string source, bool arrange)
    {
        var scene = DisplayedScene!;
        var group = cards.Where(c => scene.Section(c.Id) == source).ToArray();
        if (!arrange)
        {
            var shift = translations.GetValueOrDefault(source);
            return group.ToDictionary(c => scene.Room != null ? c.Id : scene.Key(c.Id), c => new NodePosition(c.Box.X - shift.X, c.Box.Y - shift.Y));
        }
        var edges = scene.Wires.Select(w => (A: scene.Ports[w.From], B: scene.Ports[w.To]))
            .Where(p => scene.Section(p.A.Block) == source && scene.Section(p.B.Block) == source);
        var boxes = group.ToDictionary(c => c.Id, c => c.Box);
        var layout = BlueprintLayout.Arrange(group.ToDictionary(c => c.Id, c => c.Box.Size),
            edges.Select(p => new BlueprintLayout.Link(p.A.Block, pins[p.A.Path].At.Y - boxes[p.A.Block].Top,
                p.B.Block, pins[p.B.Path].At.Y - boxes[p.B.Block].Top)));
        return layout.ToDictionary(p => scene.Room != null ? p.Key : scene.Key(p.Key), p => p.Value);
    }

    private void PackSections(PageScene scene, Dictionary<string, PageDesign>? designs)
    {
        Frames.Clear();
        translations.Clear();
        if (scene.Captions.Count == 0) return;
        var panels = scene.Captions.Keys.Select(source =>
        {
            var layout = SectionPositions(source, true);
            var positions = new Dictionary<string, Rect>();
            var saved = scene.Room != null ? scene.Room.RoomLayout : designs?.GetValueOrDefault(source)?.Layout;
            string Key(Card card) => scene.Room != null ? card.Id : scene.Key(card.Id);
            foreach (var card in cards.Where(c => scene.Section(c.Id) == source)
                .OrderByDescending(c => saved?.ContainsKey(Key(c)) == true))
            {
                string key = Key(card);
                var pos = saved?.GetValueOrDefault(key) ?? layout[key];
                var box = new Rect(new Point(pos.X, pos.Y), card.Box.Size);
                if (scene.Room != null && saved != null && !saved.ContainsKey(key))
                    foreach (var other in positions.Values.OrderBy(r => r.Top))
                        if (Rect.Inflate(other, 25, 30).IntersectsWith(box)) box.Y = other.Bottom + 40;
                positions.Add(card.Id, box);
            }
            var content = positions.Count == 0 ? new Rect(0, 0, 350, 130) : positions.Values.Aggregate(Rect.Union);
            return (source, positions, content);
        }).ToArray();
        // Try each plausible row width, then use the packing that fits the
        // largest view scale. Keep headers legible on a whole-room overview.
        frameScale = Math.Clamp(Math.Sqrt(panels.Sum(p => p.content.Width * p.content.Height)) / 1060, 1, 10);
        var ordered = scene.Room == null ? panels.OrderByDescending(p => p.content.Height).ThenByDescending(p => p.content.Width).ToArray() : panels;
        double Width(Rect rect) => Math.Max(270 * frameScale, rect.Width + 90);
        double gap = 45 * frameScale;
        double best = double.MaxValue;
        Dictionary<string, Rect> chosen = [];
        double min = ordered.Max(p => Width(p.content)), max = ordered.Sum(p => Width(p.content) + gap);
        for (int attempt = 0; attempt <= 40; attempt++)
        {
            double limit = min + (max - min) * attempt / 40;
            double left = 0, top = 0, next = 0, right = 0;
            var trial = new Dictionary<string, Rect>();
            foreach (var (source, _, content) in ordered)
            {
                double w = Width(content), h = content.Height + 78 + 52 * frameScale;
                if (left > 0 && left + w > limit) { left = 0; top = next; }
                var frame = new Rect(left, top, w, h);
                trial[source] = frame;
                next = Math.Max(next, frame.Bottom + gap);
                right = Math.Max(right, frame.Right);
                left = frame.Right + gap;
            }
            double score = Math.Max(right / 1.48, next - gap);
            if (score < best) { best = score; chosen = trial; }
        }
        foreach (var (source, positions, content) in panels)
        {
            var frame = chosen[source];
            Frames.Add(source, frame);
            var shift = new Vector(frame.X + 45 - content.Left, frame.Y + 38 + 52 * frameScale - content.Top);
            translations.Add(source, shift);
            for (int i = 0; i < cards.Count; i++)
            {
                var old = cards[i];
                if (!positions.TryGetValue(old.Id, out var box)) continue;
                box.Offset(shift);
                var delta = box.TopLeft - old.Box.TopLeft;
                var ports = old.Pins.Select(p => p with { At = p.At + delta }).ToArray();
                foreach (var pin in ports) pins[pin.Path] = pin;
                cards[i] = old with { Box = box, Pins = ports };
            }
        }
    }

    internal NodePosition InSection(string source, NodePosition pos)
    {
        var shift = translations.GetValueOrDefault(source);
        return new(pos.X - shift.X, pos.Y - shift.Y);
    }

    internal void FitSection(string source)
    {
        if (!Frames.TryGetValue(source, out var frame) || ActualWidth < 1 || ActualHeight < 1) { Fit(); return; }
        scale = Math.Clamp(Math.Min((ActualWidth - 54) / frame.Width, (ActualHeight - 76) / frame.Height), .025, 1.22);
        Jump(new(frame.Left + frame.Width / 2, frame.Top + frame.Height / 2));
    }

    private void DrawSections(DrawingContext dc)
    {
        foreach (var (id, frame) in Frames)
        {
            string label = DisplayedScene!.Captions[id];
            string color = SectionIcons.Color(label);
            dc.DrawRoundedRectangle(Ink("0A" + color), new(Ink("67" + color), 2 * frameScale), frame, 14, 14);
            var header = FrameHeader(frame);
            double font = Math.Min(23 * frameScale, 26 / scale);
            dc.DrawRoundedRectangle(Ink("25" + color), null, header, 12, 12);
            double size = font * 1.2;
            dc.DrawImage(SectionIcons.Icon(label), new Rect(frame.X + font * .75,
                frame.Y + (header.Height - size) / 2, size, size));
            var text = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                bold, font, Ink(color), VisualTreeHelper.GetDpi(this).PixelsPerDip)
                { MaxTextWidth = frame.Width - 3 * font, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
            dc.DrawText(text, new(frame.X + 2.3 * font, frame.Y + (header.Height - text.Height) / 2));
        }
    }
}
