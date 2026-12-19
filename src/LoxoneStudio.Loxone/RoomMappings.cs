using System.Text.Json;
using LoxoneStudio.Core;

namespace LoxoneStudio.Loxone;

// Types describe the allowed asset endpoints and whether an action addresses a
// particular target or a shared command. A function supplies the actual routes.
public sealed record MappingType(string[] SourceKinds, string[] TargetKinds, Dictionary<string, bool> Actions)
{
    public const string Lighting = "Lighting";
    public int? SourceSlots { get; init; }
    public int? TargetSlots { get; init; }
    internal static Dictionary<string, MappingType> All(SubgraphProgram program)
    {
        var types = new Dictionary<string, MappingType>(program.MappingTypes ?? []);
        var lighting = types.GetValueOrDefault(Lighting) ?? new(["Buttons"], ["Lights", RoomMapping.LightGroupKind], new() { ["Toggle"] = true });
        types[Lighting] = lighting with { SourceSlots = lighting.SourceSlots ?? 8, TargetSlots = lighting.TargetSlots ?? 20 };
        return types;
    }

    internal static MappingType Get(SubgraphProgram program, string name) => All(program).GetValueOrDefault(name)
        ?? throw new InvalidDataException($"Choose a definition for mapping type {name}.");
}

public sealed record MappingInputDefinition(string Name, string Type);

public sealed record MappingEndpoint(string Kind, string Item, string Port);
public sealed record MappingTarget(int Slot, MappingEndpoint Endpoint);
public sealed record MappingRow(MappingEndpoint Source, string Action, int? Slot = null);
public sealed record RoomMapping(string Id, string Name, string Type, MappingTarget[] Targets, MappingRow[] Rows)
{
    public const string LightGroupKind = "LightGroup";
    // Keep occupied channel numbers stable, even when removing the last target.
    public int? Capacity { get; init; }
    internal int Slots => Math.Max(Capacity ?? 0, Targets.Select(t => t.Slot).DefaultIfEmpty().Max());

    internal static string NameOf(StudioPage room, MappingEndpoint endpoint)
    {
        if (endpoint.Kind == LightGroupKind)
            return room.LightGroups?.SingleOrDefault(g => g.Id == endpoint.Item)?.Name
                ?? throw new InvalidDataException("A mapped light group is missing from Room layout.");
        var item = room.Items?.SingleOrDefault(i => i.Id == endpoint.Item &&
            i.Kind == (endpoint.Kind == RoomAsset.Shade ? "Windows" : endpoint.Kind))
            ?? throw new InvalidDataException("A mapped asset is missing from Room layout.");
        return endpoint.Kind == "Buttons" && int.TryParse(endpoint.Port, out int n) && n > 0 && n <= RoomAsset.Contacts(item).Length
            ? item.Name + " · " + RoomAsset.Contacts(item)[n - 1] : item.Name;
    }

    internal static IEnumerable<(MappingEndpoint Endpoint, string Name)> Sources(StudioPage room, MappingType type)
    {
        foreach (var item in room.Items ?? [])
        {
            if (!type.SourceKinds.Contains(item.Kind)) continue;
            if (item.Kind == "Windows") yield return (new(item.Kind, item.Id, "open"), item.Name + " · Open");
            else if (RoomAsset.IsInputKind(item.Kind))
                for (int n = 1; n <= RoomAsset.Contacts(item).Length; n++)
                    yield return (new(item.Kind, item.Id, n.ToString()), NameOf(room, new(item.Kind, item.Id, n.ToString())));
        }
    }

    internal static IEnumerable<(MappingEndpoint Endpoint, string Name)> TargetChoices(StudioPage room, MappingType type)
    {
        foreach (var item in room.Items ?? [])
        {
            if (type.TargetKinds.Contains(item.Kind) && item.Kind is "Lights" or "Heat" or "Audio")
                yield return (new(item.Kind, item.Id, "signal"), item.Name);
            if (item.Kind == "Windows" && type.TargetKinds.Contains(RoomAsset.Shade))
                foreach (string direction in new[] { "up", "down" })
                    yield return (new(RoomAsset.Shade, item.Id, direction), item.Name + " · Motor " + direction);
        }
        if (type.TargetKinds.Contains(LightGroupKind))
            foreach (var group in room.LightGroups ?? [])
                yield return (new(LightGroupKind, group.Id, "signal"), group.Name + " · Group");
    }

