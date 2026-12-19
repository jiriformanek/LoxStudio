using System.Text.Json;
using LoxoneStudio.Core;

namespace LoxoneStudio.Loxone;

// A count-aware compile-time reduction. Its inputs are ordinary Boolean
// signals; the expansion creates the minimal native OR chain for that count.
internal static class ArrayReduction
{
    internal const string NativeType = "AnyTrue";
    internal const int Maximum = 1024;

    internal static int Capacity(Node node)
    {
        var value = node.Args.GetValueOrDefault("Capacity", JsonSerializer.SerializeToElement(8));
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int size) || size is < 1 or > Maximum)
            throw new InvalidDataException("Any True capacity must be a whole number between 1 and 1024.");
        return size;
    }

    internal static string[] Pins(Node node) => Enumerable.Range(0, Capacity(node)).Select(n => $"Values[{n}]").ToArray();

    internal static Subgraph Lower(Subgraph graph, Dictionary<string, JsonElement> values, bool draft,
        Dictionary<string, string>? trace = null)
    {
        var reductions = graph.Nodes.Where(p => p.Value.Native == NativeType).ToArray();
        if (reductions.Length == 0) return graph;
        var nodes = new Dictionary<string, Node>(graph.Nodes);
        var wires = graph.Wires.ToList();
        foreach (var (key, node) in reductions)
        {
            var countValue = node.Args.GetValueOrDefault("Count", JsonSerializer.SerializeToElement(Capacity(node)));
            if (countValue.ValueKind == JsonValueKind.String && countValue.GetString() is ['$', .. var parameter])
                countValue = values.GetValueOrDefault(parameter);
            if (countValue.ValueKind != JsonValueKind.Number || !countValue.TryGetInt32(out int count) || count < 1 || count > Capacity(node))
                throw new InvalidDataException($"Choose a count from 1 to {Capacity(node)} for {key}.");
            string inputPrefix = key + ".in.";
            string output = key + ".out.Q";
            var inputs = wires.Where(w => w.To.StartsWith(inputPrefix, StringComparison.Ordinal)).ToLookup(w => w.To);
            var sources = new List<string>();
            var names = Pins(node);
            for (int n = 0; n < count; n++)
            {
                var candidates = inputs[inputPrefix + names[n]].ToArray();
                if (candidates.Length != 1)
                {
                    if (draft && candidates.Length == 0) continue;
                    throw new InvalidDataException($"Wire {key}.{names[n]} before compiling this array.");
                }
                sources.Add(candidates[0].From);
                if (trace != null) trace[inputPrefix + names[n]] = candidates[0].From;
            }
            if (inputs.Any(g => !names.Contains(g.Key[inputPrefix.Length..])))
                throw new InvalidDataException($"Check the array input slots on {key}.");
            var order = nodes.Keys.ToArray();
            var gates = new List<string>();
            var generatedWires = new List<Wire>();
            nodes.Remove(key);
            wires.RemoveAll(w => w.To.StartsWith(inputPrefix, StringComparison.Ordinal));
            string? result = sources.FirstOrDefault();
            // Preserve the first gate ID. A previously exported reduction can
            // therefore retain the same native identity when its count changes.
            for (int n = 1; n < sources.Count; n++)
            {
                string gate = n == 1 ? key : key + (n + 1);
                if (!nodes.TryAdd(gate, new("Or", Label: n == 1 ? node.Label ?? "Any true" : $"Any of first {n + 1} inputs")))
                    throw new InvalidDataException($"{key} expansion conflicts with node {gate}.");
                gates.Add(gate);
                generatedWires.Add(new(result!, gate + ".in.I1"));
                generatedWires.Add(new(sources[n], gate + ".in.I2"));
                result = gate + ".out.Q";
            }
            wires = wires.Where(w => w.From != output || result != null)
                .Select(w => w.From == output ? w with { From = result! } : w).ToList();
            wires.AddRange(generatedWires);
            if (trace != null && result != null) trace[output] = result;
            nodes = order.SelectMany(id => id == key ? gates : (IEnumerable<string>)[id]).ToDictionary(id => id, id => nodes[id]);
        }
        return graph with { Nodes = nodes, Wires = wires };
    }

    // Replace the exact generated lighting timeout reduction while keeping
    // the rest of the user's reusable function and every public signal intact.
    internal static Subgraph SimplifyLegacyTimeout(Subgraph graph)
    {
        if (graph.Nodes.GetValueOrDefault("active")?.Native != "Or" || graph.Parameters.GetValueOrDefault("lightCount")?.Type != SignalKind.Number)
            return graph;
        var names = new[] { "main", "wall" }.Concat(Enumerable.Range(3, 18).Select(n => "light" + n)).ToArray();
        if (names.Any(n => graph.Inputs.GetValueOrDefault(n) != SignalKind.Boolean)) return graph;
        var generated = new HashSet<string> { "active" };
        var expected = new HashSet<Wire> { new("in.main", "active.in.I1"), new("in.wall", "active.in.I2") };
        for (int n = 3; n <= 20; n++)
        {
            string key = "active" + n;
            if (graph.Nodes.GetValueOrDefault(key)?.Native != "Or") return graph;
            generated.Add(key);
            expected.Add(new(n == 3 ? "active.out.Q" : $"active{n - 1}.out.Q", key + ".in.I1"));
            expected.Add(new($"in.light{n}", key + ".in.I2"));
        }
        for (int n = 1; n < 20; n++)
        {
            string key = "count" + n;
            if (graph.Nodes.GetValueOrDefault(key) is not { Native: "IfNumberEquals" } selector ||
                selector.Args.GetValueOrDefault("Selection").ValueKind != JsonValueKind.String ||
                selector.Args["Selection"].GetString() != "$lightCount" ||
                selector.Args.GetValueOrDefault("Equals").ValueKind != JsonValueKind.Number ||
                !selector.Args["Equals"].TryGetInt32(out int selected) || selected != n) return graph;
            generated.Add(key);
            expected.Add(new(n == 1 ? "in.main" : n == 2 ? "active.out.Q" : $"active{n}.out.Q", key + ".in.Then"));
            expected.Add(new(n == 19 ? "active20.out.Q" : $"count{n + 1}.out.Value", key + ".in.Else"));
        }
        static string Owner(string path) => path.Split('.', 2)[0];
        var inner = graph.Wires.Where(w => generated.Contains(Owner(w.To)) || generated.Contains(Owner(w.From)) && w.From != "count1.out.Value").ToHashSet();
        if (!inner.SetEquals(expected)) return graph;
        string? title = graph.Nodes["active"].Label;
        return graph with
        {
            Nodes = graph.Nodes.Where(p => p.Key == "active" || !generated.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Key == "active"
                ? new(NativeType, Label: title) { Args = new() { ["Capacity"] = JsonSerializer.SerializeToElement(20), ["Count"] = JsonSerializer.SerializeToElement("$lightCount") } }
                : p.Value),
            Wires = [.. graph.Wires.Where(w => !inner.Contains(w)).Select(w => w.From == "count1.out.Value" ? w with { From = "active.out.Q" } : w),
                .. names.Select((pin, n) => new Wire("in." + pin, $"active.in.Values[{n}]"))],
            Layout = new() { ["in"] = new(0, 0), ["active"] = new(300, 0), ["absence"] = new(300, 240),
                ["idle"] = new(600, 150), ["select"] = new(860, 0), ["cancel"] = new(1160, 210), ["timer"] = new(1460, 0), ["out"] = new(1740, 0) },
            Connectors = graph.Connectors?.Where(c => !generated.Contains(Owner(c.From)) && !generated.Contains(Owner(c.To))).ToArray()
        };
    }
}
