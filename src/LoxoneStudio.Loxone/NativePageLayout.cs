using System.Xml.Linq;

namespace LoxoneStudio.Loxone;

// Config stores geometry on each native element. Place only generated blocks,
// keeping every pre-existing object (including I/O references) in place.
internal static class NativePageLayout
{
    private const int Grid = 96;
    // A native block ends 24 units past the grid, leaving 72 before the next row.
    private const int RowGap = Grid - 24;
    private readonly record struct Box(int X, int Y, int Right, int Bottom)
    {
        public bool ClearOf(Box other) =>
            Right + Grid * 2 <= other.X || X >= other.Right + Grid * 2 ||
            Bottom + RowGap <= other.Y || Y >= other.Bottom + RowGap;

        public static Box Read(XElement node) => new((int?)node.Attribute("Px") ?? 0,
            (int?)node.Attribute("Py") ?? 0, (int?)node.Attribute("Px2") ?? 0,
            (int?)node.Attribute("Py2") ?? 0);
    }

    internal static void Place(XElement page, List<XElement> added)
    {
        if (added.Count == 0) return;
        var pending = added.Where(n => n.Parent == page).ToHashSet();
        if (pending.Count == 0) return;
        var elements = page.Elements("C").ToArray();
        var owners = elements.SelectMany(n => n.Elements("Co")).ToDictionary(p => (string)p.Attribute("U")!, p => p.Parent!);
        var occupied = elements.Except(pending).ToDictionary(n => n, Box.Read);
        var parents = pending.ToDictionary(n => n, n => n.Elements("Co").Elements("In")
            .Select(w => owners.GetValueOrDefault((string)w.Attribute("Input")!)).OfType<XElement>().Distinct().ToArray());

        while (pending.Count != 0)
        {
            // Upstream blocks first. A feedback loop can also serve as its own starting point.
            var node = added.FirstOrDefault(n => pending.Contains(n) && !parents[n].Any(pending.Contains))
                ?? added.First(pending.Contains);
            pending.Remove(node);
            var initial = Box.Read(node);
            var drivers = parents[node].Where(occupied.ContainsKey).Select(n => occupied[n])
                .Where(b => b.Right > b.X).ToArray();
            int x = initial.X, y = initial.Y;
            if (drivers.Length > 0)
            {
                x = drivers.Max(b => b.Right) + 6 * Grid;
                y = drivers.Sum(b => b.Y + (b.Bottom - b.Y <= 2 * Grid ? -3 * Grid : 0)) / drivers.Length;
            }
            var slot = FreeSlot(occupied.Values, initial.Right - initial.X, initial.Bottom - initial.Y, x, y);
            node.SetAttributeValue("Px", slot.X);
            node.SetAttributeValue("Py", slot.Y);
            node.SetAttributeValue("Px2", slot.Right);
            node.SetAttributeValue("Py2", slot.Bottom);
            occupied.Add(node, slot);
        }
    }

    private static Box FreeSlot(IEnumerable<Box> occupied, int width, int height, int x, int y)
    {
        int Snap(int value) => Math.Max(Grid, (int)Math.Round((double)value / Grid) * Grid);
        x = Snap(x);
        y = Snap(y);
        // Prefer the same signal row. If there is a collision, try the nearest
        // clear gap on either side of the desired position on the Config grid.
        var boxes = occupied.Where(b => b.Right > b.X && b.Bottom > b.Y).ToArray();
        var xs = boxes.SelectMany(b => new[] { b.Right + Grid * 3, b.X - width - Grid * 3 })
            .Prepend(x).Select(Snap).Distinct().OrderBy(v => Math.Abs(v - x));
        Box best = default;
        int cost = int.MaxValue;
        foreach (var left in xs)
        {
            int horizontal = Math.Abs(left - x) * 2;
            if (horizontal >= cost) break;
            var column = boxes.Where(b => b.Right + Grid * 2 > left && b.X < left + width + Grid * 2).ToArray();
            foreach (int top in column.SelectMany(b => new[] { b.Bottom + Grid * 2, b.Y - height - Grid * 2 })
                         .Prepend(y).Select(Snap))
            {
                int distance = horizontal + Math.Abs(top - y);
                if (distance >= cost) continue;
                var candidate = new Box(left, top, left + width, top + height);
                if (!column.All(candidate.ClearOf)) continue;
                best = candidate;
                cost = distance;
            }
        }
        return best;
    }
}