    internal void Validate(StudioPage room, MappingType schema)
    {
        if (string.IsNullOrWhiteSpace(Name) || Slots > 1024 || Targets.Any(t => t.Slot <= 0) ||
            Targets.Select(t => t.Slot).Distinct().Count() != Targets.Length ||
            Targets.Select(t => t.Endpoint).Distinct().Count() != Targets.Length || Rows.Distinct().Count() != Rows.Length)
            throw new InvalidDataException($"Check the unique targets and mapping entries in {room.Name} · {Name}.");
        var sourceChoices = Sources(room, schema).Select(p => p.Endpoint).ToHashSet();
        var targetChoices = TargetChoices(room, schema).Select(p => p.Endpoint).ToHashSet();
        if (Targets.Any(t => !targetChoices.Contains(t.Endpoint)) || Rows.Any(r => !sourceChoices.Contains(r.Source) ||
            !schema.Actions.TryGetValue(r.Action, out bool target) || target != r.Slot.HasValue ||
            target && !Targets.Any(t => t.Slot == r.Slot)))
            throw new InvalidDataException($"Check the asset types, contacts and actions in {room.Name} · {Name}.");
    }
}

// Expand Mapping exposes aliases of ordinary function pins. This preserves the
// graph's native wiring, allows individual ports and keeps the editor generic.
public sealed record MappingExpansion(string Type, Dictionary<string, string[]> Sources, string[] Targets)
{
    public const string NativeType = "ExpandMapping";
    public const string Port = "$mapping";
    public const string Input = "in." + Port;
    public string? SourceCount { get; init; }
    public string? TargetCount { get; init; }
    internal static bool IsPort(string path) => path.EndsWith("." + Port, StringComparison.Ordinal);
    internal IEnumerable<string> SourcePins => Sources.Values.SelectMany(p => p).Distinct();

    internal static MappingInputDefinition? InputOf(Subgraph graph) => graph.MappingInput ??
        (Find(graph, false) is { } mapped ? new(mapped.Expansion.Type + " mapping", mapped.Expansion.Type) : null);

    internal static (string Key, MappingExpansion Expansion)? Find(Subgraph graph, bool connected = true)
    {
        var nodes = graph.Nodes.Where(p => p.Value.Native == NativeType && p.Value.Expansion != null).ToArray();
        if (nodes.Length > 1) throw new InvalidDataException("Use one Expand Mapping block per function.");
        if (nodes.Length == 0) return null;
        var node = nodes[0];
        return !connected || graph.Wires.Any(w => w.From == Input && w.To == node.Key + ".in." + Port)
            ? (node.Key, node.Value.Expansion!) : null;
    }

    internal void Validate(Subgraph graph, MappingType schema)
    {
        if (Sources.Keys.Except(schema.Actions.Keys).Any() || Sources.Values.Any(v => v.Length == 0) ||
            Sources.Any(p => !schema.Actions[p.Key] && p.Value.Length != 1) ||
            Sources.Values.SelectMany(p => p).Count() != SourcePins.Count() || Targets.Distinct().Count() != Targets.Length ||
            SourcePins.Any(p => !graph.Inputs.ContainsKey(p)) || Targets.Any(p => !graph.Outputs.ContainsKey(p)))
            throw new InvalidDataException("Check the Expand Mapping action routes and function pins.");
        foreach (string parameter in new[] { SourceCount, TargetCount }.OfType<string>())
            if (graph.Parameters.GetValueOrDefault(parameter)?.Type != SignalKind.Number)
                throw new InvalidDataException($"Choose a numeric count parameter for {parameter}.");
    }

