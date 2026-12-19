using System.Text;
using System.Text.Json;
using LoxoneStudio.Core;

namespace LoxoneStudio.Loxone;

// A declarative language for one function. It never evaluates C# or shell input.
public static class BlueprintCode
{
    private static Dictionary<string, string> Fields(SubgraphProgram program, string function)
    {
        var graph = program.Functions[function];
        var paths = new Dictionary<string, string>();
        void Add(string prefix, Subgraph fn, bool input)
        {
            if ((input ? fn.InputGroups : fn.OutputGroups) == null) return;
            foreach (var key in (input ? fn.Inputs : fn.Outputs).Keys.Where(k => PortGroups.Member(fn, input, k)))
            {
                if (paths.Count >= 100_000) throw new InvalidDataException("Too many structured pins.");
                paths.Add(prefix + key, prefix + PortGroups.Display(key));
            }
            foreach (var group in ReferencePort.List(fn, input))
                foreach (var (key, field) in group.Fields.Zip(ReferencePort.Names(group.Type)))
                    paths[prefix + key] = prefix + group.Name + "." + field;
        }
        Add("in.", graph, true);
        Add("out.", graph, false);
        foreach (var (key, node) in graph.Nodes)
            if (node.Call is string call && program.Functions.TryGetValue(call, out var fn))
            {
                Add(key + ".in.", fn, true);
                Add(key + ".out.", fn, false);
            }
        return paths;
    }

    private static readonly JsonSerializerOptions Compact = new(SubgraphProgram.Options) { WriteIndented = false };
    private static string Quote(string s) => s.Length > 0 && !s.Any(c => char.IsWhiteSpace(c) || c == '"')
        ? s : JsonSerializer.Serialize(s);

    public static string Write(SubgraphProgram program, string function)
    {
        var g = PortGroups.Definitions(program).Functions[function];
        var text = new StringBuilder();
        void Line(params string[] parts) => text.AppendLine(string.Join(" ", parts));
        foreach (var (key, kind) in g.Inputs)
            Line("input", Quote(key), kind.ToString() + (g.PublishedInputs?.GetValueOrDefault(key) is string publication ? " published " + Quote(publication) : ""));
        foreach (var (key, kind) in g.InputGroups ?? []) Line("input", Quote(key), kind);
        if (MappingExpansion.InputOf(g) is { } mappingInput) Line("mappingInput", Quote(mappingInput.Name), Quote(mappingInput.Type));
        foreach (var (key, kind) in g.Outputs) Line("output", Quote(key), kind.ToString());
        foreach (var (key, kind) in g.OutputGroups ?? []) Line("output", Quote(key), kind);
        foreach (var (key, spec) in g.Parameters)
            Line("param", Quote(key), spec.Type.ToString() + (spec.Default.ValueKind == JsonValueKind.Undefined ?
                spec.Inherit == true ? " inherit" : "" : " = " + spec.Default.GetRawText()));
        text.AppendLine();
        foreach (var (id, node) in g.Nodes)
        {
            Line(node.Native == null ? "call" : "block", Quote(id), Quote(node.Native ?? node.Call!));
            if (node.When is { } guard) Line("  when", Quote(guard.Parameter), guard.Value ? "true" : "false");
            foreach (var (key, value) in node.Args)
                Line("  arg", Quote(key), "=", value.ValueKind == JsonValueKind.String ? Quote(value.GetString()!) : value.GetRawText());
            foreach (var (key, publication) in node.PublishedOverrides ?? []) Line("  publishedOverride", Quote(key), Quote(publication));
            if (node.Label != null) Line("  label", Quote(node.Label));
            if (node.ExposeConfiguration is bool exposed)
                Line("  configuration", exposed ? "true" : "false",
                    node.ConfigurationLabel == null ? "" : Quote(node.ConfigurationLabel));
            if (node.Variable != null) Line("  variable", Quote(node.Variable));
            if (node.Scope != null) Line("  scope", node.Scope.ToString()!);
            if (node.PreservePaths is bool preserve) Line("  preservePaths", preserve ? "true" : "false");
            if (node.WindowInput is bool window) Line("  windowInput", window ? "true" : "false");
            if (node.Expansion != null) Line("  mappingExpansion", JsonSerializer.Serialize(node.Expansion, Compact));
            if (node.Adopt != null) Line("  adopt", JsonSerializer.Serialize(node.Adopt, Compact));
        }
        text.AppendLine();
        var paths = Fields(program, function);
        foreach (var wire in g.Wires)
            Line("wire", Quote(paths.GetValueOrDefault(wire.From, wire.From)), "->",
                Quote(paths.GetValueOrDefault(wire.To, wire.To)) + (wire.Count is int count ? " " + count : ""));
        return text.ToString();
    }

