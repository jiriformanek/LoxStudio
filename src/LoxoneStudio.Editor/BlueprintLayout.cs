using System.Windows;
using LoxoneStudio.Loxone;

namespace LoxoneStudio.Editor;

internal static class BlueprintLayout
{
    internal record struct Link(string From, double Out, string To, double In);

    // Pack independent signal chains as units. Use the actual card heights and
    // pin offsets so ordering and vertical alignment take tall controllers into account.
    internal static Dictionary<string, NodePosition> Arrange(Dictionary<string, Size> sizes, IEnumerable<Link> wires)
    {
        var links = wires.Where(e => e.From != e.To && sizes.ContainsKey(e.From) && sizes.ContainsKey(e.To)).ToArray();
        var outgoing = links.ToLookup(e => e.From);
        var incoming = links.ToLookup(e => e.To);
        var remaining = sizes.Keys.ToHashSet();
        var groups = new List<Dictionary<string, Rect>>();
        foreach (var first in sizes.Keys)
        {
            if (!remaining.Remove(first)) continue;
            var component = new List<string> { first };
            for (int i = 0; i < component.Count; i++)
            {
                string key = component[i];
                foreach (var neighbor in outgoing[key].Select(e => e.To).Concat(incoming[key].Select(e => e.From)))
                    if (remaining.Remove(neighbor)) component.Add(neighbor);
            }
            var degree = component.ToDictionary(k => k, k => incoming[k].Count());
            var level = component.ToDictionary(k => k, _ => 0);
            var ready = new Queue<string>(component.Where(k => degree[k] == 0));
            while (degree.Count > 0)
            {
                // In a feedback loop take a node with the fewest unplaced predecessors.
                if (!ready.TryDequeue(out var id)) id = degree.MinBy(p => p.Value).Key;
                degree.Remove(id);
                foreach (var edge in outgoing[id])
                {
                    if (!degree.ContainsKey(edge.To)) continue;
                    level[edge.To] = Math.Max(level[edge.To], level[id] + 1);
                    if (--degree[edge.To] == 0) ready.Enqueue(edge.To);
                }
            }
            // Keep short paths close to the inputs they drive.
            foreach (var k in component.OrderByDescending(k => level[k]))
                level[k] = outgoing[k].Where(e => level[e.To] > level[k])
                    .Select(e => level[e.To] - 1).DefaultIfEmpty(level[k]).Min();

            var columns = component.GroupBy(k => level[k]).OrderBy(g => g.Key).Select(g => g.ToArray()).ToArray();
            var y = component.ToDictionary(k => k, _ => 0d);
            for (int pass = 0; pass < 6; pass++)
            {
                bool forward = pass % 2 == 0;
                foreach (var column in forward ? columns : columns.Reverse())
                {
                    double Ideal(string k) => (forward ?
                        incoming[k].Where(e => level[e.From] < level[k]).Select(e => y[e.From] + e.Out - e.In) :
                        outgoing[k].Where(e => level[e.To] > level[k]).Select(e => y[e.To] + e.In - e.Out))
                        .DefaultIfEmpty(y[k]).Average();
                    var order = column.Select(k => (Key: k, Want: Ideal(k))).OrderBy(p => p.Want + sizes[p.Key].Height / 2).ToArray();
                    double bottom = double.NegativeInfinity;
                    foreach (var (key, want) in order)
                    {
                        y[key] = Math.Max(bottom, want);
                        bottom = y[key] + sizes[key].Height + 88;
                    }
                    double drift = order.Average(p => y[p.Key] - p.Want);
                    foreach (var key in column) y[key] -= drift;
                }
            }
            // Reserve a clear band for parallel commands that skip columns.
            // Move intervening cards as a stack, keeping the column order.
            var bundles = component.SelectMany(k => outgoing[k])
                .Where(e => level[e.To] > level[e.From] + 1)
                .GroupBy(e => (e.From, e.To)).Where(g => g.Count() >= 3);
            foreach (var bundle in bundles.OrderBy(g => g.Count()))
            {
                var (from, to) = bundle.Key;
                double upper = y[from] + bundle.Min(e => e.Out) - 48;
                double lower = y[from] + bundle.Max(e => e.Out) + 48;
                foreach (var column in columns.Where(c => level[c[0]] > level[from] && level[c[0]] < level[to]))
                {
                    var stack = column.OrderBy(k => y[k]).ToArray();
                    int split = stack.TakeWhile(k => y[k] + sizes[k].Height / 2 < (upper + lower) / 2).Count();
                    double bottom = upper;
                    for (int i = split - 1; i >= 0; i--)
                    {
                        var k = stack[i];
                        y[k] = Math.Min(y[k], bottom - sizes[k].Height);
                        bottom = y[k] - 75;
                    }
                    double nextTop = lower;
                    foreach (var k in stack.Skip(split))
                    {
                        y[k] = Math.Max(y[k], nextTop);
                        nextTop = y[k] + sizes[k].Height + 75;
                    }
                }
            }
            var boxes = new Dictionary<string, Rect>();
            double left = 0, top = y.Values.Min();
            foreach (var column in columns)
            {
                foreach (var key in column) boxes[key] = new(new Point(left, y[key] - top), sizes[key]);
                left += column.Max(k => sizes[k].Width) + 146;
            }
            groups.Add(boxes);
        }

        var packed = new Dictionary<string, NodePosition>();
        var tiles = groups.Select(g => (Boxes: g, Bounds: g.Values.Aggregate(Rect.Union))).ToArray();
        double width = Math.Max(tiles.Select(t => t.Bounds.Width).DefaultIfEmpty().Max(),
            Math.Sqrt(tiles.Sum(t => (t.Bounds.Width + 120) * (t.Bounds.Height + 80)) * 1.65));
        double x = 0, row = 0, next = 0;
        foreach (var (boxes, bounds) in tiles.OrderByDescending(t => t.Bounds.Height).ThenByDescending(t => t.Bounds.Width))
        {
            if (x > 0 && x + bounds.Width > width) { x = 0; row = next; }
            foreach (var (id, box) in boxes) packed.Add(id, new(Math.Round(x + box.X), Math.Round(row + box.Y)));
            x += bounds.Width + 120;
            next = Math.Max(next, row + bounds.Height + 86);
        }
        return packed;
    }
}

internal sealed partial class BlueprintCanvas
{
    internal Dictionary<string, NodePosition> AutoPositions()
    {
        var owners = cards.SelectMany(c => c.Pins.Select(p => (p.Path, Card: c))).ToDictionary(t => t.Path, t => t.Card);
        return BlueprintLayout.Arrange(cards.ToDictionary(c => c.Id, c => c.Box.Size), lines.Select(line =>
        {
            var a = owners[line.Wire.From];
            var b = owners[line.Wire.To];
            return new BlueprintLayout.Link(a.Id, pins[line.Wire.From].At.Y - a.Box.Y,
                b.Id, pins[line.Wire.To].At.Y - b.Box.Y);
        }));
    }
}
