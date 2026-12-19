namespace LoxoneStudio.Core;

public sealed record Storage(string Path, SignalKind Kind, Scope Scope, bool Remanent);
public sealed record Block(string Path, string NativeType);
public sealed record ExpandedGraph(IReadOnlyList<Block> Blocks, IReadOnlyList<Wire> Wires,
    IReadOnlyList<Storage> Storage)
{
    // Resolved function-boundary aliases for editor debugging. The native
    // graph still consists exclusively of the flattened blocks and wires.
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<string, string> SignalSources { get; init; } = new Dictionary<string, string>();
}

/// <summary>Expand fixed arrays, structures and functions before native code generation.</summary>
public static class Expansion
{
    public static ExpandedGraph Expand(StudioProgram program, int maxItems = 100_000)
    {
        var builder = new Builder(maxItems);
        builder.AddVariables("global", program.Globals, global: true);
        builder.Visit("root", program.Root);
        return builder.Finish();
    }

    private sealed class Builder(int remaining)
    {
        private readonly List<Block> blocks = [];
        private readonly List<Storage> storage = [];
        private readonly HashSet<Definition> active = new(ReferenceEqualityComparer.Instance);
        // A function boundary aliases its consumer pin to the upstream producer.
        // Native inputs and root outputs are the only final destinations.
        private readonly Dictionary<string, string> drivers = [];
        private readonly List<string> sinks = [];
        private readonly HashSet<string> boundaries = [];

        private void Reserve(int depth)
        {
            if (--remaining < 0 || depth > 128)
                throw new InvalidDataException("Expansion exceeds the configured size or nesting limit.");
        }

        private static void CheckName(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(['.', '[', ']']) >= 0)
                throw new InvalidDataException($"Invalid graph identifier '{name}'.");
        }

        private IEnumerable<(string Path, SignalKind Kind)> Leaves(string path, SignalType type, int depth = 0)
        {
            Reserve(depth);
            switch (type)
            {
                case Scalar scalar:
                    yield return (path, scalar.Kind);
                    break;
                case Structure s when s.Fields.Count > 0:
                    var names = new HashSet<string>();
                    foreach (var field in s.Fields)
                    {
                        CheckName(field.Name);
                        if (!names.Add(field.Name)) throw new InvalidDataException($"Duplicate field in {s.Name}.");
                        foreach (var leaf in Leaves($"{path}.{field.Name}", field.Type, depth + 1))
                            yield return leaf;
                    }
                    break;
                case FixedArray a when a.Length > 0:
                    for (int i = 0; i < a.Length; i++)
                        foreach (var leaf in Leaves($"{path}[{i}]", a.Element, depth + 1))
                            yield return leaf;
                    break;
                default:
                    throw new InvalidDataException($"Empty or unsupported type at {path}.");
            }
        }

        public void AddVariables(string path, IReadOnlyList<Variable> variables, bool global)
        {
            var names = new HashSet<string>();
            foreach (var variable in variables)
            {
                CheckName(variable.Name);
                if (!names.Add(variable.Name) || global != (variable.Scope == Scope.Global))
                    throw new InvalidDataException($"Invalid variable scope or duplicate name at {path}.{variable.Name}.");
                if (variable.Scope == Scope.Local && variable.Remanent)
                    throw new InvalidDataException("A call-local value cannot persist across restarts. Use instance or global storage.");
                foreach (var (key, kind) in Leaves($"{path}.{variable.Name}", variable.Type))
                {
                    if (kind == SignalKind.Execution) throw new InvalidDataException("Cannot store execution flow.");
                    storage.Add(new(key, kind, variable.Scope, variable.Remanent));
                }
            }
        }

