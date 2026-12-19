using System.Text.Json;
using System.Xml.Linq;
using LoxoneStudio.Core;

namespace LoxoneStudio.Loxone;

public static class SubgraphCompiler
{
    public static NativeBuild Compile(NativeProject source, SubgraphProgram program)
    {
        var build = program.Pages is { Count: > 0 } || program.PublishedSignals?.Count > 0 || program.DevicePresentation?.Count > 0 || program.StudioPages?.Any(r => r.Items?.Any(w =>
            w.FollowWall == true || w.ShadeSettings?.Count > 0) == true) == true
            ? PageCompiler.Build(source, program, false).Build : CompileCalls(source, program);
        return build with { Project = build.Project.ApplySecurity(program.Security) };
    }

    internal static NativeBuild CompileCalls(NativeProject source, SubgraphProgram program,
        Dictionary<PageCall, Dictionary<string, string>>? trace = null, bool draft = false)
    {
        if (source.Index.FormatVersion != "285" || source.Index.Problems.Count != 0)
            throw new InvalidDataException("A valid native project in format 285 is required.");
        if (trace != null && program.Instances.Count == 0) return new(source, []);
        var boundProgram = program with
        {
            Instances = program.Instances.Select(call =>
            {
                if (!program.Functions.TryGetValue(call.Function, out var definition)) return call;
                var page = source.Index.Pages.FirstOrDefault(p => p.Title == call.Page);
                var design = page == null ? null : program.Pages?.GetValueOrDefault(page.Id);
                string key = "call:" + (call.Anchor?.Id ?? "root");
                var wired = definition.Inputs.Keys.Where(input => design?.Feeds.GetValueOrDefault(key + ".in." + input)?.Sources.Length > 0).ToHashSet();
                var args = ConnectedArguments(definition, call.Args,
                    input => call.Inputs.ContainsKey(input) || wired.Contains(input) ||
                        PublishedInputs.IsDefault(definition, input, call.PublishedOverrides));
                return call with { Args = args, WiredInputs = wired };
            }).ToArray()
        };
        var graphs = Preview(boundProgram, false, draft);
        if (trace != null)
            foreach (var graph in graphs) trace.Add(graph.Instance, []);
        var pages = source.Index.Pages.ToLookup(p => p.Title);
        var edits = new Dictionary<string, Action<XElement>>();
        var hardware = new HardwareEdits(source);
        var routes = new PublishedRoutes(source, program, false);
        foreach (var group in graphs.GroupBy(g => g.Instance.Page))
        {
            var title = group.Key;
            var matches = pages[title].ToArray();
            if (matches.Length != 1)
                throw new InvalidDataException($"Page '{title}' must exist exactly once.");
            string id = matches[0].Id;
            foreach (var graph in group)
                foreach (var (name, binding) in graph.PublishedInputs)
                    graph.PublishedDrivers.Add(name, routes.Resolve(source, program, id, binding));
            foreach (var graph in group)
            {
                var function = program.Functions[graph.Instance.Function];
                void CheckNumbers(Dictionary<string, SignalKind> fields, Dictionary<string, Binding> bindings, bool input)
                {
                    foreach (var (name, kind) in fields.Where(f => f.Value == SignalKind.Number))
                    {
                        if ((input ? graph.InactiveInputs : graph.InactiveOutputs).Contains(name) ||
                            (draft || !input) && !bindings.ContainsKey(name)) continue;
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
            PageGraph Bound(PageGraph graph)
            {
                if (graph.InactiveInputs.Count > 0 || graph.InactiveOutputs.Count > 0)
                    graph = graph with { Instance = graph.Instance with
                    {
                        Inputs = graph.Instance.Inputs.Where(p => !graph.InactiveInputs.Contains(p.Key)).ToDictionary(),
                        Outputs = graph.Instance.Outputs.Where(p => !graph.InactiveOutputs.Contains(p.Key)).ToDictionary()
                    } };
                return graph with { Wires = graph.Wires.Where(w =>
                    (!draft || !w.From.StartsWith("root.in.", StringComparison.Ordinal) || graph.Instance.Inputs.ContainsKey(w.From[8..]) || graph.PublishedDrivers.ContainsKey(w.From[8..])) &&
                    (!w.From.StartsWith("root.in.", StringComparison.Ordinal) || graph.Instance.WiredInputs?.Contains(w.From[8..]) != true || graph.Instance.Inputs.ContainsKey(w.From[8..])) &&
                    (!w.To.StartsWith("root.out.", StringComparison.Ordinal) || graph.Instance.Outputs.ContainsKey(w.To[9..]))).ToArray() };
            }
            var actions = group.Select(graph => hardware.Prepare(id, WiredRoutes.Resolve(source, id, Bound(graph)),
                claimed: claimed, observeBlock: trace == null ? null : trace[graph.Instance].Add)).ToArray();
            edits.Add(id, page => { routes.Attach(id, page); foreach (var apply in actions) apply(page); });
        }
        foreach (var id in routes.Pages) edits.TryAdd(id, page => routes.Attach(id, page));
        var result = source.RewritePages(edits, hardware.Connectors);
        if (routes.Sources.Count > 0) result.Routes = routes;
        return new(result, graphs);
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
        var result = program.Optimize == true ? lowered.Select(GraphOptimizer.Optimize).ToArray() : lowered;
        foreach (var graph in result)
            foreach (var input in graph.PublishedInputs.Keys.Where(k => !graph.Wires.Any(w => w.From == "root.in." + k)).ToArray())
                graph.PublishedInputs.Remove(input);
        return result;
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

    internal static Dictionary<string, JsonElement> ConnectedArguments(Subgraph definition,
        Dictionary<string, JsonElement> args, Func<string, bool> connected)
    {
        if (!definition.Parameters.Values.Any(p => p.ConnectedInput != null)) return args;
        var result = new Dictionary<string, JsonElement>(args);
        foreach (var (name, parameter) in definition.Parameters)
        {
            if (parameter.ConnectedInput is not string input) continue;
            if (parameter.Type != SignalKind.Boolean || !definition.Inputs.ContainsKey(input))
                throw new InvalidDataException($"Parameter {name} must be Boolean and reference an existing input.");
            if (!result.ContainsKey(name)) result[name] = JsonSerializer.SerializeToElement(connected(input));
        }
        return result;
    }

    private sealed class Builder(SubgraphProgram program,
        Dictionary<(string Path, string Setting), string>? origins = null, bool simulation = false, bool draft = false)
    {
        // Bound specialization before expanding the resulting Core functions.
        private int remaining = 100_000;
        private readonly HashSet<string> active = [];
        private readonly Dictionary<string, NativeNode> nodes = [];

        private readonly Dictionary<string, string> physical = [];
        private readonly Dictionary<string, string> functions = [];
        private readonly Dictionary<string, string> reductionTrace = [];
        private readonly HashSet<string> inactive = [];
        private Dictionary<string, string> choices = [];
        private HashSet<string> excluded = [];
        public PageGraph Expand(PageCall call)
        {
            nodes.Clear();
            physical.Clear();
            functions.Clear();
            reductionTrace.Clear();
            inactive.Clear();
            choices = [];
            excluded = [];
            var args = program.Functions.TryGetValue(call.Function, out var definition)
                ? ConnectedArguments(definition, call.Args, input => PublishedInputs.IsWired(call, input) ||
                    PublishedInputs.IsDefault(definition, input, call.PublishedOverrides)) : call.Args;
            var root = Instantiate("root", call.Function, args, "root", call.PublishedOverrides,
                input => PublishedInputs.IsWired(call, input), out var references, true, null);
            var unused = root.Inputs.Where(f => inactive.Contains("root.in." + f.Name)).Select(f => f.Name).ToHashSet();
            var omitted = root.Outputs.Where(f => inactive.Contains("root.out." + f.Name)).Select(f => f.Name).ToHashSet();
            if (!simulation)
            {
                CheckBindings(call.Inputs, root.Inputs.Where(f => !references.ContainsKey(f.Name) &&
                    (call.WiredInputs?.Contains(f.Name) != true || call.Inputs.ContainsKey(f.Name)) &&
                    (!unused.Contains(f.Name) || call.Inputs.ContainsKey(f.Name))).ToArray(), true, draft);
                // A function output may be wired locally, published, or unused.
                // A hardware mapping is only needed when the caller provides one.
                CheckBindings(call.Outputs, root.Outputs.Where(f => !omitted.Contains(f.Name) || call.Outputs.ContainsKey(f.Name)).ToArray(), false, true);
            }
            var flat = Expansion.Expand(new(root, []));
            var blocks = flat.Blocks.Select(b => nodes[b.Path]).ToArray();
            var drivers = flat.Wires.ToDictionary(w => w.To, w => w.From);
            void RequireDriver(string pin)
            {
                if (!drivers.ContainsKey(pin)) throw new InvalidDataException($"Missing driver for {pin}.");
            }
            if (!draft) foreach (var field in root.Outputs.Where(f => !omitted.Contains(f.Name))) RequireDriver($"root.out.{field.Name}");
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
            var signals = flat.SignalSources.ToDictionary(p => p.Key, p => Remap(p.Value, ".out."));
            foreach (var field in root.Inputs) signals.TryAdd("root.in." + field.Name, "root.in." + field.Name);
            foreach (var block in blocks)
                foreach (var field in Primitive.Get(block.NativeType).Block.Outputs)
                    signals.TryAdd(block.Path + ".out." + field.Name, physical[block.Path] + ".out." + field.Name);
            foreach (var (pin, source) in reductionTrace)
                if (signals.TryGetValue(source, out var resolved)) signals[pin] = resolved;
            return new(call, blocks.Select(b => b with { Path = physical[b.Path] }).ToArray(),
                flat.Wires.Select(w => new Wire(Remap(w.From, ".out."), Remap(w.To, ".in."))).ToArray())
                { InactiveInputs = unused, InactiveOutputs = omitted, Choices = choices, Excluded = excluded, PublishedInputs = references,
                    SignalSources = signals, NativePaths = new(physical), FunctionPaths = new(functions) };
        }

        private Function Instantiate(string path, string name, Dictionary<string, JsonElement> args, string prefix,
            Dictionary<string, string>? overrides, Func<string, bool> wired, out Dictionary<string, PublishedInputBinding> references,
            bool exposeConfiguration, string? configurationPrefix)
        {
            if (!program.Functions.TryGetValue(name, out var graph))
                throw new InvalidDataException($"Unknown function '{name}' at {path}.");
            functions.Add(path, name);
            if (!active.Add(name)) throw new InvalidDataException($"Recursive call to {name} at {path}.");
            graph = MappingExpansion.Lower(program, graph);
            remaining -= 1 + graph.Nodes.Count + graph.Wires.Count + graph.Inputs.Count +
                graph.Outputs.Count + graph.Parameters.Count;
            if (remaining < 0 || active.Count > 64)
                throw new InvalidDataException("Subgraph expansion exceeds the size or nesting limit.");

            var values = Bind(path, graph.Parameters, args);
            var original = graph;
            references = PublishedInputs.Resolve(graph, overrides, wired);
            if (graph.PortMinimums is { Count: > 0 } minimums)
            {
                var disabled = new HashSet<string>();
                foreach (var (pin, minimum) in minimums)
                {
                    if (!(pin.StartsWith("in.", StringComparison.Ordinal) && graph.Inputs.ContainsKey(pin[3..]) ||
                          pin.StartsWith("out.", StringComparison.Ordinal) && graph.Outputs.ContainsKey(pin[4..])) ||
                        !values.TryGetValue(minimum.Parameter, out var value) || value.ValueKind != JsonValueKind.Number)
                        throw new InvalidDataException($"Check the numeric port condition for {path}.{pin}.");
                    if (value.GetDecimal() < minimum.Minimum) disabled.Add(pin);
                }
                foreach (var pin in disabled) inactive.Add(path + "." + pin);
                graph = graph with { Wires = graph.Wires.Where(w => !disabled.Contains(w.From) && !disabled.Contains(w.To)).ToArray() };
            }
            if (graph.Nodes.Values.Any(n => Primitive.IsChoice(n.Native) || n.When != null))
            {
                graph = CompileTimeChoices.Select(graph, values, path, choices);
                foreach (var removed in original.Nodes.Keys.Except(graph.Nodes.Keys))
                    excluded.Add(prefix + "." + removed);
            }
            bool reduced = graph.Nodes.Values.Any(n => n.Native == ArrayReduction.NativeType);
            if (reduced)
            {
                var trace = new Dictionary<string, string>();
                graph = ArrayReduction.Lower(graph, values, draft, trace);
                foreach (var (pin, source) in trace) reductionTrace[path + "." + pin] = path + "." + source;
            }
            var children = new List<Instance>();
            var lifted = new Dictionary<string, SignalKind>();
            var liftedWires = new List<Wire>();
            foreach (var (key, node) in graph.Nodes)
            {
                var child = $"{path}.{key}";
                bool exposed = exposeConfiguration && node.ConfigurationEnabled;
                string? caption = node.ConfigurationLabel?.Trim();
                if (caption?.Any(char.IsControl) == true)
                    throw new InvalidDataException($"Invalid configuration label at {child}.");
                string? ConfigurationCaption(string? local) => string.IsNullOrEmpty(configurationPrefix)
                    ? local : configurationPrefix + " / " + (local ?? key);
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
                    bool Connected(string input) => graph.Wires.Any(w => w.To == key + ".in." + input);
                    if (program.Functions.TryGetValue(node.Call, out var childDefinition))
                        passed = ConnectedArguments(childDefinition, passed,
                            input => Connected(input) || PublishedInputs.IsDefault(childDefinition, input, node.PublishedOverrides));
                    var nested = Instantiate(child, node.Call, passed,
                        node.PreservePaths == true ? prefix : $"{prefix}.{key}", node.PublishedOverrides, Connected, out var childReferences,
                        exposed, ConfigurationCaption(string.IsNullOrEmpty(caption) ? key : caption));
                    children.Add(new(key, nested));
                    foreach (var (input, binding) in childReferences)
                    {
                        string liftedName = "$published" + key + "_" + input;
                        while (graph.Inputs.ContainsKey(liftedName) || lifted.ContainsKey(liftedName)) liftedName += "_";
                        lifted.Add(liftedName, binding.Type);
                        references.Add(liftedName, binding);
                        liftedWires.Add(new("in." + liftedName, key + ".in." + input));
                    }
                    continue;
                }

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
                if (Primitive.IsChoice(node.Native))
                {
                    // A function boundary disappears during Core expansion. It also checks
                    // that the selected signal matches the declared type of this choice.
                    string selected = choices[child];
                    children.Add(new(key, new Function(node.Native!, spec.Block.Inputs, spec.Block.Outputs,
                        [], [new("in." + selected, "out.Value")], [])));
                    continue;
                }
                physical.Add(child, $"{prefix}.{key}");
                foreach (var (setting, value) in bound)
                    if (NativeProperties.Setting(node.Native!, setting) is { } field)
                        field.Validate(setting, value.GetDecimal());
                if (node.Native == "AnalogScaler" && bound["Src1"].GetDecimal() == bound["Src2"].GetDecimal())
                    throw new InvalidDataException($"Scaler input points must differ at {child}.");
                nodes.Add(child, new(child, node.Native!, node.Label, node.Adopt, bound)
                    { Variable = node.Variable, Scope = node.Scope ?? Scope.Local, LocalOwner = path, ExplicitSettings = passed.Keys.ToHashSet(),
                        ConfigurationExposed = exposed, ConfigurationCaption = exposed ? ConfigurationCaption(
                            string.IsNullOrEmpty(caption) ? null : caption) : null });
                children.Add(new(key, spec.Block));
            }
            if (reduced || choices.Count > 0 || excluded.Count > 0 || inactive.Count > 0)
            {
                graph = graph with { Wires = graph.Wires.Where(w => !inactive.Contains(path + "." + w.From) &&
                    !inactive.Contains(path + "." + w.To)).ToArray() };
                var used = graph.Wires.Select(w => w.From).ToHashSet();
                var driven = graph.Wires.Select(w => w.To).ToHashSet();
                foreach (var wire in original.Wires)
                {
                    if (wire.From.StartsWith("in.", StringComparison.Ordinal) && !used.Contains(wire.From))
                        inactive.Add(path + "." + wire.From);
                    if (wire.To.StartsWith("out.", StringComparison.Ordinal) && !driven.Contains(wire.To))
                        inactive.Add(path + "." + wire.To);
                }
            }
            active.Remove(name);
            var wires = graph.Wires.Concat(liftedWires).ToArray();
            foreach (var input in references.Keys.Where(k => !wires.Any(w => w.From == "in." + k)).ToArray())
            {
                references.Remove(input);
                inactive.Add(path + ".in." + input);
            }
            return new(name, [.. Ports(graph.Inputs), .. Ports(lifted)], Ports(graph.Outputs), children, wires, []);
        }
    }

    private static Field[] Ports(Dictionary<string, SignalKind> ports) => ports.Select(p =>
        p.Value is SignalKind.Boolean or SignalKind.Number or SignalKind.Text or SignalKind.Execution ? new Field(p.Key, new Scalar(p.Value)) :
        throw new InvalidDataException($"Only Boolean, Number, Text or Execution signals are supported at {p.Key}.")).ToArray();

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
                if (parameter.Options != null && (parameter.Type != SignalKind.Number || !value.TryGetDecimal(out var option) ||
                    option is < int.MinValue or > int.MaxValue || option != decimal.Truncate(option) || !parameter.Options.ContainsKey((int)option)))
                    throw new InvalidDataException($"Choose a listed value for {path}.{key}.");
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
