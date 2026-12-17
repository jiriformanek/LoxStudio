using System.Windows;
using System.Windows.Media;

namespace LoxoneStudio.Editor;

// Route on horizontal and vertical tracks around the actual node bounds.
// Routing a new wire reserves its tracks. Crossings cost less than sharing
// a track so that individual wires remain visible and independently pickable.
internal sealed class WireRouter
{
    private const int Lead = 22;
    private readonly double[] xs, ys;
    private readonly int width, height;
    private readonly bool[] blocked;
    private readonly byte[] traffic;
    private readonly double[] best;
    private readonly int[] previous;
    private readonly List<int> visited = [];
    private readonly PriorityQueue<(int State, double Cost), double> queue = new();

    internal WireRouter(IEnumerable<Rect> bounds, IEnumerable<Point> endpoints)
    {
        var boxes = bounds.Select(r => Rect.Inflate(r, 12, 12)).ToArray();
        var x = new SortedSet<double>();
        var y = new SortedSet<double>();
        foreach (var p in endpoints)
        {
            y.Add(p.Y);
            x.Add(p.X - Lead);
            x.Add(p.X + Lead);
        }
        foreach (var r in boxes)
        {
            // Even a card with no ports must block a step across the grid.
            x.Add(r.Left + r.Width / 2);
            y.Add(r.Top + r.Height / 2);
            for (int i = 0; i < 6; i++)
            {
                double offset = Lead - 12 + i * 15;
                x.Add(r.Left - offset);
                x.Add(r.Right + offset);
            }
            for (int i = 0; i < 4; i++)
            {
                y.Add(r.Top - 5 - i * 15);
                y.Add(r.Bottom + 5 + i * 15);
            }
        }
        xs = x.ToArray();
        ys = y.ToArray();
        width = xs.Length;
        height = ys.Length;
        int n = checked(width * height);
        blocked = new bool[n];
        traffic = new byte[n];
        best = new double[n * 2];
        previous = new int[n * 2];
        Array.Fill(best, double.PositiveInfinity);
        foreach (var r in boxes)
        {
            int left = Lower(xs, r.Left), right = Lower(xs, r.Right);
            int top = Lower(ys, r.Top), bottom = Lower(ys, r.Bottom);
            for (int row = top; row < bottom; row++)
                Array.Fill(blocked, true, row * width + left, right - left);
        }
    }

    private static int Lower(double[] data, double position)
    {
        int i = Array.BinarySearch(data, position);
        return i < 0 ? ~i : i;
    }

    private Point At(int index) => new(xs[index % width], ys[index / width]);

    internal Point[]? Route(Point from, Point to)
    {
        int start = Lower(ys, from.Y) * width + Lower(xs, from.X + Lead);
        int end = Lower(ys, to.Y) * width + Lower(xs, to.X - Lead);
        if (blocked[start] || blocked[end]) return null;
        var dest = At(end);
        foreach (int i in visited) best[i] = double.PositiveInfinity;
        visited.Clear();
        queue.Clear();
        void Offer(int state, double cost, int parent)
        {
            if (cost >= best[state]) return;
            if (double.IsInfinity(best[state])) visited.Add(state);
            best[state] = cost;
            previous[state] = parent;
            var point = At(state / 2);
            var distance = Math.Abs(point.X - dest.X) + Math.Abs(point.Y - dest.Y);
            queue.Enqueue((state, cost), cost + distance * 1.15);
        }

        Offer(start * 2, 0, -1);
        while (queue.TryDequeue(out var current, out _))
        {
            int state = current.State, cell = state / 2;
            if (current.Cost != best[state]) continue;
            if (cell == end)
            {
                var path = new List<Point> { to };
                int axis = 0;
                for (int step = state; step != -1; step = previous[step])
                {
                    int here = step / 2;
                    if (step % 2 != axis || here == start && axis != 0) path.Add(At(here));
                    axis = step % 2;
                    Reserve(here, axis);
                }
                path.Add(from);
                path.Reverse();
                return path.ToArray();
            }

            int col = cell % width, row = cell / width;
            void Move(int next, int axis, double length)
            {
                if (blocked[next]) return;
                double cost = current.Cost + length;
                if (state % 2 != axis) cost += 48;
                if (next == end && axis == 1) cost += 48;
                if ((traffic[next] & traffic[cell] & (1 << axis)) != 0) cost += length * 9;
                else if ((traffic[next] & traffic[cell] & (4 << axis)) != 0) cost += length * 3;
                else if ((traffic[next] & 3) != 0 && next != end) cost += 22;
                Offer(next * 2 + axis, cost, state);
            }
            if (col + 1 < width)
                Move(cell + 1, 0, xs[col + 1] - xs[col]);
            if (col > 0 && cell != start && cell - 1 != end) Move(cell - 1, 0, xs[col] - xs[col - 1]);
            if (row + 1 < height) Move(cell + width, 1, ys[row + 1] - ys[row]);
            if (row > 0) Move(cell - width, 1, ys[row] - ys[row - 1]);
        }
        return null;
    }

    private void Reserve(int cell, int axis)
    {
        traffic[cell] |= (byte)(1 << axis);
        // Adjacent rows can be only a pixel apart when they come from
        // unrelated cards. Leave breathing room on either side of the line.
        var coords = axis == 0 ? ys : xs;
        int at = axis == 0 ? cell / width : cell % width;
        int stride = axis == 0 ? width : 1;
        for (int i = at - 1; i >= 0 && coords[at] - coords[i] < 14; i--)
            traffic[cell + (i - at) * stride] |= (byte)(4 << axis);
        for (int i = at + 1; i < coords.Length && coords[i] - coords[at] < 14; i++)
            traffic[cell + (i - at) * stride] |= (byte)(4 << axis);
    }

    internal static Geometry Rounded(Point[] path)
    {
        var shape = new StreamGeometry();
        using (var ctx = shape.Open())
        {
            ctx.BeginFigure(path[0], false, false);
            for (int i = 1; i < path.Length - 1; i++)
            {
                var p = path[i];
                var before = path[i - 1] - p;
                var after = path[i + 1] - p;
                double radius = Math.Min(12, Math.Min(before.Length, after.Length) / 2);
                if (radius == 0) continue;
                before.Normalize();
                after.Normalize();
                ctx.LineTo(p + before * radius, true, false);
                ctx.QuadraticBezierTo(p, p + after * radius, true, true);
            }
            ctx.LineTo(path[^1], true, false);
        }
        shape.Freeze();
        return shape;
    }
}
