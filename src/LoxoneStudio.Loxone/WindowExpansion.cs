using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using LoxoneStudio.Core;

namespace LoxoneStudio.Loxone;

public sealed record WindowRow(string Name, string Id, Dictionary<string, decimal> Settings);

internal static class WindowExpansion
{
    internal sealed record BoundWindow(string Name, string Controller, Dictionary<string, decimal> Settings);

    internal static decimal Direction(NodePosition position, decimal planBearing = 0)
    {
        if (planBearing < 0 || planBearing > 360)
            throw new InvalidDataException("The room plan bearing must be between 0 and 360 degrees.");
        int wall = position switch
        {
            { Y: 0 } => 0, { Y: 1 } => 180, { X: 0 } => 270, { X: 1 } => 90,
            _ => throw new InvalidDataException("Place the window on a wall to follow its direction.")
        };
        return (wall + planBearing) % 360;
    }

    internal static Dictionary<string, decimal> Settings(StudioPage room, RoomItem window)
    {
        var settings = new Dictionary<string, decimal>(window.ShadeSettings ?? []);
        if (window.FollowWall == true)
            settings["Dir"] = Direction(window.Symbol ??
                throw new InvalidDataException($"Place {window.Name} on a wall or disable Follow wall."), room.PlanBearing ?? 0);
        return settings;
    }

    // Supply exposed settings before expansion, so other nodes in a single-window
    // wrapper can also consume the same parameter. Never overwrite saved defaults.
    internal static PageCall Supply(PageCall call, Subgraph function, StudioPage room, RoomItem window)
    {
        var args = new Dictionary<string, JsonElement>(call.Args);
        foreach (var (key, value) in Settings(room, window))
        {
            void Set(string name)
            {
                if (function.Parameters.GetValueOrDefault(name)?.Type is SignalKind.Number or SignalKind.Duration)
                    args[name] = JsonSerializer.SerializeToElement(value);
            }
            if (function.Parameters.GetValueOrDefault(key)?.Inherit == true) Set(key);
            foreach (var node in function.Nodes.Values.Where(n => n.Native == "AutoJalousie"))
                if (node.Args.TryGetValue(key, out var expression) && expression.ValueKind == JsonValueKind.String &&
                    expression.GetString() is ['$', .. var arg]) Set(arg);
        }
        return call with { Args = args };
    }

    // The device links on a sketch are descriptive. A window's settings follow
    // the room call's bindings, falling back to its imported controller only
    // when no call includes this window. An explicit skip stays a skip.
    internal static string[] Targets(SubgraphProgram program, StudioPage room, RoomItem window)
    {
        bool included = false;
        var targets = new HashSet<string>();
        foreach (var design in program.Pages?.Values.AsEnumerable() ?? [])
        foreach (var (call, source) in design.WindowRooms ?? [])
        {
            if (source != room.Id) continue;
            if (design.WindowItems?.GetValueOrDefault(call) is string single && single != window.Id) continue;
            if (design.WindowGroups?.GetValueOrDefault(call) is string group &&
                room.ShadingGroups?.Any(g => g.Id == group && g.WindowIds.Contains(window.Id)) != true) continue;
            included = true;
            if (design.WindowBindings?.GetValueOrDefault(call)?.GetValueOrDefault(window.Id) is string id)
                targets.Add(id);
        }
        if (!included && window.Block != null) targets.Add(window.Block);
        return targets.ToArray();
    }

    internal static void ScheduleSettings(SubgraphProgram program, ProjectIndex index,
        Dictionary<string, Action<XElement>> edits)
    {
        var seen = new HashSet<string>();
        foreach (var room in program.StudioPages ?? [])
        foreach (var window in room.Items ?? [])
        {
            if (window.Kind != "Windows" || window.FollowWall != true && window.ShadeSettings is not { Count: > 0 }) continue;
            var settings = Settings(room, window);
            Validate([new(window.Name, window.Id, settings)]);
            var targets = Targets(program, room, window);
            if (targets.Length == 0) continue;
            var id = targets[0];
            if (targets.Length != 1 || !seen.Add(id) ||
                index.Objects.GetValueOrDefault(id) is not { Type: "AutoJalousie", ParentId: { } pageId } ||
                !room.Sections.ContainsKey(pageId))
                throw new InvalidDataException($"Check the blind assignment for {room.Name} · {window.Name} before applying shade settings.");
            var previous = edits.GetValueOrDefault(pageId);
            edits[pageId] = page =>
            {
                previous?.Invoke(page);
                var blind = page.Elements("C").SingleOrDefault(c => (string?)c.Attribute("U") == id);
                foreach (var (key, value) in settings)
                {
                    var pin = blind?.Elements("Co").SingleOrDefault(p => (string?)p.Attribute("K") == key);
                    if (pin == null || pin.Elements("In").Any())
                        throw new InvalidDataException($"{room.Name} · {window.Name} has a missing or wired {key}. Clear the override in Room layout.");
                    pin.SetAttributeValue("Def", XmlConvert.ToString(value));
                }
            };
        }
    }

