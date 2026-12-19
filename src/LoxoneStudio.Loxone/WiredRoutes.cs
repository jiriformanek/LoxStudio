namespace LoxoneStudio.Loxone;

// A wired selector follows connections between marked nodes on this page.
// Recompute the IDs for each expansion. They never enter the reusable function.
internal static class WiredRoutes
{
    private sealed record Edge(string From, string Output, string To, string Input);

    internal static NativeNode? RepeatedBlock(PageGraph graph)
    {
        var repeat = graph.Blocks.Where(b => b.Adopt?.Repeat == true).Take(2).ToArray();
        if (repeat.Length > 1)
            throw new InvalidDataException("Choose only one Repeat block per expanded function.");
        return repeat.FirstOrDefault();
    }

    internal static PageGraph Resolve(NativeProject source, string pageId, PageGraph graph)
    {
        var repeat = RepeatedBlock(graph);
        var anchor = graph.Instance.Anchor;
        if ((repeat == null) != (anchor == null))
            throw new InvalidDataException("Repeat requires a matched native block. Use Find matches.");
        var marked = graph.Blocks.Where(b => b.Adopt?.Wired == true).ToArray();
        if (marked.Length == 0) return graph;
        var objects = source.Index.Objects.Values.Where(o => o.ParentId == pageId).ToLookup(o => o.Type);
        var candidates = new Dictionary<string, HashSet<string>>();
        int remaining = 100_000;
        foreach (var b in marked)
        {
            var ids = objects[b.NativeType].Where(o => b != repeat || o.Id == anchor!.Id).Select(o => o.Id).ToHashSet();
            remaining -= 1 + ids.Count;
            if (remaining < 0) throw new InvalidDataException("Too many candidate blocks for wired matching.");
            candidates.Add(b.Path, ids);
        }

        var edges = new List<Edge>();
        foreach (var wire in graph.Wires)
        {
            int a = wire.From.LastIndexOf(".out.", StringComparison.Ordinal);
            int b = wire.To.LastIndexOf(".in.", StringComparison.Ordinal);
            if (a < 0 || b < 0 || !candidates.ContainsKey(wire.From[..a]) || !candidates.ContainsKey(wire.To[..b])) continue;
            edges.Add(new(wire.From[..a], wire.From[(a + 5)..], wire.To[..b], wire.To[(b + 4)..].Split('[')[0]));
        }

        // Narrow both endpoints and revisit neighboring edges whenever a set
        // shrinks. For example, InputTriggerUp distinguishes two identical
        // MultiClick blocks and then their respective LongClick drivers.
        var adjacent = edges.SelectMany(e => new[] { (e.From, Edge: e), (e.To, Edge: e) }).ToLookup(p => p.Item1, p => p.Edge);
        var queue = new Queue<Edge>(edges);
        var pending = edges.ToHashSet();
        var catalog = source.Hardware;
        // A switch with extra output branches represents different behavior.
        // Leave it for review even if one of its consumers fits the pattern.
        if (repeat != null)
            foreach (var port in Primitive.Get(repeat.NativeType).Block.Outputs)
            {
                var pin = catalog.Port(anchor!.Id, port.Name);
                var wires = graph.Wires.Where(w => w.From == $"{repeat.Path}.out.{port.Name}").ToArray();
                int expected = wires.Length;
                // While matching, output placeholders may have no hardware
                // destination. The final emission still verifies all drivers.
                int optional = wires.Count(w => w.To.StartsWith("root.out.", StringComparison.Ordinal) &&
                    graph.Instance.Outputs.GetValueOrDefault(w.To[9..])?.Type is null or "Probe");
                if (expected == 0 && !Primitive.Get(repeat.NativeType).Keys.Contains(port.Name)) continue;
                int actual = pin == null ? -1 : catalog.Consumers(pin.Id).Count();
                if (actual < expected - optional || actual > expected)
                    throw new InvalidDataException($"The connections on {repeat.NativeType}.{port.Name} differ from the function.");
            }
        void Narrow(string path, Func<string, bool> matches)
        {
            var set = candidates[path];
            if (set.RemoveWhere(id => !matches(id)) == 0) return;
            foreach (var next in adjacent[path])
                if (pending.Add(next)) queue.Enqueue(next);
        }
        while (queue.TryDequeue(out var edge))
        {
            pending.Remove(edge);
            Narrow(edge.From, id => catalog.Port(id, edge.Output) is { } pin &&
                catalog.Consumers(pin.Id).Any(c => c.Target.Key == edge.Input && candidates[edge.To].Contains(c.Target.ObjectId)));
            Narrow(edge.To, id => catalog.Port(id, edge.Input) is { } pin &&
                catalog.Drivers(pin.Id).Any(c => c.Source.Key == edge.Output && candidates[edge.From].Contains(c.Source.ObjectId)));
        }

        var claimed = new HashSet<string>();
        NativeNode Assign(NativeNode block)
        {
            if (!candidates.TryGetValue(block.Path, out var ids)) return block;
            if (ids.Count != 1 || !claimed.Add(ids.Single()))
                throw new InvalidDataException($"Page {graph.Instance.Page} needs one distinct wired {block.NativeType} for {block.Path}. Found {ids.Count} candidates.");
            return block with { Adopt = block.Adopt! with { Id = ids.Single() } };
        }
        return graph with { Blocks = graph.Blocks.Select(Assign).ToArray() };
    }
}