    public static SubgraphProgram Read(SubgraphProgram program, string function, string code)
    {
        if (code.Length > 2_000_000) throw new InvalidDataException("Function source is too large.");
        var copy = SubgraphProgram.Parse(program.ToJson());
        var old = copy.Functions[function];
        var inputs = new Dictionary<string, string>();
        var outputs = new Dictionary<string, string>();
        var defaults = new Dictionary<string, string>();
        var graph = old with { Inputs = [], Outputs = [], Nodes = [], Wires = [], Parameters = [], PublishedInputs = defaults,
            InputGroups = inputs, OutputGroups = outputs };
        var wires = new List<Wire>();
        var lines = code.Replace("\r", "").Split('\n');
        string? current = null;
        for (int i = 0; i < lines.Length; i++)
        {
            string rest = lines[i].Trim();
            if (rest.Length == 0 || rest.StartsWith("//", StringComparison.Ordinal)) continue;
            string Next()
            {
                if (rest.Length == 0) throw new InvalidDataException("Missing word.");
                int end;
                string token;
                if (rest[0] == '"')
                {
                    for (end = 1; end < rest.Length && rest[end] != '"'; end++)
                        if (rest[end] == '\\') end++;
                    if (end >= rest.Length) throw new InvalidDataException("Unclosed quotation mark.");
                    token = JsonSerializer.Deserialize<string>(rest[..++end])!;
                }
                else
                {
                    end = 0;
                    while (end < rest.Length && !char.IsWhiteSpace(rest[end])) end++;
                    token = rest[..end];
                }
                rest = rest[end..].TrimStart();
                return token;
            }
            JsonElement Value(bool reference)
            {
                if (Next() != "=") throw new InvalidDataException("Expected = followed by a value.");
                var token = Next();
                if (reference && token.StartsWith('$')) return JsonSerializer.SerializeToElement(token);
                var value = JsonSerializer.Deserialize<JsonElement>(token);
                if (value.ValueKind is not (JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False))
                    throw new InvalidDataException("A literal must be a number or Boolean.");
                return value;
            }
            try
            {
                var op = Next();
                switch (op)
                {
                    case "input":
                    case "output":
                        var name = Next();
                        var kind = Next();
                        if (kind is "Boolean" or "Number" or "Text" or "Execution")
                            (op == "input" ? graph.Inputs : graph.Outputs).Add(name, Enum.Parse<SignalKind>(kind));
                        else (op == "input" ? inputs : outputs).Add(name, kind);
                        if (rest.Length > 0 && op == "input" && (kind is "Boolean" or "Number"))
                        {
                            if (Next() != "published") throw new InvalidDataException("Expected published followed by a publication ID.");
                            defaults.Add(name, Next());
                        }
                        break;
                    case "mappingInput":
                        graph = graph with { MappingInput = new(Next(), Next()) };
                        break;
                    case "param":
                        var key = Next();
                        var type = Next();
                        if (type is not ("Duration" or "Boolean" or "Number")) throw new InvalidDataException("Invalid parameter type.");
                        bool inherit = rest.Trim() == "inherit";
                        if (inherit) Next();
                        graph.Parameters.Add(key, new(Enum.Parse<SignalKind>(type), rest.Length > 0 ? Value(false) : default)
                            { Inherit = inherit ? true : null, Caption = old.Parameters.GetValueOrDefault(key)?.Caption,
                                NativeSetting = old.Parameters.GetValueOrDefault(key)?.NativeSetting,
                                Unit = old.Parameters.GetValueOrDefault(key)?.Unit,
                                Options = old.Parameters.GetValueOrDefault(key)?.Options,
                                ConnectedInput = old.Parameters.GetValueOrDefault(key)?.ConnectedInput,
                                Help = old.Parameters.GetValueOrDefault(key)?.Help });
                        break;
                    case "block":
                    case "call":
                        current = Next();
                        var target = Next();
                        if (op == "block") _ = Primitive.Get(target);
                        else if (!copy.Functions.ContainsKey(target)) throw new InvalidDataException("Unknown function " + target);
                        if (current is "in" or "out" || current.IndexOfAny(['.', '[', ']']) >= 0)
                            throw new InvalidDataException("Invalid block name.");
                        var declared = op == "block" ? new Node(target) : new Node(Call: target);
                        var previous = old.Nodes.GetValueOrDefault(current);
                        bool same = previous != null && previous.Native == declared.Native && previous.Call == declared.Call;
                        graph.Nodes.Add(current, declared with
                        {
                            ExposeConfiguration = same ? previous!.ExposeConfiguration : false,
                            ConfigurationLabel = same ? previous!.ConfigurationLabel : null
                        });
                        break;
                    case "wire":
                        var from = Next();
                        if (Next() != "->") throw new InvalidDataException("Expected ->.");
                        wires.Add(new(from, Next(), rest.Length == 0 ? null : int.Parse(Next())));
                        break;
                    default:
                        if (current == null) throw new InvalidDataException("Expected a declaration.");
                        var node = graph.Nodes[current];
                        switch (op)
                        {
                            case "arg": node.Args.Add(Next(), Value(true)); break;
                            case "publishedOverride":
                                var overrides = node.PublishedOverrides ?? [];
                                overrides.Add(Next(), Next());
                                node = node with { PublishedOverrides = overrides };
                                break;
                            case "when": node = node with { When = new(Next(), bool.Parse(Next())) }; break;
                            case "label": node = node with { Label = Next() }; break;
                            case "configuration":
                                node = node with { ExposeConfiguration = bool.Parse(Next()), ConfigurationLabel = rest.Length > 0 ? Next() : null };
                                break;
                            case "scope": node = node with { Scope = Enum.Parse<Scope>(Next()) }; break;
                            case "variable": node = node with { Variable = Next() }; break;
                            case "preservePaths": node = node with { PreservePaths = bool.Parse(Next()) }; break;
                            case "adopt":
                                node = node with { Adopt = JsonSerializer.Deserialize<Selection>(rest, Compact)
                                    ?? throw new InvalidDataException("Missing selector.") };
                                rest = "";
                                break;
                            case "windowInput": node = node with { WindowInput = bool.Parse(Next()) }; break;
                            case "mappingExpansion":
                                node = node with { Expansion = JsonSerializer.Deserialize<MappingExpansion>(rest, Compact)
                                    ?? throw new InvalidDataException("Missing mapping expansion.") };
                                rest = "";
                                break;
                            default: throw new InvalidDataException("Unknown instruction " + op);
                        }
                        graph.Nodes[current] = node;
                        break;
                }
                if (rest.Length > 0) throw new InvalidDataException("Unexpected text " + rest);
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException or FormatException or InvalidDataException or OverflowException)
            { throw new InvalidDataException($"Line {i + 1} — {ex.Message}", ex); }
        }
        copy.Functions[function] = graph with { Category = old.Category, PublishedInputs = defaults.Count == 0 ? null : defaults, InputGroups = inputs.Count == 0 ? null : inputs,
            OutputGroups = outputs.Count == 0 ? null : outputs,
            Layout = old.Layout?.Where(p => p.Key is "in" or "out" or "$published" || graph.Nodes.ContainsKey(p.Key)).ToDictionary() };
        var result = SubgraphProgram.Parse(copy.ToJson());
        graph = result.Functions[function];
        if (graph.PortTooltips is { } tips)
        {
            var ports = graph.Inputs.Keys.Concat(inputs.Keys).Select(k => "in." + k)
                .Concat(graph.Outputs.Keys.Concat(outputs.Keys).Select(k => "out." + k));
            foreach (var removed in tips.Keys.Except(ports).ToArray()) tips.Remove(removed);
            if (tips.Count == 0) graph = graph with { PortTooltips = null };
        }
        var expanded = new List<Wire>();
        var paths = Fields(result, function).ToDictionary(p => p.Value, p => p.Key);
        string Resolve(string pin) => paths.GetValueOrDefault(pin, pin);
        foreach (var wire in wires)
        {
            if (!wire.From.EndsWith(".*", StringComparison.Ordinal))
            {
                expanded.Add(wire with { From = Resolve(wire.From), To = Resolve(wire.To) });
                continue;
            }
            if (!wire.To.EndsWith(".*", StringComparison.Ordinal) || wire.Count != null)
                throw new InvalidDataException("Use matching .* suffixes for structured wires.");
            string stem = wire.From[..^2], destination = wire.To[..^2];
            string[] Members(string prefix) => paths.Keys.Where(k => k.StartsWith(prefix + ".", StringComparison.Ordinal) ||
                k.StartsWith(prefix + "[", StringComparison.Ordinal)).Select(k => k[prefix.Length..]).ToArray();
            var fields = Members(stem);
            if (fields.Length == 0 || !fields.ToHashSet().SetEquals(Members(destination)))
                throw new InvalidDataException("Structured wires require matching field names.");
            if (expanded.Count + fields.Length > 100_000) throw new InvalidDataException("Too many wires.");
            foreach (var field in fields) expanded.Add(new(Resolve(stem + field), Resolve(destination + field)));
        }
        result.Functions[function] = graph = graph with { Wires = expanded };
        var seen = new HashSet<string>();
        foreach (var w in expanded.Where(w => w.Count == null))
        {
            try
            {
                if (MappingExpansion.IsPort(w.From) || MappingExpansion.IsPort(w.To))
                {
                    if (MappingExpansion.Find(graph, false) is not { } mapping || w.From != MappingExpansion.Input ||
                        w.To != mapping.Key + ".in." + MappingExpansion.Port || !seen.Add(w.To))
                        throw new InvalidDataException("Connect the typed mapping input to Expand Mapping.");
                    continue;
                }
                if (!(w.From.StartsWith("in.", StringComparison.Ordinal) || w.From.Contains(".out.", StringComparison.Ordinal)) ||
                    !(w.To.StartsWith("out.", StringComparison.Ordinal) || w.To.Contains(".in.", StringComparison.Ordinal)))
                    throw new InvalidDataException("A wire must start at a source and end at a destination.");
                if (!seen.Add(w.To) || FunctionExtraction.Kind(result, graph, w.From) != FunctionExtraction.Kind(result, graph, w.To))
                    throw new InvalidDataException($"Conflicting driver or incompatible types at {w.To}.");
            }
            catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
            { throw new InvalidDataException($"Unknown endpoint in {w.From} → {w.To}.", ex); }
        }
        _ = MappingExpansion.Lower(result, graph);
        return result;
    }
}
