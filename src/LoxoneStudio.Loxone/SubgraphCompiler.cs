using System.Text.Json;
using System.Xml.Linq;
using LoxoneStudio.Core;

namespace LoxoneStudio.Loxone;

public static class SubgraphCompiler
{
    public static NativeBuild Compile(NativeProject source, SubgraphProgram program) =>
        program.Pages is { Count: > 0 } ? PageCompiler.Build(source, program, false).Build : CompileCalls(source, program);

    internal static NativeBuild CompileCalls(NativeProject source, SubgraphProgram program,
        Dictionary<PageCall, Dictionary<string, string>>? trace = null, bool draft = false)
    {
        if (source.Index.FormatVersion != "285" || source.Index.Problems.Count != 0)
            throw new InvalidDataException("A valid native project in format 285 is required.");
        if (trace != null && program.Instances.Count == 0) return new(source, []);
        var graphs = Preview(program, false, draft);
        if (trace != null)
            foreach (var graph in graphs) trace.Add(graph.Instance, []);
        var pages = source.Index.Pages.ToLookup(p => p.Title);
        var edits = new Dictionary<string, Action<XElement>>();
        var hardware = new HardwareEdits(source);
        foreach (var group in graphs.GroupBy(g => g.Instance.Page))
        {
            var title = group.Key;
            var matches = pages[title].ToArray();
            if (matches.Length != 1)
                throw new InvalidDataException($"Page '{title}' must exist exactly once.");
            string id = matches[0].Id;
            foreach (var graph in group)
            {
                var function = program.Functions[graph.Instance.Function];
                void CheckNumbers(Dictionary<string, SignalKind> fields, Dictionary<string, Binding> bindings, bool input)
                {
                    foreach (var (name, kind) in fields.Where(f => f.Value == SignalKind.Number))
                    {
                        if (draft && !bindings.ContainsKey(name)) continue;
                        var binding = bindings[name];
                        var device = binding.DeviceId ?? source.Hardware.Slot(id, input, binding)?.ReferenceId;
                        if (device != null && !source.Hardware.Channel(device, input, binding.Type).Analog)
                            throw new InvalidDataException($"Page {title} requires an analog channel for {name}.");
                    }
                }
                CheckNumbers(function.Inputs, graph.Instance.Inputs, true);
                CheckNumbers(function.Outputs, graph.Instance.Outputs, false);
            }
            // Rewrite each page once. Distinct calls must own disjoint native objects.
            var claimed = new HashSet<XElement>();
            // Keep the full interface in the projection. Only emit bound hardware in a draft.
            PageGraph Bound(PageGraph graph) => !draft ? graph : graph with
            {
                Wires = graph.Wires.Where(w =>
                    (!w.From.StartsWith("root.in.", StringComparison.Ordinal) || graph.Instance.Inputs.ContainsKey(w.From[8..])) &&
                    (!w.To.StartsWith("root.out.", StringComparison.Ordinal) || graph.Instance.Outputs.ContainsKey(w.To[9..]))).ToArray()
            };
            var actions = group.Select(graph => hardware.Prepare(id, WiredRoutes.Resolve(source, id, Bound(graph)),
                claimed: claimed, observeBlock: trace == null ? null : trace[graph.Instance].Add)).ToArray();
            edits.Add(id, page => { foreach (var apply in actions) apply(page); });
        }
        return new(source.RewritePages(edits, hardware.Connectors), graphs);
    }

    public static IReadOnlyList<PageGraph> Preview(SubgraphProgram program) => Preview(program, false);

    internal static IReadOnlyList<PageGraph> Preview(SubgraphProgram program, bool simulation, bool draft = false)
    {
        if (program.Instances.Count == 0) throw new InvalidDataException("Specify at least one page instance.");
        PageCall.ValidatePages(program.Instances);
        var pages = new List<PageGraph>();
        var builder = new Builder(program, simulation: simulation, draft: draft);
        foreach (var call in program.Instances)
        {
            try
            {
                var graph = builder.Expand(call);
                var repeat = WiredRoutes.RepeatedBlock(graph);
                if (!simulation && (repeat == null) != (call.Anchor == null))
                    throw new InvalidDataException("Repeat requires a matched native block. Use Find matches.");
                pages.Add(graph);
            }
            catch (InvalidDataException ex) { throw new InvalidDataException($"Page {call.DisplayName}: {ex.Message}", ex); }
        }
        var lowered = StudioLowering.Lower(pages);
        foreach (var graph in lowered)
        {
            try { CheckGateCycles(graph.Blocks, graph.Wires); }
            catch (InvalidDataException ex) { throw new InvalidDataException($"Page {graph.Instance.DisplayName}: {ex.Message}", ex); }
        }
        return program.Optimize == true ? lowered.Select(GraphOptimizer.Optimize).ToArray() : lowered;
    }