        public void Visit(string path, Definition definition)
        {
            Reserve(active.Count);
            CheckName(definition.Name);
            if (definition is NativeBlock)
            {
                blocks.Add(new(path, definition.Name));
                return;
            }
            if (definition is not Function function || !active.Add(function))
                throw new InvalidDataException($"Recursive or unknown definition at {path}.");
            AddVariables(path, function.Variables, global: false);
            var sources = new PinIndex();
            var targets = new PinIndex();

            void Ports(string prefix, IReadOnlyList<Field> fields, bool source, bool final = false)
            {
                var map = source ? sources : targets;
                var names = new HashSet<string>();
                foreach (var field in fields)
                {
                    CheckName(field.Name);
                    if (!names.Add(field.Name)) throw new InvalidDataException($"Duplicate port {path}.{prefix}.{field.Name}.");
                    string pin = $"{prefix}.{field.Name}";
                    foreach (var (key, kind) in Leaves(pin, field.Type))
                    {
                        map.Add(key, kind, pin.Length);
                        if (!source && !final) boundaries.Add($"{path}.{key}");
                    }
                }
            }

            Ports("in", function.Inputs, true);
            Ports("out", function.Outputs, false, path == "root");
            var instances = new HashSet<string> { "in", "out" };
            foreach (var instance in function.Instances)
            {
                CheckName(instance.Name);
                if (!instances.Add(instance.Name) || instance.Count is <= 0)
                    throw new InvalidDataException($"Invalid instance {path}.{instance.Name}.");
                for (int i = 0; i < (instance.Count ?? 1); i++)
                {
                    var name = instance.Count is null ? instance.Name : $"{instance.Name}[{i}]";
                    var child = instance.Definition;
                    Ports($"{name}.in", child.Inputs, false, child is NativeBlock);
                    Ports($"{name}.out", child.Outputs, true);
                    Visit($"{path}.{name}", child);
                }
            }

            foreach (var wire in function.Wires.SelectMany(Unroll))
            {
                var from = sources.Select(wire.From);
                var to = targets.Select(wire.To);
                if (from.Count != to.Count || !from.All(p => to.TryGetValue(p.Key, out var k) && k == p.Value))
                    throw new InvalidDataException($"Incompatible ports at {path}: {wire.From} → {wire.To}.");
                foreach (var suffix in from.Keys)
                {
                    Reserve(active.Count);
                    var target = $"{path}.{wire.To}{suffix}";
                    if (!drivers.TryAdd(target, $"{path}.{wire.From}{suffix}"))
                        throw new InvalidDataException($"Multiple drivers for {target}.");
                    if (!boundaries.Contains(target)) sinks.Add(target);
                }
            }
            active.Remove(function);
        }

        private static IEnumerable<Wire> Unroll(Wire pattern)
        {
            if (pattern.Count is null)
            {
                yield return pattern;
                yield break;
            }
            if (pattern.Count <= 0 || !pattern.To.Contains("[]"))
                throw new InvalidDataException("A repeated wire requires a positive count and indexed target.");
            for (int i = 0; i < pattern.Count; i++)
                yield return new(pattern.From.Replace("[]", $"[{i}]"), pattern.To.Replace("[]", $"[{i}]"));
        }

        // Index only the field and array prefixes a wire may select. A loop over
        // thousands of instances must not scan every pin once per wire.
        private sealed class PinIndex
        {
            private readonly Dictionary<string, Dictionary<string, SignalKind>> groups = [];

            public void Add(string name, SignalKind kind, int prefixLength)
            {
                for (int i = prefixLength; i <= name.Length; i++)
                {
                    if (i != name.Length && name[i] is not ('.' or '[')) continue;
                    string key = name[..i];
                    if (!groups.TryGetValue(key, out var fields)) groups.Add(key, fields = []);
                    fields.Add(name[i..], kind);
                }
            }

            public Dictionary<string, SignalKind> Select(string name) =>
                groups.TryGetValue(name, out var fields) ? fields :
                throw new InvalidDataException($"Unknown pin '{name}'.");
        }

        public ExpandedGraph Finish()
        {
            var wires = new List<Wire>();
            var aliases = new Dictionary<string, string>();
            string? Resolve(string target, bool required)
            {
                var source = drivers[target];
                var seen = new HashSet<string>();
                while (boundaries.Contains(source))
                {
                    if (!seen.Add(source))
                    {
                        if (required) throw new InvalidDataException($"Circular function wiring at {source}.");
                        return null;
                    }
                    if (!drivers.TryGetValue(source, out var previous))
                    {
                        if (required) throw new InvalidDataException($"Unconnected function pin {source}.");
                        return null;
                    }
                    source = previous;
                }
                return source;
            }
            foreach (var sink in sinks) wires.Add(new(Resolve(sink, true)!, sink));
            foreach (var target in drivers.Keys)
                if (Resolve(target, false) is string source) aliases.Add(target, source);
            return new(blocks.AsReadOnly(), wires.AsReadOnly(), storage.AsReadOnly()) { SignalSources = aliases };
        }
    }
}
