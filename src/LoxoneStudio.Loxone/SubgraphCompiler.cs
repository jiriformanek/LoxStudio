using System.Text.Json;
using System.Xml.Linq;
using LoxoneStudio.Core;

namespace LoxoneStudio.Loxone;

public static class SubgraphCompiler
{
    public static NativeBuild Compile(NativeProject source, SubgraphProgram program)
    {
        if (source.Index.FormatVersion != "285" || source.Index.Problems.Count != 0)
            throw new InvalidDataException("A valid native project in format 285 is required.");
        var graphs = Preview(program);
        var pages = source.Index.Pages.ToLookup(p => p.Title);
        var edits = new Dictionary<string, Action<XElement>>();
        var hardware = new HardwareEdits(source);
        foreach (var graph in graphs)
        {
            var title = graph.Instance.Page;
            var matches = pages[title].ToArray();
            if (matches.Length != 1)
                throw new InvalidDataException($"Page '{title}' must exist exactly once.");
            edits.Add(matches[0].Id, hardware.Prepare(matches[0].Id, graph));
        }
        return new(source.RewritePages(edits, hardware.Connectors), graphs);
    }

    public static IReadOnlyList<PageGraph> Preview(SubgraphProgram program)
    {
        if (program.Instances.Count == 0) throw new InvalidDataException("Specify at least one page instance.");
        var seen = new HashSet<string>();
        var pages = new List<PageGraph>();
        var builder = new Builder(program);
        foreach (var call in program.Instances)
        {
            if (string.IsNullOrWhiteSpace(call.Page) || !seen.Add(call.Page))
                throw new InvalidDataException($"Invalid or duplicate page '{call.Page}'.");
            try { pages.Add(builder.Expand(call)); }
            catch (InvalidDataException ex) { throw new InvalidDataException($"Page {call.Page}: {ex.Message}", ex); }
        }
        return pages;
    }

    // Trace only during import. Each forwarded argument keeps the name of its
    // top-level parameter. Constants and nested defaults have no such source.
    internal static PageGraph TraceParameters(SubgraphProgram program, PageCall call,
        Dictionary<(string Path, string Setting), string> origins) =>
        new Builder(program, origins).Expand(call);

    private sealed class Builder(SubgraphProgram program,
        Dictionary<(string Path, string Setting), string>? origins = null)
    {
        // Bound specialization before expanding the resulting Core functions.
        private int remaining = 100_000;
        private readonly HashSet<string> active = [];
        private readonly Dictionary<string, NativeNode> nodes = [];

        public PageGraph Expand(PageCall call)
        {
            nodes.Clear();
            var root = Instantiate("root", call.Function, call.Args);
            CheckBindings(call.Inputs, root.Inputs, true);
            CheckBindings(call.Outputs, root.Outputs, false);
            var flat = Expansion.Expand(new(root, []));
            var blocks = flat.Blocks.Select(b => nodes[b.Path]).ToArray();
            var drivers = flat.Wires.ToDictionary(w => w.To, w => w.From);
            void RequireDriver(string pin)
            {
                if (!drivers.ContainsKey(pin)) throw new InvalidDataException($"Missing driver for {pin}.");
            }
            foreach (var field in root.Outputs) RequireDriver($"root.out.{field.Name}");
            foreach (var block in blocks)
                foreach (var pin in Primitive.Get(block.NativeType).RequiredInputs)
                    RequireDriver($"{block.Path}.in.{pin}");
            CheckGateCycles(blocks, flat.Wires);
            return new(call, blocks, flat.Wires);
        }

        private Function Instantiate(string path, string name, Dictionary<string, JsonElement> args)
        {
            if (!program.Functions.TryGetValue(name, out var graph))
                throw new InvalidDataException($"Unknown function '{name}' at {path}.");
            if (!active.Add(name)) throw new InvalidDataException($"Recursive call to {name} at {path}.");
            remaining -= 1 + graph.Nodes.Count + graph.Wires.Count + graph.Inputs.Count +
                graph.Outputs.Count + graph.Parameters.Count;
            if (remaining < 0 || active.Count > 64)
                throw new InvalidDataException("Subgraph expansion exceeds the size or nesting limit.");

            var values = Bind(path, graph.Parameters, args);
            var children = new List<Instance>();
            foreach (var (key, node) in graph.Nodes)
            {
                var child = $"{path}.{key}";
                if (string.IsNullOrWhiteSpace(key) || key.IndexOfAny(['.', '[', ']']) >= 0 ||
                    (node.Native is null) == (node.Call is null))
                    throw new InvalidDataException($"Expected a named node with exactly one native or call at {child}.");
                var passed = new Dictionary<string, JsonElement>();
                foreach (var (arg, expression) in node.Args)
                {
                    if (expression.ValueKind == JsonValueKind.String && expression.GetString() is ['$', .. var param])
                    {
                        if (!values.TryGetValue(param, out var value))
                            throw new InvalidDataException($"Unknown parameter ${param} at {child}.{arg}.");
                        passed.Add(arg, value);
                        if (origins != null)
                        {
                            string? origin = path == "root" ? param : origins.GetValueOrDefault((path, param));
                            if (origin != null) origins.Add((child, arg), origin);
                        }
                    }
                    else passed.Add(arg, expression);
                }
                if (node.Call != null)
                {
                    if (node.Label != null || node.Adopt != null)
                        throw new InvalidDataException($"Only native nodes support label and adopt at {child}.");
                    children.Add(new(key, Instantiate(child, node.Call, passed)));
                    continue;
                }

                var spec = Primitive.Get(node.Native!);
                if (node.Label != null && (string.IsNullOrWhiteSpace(node.Label) || node.Label.Any(char.IsControl)))
                    throw new InvalidDataException($"Invalid label at {child}.");
                if (node.Adopt?.Remanent != null && !spec.Keys.Contains("Remanence"))
                    throw new InvalidDataException($"Invalid remanence selector at {child}.");
                var settings = spec.Parameters;
                if (passed.ContainsKey("Remanence") && spec.Keys.Contains("Remanence"))
                    settings = new(settings) { ["Remanence"] = new(SignalKind.Boolean) };
                nodes.Add(child, new(child, node.Native!, node.Label, node.Adopt, Bind(child, settings, passed)));
                children.Add(new(key, spec.Block));
            }
            active.Remove(name);
            return new(name, Ports(graph.Inputs), Ports(graph.Outputs), children, graph.Wires, []);
        }
    }