    internal static Subgraph Lower(SubgraphProgram program, Subgraph graph)
    {
        var mappingNodes = graph.Nodes.Where(p => p.Value.Native == NativeType).ToArray();
        if (mappingNodes.Length == 0) return graph;
        if (mappingNodes.Length > 1) throw new InvalidDataException("Use one Expand Mapping block per function.");
        var (key, node) = mappingNodes[0];
        string prefix = key + ".";
        if (node.Expansion == null)
        {
            if (graph.Wires.Any(w => w.From.StartsWith(prefix) || w.To.StartsWith(prefix)))
                throw new InvalidDataException("Configure the Expand Mapping block before wiring it.");
        }
        else
        {
            node.Expansion.Validate(graph, MappingType.Get(program, node.Expansion.Type));
            if (graph.MappingInput != null && graph.MappingInput.Type != node.Expansion.Type)
                throw new InvalidDataException("The mapping input and Expand Mapping must have the same type.");
        }
        if (graph.Wires.Any(w => (IsPort(w.From) || IsPort(w.To)) &&
            (node.Expansion == null || w.From != Input || w.To != key + ".in." + Port)))
            throw new InvalidDataException("Connect the typed function mapping input to Expand Mapping.");
        string Route(string port, bool source)
        {
            if (!port.StartsWith(prefix, StringComparison.Ordinal)) return port;
            var pins = source ? node.Expansion!.SourcePins : node.Expansion!.Targets;
            var direction = source ? ".out." : ".in.";
            if (!port.StartsWith(key + direction, StringComparison.Ordinal) || !pins.Contains(port[(key.Length + direction.Length)..]))
                throw new InvalidDataException($"Invalid Expand Mapping port {port}.");
            return (source ? "in." : "out.") + port[(key.Length + direction.Length)..];
        }
        return graph with { Nodes = graph.Nodes.Where(p => p.Key != key).ToDictionary(),
            Wires = graph.Wires.Where(w => !IsPort(w.From) && !IsPort(w.To))
                .Select(w => w with { From = Route(w.From, true), To = Route(w.To, false) }).ToArray(),
            Connectors = graph.Connectors?.Where(w => !IsPort(w.From) && !IsPort(w.To))
                .Select(w => w with { From = Route(w.From, true), To = Route(w.To, false) }).ToArray() };
    }

    internal static Subgraph Embed(SubgraphProgram program, Subgraph graph, string key, MappingExpansion expansion)
    {
        if (graph.Nodes.TryGetValue(key, out var existing) && existing.Native != NativeType)
            throw new InvalidDataException("Choose a unique Expand Mapping node ID.");
        var plain = Lower(program, graph);
        expansion.Validate(plain, MappingType.Get(program, expansion.Type));
        string From(string pin) => pin.StartsWith("in.", StringComparison.Ordinal) && expansion.SourcePins.Contains(pin[3..]) ? key + ".out." + pin[3..] : pin;
        string To(string pin) => pin.StartsWith("out.", StringComparison.Ordinal) && expansion.Targets.Contains(pin[4..]) ? key + ".in." + pin[4..] : pin;
        return plain with
        {
            MappingInput = graph.MappingInput?.Type == expansion.Type ? graph.MappingInput : new(expansion.Type + " mapping", expansion.Type),
            Nodes = new(plain.Nodes) { [key] = new(NativeType) { Expansion = expansion } },
            Wires = [.. plain.Wires.Select(w => w with { From = From(w.From), To = To(w.To) }), new(Input, key + ".in." + Port)],
            Connectors = plain.Connectors?.Select(w => w with { From = From(w.From), To = To(w.To) }).ToArray()
        };
    }

