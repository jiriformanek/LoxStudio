using System.Text.Json;
using LoxoneStudio.Core;

namespace LoxoneStudio.Loxone;

// Specialize one call before instantiating its children. The same definition may be
// used with different options on one page. Never mutate the library graph.
internal static class CompileTimeChoices
{
    internal static Subgraph Select(Subgraph graph, Dictionary<string, JsonElement> values, string path,
        Dictionary<string, string> decisions)
    {
        static string Owner(string pin) => pin.Split('.', 2)[0];
        var incoming = graph.Wires.ToLookup(w => Owner(w.To));
        var selectors = graph.Nodes.Where(p => Primitive.IsChoice(p.Value.Native)).Select(p => p.Key).ToHashSet();
        var excluded = new HashSet<string>();
        foreach (var (id, node) in graph.Nodes)
        {
            if (node.When is not { } condition) continue;
            if (!values.TryGetValue(condition.Parameter, out var value) ||
                value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new InvalidDataException($"Choose a Boolean parameter for {path}.{id}. Check ${condition.Parameter}.");
            if (value.GetBoolean() != condition.Value) excluded.Add(id);
            else decisions[path + "." + id] = condition.Value ? "Then" : "Else";
        }

        // Only nodes feeding choices are candidates for removal. A shared producer,
        // independent logic or a variable writer may still be needed elsewhere.
        var candidates = new HashSet<string>();
        var queue = new Queue<string>(selectors.Concat(excluded));
        while (queue.TryDequeue(out var id))
        {
            if (!candidates.Add(id)) continue;
            foreach (var wire in incoming[id]) queue.Enqueue(Owner(wire.From));
        }

        string SelectPin(string id)
        {
            var node = graph.Nodes[id];
            var key = path + "." + id;
            JsonElement Read(string argument)
            {
                var value = node.Args.GetValueOrDefault(argument, Primitive.Get(node.Native!).Parameters[argument].Default);
                if (value.ValueKind == JsonValueKind.String && value.GetString() is ['$', .. var parameter] && !values.TryGetValue(parameter, out value))
                    throw new InvalidDataException($"Unknown or unset parameter ${parameter} at {key}.");
                return value;
            }
            bool selected;
            if (node.Native == "IfNumberEquals")
            {
                var value = Read("Selection");
                var comparison = Read("Equals");
                if (value.ValueKind != JsonValueKind.Number || comparison.ValueKind != JsonValueKind.Number ||
                    !value.TryGetDecimal(out var number) || !comparison.TryGetDecimal(out var expected))
                    throw new InvalidDataException($"Expected numeric values at {key}.");
                selected = number == expected;
            }
            else
            {
                var value = Read("Condition");
                if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    throw new InvalidDataException($"Expected a Boolean condition at {key}.");
                selected = value.GetBoolean();
            }
            string branch = selected ? "Then" : "Else";
            decisions[key] = branch;
            string pin = id + ".in." + branch;
            if (!incoming[id].Any(w => w.To == pin && !excluded.Contains(Owner(w.From))))
                throw new InvalidDataException($"Wire {key}.{branch} for this parameter setting.");
            return pin;
        }

        queue.Enqueue("out");
        foreach (var (id, node) in graph.Nodes)
            if (!candidates.Contains(id) || node.Native is "Variable" or "NumberVariable") queue.Enqueue(id);
        var live = new HashSet<string>();
        var keep = new HashSet<Wire>();
        while (queue.TryDequeue(out var id))
        {
            if (excluded.Contains(id) || !live.Add(id)) continue;
            var pin = selectors.Contains(id) ? SelectPin(id) : null;
            foreach (var wire in incoming[id])
            {
                if (pin != null && wire.To != pin || excluded.Contains(Owner(wire.From))) continue;
                keep.Add(wire);
                queue.Enqueue(Owner(wire.From));
            }
        }
        return graph with
        {
            Nodes = graph.Nodes.Where(n => live.Contains(n.Key)).ToDictionary(),
            Wires = graph.Wires.Where(w => keep.Contains(w) || !graph.Nodes.ContainsKey(Owner(w.To)) && Owner(w.To) != "out").ToArray()
        };
    }
}