    private static Field[] Ports(Dictionary<string, SignalKind> ports) => ports.Select(p =>
        p.Value == SignalKind.Boolean ? new Field(p.Key, new Scalar(p.Value)) :
        throw new InvalidDataException($"Only Boolean signals are supported at {p.Key}.")).ToArray();

    private static Dictionary<string, JsonElement> Bind(string path, Dictionary<string, Parameter> parameters,
        Dictionary<string, JsonElement> args)
    {
        foreach (var key in args.Keys)
            if (!parameters.ContainsKey(key)) throw new InvalidDataException($"Unknown argument {path}.{key}.");
        var result = new Dictionary<string, JsonElement>();
        foreach (var (key, parameter) in parameters)
        {
            if (string.IsNullOrWhiteSpace(key) || key.StartsWith('$'))
                throw new InvalidDataException($"Invalid parameter name at {path}.");
            void Check(JsonElement value)
            {
                bool valid = parameter.Type switch
                {
                    SignalKind.Boolean => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                    SignalKind.Duration => value.ValueKind == JsonValueKind.Number &&
                        value.TryGetDecimal(out var seconds) && seconds > 0,
                    _ => false
                };
                if (!valid) throw new InvalidDataException($"Expected {parameter.Type} at {path}.{key} (durations must be positive seconds).");
            }
            if (parameter.Default.ValueKind != JsonValueKind.Undefined) Check(parameter.Default);
            var value = args.GetValueOrDefault(key, parameter.Default);
            if (value.ValueKind == JsonValueKind.Undefined)
                throw new InvalidDataException($"Missing argument {path}.{key}.");
            Check(value);
            result.Add(key, value);
        }
        return result;
    }

    private static void CheckBindings(Dictionary<string, Binding> bindings, IReadOnlyList<Field> fields, bool input)
    {
        var names = fields.Select(f => f.Name).ToHashSet();
        if (!names.SetEquals(bindings.Keys))
            throw new InvalidDataException($"Expected {(input ? "input" : "output")} bindings for [{string.Join(", ", names)}].");
        foreach (var (name, binding) in bindings)
            if (string.IsNullOrWhiteSpace(binding.Type) ||
                !(input ? binding.Pin is "Q" or "AQ" : binding.Pin is "I" or "AI"))
                throw new InvalidDataException($"Invalid reference binding for {name}.");
    }

    // Only a stateful native block can break a feedback loop.
    private static void CheckGateCycles(NativeNode[] blocks, IReadOnlyList<Wire> wires)
    {
        var degree = blocks.Where(b => b.NativeType is "And" or "Or" or "Not").ToDictionary(b => b.Path, _ => 0);
        var edges = new Dictionary<string, List<string>>();
        foreach (var wire in wires)
        {
            if (wire.From.StartsWith("root.in.", StringComparison.Ordinal) ||
                wire.To.StartsWith("root.out.", StringComparison.Ordinal)) continue;
            var from = wire.From[..wire.From.LastIndexOf(".out.", StringComparison.Ordinal)];
            var to = wire.To[..wire.To.LastIndexOf(".in.", StringComparison.Ordinal)];
            if (!degree.ContainsKey(from) || !degree.ContainsKey(to)) continue;
            if (!edges.TryGetValue(from, out var next)) edges.Add(from, next = []);
            next.Add(to);
            degree[to]++;
        }
        var ready = new Queue<string>(degree.Where(p => p.Value == 0).Select(p => p.Key));
        while (ready.TryDequeue(out var gate))
            if (edges.TryGetValue(gate, out var next))
                foreach (var target in next)
                    if (--degree[target] == 0) ready.Enqueue(target);
        if (degree.Any(p => p.Value > 0)) throw new InvalidDataException("Circular wiring between logic gates.");
    }
}
