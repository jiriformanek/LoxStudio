using System.Text.Json;
using LoxoneStudio.Core;

namespace LoxoneStudio.Loxone;

public static class PatternDraft
{
    // Build a reusable function with no device IDs. The existing matcher must
    // rediscover the original bindings and reproduce every native connection.
    public static Subgraph Create(NativeProject project, PatternMatch match)
    {
        var index = project.Index;
        var center = index.Objects[match.Center];
        var nodes = new Dictionary<string, Node>();
        var keys = new Dictionary<string, string>();
        var parameters = new Dictionary<string, Parameter>();
        var wires = new List<Wire>();
        var graph = new Subgraph([], [], nodes, wires) { Parameters = parameters };
        static string Unique<T>(string stem, Dictionary<string, T> names)
        {
            string key = stem;
            for (int i = 2; names.ContainsKey(key); i++) key = stem + i;
            return key;
        }
        foreach (var id in match.Nodes)
        {
            var obj = index.Objects[id];
            if (obj.PageId != center.PageId) throw new InvalidDataException("This pattern spans multiple pages.");
            var spec = Primitive.Get(obj.Type);
            var name = Unique(char.ToLowerInvariant(obj.Type[0]) + obj.Type[1..], nodes);
            keys.Add(id, name);
            var node = new Node(obj.Type, Adopt: new(Wired: true, Repeat: id == center.Id));
            nodes.Add(name, node);
            void Argument(string key, SignalKind kind)
            {
                string parameter = Unique(key, parameters);
                parameters.Add(parameter, new(kind));
                node.Args.Add(key, JsonSerializer.SerializeToElement("$" + parameter));
            }
            foreach (var (key, p) in spec.Parameters)
            {
                if (p.Inherit == true && project.Hardware.Port(id, key)?.DefaultValue == null) continue;
                if (key == "Input2" && project.Hardware.Port(id, key) is { } pin && project.Hardware.Drivers(pin.Id).Any())
                    continue;
                Argument(key, p.Type);
            }
            if (spec.Keys.Contains("Remanence")) Argument("Remanence", SignalKind.Boolean);
        }

        var template = new SubgraphProgram(new() { ["Draft"] = graph }, []);
        var inputs = new Dictionary<string, string>();
        var counts = new Dictionary<string, int>();
        foreach (var edge in index.Connections)
        {
            bool internalFrom = keys.TryGetValue(edge.Source.ObjectId, out var source);
            bool internalTo = keys.TryGetValue(edge.Target.ObjectId, out var target);
            if (!internalFrom && !internalTo) continue;
            var a = index.Objects[edge.Source.ObjectId];
            var b = index.Objects[edge.Target.ObjectId];
            // Memory publishes its value to device references elsewhere in the house.
            // These consumers stay outside this function and are never rewritten.
            if (a.Type == "Memory" && b.Type == "InputRef" && b.ReferenceId == a.Id) continue;
            string from = $"{source}.out.{edge.Source.Key}";
            string to = $"{target}.in.{edge.Target.Key}";
            if (internalTo)
            {
                var field = Primitive.Get(b.Type).Block.Inputs.FirstOrDefault(p => p.Name == edge.Target.Key);
                if (field == null) throw new InvalidDataException($"Unsupported input {b.Type}.{edge.Target.Key}.");
                if (field.Type is FixedArray)
                {
                    int i = counts.GetValueOrDefault(to);
                    counts[to] = i + 1;
                    to += $"[{i}]";
                }
            }
            if (internalFrom && !Primitive.Get(a.Type).Block.Outputs.Any(p => p.Name == edge.Source.Key))
                throw new InvalidDataException($"Unsupported output {a.Type}.{edge.Source.Key}.");
            if (!internalFrom)
            {
                if (a.Type != "InputRef") throw new InvalidDataException($"The pattern also needs an upstream {a.Type} block.");
                if (!inputs.TryGetValue(edge.Source.Id, out var key))
                {
                    key = Unique(edge.Target.Key, graph.Inputs);
                    graph.Inputs.Add(key, FunctionExtraction.Kind(template, graph, to));
                    inputs.Add(edge.Source.Id, key);
                }
                from = "in." + key;
            }
            if (!internalTo)
            {
                if (b.Type != "OutputRef") throw new InvalidDataException($"The pattern also drives {b.Type}.");
                var key = Unique(edge.Source.Key, graph.Outputs);
                graph.Outputs.Add(key, FunctionExtraction.Kind(template, graph, from));
                to = "out." + key;
            }
            wires.Add(new(from, to));
        }
        var probe = new PageCall(match.Location, "Draft", [], []) { Anchor = new(center.Id, center.Type) };
        var verified = WiringMatcher.Import(project, template, probe);
        foreach (var (key, value) in verified.Args) parameters[key] = parameters[key] with { Default = value };
        return graph;
    }
}
