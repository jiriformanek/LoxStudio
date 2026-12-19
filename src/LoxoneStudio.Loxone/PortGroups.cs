using LoxoneStudio.Core;

namespace LoxoneStudio.Loxone;

// A single layout for the UI, compiler, simulator and individual hardware bindings.
// The JSON stores the declarations. Derived leaves are recreated on every load.
public static class PortGroups
{
    internal static bool Member(Subgraph graph, bool input, string name) =>
        (input ? graph.InputGroups : graph.OutputGroups)?.Keys.Any(k =>
            graph.GroupFields?.GetValueOrDefault((input ? "in." : "out.") + k) is { } fields
                ? fields.Contains(name) : name.StartsWith(k + "__", StringComparison.Ordinal)) == true;

    public static string Display(string name) => System.Text.RegularExpressions.Regex.Replace(name, @"__(\d+)(?=__|$)", "[$1]").Replace("__", ".");

    internal static SubgraphProgram Definitions(SubgraphProgram program)
    {
        if (program.Functions.Values.All(g => g.InputGroups == null && g.OutputGroups == null)) return program;
        static Subgraph Strip(Subgraph g) => g with
        {
            Inputs = g.Inputs.Where(p => !Member(g, true, p.Key)).ToDictionary(),
            Outputs = g.Outputs.Where(p => !Member(g, false, p.Key)).ToDictionary()
        };
        return program with { Functions = program.Functions.ToDictionary(p => p.Key, p => Strip(p.Value)) };
    }

    private static void Identifier(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || !char.IsLetter(name[0]) ||
            name.Contains("__") || name.Any(c => !char.IsLetterOrDigit(c) && c != '_'))
            throw new InvalidDataException($"Use a simple name for '{name}' without double underscores.");
    }

    internal static SubgraphProgram Expand(SubgraphProgram program)
    {
        int budget = 100_000;
        void Add(Dictionary<string, SignalKind> pins, string name, string type, int depth)
        {
            if (--budget < 0 || depth > 24) throw new InvalidDataException("Recursive or oversized structured port.");
            if (type.EndsWith(']') && type.LastIndexOf('[') is int start && start > 0)
            {
                if (!int.TryParse(type[(start + 1)..^1], out int length) || length is < 1 or > 1024)
                    throw new InvalidDataException("Array length must be between 1 and 1024.");
                for (int i = 0; i < length; i++) Add(pins, $"{name}__{i}", type[..start], depth + 1);
            }
            else if (type is "Number" or "Boolean" or "Text" or "Execution")
            {
                if (!pins.TryAdd(name, Enum.Parse<SignalKind>(type)))
                    throw new InvalidDataException($"Duplicate field {name}.");
            }
            else
            {
                if (program.Types == null || !program.Types.TryGetValue(type, out var fields) || fields.Count == 0)
                    throw new InvalidDataException($"Unknown or empty structure '{type}'.");
                foreach (var (key, field) in fields)
                {
                    Identifier(key);
                    Add(pins, name + "__" + key, field, depth + 1);
                }
            }
        }
        foreach (var type in program.Types?.Keys.AsEnumerable() ?? [])
        {
            Identifier(type);
            if (Enum.GetNames<SignalKind>().Contains(type)) throw new InvalidDataException("Reserved type name " + type);
            Add([], "test", type, 0);
        }
        void ExpandPins(Subgraph graph, bool input)
        {
            var ports = input ? graph.Inputs : graph.Outputs;
            var groups = input ? graph.InputGroups : graph.OutputGroups;
            if (groups == null) return;
            foreach (var (name, type) in groups)
            {
                Identifier(name);
                if (type is "Number" or "Boolean" or "Text" or "Execution" ||
                    ports.Keys.Any(k => k == name || k.StartsWith(name + "__", StringComparison.Ordinal)))
                    throw new InvalidDataException($"Invalid or conflicting port group '{name}'.");
                if (ReferencePort.BuiltIn(type) && program.Types?.ContainsKey(type) != true)
                {
                    if (type == "Window" && (!input || groups.Values.Count(v => v == type) > 1))
                        throw new InvalidDataException("A function accepts one Window input.");
                    var port = ReferencePort.Create(graph, input, name, type);
                    foreach (var field in port.Fields) Add(ports, field, ReferencePort.FieldKind(type).ToString(), 0);
                }
                else Add(ports, name, type, 0);
            }
        }
        foreach (var graph in program.Functions.Values)
        {
            ExpandPins(graph, true);
            ExpandPins(graph, false);
        }
        return program;
    }

    public static SubgraphProgram WithTypes(SubgraphProgram program, Dictionary<string, Dictionary<string, string>> types)
    {
        var next = SubgraphProgram.Parse((program with { Types = types }).ToJson());
        foreach (var (name, graph) in next.Functions)
        {
            var old = program.Functions[name];
            foreach (bool input in new[] { true, false })
            {
                var before = input ? old.Inputs : old.Outputs;
                var after = input ? graph.Inputs : graph.Outputs;
                foreach (var (key, kind) in before)
                    if (Member(old, input, key) && (!after.TryGetValue(key, out var updated) || updated != kind))
                    {
                        string port = (input ? "in." : "out.") + key;
                        if (graph.Wires.Any(w => w.To == port || w.From == port) ||
                            program.Instances.Any(c => c.Function == name && (input ? c.Inputs : c.Outputs).ContainsKey(key)) ||
                            program.Functions.Values.Any(g => g.Nodes.Any(n => n.Value.Call == name &&
                                g.Wires.Any(w => w.To == n.Key + "." + port || w.From == n.Key + "." + port))))
                            throw new InvalidDataException($"Disconnect {name}.{key} before removing or changing it.");
                    }
            }
        }
        return next;
    }
}