    // Trace only during import. Each forwarded argument keeps the name of its
    // top-level parameter. Constants and nested defaults have no such source.
    internal static PageGraph TraceParameters(SubgraphProgram program, PageCall call,
        Dictionary<(string Path, string Setting), string>? origins)
    {
        var graph = new Builder(program, origins).Expand(call);
        if (graph.Blocks.Any(b => Primitive.IsStudio(b.NativeType)))
            throw new InvalidDataException("Match native block patterns before adding Studio instructions.");
        return graph;
    }

    private sealed class Builder(SubgraphProgram program,
        Dictionary<(string Path, string Setting), string>? origins = null, bool simulation = false, bool draft = false)
    {
        // Bound specialization before expanding the resulting Core functions.
        private int remaining = 100_000;
        private readonly HashSet<string> active = [];
        private readonly Dictionary<string, NativeNode> nodes = [];

        private readonly Dictionary<string, string> physical = [];
        public PageGraph Expand(PageCall call)
        {
            nodes.Clear();
            physical.Clear();
            var root = Instantiate("root", call.Function, call.Args, "root");
            if (!simulation)
            {
                CheckBindings(call.Inputs, root.Inputs, true, draft);
                CheckBindings(call.Outputs, root.Outputs, false, draft);
            }
            var flat = Expansion.Expand(new(root, []));
            var blocks = flat.Blocks.Select(b => nodes[b.Path]).ToArray();
            var drivers = flat.Wires.ToDictionary(w => w.To, w => w.From);
            void RequireDriver(string pin)
            {
                if (!drivers.ContainsKey(pin)) throw new InvalidDataException($"Missing driver for {pin}.");
            }
            if (!draft) foreach (var field in root.Outputs) RequireDriver($"root.out.{field.Name}");
            foreach (var block in blocks)
                foreach (var pin in Primitive.Get(block.NativeType).RequiredInputs)
                    RequireDriver($"{block.Path}.in.{pin}");

            if (physical.Values.Distinct().Count() != physical.Count)
                throw new InvalidDataException("A node ID conflicts with an extracted block. Use a unique ID.");
            if (origins != null)
            {
                // Imported values are read by physical path, after the extracted
                // call boundary has been removed. Only native settings survive.
                var settings = origins.Where(x => physical.ContainsKey(x.Key.Path)).ToArray();
                origins.Clear();
                foreach (var (key, parameter) in settings)
                    origins.Add((physical[key.Path], key.Setting), parameter);
            }
            string Remap(string pin, string direction)
            {
                int i = pin.LastIndexOf(direction, StringComparison.Ordinal);
                return i < 0 || !physical.TryGetValue(pin[..i], out var mapped) ? pin : mapped + pin[i..];
            }
            return new(call, blocks.Select(b => b with { Path = physical[b.Path] }).ToArray(),
                flat.Wires.Select(w => new Wire(Remap(w.From, ".out."), Remap(w.To, ".in."))).ToArray());
        }

        private Function Instantiate(string path, string name, Dictionary<string, JsonElement> args, string prefix)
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
                        {
                            if (graph.Parameters.GetValueOrDefault(param)?.Inherit == true) continue;
                            throw new InvalidDataException($"Unknown parameter ${param} at {child}.{arg}.");
                        }
                        passed.Add(arg, value);
                        if (origins != null)
                        {
                            string? origin = path == "root" ? param : origins.GetValueOrDefault((path, param));
                            if (origin != null) origins.Add((child, arg), origin);
                        }
                    }
                    else passed.Add(arg, expression);
                }
                if ((node.Variable != null || node.Scope != null) && !Primitive.IsVariable(node.Native))
                    throw new InvalidDataException($"Only variable nodes support storage at {child}.");
                if (node.Variable != null && (string.IsNullOrWhiteSpace(node.Variable) || node.Variable.Any(char.IsControl)))
                    throw new InvalidDataException($"Invalid variable name at {child}.");
                if (Primitive.IsStudio(node.Native) && node.Adopt != null)
                    throw new InvalidDataException($"Studio instructions cannot adopt blocks at {child}.");
                if (node.Call != null)
                {
                    if (node.Label != null || node.Adopt != null)
                        throw new InvalidDataException($"Only native nodes support label and adopt at {child}.");
                    children.Add(new(key, Instantiate(child, node.Call, passed,
                        node.PreservePaths == true ? prefix : $"{prefix}.{key}")));
                    continue;
                }

                physical.Add(child, $"{prefix}.{key}");
                var spec = Primitive.Get(node.Native!);
                if (node.Adopt is { Repeat: true, Wired: false })
                    throw new InvalidDataException($"Repeat requires wired matching at {child}.");
                if (node.Adopt is { Wired: true } selector &&
                    (selector.Id != null || selector.Title != null || selector.Remanent != null))
                    throw new InvalidDataException($"Wired matching cannot be combined with another selector at {child}.");
                if (node.Label != null && (string.IsNullOrWhiteSpace(node.Label) || node.Label.Any(char.IsControl)))
                    throw new InvalidDataException($"Invalid label at {child}.");
                if (node.Adopt?.Remanent != null && !spec.Keys.Contains("Remanence"))
                    throw new InvalidDataException($"Invalid remanence selector at {child}.");
                var settings = spec.Parameters;
                if (passed.ContainsKey("Remanence") && spec.Keys.Contains("Remanence"))
                    settings = new(settings) { ["Remanence"] = new(SignalKind.Boolean) };
                var bound = Bind(child, settings, passed);
                if (node.Native == "AutoJalousie")
                    foreach (var (keyName, value) in bound) ShadingSettings.Validate(keyName, value.GetDecimal());
                if (node.Native == "AnalogScaler" && bound["Src1"].GetDecimal() == bound["Src2"].GetDecimal())
                    throw new InvalidDataException($"Scaler input points must differ at {child}.");
                nodes.Add(child, new(child, node.Native!, node.Label, node.Adopt, bound)
                    { Variable = node.Variable, Scope = node.Scope ?? Scope.Local, LocalOwner = path });
                children.Add(new(key, spec.Block));
            }
            active.Remove(name);
            return new(name, Ports(graph.Inputs), Ports(graph.Outputs), children, graph.Wires, []);
        }
    }

    private static Field[] Ports(Dictionary<string, SignalKind> ports) => ports.Select(p =>
        p.Value is SignalKind.Boolean or SignalKind.Number or SignalKind.Execution ? new Field(p.Key, new Scalar(p.Value)) :
        throw new InvalidDataException($"Only Boolean, Number or Execution signals are supported at {p.Key}.")).ToArray();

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
                    SignalKind.Number => value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out _),
                    SignalKind.Duration => value.ValueKind == JsonValueKind.Number &&
                        value.TryGetDecimal(out var seconds) && seconds > 0,
                    _ => false
                };
                if (!valid) throw new InvalidDataException($"Expected {parameter.Type} at {path}.{key} (durations must be positive seconds).");
            }
            if (parameter.Default.ValueKind != JsonValueKind.Undefined) Check(parameter.Default);
            var value = args.GetValueOrDefault(key, parameter.Default);
            if (value.ValueKind == JsonValueKind.Undefined && parameter.Inherit == true) continue;
            if (value.ValueKind == JsonValueKind.Undefined)
                throw new InvalidDataException($"Missing argument {path}.{key}.");
            Check(value);
            result.Add(key, value);
        }
        return result;
    }

    private static void CheckBindings(Dictionary<string, Binding> bindings, IReadOnlyList<Field> fields, bool input, bool draft)
    {
        if (draft) fields = fields.Where(f => bindings.ContainsKey(f.Name)).ToArray();
        var names = fields.Select(f => f.Name).ToHashSet();
        if (!names.SetEquals(bindings.Keys))
            throw new InvalidDataException($"Expected {(input ? "input" : "output")} bindings for [{string.Join(", ", names)}].");
        foreach (var field in fields)
        {
            if (field.Type is Scalar { Kind: SignalKind.Execution })
                throw new InvalidDataException($"Use Event or Pulse between hardware and execution pin {field.Name}.");
            if (field.Type is Scalar { Kind: SignalKind.Number } && bindings[field.Name].Pin != (input ? "AQ" : "AI"))
                throw new InvalidDataException($"Use an analog reference for {field.Name}.");
        }
        foreach (var (name, binding) in bindings)
            if (string.IsNullOrWhiteSpace(binding.Type) ||
                !(input ? binding.Pin is "Q" or "AQ" : binding.Pin is "I" or "AI"))
                throw new InvalidDataException($"Invalid reference binding for {name}.");
    }

    // Only a stateful native block can break a feedback loop.
    internal static void CheckGateCycles(IReadOnlyList<NativeNode> blocks, IReadOnlyList<Wire> wires)
    {
        var degree = blocks.Where(b => Primitive.Arithmetic(b.NativeType) ||
            b.NativeType is "And" or "Or" or "Not" or "AnalogScaler").ToDictionary(b => b.Path, _ => 0);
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