    internal static WindowRow[] FromRoom(StudioPage room, string? groupId = null, string? itemId = null)
    {
        var windows = (room.Items ?? []).Where(i => i.Kind == "Windows").ToArray();
        if (itemId != null)
        {
            windows = windows.Where(w => w.Id == itemId).ToArray();
            if (windows.Length != 1 || groupId != null)
                throw new InvalidDataException($"Choose a valid window in the {room.Name} Blueprint before removing this one.");
        }
        if (groupId != null)
        {
            var group = room.ShadingGroups?.FirstOrDefault(g => g.Id == groupId)
                ?? throw new InvalidDataException($"Choose another shading group in the {room.Name} Blueprint before removing this one.");
            var members = group.WindowIds.ToHashSet();
            windows = windows.Where(w => members.Contains(w.Id)).ToArray();
            if (windows.Length != group.WindowIds.Length || members.Count != group.WindowIds.Length || windows.Length == 0)
                throw new InvalidDataException($"Check the windows in {room.Name} · {group.Name}.");
        }
        return windows.Select(i => new WindowRow(i.Name, i.Id, Settings(room, i))).ToArray();
    }

    internal static BoundWindow[] Bind(WindowRow[] rows, Dictionary<string, string> hardware)
    {
        Validate(rows);
        if (hardware.Count == 0 || hardware.Keys.Except(rows.Select(r => r.Id)).Any())
            throw new InvalidDataException("Map windows to blinds in the room Blueprint. Unbind a window before removing it.");
        if (hardware.Values.Distinct().Count() != hardware.Count)
            throw new InvalidDataException("Each mapped window needs a different blind.");
        return rows.Where(r => hardware.ContainsKey(r.Id))
            .Select(r => new BoundWindow(r.Name, hardware[r.Id], r.Settings)).ToArray();
    }

    internal static void Validate(WindowRow[] rows)
    {
        if (rows.Length is < 1 or > 1024 || rows.Any(r => string.IsNullOrWhiteSpace(r.Id)) || rows.Select(r => r.Id).Distinct().Count() != rows.Length ||
            rows.Select(r => r.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != rows.Length)
            throw new InvalidDataException("Choose 1–1024 different blinds with unique window names.");
        foreach (var row in rows)
        {
            if (string.IsNullOrWhiteSpace(row.Name) || row.Name.Any(char.IsControl))
                throw new InvalidDataException("Give each window a name.");
            foreach (var (key, value) in row.Settings)
            {
                if (!ShadingSettings.Fields.ContainsKey(key)) throw new InvalidDataException($"Unknown shade setting {key}.");
                ShadingSettings.Validate(key, value);
            }
        }
    }

    internal static NativeNode Controller(PageGraph graph)
    {
        var controllers = graph.Blocks.Where(b => b.NativeType is "AutoJalousie" or "CentralShade").ToArray();
        return controllers.Length == 1 ? controllers[0] :
            throw new InvalidDataException("A window table needs exactly one active shading controller in the function.");
    }

    // Share the command logic. Each blind retains its Config identity and its own motor wires.
    internal static PageGraph Expand(PageGraph graph, NativeNode blind, BoundWindow[] rows, Dictionary<string, string> bindings)
    {
        var blocks = graph.Blocks.Where(b => b != blind).ToList();
        bool FromBlind(Wire w) => w.From.StartsWith(blind.Path + ".out.", StringComparison.Ordinal);
        bool ToBlind(Wire w) => w.To.StartsWith(blind.Path + ".in.", StringComparison.Ordinal);
        var wires = graph.Wires.Where(w => !FromBlind(w) && !ToBlind(w)).ToList();
        var commands = graph.Wires.Where(ToBlind).ToArray();
        var outputs = graph.Wires.Where(FromBlind).ToArray();
        if (outputs.Any(w => !w.To.StartsWith("root.out.", StringComparison.Ordinal)))
            throw new InvalidDataException("Expose blind outputs directly on the function before using a window table.");
        var inactive = new HashSet<string>(graph.InactiveOutputs);
        var labels = new Dictionary<string, string>();
        foreach (var output in outputs) inactive.Add(output.To[9..]);
        foreach (var row in rows)
        {
            var path = blind.Path + "[" + row.Controller + "]";
            bindings.Add(path, row.Controller);
            var settings = new Dictionary<string, JsonElement>(blind.Settings);
            foreach (var (key, value) in row.Settings) settings[key] = JsonSerializer.SerializeToElement(value);
            blocks.Add(blind with { Path = path, Settings = settings });
            foreach (var wire in commands) wires.Add(new(wire.From, path + wire.To[blind.Path.Length..]));
            foreach (var wire in outputs)
            {
                string pin = wire.To[9..] + "[" + row.Controller + "]";
                labels.Add(pin, row.Name + " · " + wire.To[9..]);
                wires.Add(new(path + wire.From[blind.Path.Length..], "root.out." + pin));
            }
        }
        return graph with { Blocks = blocks, Wires = wires, InactiveOutputs = inactive, WindowOutputs = labels };
    }
}
