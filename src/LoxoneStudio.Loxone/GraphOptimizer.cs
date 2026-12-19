using System.Text.Json;
using LoxoneStudio.Core;

namespace LoxoneStudio.Loxone;

public sealed record ResourceEstimate(int Blocks, int Connections, int Connectors, int Stateful, int Imported);
public sealed record OptimizationReport(ResourceEstimate Before, ResourceEstimate After);

public static class GraphOptimizer
{
    private static bool Pure(NativeNode b) => b.Adopt == null && b.Label == null &&
        (Primitive.Arithmetic(b.NativeType) || b.NativeType is "And" or "Or" or "Not" or "AnalogScaler");

    public static OptimizationReport Estimate(SubgraphProgram program)
    {
        static ResourceEstimate Cost(IReadOnlyList<PageGraph> pages)
        {
            var blocks = pages.SelectMany(p => p.Blocks).ToArray();
            return new(blocks.Length, pages.Sum(g => g.Wires.Count),
                blocks.Sum(b => Primitive.Get(b.NativeType).Keys.Length),
                blocks.Count(b => b.NativeType is "Monoflop" or "OnPulseDelay" or "RSFlipFlop" or
                    "AMemory" or "AnalogThresholdTrigger" or "Memory" or "LongClick" or "MultiClick"),
                blocks.Count(b => b.Adopt != null || Primitive.Get(b.NativeType).Imported));
        }
        if (program.Instances.Count == 0 && program.Functions.Count > 0)
            program = program with { Instances = [new("Estimate", program.Functions.Keys.First(), [], [])] };
        var original = SubgraphCompiler.Preview(program with { Optimize = false }, true);
        return new(Cost(original), Cost(original.Select(Optimize).ToArray()));
    }

    internal static PageGraph Optimize(PageGraph graph)
    {
        var blocks = graph.Blocks.ToDictionary(b => b.Path);
        var inputs = graph.Wires.ToDictionary(w => w.To, w => w.From);
        var aliases = new Dictionary<string, string>();
        var constants = new Dictionary<string, decimal>();
        var shared = new Dictionary<(string Type, string First, string Second), string>();
        var outgoing = graph.Wires.ToLookup(w => w.From);
        var pure = graph.Blocks.Where(Pure).ToDictionary(b => b.Path);
        var pending = pure.Keys.ToDictionary(path => path, _ => 0);
        static string? Owner(string path, string marker)
        {
            int i = path.LastIndexOf(marker, StringComparison.Ordinal);
            return i < 0 ? null : path[..i];
        }
        foreach (var w in graph.Wires)
            if (Owner(w.From, ".out.") is string from && pure.ContainsKey(from) &&
                Owner(w.To, ".in.") is string to && pure.ContainsKey(to)) pending[to]++;
        var queue = new Queue<string>(pending.Where(p => p.Value == 0).Select(p => p.Key));
        while (queue.TryDequeue(out var path))
        {
            var node = blocks[path];
            var type = node.NativeType;
            var spec = Primitive.Get(type);
            string output = path + ".out." + spec.Block.Outputs.Single().Name;
            foreach (var w in outgoing[output])
                if (Owner(w.To, ".in.") is string target && pending.ContainsKey(target) && --pending[target] == 0)
                    queue.Enqueue(target);

            string Source(string pin)
            {
                if (!inputs.TryGetValue(path + ".in." + pin, out var from)) return "";
                return aliases.GetValueOrDefault(from, from);
            }
            decimal? Known(string pin, string source) => source.Length == 0 ?
                node.Settings.TryGetValue(pin, out var value) ? value.GetDecimal() : null :
                constants.TryGetValue(source, out var n) ? n : null;

            if (type == "AnalogScaler") continue;
            bool arithmetic = Primitive.Arithmetic(type);
            string left = arithmetic ? "Input1" : type == "Not" ? "I" : "I1";
            string right = arithmetic ? "Input2" : "I2";
            var a = Source(left);
            var b = Source(right);
            decimal? x = Known(left, a), y = Known(right, b);
            decimal? result = null;
            string? substitute = null;
            if (type == "Not" && x.HasValue) result = x == 0 ? 1 : 0;
            if (type is "And" or "Or")
            {
                decimal identity = type == "And" ? 1 : 0;
                if (x == 1 - identity || y == 1 - identity) result = 1 - identity;
                else if (a == b || y == identity) substitute = a;
                else if (x == identity) substitute = b;
            }
            if (arithmetic && x.HasValue && y.HasValue)
                result = type switch
                {
                    "Add" => x + y, "Sub" => x - y, "Mult" => x * y,
                    "Greater" => x > y ? 1 : 0, "Less" => x < y ? 1 : 0,
                    "GreaterEqual" => x >= y ? 1 : 0, "LessEqual" => x <= y ? 1 : 0,
                    "Equal" => x == y ? 1 : 0, _ => null
                };
            if (result.HasValue)
            {
                constants[output] = result.Value;
                string folded = output.EndsWith(".AQ", StringComparison.Ordinal) ? "Add" : "Greater";
                blocks[path] = node with { NativeType = folded, Settings = new()
                {
                    ["Input1"] = JsonSerializer.SerializeToElement(result.Value),
                    ["Input2"] = JsonSerializer.SerializeToElement(0)
                }};
                inputs.Remove(path + ".in." + left);
                inputs.Remove(path + ".in." + right);
            }
            else if (substitute == null)
            {
                string Key(string source, decimal? value) => value.HasValue ?
                    "#" + value.Value.ToString("G29", System.Globalization.CultureInfo.InvariantCulture) : source;
                string first = Key(a, x), second = Key(b, y);
                if (type is "And" or "Or" or "Mult" or "Add" or "Equal" && string.CompareOrdinal(first, second) > 0)
                    (first, second) = (second, first);
                var signature = (type, first, second);
                if (!shared.TryAdd(signature, output)) substitute = shared[signature];
            }
            if (substitute != null)
            {
                aliases[output] = substitute;
                if (constants.TryGetValue(substitute, out var value)) constants[output] = value;
            }
        }

        // Every stateful, labelled or adopted block remains a root, even if a
        // reader lives on a different native page or outside the Blueprint.
        var live = graph.Blocks.Where(b => !Pure(b)).Select(b => b.Path).ToHashSet();
        var work = new Queue<string>(live);
        var wires = new List<Wire>();
        var byTarget = inputs.ToLookup(p => Owner(p.Key, ".in.") ?? "");
        work.Enqueue("");
        while (work.TryDequeue(out var target))
            foreach (var (pin, from) in byTarget[target])
            {
                var driver = aliases.GetValueOrDefault(from, from);
                wires.Add(new(driver, pin));
                if (Owner(driver, ".out.") is string path && blocks.ContainsKey(path) && live.Add(path)) work.Enqueue(path);
            }
        return graph with { Blocks = graph.Blocks.Where(n => live.Contains(n.Path)).Select(n => blocks[n.Path]).ToArray(),
            Wires = wires, SignalSources = graph.SignalSources.ToDictionary(p => p.Key, p => aliases.GetValueOrDefault(p.Value, p.Value)) };
    }
}
