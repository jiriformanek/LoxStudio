using LoxoneStudio.Core;

namespace LoxoneStudio.Loxone;

public static class GraphEdits
{
    // Layer a DAG from inputs to outputs. Back edges on stateful paths are
    // drawn by the existing feedback router and cannot stall layout.
    public static Subgraph Arrange(SubgraphProgram program, string function)
    {
        var g = program.Functions[function];
        var nodes = g.Nodes.Keys.ToHashSet();
        var edges = g.Wires.Select(w => (A: w.From.Split('.')[0], B: w.To.Split('.')[0]))
            .Where(e => nodes.Contains(e.A) && nodes.Contains(e.B) && e.A != e.B).Distinct().ToArray();
        var incoming = edges.ToLookup(p => p.B);
        var outgoing = edges.ToLookup(p => p.A);
        var degree = nodes.ToDictionary(n => n, n => incoming[n].Count());
        var level = nodes.ToDictionary(n => n, _ => 1);
        var ready = new Queue<string>(nodes.Where(n => degree[n] == 0));
        var order = new List<string>();
        while (nodes.Count > 0)
        {
            if (!ready.TryDequeue(out var name)) name = nodes.First();
            if (!nodes.Remove(name)) continue;
            order.Add(name);
            foreach (var (_, next) in outgoing[name])
            {
                if (!nodes.Contains(next)) continue;
                level[next] = Math.Max(level[next], level[name] + 1);
                if (--degree[next] == 0) ready.Enqueue(next);
            }
        }
        var layout = new Dictionary<string, NodePosition> { ["in"] = new(0, 0) };
        foreach (var group in order.GroupBy(n => level[n]).OrderBy(g => g.Key))
        {
            double row = 0;
            foreach (var key in group.OrderBy(k => incoming[k].Select(e => layout.GetValueOrDefault(e.A)?.Y ?? 0)
                         .DefaultIfEmpty().Average()))
            {
                var node = g.Nodes[key];
                int pins;
                if (node.Call is string call)
                {
                    if (!program.Functions.TryGetValue(call, out var child)) throw new InvalidDataException("Unknown call " + call);
                    pins = Math.Max(child.Inputs.Count, child.Outputs.Count);
                }
                else
                {
                    var spec = Primitive.Get(node.Native!).Block;
                    pins = Math.Max(spec.Inputs.Sum(f => f.Type is FixedArray a ? a.Length : 1), spec.Outputs.Count);
                }
                layout[key] = new(group.Key * 336, row);
                row += 178 + 29 * Math.Max(pins, 1) + node.Args.Count * 22;
            }
        }
        layout["out"] = new((level.Values.DefaultIfEmpty(0).Max() + 1) * 336, 0);
        return g with { Layout = layout };
    }

    public static Subgraph Copy(Subgraph graph, IEnumerable<string> selected, IReadOnlyDictionary<string, NodePosition> positions)
    {
        var ids = selected.Where(graph.Nodes.ContainsKey).ToHashSet();
        if (ids.Count == 0) throw new InvalidDataException("Select blocks first.");
        return new([], [], graph.Nodes.Where(p => ids.Contains(p.Key)).ToDictionary(),
            graph.Wires.Where(w => ids.Contains(w.From.Split('.')[0]) && ids.Contains(w.To.Split('.')[0])).ToArray())
        {
            Layout = ids.ToDictionary(n => n, n => positions.GetValueOrDefault(n, new(0, 0))),
            Comments = graph.Comments?.Where(p => p.Value.All(ids.Contains)).ToDictionary()
        };
    }

    public static Subgraph Paste(Subgraph graph, Subgraph clip, NodePosition position)
    {
        if (clip.Nodes.Count == 0) throw new InvalidDataException("Copy blocks first.");
        var copy = SubgraphProgram.Parse(new SubgraphProgram(new() { ["clip"] = clip }, []).ToJson()).Functions["clip"];
        var nodes = new Dictionary<string, Node>(graph.Nodes);
        var layout = new Dictionary<string, NodePosition>(graph.Layout ?? []);
        var names = new Dictionary<string, string>();
        static string Unique(string name, IEnumerable<string> used)
        {
            string key = name;
            for (int i = 2; used.Contains(key); i++) key = name + i;
            return key;
        }
        double x = copy.Layout!.Values.Min(p => p.X), y = copy.Layout.Values.Min(p => p.Y);
        var bindings = new Dictionary<string, string>();
        foreach (var (id, node) in copy.Nodes.Where(n => n.Value.Native is "Variable" or "NumberVariable"))
        {
            string key = node.Variable ?? id;
            bindings[key] = Unique(key, nodes.Select(n => n.Value.Variable ?? n.Key).Concat(bindings.Values));
        }
        foreach (var (id, node) in copy.Nodes)
        {
            string key = Unique(id, nodes.Keys);
            names[id] = key;
            var at = copy.Layout[id];
            layout[key] = new(at.X - x + position.X, at.Y - y + position.Y);
            nodes[key] = node with
            {
                PreservePaths = null,
                Variable = Primitive.IsVariable(node.Native) ? bindings.GetValueOrDefault(node.Variable ?? id,
                    node.Variable ?? id) : null,
                Adopt = node.Adopt is { Id: not null } or { Title: not null } ? null : node.Adopt
            };
        }
        string Map(string path) => names[path.Split('.')[0]] + path[path.IndexOf('.')..];
        var comments = new Dictionary<string, string[]>(graph.Comments ?? []);
        foreach (var (text, group) in copy.Comments ?? []) comments[Unique(text, comments.Keys)] = group.Select(id => names[id]).ToArray();
        return graph with { Nodes = nodes, Layout = layout, Comments = comments.Count == 0 ? null : comments,
            Wires = [.. graph.Wires, .. copy.Wires.Select(w => w with { From = Map(w.From), To = Map(w.To) })] };
    }

    public static Subgraph Reroute(SubgraphProgram program, string function, string target, NodePosition position)
    {
        var g = program.Functions[function];
        var w = g.Wires.Single(x => x.To == target);
        if (w.Count != null) throw new InvalidDataException("Expand repeated wires before inserting a reroute.");
        string type = FunctionExtraction.Kind(program, g, w.From) switch
        {
            SignalKind.Number => "NumberReroute", SignalKind.Execution => "ExecReroute", _ => "Reroute"
        };
        string key = "via";
        for (int i = 2; g.Nodes.ContainsKey(key); i++) key = "via" + i;
        var layout = new Dictionary<string, NodePosition>(g.Layout ?? []) { [key] = position };
        return g with { Layout = layout, Nodes = new(g.Nodes) { [key] = new(type) },
            Wires = [.. g.Wires.Where(x => x.To != target), new(w.From, key + ".in.Value"), new(key + ".out.Value", target)] };
    }
}
