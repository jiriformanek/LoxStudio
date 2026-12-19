using LoxoneStudio.Core;

namespace LoxoneStudio.Loxone;

// A structured port has an identity independent of its public name. Its
// leaves stay ordinary signals in the compiler, hardware bindings and tests.
internal sealed record ReferencePort(string Name, string Type, string[] Fields)
{
    internal string Label => "◇ " + Name;
    internal string Key => Type == "Window" ? RoomAsset.Window : "$ref:" + Name;
    internal static readonly string[] SignalTypes = ["Button", "Button4", "Shade", "Light", "Heating", "Audio"];
    internal static bool BuiltIn(string type) => type == "Window" || SignalTypes.Contains(type);
    internal static SignalKind FieldKind(string type) => type == "Audio" ? SignalKind.Number : SignalKind.Boolean;
    internal static ReferencePort? ControllerButton(string? native) => native switch
    {
        "MusicPlayer" => new("Volume − / +", "Button", ["VolDown", "VolUp"]),
        "LightController2" => new("Button", "Button", ["I1", "I2"]),
        _ => null
    };
    internal static string[] Names(string type) => type switch
    {
        "Button" => ["up", "down"],
        "Button4" => ["contact1", "contact2", "contact3", "contact4"],
        "Shade" => ["motorUp", "motorDown"],
        "Light" => ["on"],
        "Heating" => ["enable"],
        "Audio" => ["audio"],
        "Window" => [],
        _ => throw new InvalidDataException($"Unknown reference type {type}.")
    };

    internal static ReferencePort Create(Subgraph graph, bool input, string name, string type)
    {
        var names = Names(type);
        var fields = graph.GroupFields?.GetValueOrDefault((input ? "in." : "out.") + name) ??
            names.Select(n => name + "__" + n).ToArray();
        if (fields.Length != names.Length || fields.Any(k => string.IsNullOrWhiteSpace(k) || k.Contains('.') || k.StartsWith('$')))
            throw new InvalidDataException($"Check the fields of {name} ({type}).");
        return new(name, type, fields);
    }

    internal static IEnumerable<ReferencePort> List(Subgraph graph, bool input)
    {
        foreach (var (name, type) in (input ? graph.InputGroups : graph.OutputGroups) ?? [])
        {
            if (!BuiltIn(type)) continue;
            var port = Create(graph, input, name, type);
            var pins = input ? graph.Inputs : graph.Outputs;
            if (port.Fields.All(p => pins.TryGetValue(p, out var kind) && kind == FieldKind(type)))
                yield return port;
        }
    }

    // Migrate old shading interfaces in memory. Keep every original pin key,
    // including the addresses already used in page feeds and nested calls.
    internal static void Upgrade(SubgraphProgram program)
    {
        foreach (var (name, definition) in program.Functions.ToArray())
        {
            if (definition.Category != "Shading" && name is not ("Room Shade" or "ShadeControl")) continue;
            var graph = definition;
            void Group(bool input, string type)
            {
                if (program.Types?.ContainsKey(type) == true) return;
                var ports = input ? graph.Inputs : graph.Outputs;
                var groups = input ? graph.InputGroups : graph.OutputGroups;
                var fields = Names(type);
                if (ports.ContainsKey(type) || groups?.ContainsKey(type) == true ||
                    fields.Any(p => !ports.TryGetValue(p, out var kind) || kind != SignalKind.Boolean ||
                        PortGroups.Member(graph, input, p))) return;
                var next = new Dictionary<string, string>(groups ?? []) { [type] = type };
                graph = input ? graph with { InputGroups = next } : graph with { OutputGroups = next };
                graph = graph with { GroupFields = new(graph.GroupFields ?? []) { [(input ? "in." : "out.") + type] = fields } };
            }
            Group(true, "Button");
            Group(false, "Shade");
            if (graph.Nodes.Values.Any(n => n.Native is "AutoJalousie" or "CentralShade") &&
                graph.InputGroups?.ContainsValue("Window") != true) Group(true, "Window");
            program.Functions[name] = graph;
        }
    }
}
