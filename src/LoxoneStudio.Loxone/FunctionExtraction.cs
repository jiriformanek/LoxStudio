using System.Text.Json;
using LoxoneStudio.Core;

namespace LoxoneStudio.Loxone;

public static class FunctionExtraction
{
    internal static SignalKind Kind(SubgraphProgram program, Subgraph graph, string path)
    {
        var parts = path.Split('.');
        if (parts.Length == 2) return (parts[0] == "in" ? graph.Inputs : graph.Outputs)[parts[1]];
        var node = graph.Nodes[parts[0]];
        bool input = parts[1] == "in";
        if (node.Native == MappingExpansion.NativeType && node.Expansion != null)
            return (input ? graph.Outputs : graph.Inputs)[parts[2]];
        if (node.Call is string call)
        {
            var fn = program.Functions[call];
            return (input ? fn.Inputs : fn.Outputs)[parts[2]];
        }
        var block = Primitive.Get(node.Native!).Block;
        var field = (input ? block.Inputs : block.Outputs).Single(f => f.Name == parts[2].Split('[')[0]);
        return ((Scalar)(field.Type is FixedArray array ? array.Element : field.Type)).Kind;
    }

    public static SubgraphProgram Extract(SubgraphProgram source, string function, IEnumerable<string> selection, string name)
    {
        var program = SubgraphProgram.Parse(source.ToJson());
        if (string.IsNullOrWhiteSpace(name) || name.StartsWith('$') || name.IndexOfAny(['.', '[', ']']) >= 0 ||
            name.Any(char.IsControl) || program.Functions.ContainsKey(name))
            throw new InvalidDataException("Choose a new function name without dots or brackets.");
        var graph = program.Functions[function];
        var selected = selection.ToHashSet();
        if (selected.Count == 0 || !selected.IsSubsetOf(graph.Nodes.Keys))
            throw new InvalidDataException("Select at least one existing node.");
        if (selected.Any(id => graph.Nodes[id].Native == MappingExpansion.NativeType))
            throw new InvalidDataException("Keep Expand Mapping at the function interface when extracting internal logic.");
        string Unique(string hint, IEnumerable<string> taken)
        {
            var set = taken.ToHashSet();
            string candidate = hint;
            for (int i = 2; set.Contains(candidate); i++) candidate = hint + i;
            return candidate;
        }
        var id = Unique(name, graph.Nodes.Keys.Append("in").Append("out"));
        var call = new Node(Call: name) { PreservePaths = true,
            ExposeConfiguration = selected.Any(key => graph.Nodes[key].ConfigurationEnabled) };
        var inside = new List<Wire>();
        var outside = new List<Wire>();
        var child = new Subgraph([], [], [], inside);
        var ports = new Dictionary<string, string>();
        foreach (var wire in graph.Wires)
        {
            bool from = selected.Contains(wire.From.Split('.')[0]);
            bool to = selected.Contains(wire.To.Split('.')[0]);
            if (from == to) { (from ? inside : outside).Add(wire); continue; }
            if (wire.Count != null || wire.From.Contains("[]") || wire.To.Contains("[]"))
                throw new InvalidDataException("Expand repeated wires before extracting across their boundary.");
            if (!ports.TryGetValue(wire.From, out var port))
            {
                var fields = from ? child.Outputs : child.Inputs;
                var sourcePin = wire.From.Split('.')[^1].Split('[')[0];
                port = Unique(sourcePin, fields.Keys);
                fields.Add(port, Kind(program, graph, wire.From));
                ports.Add(wire.From, port);
                if (from) inside.Add(new(wire.From, "out." + port));
                else outside.Add(new(wire.From, id + ".in." + port));
            }
            if (from) outside.Add(new(id + ".out." + port, wire.To));
            else inside.Add(new("in." + port, wire.To));
        }
        var forwarded = new Dictionary<string, string>();
        foreach (var key in graph.Nodes.Keys.Where(selected.Contains).ToArray())
        {
            var node = graph.Nodes[key];
            if (node.When is { } guard)
            {
                if (!forwarded.TryGetValue(guard.Parameter, out var parameter))
                {
                    parameter = Unique(guard.Parameter, child.Parameters.Keys);
                    child.Parameters.Add(parameter, graph.Parameters[guard.Parameter]);
                    call.Args.Add(parameter, JsonSerializer.SerializeToElement("$" + guard.Parameter));
                    forwarded.Add(guard.Parameter, parameter);
                }
                node = node with { When = guard with { Parameter = parameter } };
            }
            if (Primitive.IsVariable(node.Native) && (node.Scope ?? Scope.Local) == Scope.Local &&
                graph.Nodes.Any(p => !selected.Contains(p.Key) && Primitive.IsVariable(p.Value.Native) &&
                    (p.Value.Scope ?? Scope.Local) == Scope.Local &&
                    (p.Value.Variable ?? p.Key) == (node.Variable ?? key)))
                throw new InvalidDataException("Include all readers and the writer of a local variable, or use Instance scope.");
            foreach (var (arg, expression) in node.Args.ToArray())
            {
                string parameter;
                if (expression.ValueKind == JsonValueKind.String && expression.GetString() is ['$', .. var outer])
                {
                    if (!forwarded.TryGetValue(outer, out parameter!))
                    {
                        parameter = Unique(outer, child.Parameters.Keys);
                        child.Parameters.Add(parameter, graph.Parameters[outer]);
                        forwarded.Add(outer, parameter);
                        call.Args.Add(parameter, expression);
                    }
                }
                else
                {
                    var type = node.Call != null ? program.Functions[node.Call].Parameters[arg].Type :
                        arg == "Remanence" ? SignalKind.Boolean : Primitive.Get(node.Native!).Parameters[arg].Type;
                    parameter = Unique(arg, child.Parameters.Keys);
                    child.Parameters.Add(parameter, new(type, expression));
                }
                node.Args[arg] = JsonSerializer.SerializeToElement("$" + parameter);
            }
            child.Nodes.Add(key, node);
            graph.Nodes.Remove(key);
        }
        graph.Nodes.Add(id, call);
        if (graph.Layout is { } layout)
        {
            var moved = layout.Where(p => selected.Contains(p.Key)).ToArray();
            if (moved.Length > 0)
            {
                double x = moved.Min(p => p.Value.X), y = moved.Min(p => p.Value.Y);
                foreach (var pair in moved) layout.Remove(pair.Key);
                layout[id] = new(x, y);
                child = child with { Layout = moved.ToDictionary(p => p.Key, p =>
                    new NodePosition(p.Value.X - x + 284, p.Value.Y - y)) };
            }
        }
        program.Functions[function] = graph with { Wires = outside };
        program.Functions.Add(name, child);
        return program;
    }
}