    // Generate the interface and routes from the declared room mapping type.
    // Existing structured or mapped signals are reused before adding new slots.
    internal static Subgraph AutoConfigure(SubgraphProgram program, Subgraph graph, string key, string typeName)
    {
        var schema = MappingType.Get(program, typeName);
        var current = Find(graph, false)?.Expansion;
        if (current != null && current.Type != typeName && graph.Wires.Any(w => !IsPort(w.From) && !IsPort(w.To) &&
            (w.From.StartsWith(key + ".out.", StringComparison.Ordinal) || w.To.StartsWith(key + ".in.", StringComparison.Ordinal))))
            throw new InvalidDataException("Disconnect the existing mapping signal routes before changing the mapping type.");
        var plain = Lower(program, graph);
        int observed = (program.StudioPages ?? []).SelectMany(r => r.Mappings ?? []).Where(m => m.Type == typeName)
            .Select(m => m.Slots).DefaultIfEmpty(1).Max();
        var inputPins = current?.Type == typeName ? current.Sources : new Dictionary<string, string[]>();
        var targets = current?.Type == typeName ? current.Targets : ReferencePort.List(plain, false)
            .Where(p => p.Type switch
            {
                "Light" => schema.TargetKinds.Contains("Lights") || schema.TargetKinds.Contains(RoomMapping.LightGroupKind),
                "Heating" => schema.TargetKinds.Contains("Heat"), "Audio" => schema.TargetKinds.Contains("Audio"),
                "Shade" => schema.TargetKinds.Contains(RoomAsset.Shade), _ => false
            }).SelectMany(p => p.Fields).ToArray();
        var candidates = ReferencePort.List(plain, true).Where(p => schema.SourceKinds.Contains("Buttons") && p.Type is "Button" or "Button4")
            .SelectMany(p => p.Fields).ToArray();
        int targetSlots = schema.TargetKinds.Length == 0 ? 0 : Math.Max(targets.Length, schema.TargetSlots ?? observed);
        int sourceSlots = Math.Max(candidates.Length, schema.SourceSlots ?? observed);
        foreach (var pins in inputPins.Values) sourceSlots = Math.Max(sourceSlots, pins.Length);
        if (Math.Max(targetSlots, sourceSlots) > 1024) throw new InvalidDataException("Mapping arrays support up to 1024 slots.");
        var inputs = new Dictionary<string, SignalKind>(plain.Inputs);
        var outputs = new Dictionary<string, SignalKind>(plain.Outputs);
        var parameters = new Dictionary<string, Parameter>(plain.Parameters);
        var minimums = new Dictionary<string, PortMinimum>(plain.PortMinimums ?? []);
        string Unique(string hint, IEnumerable<string> existing)
        {
            string key = hint;
            for (int n = 2; existing.Contains(key); n++) key = hint + n;
            return key;
        }
        string Count(string? existing, string hint, int maximum, int initial)
        {
            if (existing != null && parameters.ContainsKey(existing)) return existing;
            string name = Unique(hint, parameters.Keys);
            parameters.Add(name, new(SignalKind.Number, JsonSerializer.SerializeToElement(Math.Clamp(initial, 1, maximum)))
            { Caption = hint == "mappedInputCount" ? "Mapped input slots" : "Mapped target slots",
                Options = Enumerable.Range(1, maximum).ToDictionary(n => n, n => n.ToString()) });
            return name;
        }
        string? sourceCount = schema.Actions.ContainsValue(true) ? Count(current?.SourceCount, "mappedInputCount", Math.Max(1, sourceSlots), Math.Max(candidates.Length, observed)) : null;
        string? targetCount = targetSlots > 0 ? Count(current?.TargetCount, "mappedTargetCount", targetSlots, Math.Max(targets.Length, observed)) : null;
        string[] Fill(string[] existing, int count, string prefix, Dictionary<string, SignalKind> ports, SignalKind signal, string? countParam, bool input)
        {
            var result = existing.ToList();
            for (int n = result.Count + 1; n <= count; n++)
            {
                string pin = Unique(prefix + n, ports.Keys);
                ports.Add(pin, signal);
                result.Add(pin);
                if (countParam != null && n > 1) minimums[(input ? "in." : "out.") + pin] = new(countParam, n);
            }
            return result.ToArray();
        }
        var sourceKind = schema.SourceKinds.All(k => k == RoomAsset.Temperature) ? SignalKind.Number : SignalKind.Boolean;
        var targetKind = schema.TargetKinds.All(k => k == "Audio") ? SignalKind.Number : SignalKind.Boolean;
        var routes = new Dictionary<string, string[]>();
        foreach (var (action, addressed) in schema.Actions)
        {
            string[] pins = inputPins.GetValueOrDefault(action) ?? (addressed && routes.Count == 0 ? candidates : []);
            string prefix = new(action.Where(char.IsLetterOrDigit).ToArray());
            if (prefix.Length == 0 || !char.IsLetter(prefix[0])) prefix = "action" + prefix;
            routes.Add(action, Fill(pins, addressed ? Math.Max(1, sourceSlots) : 1, prefix, inputs, sourceKind, addressed ? sourceCount : null, true));
        }
        targets = Fill(targets, targetSlots, "target", outputs, targetKind, targetCount, false);
        var expansion = new MappingExpansion(typeName, routes, targets) { SourceCount = sourceCount, TargetCount = targetCount };
        plain = plain with { Inputs = inputs, Outputs = outputs, Parameters = parameters, PortMinimums = minimums.Count == 0 ? null : minimums,
            MappingInput = graph.MappingInput?.Type == typeName ? graph.MappingInput : new(typeName + " mapping", typeName) };
        return Embed(program, plain, key, expansion);
    }
}

internal sealed record MappingUsage(string Asset, HashSet<string> Inputs, HashSet<string> Outputs);

// Native blocks expose a mapping socket when their fixed channel bank can
// implement a compatible mapping directly. Keep the scalar graph as the source
// of truth so expanding the socket supports ordinary custom Blueprint wiring.
internal sealed record DirectLightingMapping(string Controller, string Expand, string[] Inputs, string[] Outputs)
{
    internal string Port => Controller + ".in." + MappingExpansion.Port;
    internal string DetailPort => Expand + ".in." + MappingExpansion.Port;
    internal static bool Supports(SubgraphProgram program, Subgraph graph, string key)
    {
        if (graph.Nodes.GetValueOrDefault(key)?.Native != "LightController2" || MappingExpansion.InputOf(graph) is not { } input) return false;
        var type = MappingType.Get(program, input.Type);
        return type.SourceKinds.SequenceEqual(["Buttons"]) && type.TargetKinds.Length > 0 &&
            type.TargetKinds.All(k => k is "Lights" or RoomMapping.LightGroupKind) && type.Actions.Count == 1 && type.Actions.Values.Single();
    }

    internal static DirectLightingMapping? Find(SubgraphProgram program, Subgraph graph)
    {
        if (MappingExpansion.Find(graph) is not { } expand || expand.Expansion.Sources.Count != 1) return null;
        var sources = expand.Expansion.SourcePins.ToArray();
        var targets = expand.Expansion.Targets;
        if (sources.Length == 0 || targets.Length == 0) return null;
        foreach (var key in graph.Nodes.Keys.Where(key => Supports(program, graph, key)))
        {
            string[] input = Enumerable.Range(1, sources.Length).Select(n => "I" + n).ToArray();
            string[] output = Enumerable.Range(1, targets.Length).Select(n => "AQ" + n).ToArray();
            var incoming = sources.Zip(input, (s, n) => new Wire(expand.Key + ".out." + s, key + ".in." + n));
            var outgoing = targets.Zip(output, (t, n) => new Wire(key + ".out." + n, expand.Key + ".in." + t));
            var expected = incoming.Concat(outgoing).Append(new(MappingExpansion.Input, expand.Key + ".in." + MappingExpansion.Port)).ToHashSet();
            var actual = graph.Wires.Where(w => w.From.StartsWith(expand.Key + ".", StringComparison.Ordinal) || w.To.StartsWith(expand.Key + ".", StringComparison.Ordinal));
            if (expected.SetEquals(actual) && input.Length <= 8 && output.Length <= 20)
                return new(key, expand.Key, input, output);
        }
        return null;
    }

    internal static Subgraph Connect(SubgraphProgram program, Subgraph graph, string controller)
    {
        if (!Supports(program, graph, controller)) throw new InvalidDataException("Choose a compatible lighting mapping input.");
        string key = MappingExpansion.Find(graph, false)?.Key ?? "expandMapping";
        while (graph.Nodes.ContainsKey(key) && graph.Nodes[key].Native != MappingExpansion.NativeType) key += "2";
        var input = MappingExpansion.InputOf(graph)!;
        if (MappingExpansion.Find(graph, false) == null) graph = MappingExpansion.AutoConfigure(program, graph, key, input.Type);
        var expansion = MappingExpansion.Find(graph, false)!.Value.Expansion;
        var sources = expansion.SourcePins.ToArray();
        if (sources.Length > 8 || expansion.Targets.Length > 20)
            throw new InvalidDataException("The native Lighting Controller has eight direct button inputs and twenty light outputs.");
        var expected = sources.Select((pin, i) => new Wire(key + ".out." + pin, controller + ".in.I" + (i + 1)))
            .Concat(expansion.Targets.Select((pin, i) => new Wire(controller + ".out.AQ" + (i + 1), key + ".in." + pin)))
            .Append(new(MappingExpansion.Input, key + ".in." + MappingExpansion.Port)).ToArray();
        var existing = graph.Wires.ToHashSet();
        if (expected.Any(w => graph.Wires.Any(old => old.To == w.To && old.From != w.From)) ||
            graph.Wires.Any(w => (w.From.StartsWith(key + ".out.") || w.To.StartsWith(key + ".in.")) && !expected.Contains(w)))
            throw new InvalidDataException("Disconnect custom routes on Expand Mapping before connecting the native mapping socket.");
        return graph with { Wires = [.. graph.Wires, .. expected.Where(w => !existing.Contains(w))] };
    }
}

// Build an ephemeral page design. The usual feed resolver performs native type,
// output and publication checks, and the saved workspace keeps only the mapping.
internal sealed class MappingPlan
{
    internal readonly PageDesign Design;
    internal readonly Dictionary<string, MappingUsage> Calls = [];
    internal readonly Dictionary<string, string> Generated = [];
    internal MappingPlan(SubgraphProgram program, string page, PageDesign design)
    {
        Design = design;
        if (design.MappingBindings is not { Count: > 0 }) return;
        Design = design with { Assets = new(design.Assets ?? []), Feeds = new(design.Feeds), Nodes = new(design.Nodes) };
        foreach (var (call, assetId) in design.MappingBindings)
        {
            if (design.Nodes.GetValueOrDefault(call) is not { Call: { } function } node ||
                design.Assets?.GetValueOrDefault(assetId) is not { Kind: RoomAsset.Mapping } asset ||
                asset.FindRoom(program) is not { } room || !room.Sections.ContainsKey(page) ||
                room.Mappings?.SingleOrDefault(m => m.Id == asset.Item) is not { } mapping ||
                MappingExpansion.Find(program.Functions[function]) is not { } expanded || expanded.Expansion.Type != mapping.Type)
                throw new InvalidDataException("Connect a compatible room mapping to Expand Mapping on this function.");
            var schema = MappingType.Get(program, mapping.Type);
            mapping.Validate(room, schema);
            var expansion = expanded.Expansion;
            expansion.Validate(program.Functions[function], schema);
            int capacity = mapping.Slots;
            if (capacity > expansion.Targets.Length)
                throw new InvalidDataException($"{mapping.Name} needs more target ports on {function}.");
            var result = new MappingUsage(assetId, [], []);
            Calls.Add(call, result);
            var args = new Dictionary<string, JsonElement>(node.Args);
            int sourceCount = 0;
            int sequence = 0;
            string Endpoint(MappingEndpoint endpoint, bool input)
            {
                string key = RoomAsset.Prefix + "mapping-" + assetId[RoomAsset.Prefix.Length..] + "-" + (++sequence) + "-" + call.Replace(':', '-');
                Design.Assets!.Add(key, new(room.Id, endpoint.Item, endpoint.Kind));
                return key + (input ? ".out." : ".in.") + endpoint.Port;
            }
            void Feed(string target, string[] sources)
            {
                if (!Design.Feeds.TryAdd(target, new([], sources)))
                    throw new InvalidDataException($"Disconnect the individual wire on {target} before using {mapping.Name}.");
                Generated.Add(target, call);
            }
            foreach (var (action, routes) in expansion.Sources)
            {
                bool addressed = schema.Actions[action];
                int count = addressed ? Math.Min(capacity, routes.Length) : 1;
                if (addressed && mapping.Rows.Any(r => r.Action == action && r.Slot > routes.Length))
                    throw new InvalidDataException($"{mapping.Name} needs a {action} input for each assigned target.");
                for (int n = 0; n < count; n++)
                {
                    string pin = routes[n];
                    result.Inputs.Add(pin);
                    var rows = mapping.Rows.Where(r => r.Action == action && r.Slot == (addressed ? n + 1 : (int?)null));
                    Feed(call + ".in." + pin, rows.Select(r => r.Source).Distinct().Select(e => Endpoint(e, true)).ToArray());
                }
                if (addressed) sourceCount = Math.Max(sourceCount, count);
            }
            if (mapping.Rows.Any(r => !expansion.Sources.ContainsKey(r.Action)))
                throw new InvalidDataException($"Add the missing action routes to Expand Mapping in {function}.");
            foreach (string pin in expansion.Targets.Take(capacity)) result.Outputs.Add(pin);
            var selected = new HashSet<MappingEndpoint>();
            foreach (var target in mapping.Targets)
            {
                var endpoint = target.Endpoint;
                var members = endpoint.Kind == RoomMapping.LightGroupKind
                    ? (room.LightGroups!.Single(g => g.Id == endpoint.Item).LightIds).Select(id => new MappingEndpoint("Lights", id, "signal")).ToArray()
                    : [endpoint];
                if (members.Length == 0 || !members.All(selected.Add))
                    throw new InvalidDataException($"A target is empty or assigned to more than one output in {mapping.Name}.");
                foreach (var member in members)
                    Feed(Endpoint(member, false), [call + ".out." + expansion.Targets[target.Slot - 1]]);
            }
            if (expansion.SourceCount != null) args[expansion.SourceCount] = JsonSerializer.SerializeToElement(Math.Max(1, sourceCount));
            if (expansion.TargetCount != null) args[expansion.TargetCount] = JsonSerializer.SerializeToElement(Math.Max(1, capacity));
            Design.Nodes[call] = node with { Args = args };
        }
    }
}
