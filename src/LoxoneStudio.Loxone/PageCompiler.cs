using System.Globalization;
using LoxoneStudio.Core;
using System.Xml;
using System.Xml.Linq;

namespace LoxoneStudio.Loxone;

// A page only stores differences from Config. Unedited fields and devices stay in the source.
public sealed record PageDesign
{
    public HeatingUpgrade[]? HeatingUpgrades { get; set; }
    public Dictionary<string, string>? HousePlacements { get; set; }
    public Dictionary<string, Dictionary<string, string>>? BlockProperties { get; set; }
    public Dictionary<string, ScheduleEdit[]>? Schedules { get; set; }
    public Dictionary<string, RoomAsset>? Assets { get; set; }
    // View only. Hiding an unused local symbol never removes its device or wiring.
    public HashSet<string>? HiddenReferences { get; set; }
    public HashSet<string>? ShownReferences { get; set; }
    public Dictionary<string, Node> Nodes { get; init; } = [];
    public Dictionary<string, Dictionary<string, string>> Adoptions { get; init; } = [];
    // Native components extracted into optional function branches can be
    // removed from the export while that branch is disabled.
    public HashSet<string>? OptionalAdoptedBlocks { get; set; }
    public Dictionary<string, NodePosition> Layout { get; init; } = [];
    public Dictionary<string, string> Titles { get; init; } = [];
    public Dictionary<string, string> Defaults { get; init; } = [];
    public Dictionary<string, bool> Inverted { get; init; } = [];
    public Dictionary<string, PageFeed> Feeds { get; init; } = [];
    public Dictionary<string, string> Removed { get; init; } = [];
    public Dictionary<string, string[]>? ShadeGroups { get; set; }
    public Dictionary<string, string>? WindowTables { get; set; }
    public Dictionary<string, string>? WindowRooms { get; set; }
    public Dictionary<string, string>? WindowGroups { get; set; }
    public Dictionary<string, string>? WindowItems { get; set; }
    public Dictionary<string, LightTarget>? LightTargets { get; set; }
    // Call ID to the room mapping node connected to its typed mapping pin.
    public Dictionary<string, string>? MappingBindings { get; set; }
    public Dictionary<string, Dictionary<string, string>>? WindowBindings { get; set; }
}

public sealed record PageFeed(string[] Previous, string[] Sources);

internal sealed record PageFunction(string Id, int? Instance, PageGraph Graph, Dictionary<string, string> Blocks,
    Subgraph Definition)
{
    internal string Name => Graph.Instance.Function;
    internal string? RoomTarget { get; set; }
    internal MappingUsage? Mapping { get; set; }
    internal HashSet<(string Source, string Target)> MappingConnections { get; } = [];
    // The interface exists even before a public port reaches a native connector.
    internal Dictionary<string, List<string>> Inputs { get; private init; } = Definition.Inputs.Keys.ToDictionary(k => k, _ => new List<string>());
    internal Dictionary<string, List<string>> Outputs { get; private init; } = Definition.Outputs.Keys.ToDictionary(k => k, _ => new List<string>());

    internal PageFunction WithInterface(Subgraph definition) => this with
    {
        Definition = definition,
        Inputs = definition.Inputs.Keys.ToDictionary(k => k, k => Inputs.GetValueOrDefault(k) ?? []),
        Outputs = definition.Outputs.Keys.Concat(Graph.WindowOutputs.Keys).ToDictionary(k => k, k => Outputs.GetValueOrDefault(k) ?? [])
    };

    internal Dictionary<string, List<string>> InternalSources { get; } = [];
    // An output may simply expose an input, even after flattening nested calls.
    // Keep that boundary visible in Studio without inventing a native block.
    internal Dictionary<string, string> Forwarded { get; } = [];
    internal Dictionary<string, string[]> ForwardedDrivers { get; } = [];
    internal void Resolve(XElement page)
    {
        var elements = page.Elements("C").ToDictionary(n => (string)n.Attribute("U")!);
        string? Pin(string path, string direction)
        {
            int split = path.LastIndexOf(direction, StringComparison.Ordinal);
            if (split < 0 || !Blocks.TryGetValue(path[..split], out var block)) return null;
            var key = path[(split + direction.Length)..].Split('[')[0];
            return (string?)elements[block].Elements("Co").SingleOrDefault(c => (string?)c.Attribute("K") == key)?.Attribute("U");
        }
        foreach (var wire in Graph.Wires)
        {
            if (wire.From.StartsWith("root.in.", StringComparison.Ordinal) &&
                wire.To.StartsWith("root.out.", StringComparison.Ordinal))
            {
                Forwarded.Add(wire.To[9..], wire.From[8..]);
                continue;
            }
            if (Pin(wire.From, ".out.") is { } driver && Pin(wire.To, ".in.") is { } destination)
            {
                if (!InternalSources.TryGetValue(destination, out var list)) InternalSources.Add(destination, list = []);
                list.Add(driver);
            }
            if (wire.From.StartsWith("root.in.", StringComparison.Ordinal) && Pin(wire.To, ".in.") is { } target)
            {
                string key = wire.From[8..];
                if (!Inputs.TryGetValue(key, out var pins)) Inputs.Add(key, pins = []);
                if (!pins.Contains(target)) pins.Add(target);
            }
            if (wire.To.StartsWith("root.out.", StringComparison.Ordinal) && Pin(wire.From, ".out.") is { } source)
            {
                string key = wire.To[9..];
                if (!Outputs.TryGetValue(key, out var pins)) Outputs.Add(key, pins = []);
                pins.Add(source);
            }
        }
    }
}

internal sealed record PageProjection(NativeBuild Build, Dictionary<string, List<PageFunction>> Calls);

internal static class PageCompiler
{
    internal const string NewShadingGroup = "@new-group";
    // The local side of a hardware reference can be unused throughout a new project.
    internal static bool ReferencePort(string type, string key, bool output) =>
        output ? type == "InputRef" && key is "Q" or "AQ" :
        type is "OutputRef" or "OutputRefLM" && key is "I" or "AI";

    public static bool Creatable(string type) => Primitive.Names.Contains(type) && !Primitive.IsStudio(type) &&
        !Primitive.Get(type).Imported && Primitive.Get(type).Keys.Length > 0;

    public static PageProjection Build(NativeProject source, SubgraphProgram program, bool draft = true)
    {
        if (source.Index.FormatVersion != "285" || source.Index.Problems.Count != 0)
            throw new InvalidDataException("A valid native project in format 285 is required.");
        var trace = new Dictionary<PageCall, Dictionary<string, string>>();
        var compiled = SubgraphCompiler.CompileCalls(HouseReference.Materialize(HeatingUpgrade.Materialize(source, program), program), program, trace, draft);
        var project = compiled.Project;
        var calls = project.Index.Pages.ToDictionary(p => p.Id, _ => new List<PageFunction>());
        foreach (var (graph, i) in compiled.Pages.Select((graph, i) => (graph, i)))
        {
            var id = project.Index.Pages.Single(p => p.Title == graph.Instance.Page).Id;
            calls[id].Add(new("call:" + (graph.Instance.Anchor?.Id ?? "root"), i, graph, trace[graph.Instance], program.Functions[graph.Instance.Function]));
        }
        var changes = new Dictionary<string, Action<XElement>>();
        int omitted = 0;
        var mappings = (program.Pages ?? []).ToDictionary(p => p.Key, p => new MappingPlan(program, p.Key, p.Value));
        var effective = program with { Pages = mappings.ToDictionary(p => p.Key, p => p.Value.Design) };
        var routes = new PublishedRoutes(project, effective);
        foreach (var (id, plan) in mappings)
        {
            var design = plan.Design;
            if (!calls.ContainsKey(id)) throw new InvalidDataException("A modified page is missing from this project.");
            var graphs = new Dictionary<string, PageGraph>();
            foreach (var (key, node) in design.Nodes.Where(n => n.Value.Call != null))
            {
                var graph = PreviewCall(program, project.Index.Objects[id].Title, design, key, node, draft);
                foreach (var (name, binding) in graph.PublishedInputs)
                    graph.PublishedDrivers.Add(name, routes.Resolve(project, program, id, binding));
                graphs.Add(key, graph);
            }
            changes.Add(id, page =>
            {
                routes.Attach(id, page);
                omitted += Apply(program, project, page, id, design, calls[id], draft, routes, graphs, plan);
            });
        }
        foreach (var id in routes.Pages)
            changes.TryAdd(id, page => routes.Attach(id, page));
        WindowExpansion.ScheduleSettings(program, project.Index, changes);
        var devices = new Dictionary<string, Action<XElement>>();
        if (program.DevicePresentation is { Count: > 0 } settings)
        {
            var channels = project.Hardware.Channels.Select(c => c.Id).ToHashSet();
            foreach (var (id, properties) in settings)
            {
                if (!channels.Contains(id) || project.Index.Objects[id].PageId != null)
                    throw new InvalidDataException("The selected app device is missing or no longer a hardware channel.");
                devices.Add(id, node =>
                {
                    foreach (var (key, value) in properties)
                        AppPresentation.Apply(project, node, key, value);
                });
            }
        }
        if (changes.Count > 0 || devices.Count > 0)
            compiled = compiled with { Project = project.RewritePages(changes, devices: devices), OmittedBlocks = omitted };
        if (program.Pages?.Values.Any(d => d.ShadeGroups?.Count > 0 || d.WindowRooms?.Count > 0 || d.WindowTables?.Count > 0 ||
            d.Removed.ContainsValue("AutoJalousie")) == true)
        {
            var result = compiled.Project;
            foreach (var group in result.Index.Objects.Values.Where(n => n.Type == "CentralShade" && n.PageId != null))
            {
                var node = result.CopyPage(group.PageId!).Elements("C").Single(n => (string?)n.Attribute("U") == group.Id);
                foreach (var member in ((string?)node.Attribute("rec") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
                    if (!result.Index.Objects.ContainsKey(member))
                        throw new InvalidDataException($"Missing blind in {group.Title}. Update its Central Shading group first.");
            }
        }
        foreach (var (id, group) in calls.Where(p => p.Value.Count > 0 && program.Pages?.ContainsKey(p.Key) != true))
        {
            var page = project.CopyPage(id);
            foreach (var call in group) call.Resolve(page);
        }
        PublishedRoutes.Validate(compiled.Project, program);
        foreach (var (id, signal) in program.PublishedSignals ?? [])
        {
            if (signal.Call == null && signal.Output == null) continue;
            var call = calls.GetValueOrDefault(signal.Page)?.SingleOrDefault(c => c.Id == signal.Call);
            if (signal.Output == null || call == null || !call.Outputs.TryGetValue(signal.Output, out var outputs) ||
                outputs.Count != 1 || outputs[0] != signal.ConnectorId(id) || call.Graph.InactiveOutputs.Contains(signal.Output))
                throw new InvalidDataException($"Published output {signal.Path} changed. Restore its original function output or unpublish it before changing the binding.");
        }
        if (routes.Sources.Count != 0 || routes.Helpers.Count != 0) compiled.Project.Routes = routes;
        return new(compiled, calls);
    }

    private static PageGraph PreviewCall(SubgraphProgram program, string page, PageDesign design, string key, Node node, bool draft)
    {
        var function = program.Functions[node.Call!];
        var connected = function.Inputs.Keys.Where(input => design.Feeds.GetValueOrDefault(key + ".in." + input)?.Sources.Length > 0).ToHashSet();
        var args = SubgraphCompiler.ConnectedArguments(function, node.Args,
            input => connected.Contains(input) || PublishedInputs.IsDefault(function, input, node.PublishedOverrides));
        var instance = new PageCall(page, node.Call!, [], [])
        {
            Args = args, PublishedOverrides = node.PublishedOverrides, WiredInputs = connected
        };
        if (design.WindowItems?.GetValueOrDefault(key) is string windowId &&
            design.WindowRooms?.GetValueOrDefault(key) is string sourceId &&
            program.StudioPages?.FirstOrDefault(r => r.Id == sourceId) is { } sourceRoom &&
            sourceRoom.Items?.FirstOrDefault(w => w.Id == windowId && w.Kind == "Windows") is { } selected)
            instance = WindowExpansion.Supply(instance, function, sourceRoom, selected);
        return SubgraphCompiler.Preview(program with { Instances = [instance], Optimize = false }, true, draft).Single();
    }

    private static int Apply(SubgraphProgram program, NativeProject project, XElement page, string id, PageDesign design,
        List<PageFunction> calls, bool draft, PublishedRoutes routes, Dictionary<string, PageGraph> graphs, MappingPlan mappingPlan)
    {
        var index = project.Index;
        static string U(XElement n) => (string)n.Attribute("U")!;
        static string Type(XElement n) => (string)n.Attribute("Type")!;
        static string Key(XElement n) => (string)n.Attribute("K")!;
        static string[] Drivers(XElement n) => n.Elements("In").Select(x => (string)x.Attribute("Input")!).ToArray();
        static XElement Require(Dictionary<string, XElement> map, string key) =>
            map.GetValueOrDefault(key) ?? throw new InvalidDataException($"Missing page block or pin {key}. Check the source project.");
        var owned = calls.SelectMany(c => c.Blocks.Values).ToHashSet();
        var restoredGroups = new HashSet<string>();
        var groups = new Dictionary<string, string[]>(design.ShadeGroups ?? []);
        var tableSettings = new Dictionary<string, WindowExpansion.BoundWindow>();
        var nodes = page.Elements("C").ToDictionary(U);
        var optionalRemoved = new Dictionary<string, string>();
        var inactiveGeneratedBlocks = new HashSet<string>();
        var inactiveGeneratedPins = new HashSet<string>();
        var added = new List<XElement>();
        var constantBlocks = new HashSet<XElement>();
        var label = (string?)page.Attribute("Title") ?? id;
        int position = 0;
        foreach (var (key, node) in design.Nodes)
        {
            XElement Create(string type, string path, string? title, bool newGroup = false, bool configurable = false)
            {
                if (!Creatable(type) && !(newGroup && type == "CentralShade") && !configurable)
                    throw new InvalidDataException($"{type} needs an existing Config block. Use a matched hardware instance.");
                string Stable(string part) => NativeEmitter.StableId(id, $"page/{key}/{path}", part);
                var item = newGroup ? NativeEmitter.CreateShadingGroup(Stable, position++) :
                    configurable ? NativeEmitter.CreateConfigurable(Primitive.Get(type), Stable, position++, page) :
                    NativeEmitter.Create(Primitive.Get(type), Stable, position++);
                item.SetAttributeValue("Title", title ?? type);
                if (nodes.ContainsKey(U(item)))
                    throw new InvalidDataException($"Page {label} already contains generated Studio blocks. Open the workspace with its original Config source.");
                nodes.Add(U(item), item);
                added.Add(item);
                page.Add(item);
                return item;
            }
            if (node.Native != null && node.Call == null)
            {
                var (type, configurable) = node.Native switch
                {
                    "DigitalDayTimer" => ("DayTimer", true),
                    "AppSwitch" => ("PushButton", true),
                    "AppPulse" => ("PButtonT", true),
                    _ => (node.Native, false)
                };
                var item = Create(type, "native", node.Label, configurable: configurable);
                foreach (var (name, setting) in Primitive.Get(node.Native).Parameters)
                    if (setting.Default.ValueKind == System.Text.Json.JsonValueKind.Number)
                        item.Elements("Co").Single(p => Key(p) == name)
                            .SetAttributeValue("Def", XmlConvert.ToString(setting.Default.GetDecimal()));
                continue;
            }
            if (node.Call == null || node.Native != null)
                throw new InvalidDataException("Choose a native block or a function.");
            var graph = graphs[key];
            if (design.Adoptions.TryGetValue(key, out var existing) &&
                existing.Keys.Except(graph.Blocks.Select(b => b.Path)).Any(path =>
                    !graph.Excluded.Any(e => path == e || path.StartsWith(e + ".", StringComparison.Ordinal))))
                throw new InvalidDataException($"The existing {node.Call} block mapping on {label} no longer matches the function.");
            if (existing != null && design.OptionalAdoptedBlocks is { } optional)
                foreach (var (path, native) in existing)
                    if (optional.Contains(native) && graph.Excluded.Any(e => path == e || path.StartsWith(e + ".", StringComparison.Ordinal)) &&
                        nodes.TryGetValue(native, out var excluded))
                        optionalRemoved.TryAdd(native, Type(excluded));
            foreach (var path in graph.Excluded)
            {
                inactiveGeneratedBlocks.Add(NativeEmitter.StableId(id, $"page/{key}/{path}", "block"));
                // Configurable weekly timers have an editable pulse duration.
                inactiveGeneratedPins.Add(NativeEmitter.StableId(id, $"page/{key}/{path}", "PulseTime"));
            }
            if (existing != null && existing.ContainsValue("@combine"))
                graph = CombineOrInputs(graph, existing, nodes);
            var bindings = new Dictionary<string, string>(existing ?? []);
            var table = design.WindowTables?.GetValueOrDefault(key);
            var roomId = design.WindowRooms?.GetValueOrDefault(key);
            var groupId = design.WindowGroups?.GetValueOrDefault(key);
            var itemId = design.WindowItems?.GetValueOrDefault(key);
            string? roomTarget = null;
            if ((groupId != null || itemId != null) && roomId == null)
                throw new InvalidDataException($"Choose a room for the shading group on {label}.");
            foreach (var block in graph.Blocks.Where(b => bindings.GetValueOrDefault(b.Path) == NewShadingGroup))
            {
                if (block.NativeType != "CentralShade" || block.Adopt?.Id != null || block.Adopt?.Title != null)
                    throw new InvalidDataException("Choose a compatible Central Shading controller.");
                if (!draft && table == null && roomId == null)
                    throw new InvalidDataException($"Assign windows to the new Central Shading controller on {label} before exporting.");
                var groupName = program.StudioPages?.FirstOrDefault(r => r.Id == roomId)?.ShadingGroups?
                    .FirstOrDefault(g => g.Id == groupId)?.Name;
                var title = groupName ?? table ?? block.Label ?? node.Call;
                bindings[block.Path] = U(Create(block.NativeType, block.Path, title, true));
            }
            if (table != null || roomId != null)
            {
                WindowRow[] data;
                var controller = WindowExpansion.Controller(graph);
                if (!draft && !RoomAsset.ReceivesWindow(program, node.Call, controller.Path))
                    throw new InvalidDataException($"Page {label} · Connect ◇ Window to the shading controller inside {node.Call} or clear its window binding.");
                StudioPage? room = null;
                if (roomId != null)
                {
                    if (table != null) throw new InvalidDataException("Choose a room or a window table for this call.");
                    room = program.StudioPages?.SingleOrDefault(r => r.Id == roomId)
                        ?? throw new InvalidDataException($"Missing room for {node.Call} on {label}.");
                    table = room.Name;
                    if (!room.Sections.ContainsKey(id)) throw new InvalidDataException($"Check the page mapping for {table}.");
                    data = WindowExpansion.FromRoom(room, groupId, itemId);
                    roomTarget = itemId != null ? data.Single().Name : groupId != null ?
                        room.ShadingGroups!.Single(g => g.Id == groupId).Name : room.Name;
                }
                else data = program.WindowTables?.GetValueOrDefault(table!)
                    ?? throw new InvalidDataException($"Missing window table '{table}'.");
                var hardware = design.WindowBindings?.GetValueOrDefault(key) ?? [];
                if (groupId != null)
                {
                    var members = data.Select(w => w.Id).ToHashSet();
                    hardware = hardware.Where(p => members.Contains(p.Key)).ToDictionary();
                    if (hardware.Count == 0)
                        throw new InvalidDataException($"Keep at least one mapped window in the group or change its bindings in {label} first.");
                }
                var rows = WindowExpansion.Bind(data, hardware);
                foreach (var row in rows)
                {
                    if (controller.NativeType == "CentralShade" && room != null &&
                        index.Objects.GetValueOrDefault(row.Controller) is { Type: "AutoJalousie", ParentId: { } memberPage } &&
                        room.Sections.ContainsKey(memberPage) && program.Pages?.GetValueOrDefault(memberPage)?.Removed.ContainsKey(row.Controller) != true)
                        continue;
                    if (!nodes.TryGetValue(row.Controller, out var blind) || Type(blind) != "AutoJalousie" ||
                        design.Removed.ContainsKey(row.Controller))
                        throw new InvalidDataException($"Choose a blind on {label} for {row.Name}. Use Central Shading for windows on other Config pages of the room.");
                }
                if (controller.NativeType == "CentralShade")
                {
                    if (!bindings.TryGetValue(controller.Path, out var group))
                        throw new InvalidDataException($"Choose a Central Shading group for {table}.");
                    if (group.StartsWith("@reuse:", StringComparison.Ordinal)) group = group[7..];
                    groups[group] = rows.Select(r => r.Controller).ToArray();
                    // Shared room settings are applied once on the blind's owning page.
                    foreach (var row in rows.Where(r => room == null && r.Settings.Count > 0))
                        if (!tableSettings.TryAdd(row.Controller, row) && tableSettings[row.Controller] != row)
                            throw new InvalidDataException($"Conflicting window tables for {row.Name}.");
                }
                else if (itemId != null)
                {
                    // One window keeps the ordinary motor pins and existing page wires.
                    var row = rows.Single();
                    bindings[controller.Path] = row.Controller;
                    var settings = new Dictionary<string, System.Text.Json.JsonElement>(controller.Settings);
                    foreach (var (name, value) in row.Settings) settings[name] = System.Text.Json.JsonSerializer.SerializeToElement(value);
                    graph = graph with { Blocks = graph.Blocks.Select(b => b == controller ? b with { Settings = settings } : b).ToArray() };
                }
                else graph = WindowExpansion.Expand(graph, controller, rows, bindings);
            }
            var parts = new Dictionary<string, XElement>();
            foreach (var block in graph.Blocks)
            {
                XElement item;
                var native = bindings.GetValueOrDefault(block.Path);
                bool restore = native?.StartsWith("@reuse:", StringComparison.Ordinal) == true;
                if (restore) native = native![7..];
                if (Primitive.Get(block.NativeType).Imported && !block.CreateConfigurable || native != null)
                {
                    if (native == null ||
                        !nodes.TryGetValue(native, out item!) || Type(item) != block.NativeType || owned.Contains(native))
                        throw new InvalidDataException($"Choose a distinct {block.NativeType} on this page.");
                    if (block.NativeType == "Memory" && (string?)item.Attribute("Tp") != "0")
                        throw new InvalidDataException("Choose a digital Memory block.");
                    if (restore)
                    {
                        if (block.NativeType != "CentralShade" || design.Removed.GetValueOrDefault(native) != "CentralShade")
                            throw new InvalidDataException("Choose a removed Central Shading group to reuse.");
                        // Reuse only the group identity and membership. Its old command
                        // wiring was explicitly deleted and must stay disconnected.
                        foreach (var pin in item.Elements("Co").Where(p => p.Elements("In").Any()))
                        {
                            pin.Elements("In").Remove();
                            pin.SetAttributeValue("Nc", null);
                        }
                        restoredGroups.Add(native);
                    }
                }
                else item = Create(block.NativeType, block.Path, block.Label ?? node.Call + " · " + block.Path[5..], configurable: block.CreateConfigurable);
                if (block.DigitalTimer && (string?)item.Attribute("Analog") == "true")
                    throw new InvalidDataException("A digital weekly timer needs a digital Config schedule.");
                parts.Add(block.Path, item);
                owned.Add(U(item));
                if (Primitive.Arithmetic(block.NativeType) && block.Settings.ContainsKey("Input1"))
                    constantBlocks.Add(item);
                foreach (var (setting, value) in block.Settings)
                {
                    var pin = item.Elements("Co").SingleOrDefault(p => Key(p) == setting)
                        ?? throw new InvalidDataException($"{block.NativeType} on {label} has no {setting} setting.");
                    // Adopting a comparison with an already connected operand
                    // preserves its original fallback unless explicitly edited.
                    if (native != null && Primitive.Arithmetic(block.NativeType) && setting == "Input2" &&
                        !block.ExplicitSettings.Contains(setting) && pin.Elements("In").Any())
                        continue;
                    if (NativeProperties.Setting(block.NativeType, setting) != null && pin.Elements("In").Any())
                        throw new InvalidDataException($"{setting} on {label} is wired in Config.");
                    if (setting == "Remanence") pin.SetAttributeValue("Inv", value.GetBoolean() ? "true" : null);
                    else pin.SetAttributeValue("Def", XmlConvert.ToString(value.GetDecimal()));
                }
            }
            XElement Port(string name, string direction)
            {
                int split = name.LastIndexOf(direction, StringComparison.Ordinal);
                if (split < 0 || !parts.TryGetValue(name[..split], out var part))
                    throw new InvalidDataException($"Page {label} · {node.Call} cannot resolve {name} to a native connector.");
                return part.Elements("Co").SingleOrDefault(p => Key(p) == name[(split + direction.Length)..].Split('[')[0])
                    ?? throw new InvalidDataException($"Missing native pin {name} on {label}.");
            }
            var internalPins = parts.Values.SelectMany(part => part.Elements("Co")).Select(U).ToHashSet();
            var incomingCounts = graph.Wires.GroupBy(w => w.To).ToDictionary(g => g.Key, g => g.Count());
            foreach (var wire in graph.Wires)
            {
                if (wire.From.StartsWith("root.in.", StringComparison.Ordinal)) continue;
                if (wire.To.StartsWith("root.out.", StringComparison.Ordinal))
                {
                    _ = Port(wire.From, ".out.");
                    continue;
                }
                var target = Port(wire.To, ".in.");
                var origin = Port(wire.From, ".out.");
                var driver = U(origin);
                if (Drivers(target).Contains(driver)) continue;
                if (!added.Contains(target.Parent!) && !added.Contains(origin.Parent!))
                    throw new InvalidDataException($"The existing {node.Call} wiring on {label} no longer matches {wire.To}.");
                if (!added.Contains(target.Parent!) && Drivers(target).Length > 0)
                {
                    // Specializing a function can insert a new block between
                    // existing components (for example a guard before a meter).
                    // Replace only a single internal link that belongs to this call.
                    if (incomingCounts[wire.To] != 1 || Drivers(target).Length != 1 || !internalPins.Contains(Drivers(target)[0]))
                        throw new InvalidDataException($"{Key(target)} already has a driver. Choose a free controller.");
                    target.Elements("In").Remove();
                }
                target.Add(new XElement("In", new XAttribute("Input", driver)));
                target.SetAttributeValue("Nc", Drivers(target).Length);
            }
            if (parts.Count == 0 && graph.Wires.Count == 0 && graph.Excluded.Count == 0)
                throw new InvalidDataException($"Page {label} · {node.Call} has no blocks or connected outputs.");
            calls.Add(new(key, null, graph, parts.ToDictionary(p => p.Key, p => U(p.Value)), program.Functions[node.Call])
                { RoomTarget = roomTarget });
        }
        foreach (var call in calls)
        {
            call.Resolve(page);
            call.Mapping = mappingPlan.Calls.GetValueOrDefault(call.Id);
            if (call.Mapping != null)
                call.RoomTarget = design.Assets![call.Mapping.Asset].Name(program);
        }
        var pins = nodes.Values.SelectMany(n => n.Elements("Co")).ToDictionary(U);
        foreach (var row in tableSettings.Values)
        {
            if (owned.Contains(row.Controller))
                throw new InvalidDataException($"Set {row.Name} overrides on its direct controller or clear them in the group table.");
            foreach (var (setting, value) in row.Settings)
            {
                var pin = nodes[row.Controller].Elements("Co").SingleOrDefault(p => Key(p) == setting);
                if (pin == null || pin.Elements("In").Any() || design.Defaults.ContainsKey(U(pin)))
                    throw new InvalidDataException($"Check {setting} on {row.Name}. It is missing, wired or already overridden.");
                pin.SetAttributeValue("Def", XmlConvert.ToString(value));
            }
        }
        foreach (var (key, members) in groups)
        {
            var controller = Require(nodes, key);
            if (Type(controller) != "CentralShade" || members.Distinct().Count() != members.Length ||
                members.Any(m => index.Objects.GetValueOrDefault(m)?.Type != "AutoJalousie"))
                throw new InvalidDataException("Choose distinct Automatic Shading controllers for this group.");
            controller.SetAttributeValue("rec", members.Length == 0 ? null : string.Join(",", members));
        }
        foreach (var (key, title) in design.Titles)
        {
            if (owned.Contains(key)) throw new InvalidDataException("Edit this title in the shared function.");
            Require(nodes, key).SetAttributeValue("Title", title);
        }
        foreach (var (key, edits) in design.Schedules ?? [])
        {
            if (optionalRemoved.ContainsKey(key) || inactiveGeneratedBlocks.Contains(key) && !nodes.ContainsKey(key)) continue;
            WeeklySchedule.Apply(Require(nodes, key), edits);
        }
        foreach (var (key, properties) in design.BlockProperties ?? [])
        {
            if (optionalRemoved.ContainsKey(key) || inactiveGeneratedBlocks.Contains(key) && !nodes.ContainsKey(key)) continue;
            var item = Require(nodes, key);
            foreach (var (name, value) in properties)
                if (name.StartsWith("App.", StringComparison.Ordinal))
                    AppPresentation.Apply(project, item, name[4..], value);
                else NativeProperties.Apply(item, name, value);
        }
        var controlled = calls.SelectMany(c => c.Graph.Blocks.Where(b => c.Blocks.ContainsKey(b.Path))
            .SelectMany(b => b.Settings.Keys.Select(k => (c.Blocks[b.Path], k)))).ToHashSet();
        foreach (var (key, value) in design.Defaults)
        {
            if (!pins.ContainsKey(key) && inactiveGeneratedPins.Contains(key)) continue;
            var pin = Require(pins, key);
            var type = Type(pin.Parent!);
            var owner = U(pin.Parent!);
            var setting = NativeProperties.Setting(type, Key(pin));
            if (owned.Contains(owner) && setting == null ||
                !decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                throw new InvalidDataException($"Invalid native value for {Key(pin)}.");
            // Explicit function arguments override the local Config defaults.
            if (controlled.Contains((owner, Key(pin)))) continue;
            if (setting != null && pin.Elements("In").Any())
                throw new InvalidDataException($"{setting.Caption} is wired in Config. Edit its driver instead.");
            if (Primitive.Names.Contains(type) && Primitive.Get(type).Parameters.GetValueOrDefault(Key(pin))?.Type == SignalKind.Duration && number <= 0)
                throw new InvalidDataException($"{Key(pin)} requires a positive duration.");
            if (type == "AutoJalousie") ShadingSettings.Validate(Key(pin), number);
            else setting?.Validate(Key(pin), number);
            pin.SetAttributeValue("Def", XmlConvert.ToString(number));
        }
        foreach (var (key, inverted) in design.Inverted)
        {
            var pin = Require(pins, key);
            if (owned.Contains(U(pin.Parent!))) throw new InvalidDataException("Edit this setting in the shared function.");
            pin.SetAttributeValue("Inv", inverted ? "true" : null);
        }

        // Calls keep their public pin names when their implementation changes.
        var inputs = calls.SelectMany(c => c.Inputs.Select(p => (Name: c.Id + ".in." + p.Key, p.Value)))
            .ToDictionary(p => p.Name, p => p.Value);
        // A compiler-lowered conversion can have a native connector type that
        // differs from its public pin (for example Boolean to Number).
        var inputKinds = calls.SelectMany(c => c.Definition.Inputs.Select(p => (Name: c.Id + ".in." + p.Key, p.Value)))
            .ToDictionary(p => p.Name, p => p.Value);
        var outputs = calls.SelectMany(c => c.Outputs.Select(p => (Name: c.Id + ".out." + p.Key, p.Value)))
            .ToDictionary(p => p.Name, p => p.Value);
        var internalWires = calls.SelectMany(c => c.InternalSources).ToDictionary(p => p.Key, p => p.Value);
        var forwards = calls.SelectMany(c => c.Forwarded.Select(p =>
            (Output: c.Id + ".out." + p.Key, Input: c.Id + ".in." + p.Value, Call: c, Name: p.Key)))
            .ToDictionary(f => f.Output);
        var forwardedInputs = forwards.Values.Select(f => f.Input).ToHashSet();
        var inactive = calls.SelectMany(c => c.Graph.InactiveInputs.Select(k => c.Id + ".in." + k)).ToHashSet();
        var inactiveOutputs = calls.SelectMany(c => c.Graph.InactiveOutputs.Select(k => c.Id + ".out." + k)).ToHashSet();
        // A mapping owns the assigned ports and hardware destinations. Remove
        // old native output wiring when a member is removed from a mapped group.
        if (mappingPlan.Calls.Count > 0)
        {
            var destinations = new HashSet<string>();
            foreach (var (target, feed) in design.Feeds)
            {
                if (target.StartsWith(RoomAsset.Prefix, StringComparison.Ordinal))
                {
                    var physical = RoomAsset.OutputTarget(design, program, project, id, target);
                    if (!destinations.Add(physical) && mappingPlan.Generated.ContainsKey(target))
                        throw new InvalidDataException("A room output is already assigned by another wire or mapping.");
                    if (mappingPlan.Generated.TryGetValue(target, out var callId))
                    {
                        var owner = calls.Single(c => c.Id == callId);
                        var allowed = owner.Mapping!.Outputs.SelectMany(p => owner.Outputs.GetValueOrDefault(p) ?? []).ToHashSet();
                        if (Drivers(Require(pins, physical)).Any(driver => !allowed.Contains(driver)))
                            throw new InvalidDataException($"Page {label} · Disconnect the existing driver before mapping {Key(Require(pins, physical))}.");
                    }
                }
                else if (pins.ContainsKey(target)) destinations.Add(target);
            }
            foreach (var call in calls.Where(c => c.Mapping != null))
            {
                var mappedOutputs = call.Mapping!.Outputs.SelectMany(p => call.Outputs.GetValueOrDefault(p) ?? []).ToHashSet();
                foreach (var target in index.Connections.Where(c => mappedOutputs.Contains(c.Source.Id) &&
                    index.Objects[c.Target.ObjectId] is { ParentId: { } owner, Type: "OutputRef", ReferenceId: { } device } &&
                    owner == id && index.Objects[device].Type != "Memory")
                    .Select(c => c.Target.Id).Distinct().Where(p => !destinations.Contains(p)))
                {
                    var previous = Drivers(Require(pins, target));
                    design.Feeds.Add(target, new(previous, previous.Where(p => !mappedOutputs.Contains(p)).ToArray()));
                    destinations.Add(target);
                }
            }
        }
        var resolving = new HashSet<string>();
        string[] ResolveSource(string address)
        {
            if (routes.Sources.TryGetValue((id, address), out var signal)) return [signal];
            if (RoomAsset.ContactSource(design, program, index, id, address) is string contact)
                return [contact];
            if (!forwards.TryGetValue(address, out var link))
                return outputs.TryGetValue(address, out var connectors) ? connectors.ToArray() : [address];
            var call = link.Call;
            if (call.ForwardedDrivers.TryGetValue(link.Name, out var result)) return result;
            var input = call.Forwarded[link.Name];
            if (!resolving.Add(address) || resolving.Count > 256)
                throw new InvalidDataException($"Page {label} · Check the forwarding chain at {call.Name}.{link.Name} for a loop or excessive depth.");
            if (call.Graph.PublishedDrivers.TryGetValue(input, out var published)) result = [published];
            else if (design.Feeds.TryGetValue(link.Input, out var feed))
                result = feed.Sources.SelectMany(ResolveSource).ToArray();
            else
            {
                // An adopted input may already have a driver in the original Config page.
                var existing = inputs[link.Input].Select(pin =>
                    Drivers(Require(pins, pin)).Except(internalWires.GetValueOrDefault(pin) ?? []).Order().ToArray()).ToArray();
                result = existing.FirstOrDefault() ?? [];
                if (existing.Any(set => !set.SequenceEqual(result)))
                    throw new InvalidDataException($"Page {label} · {call.Name}.{input} has conflicting drivers.");
            }
            resolving.Remove(address);
            if (result.Length == 0 && !draft)
                throw new InvalidDataException($"Page {label} · Connect {call.Name}.{input} to supply output {link.Name}.");
            call.ForwardedDrivers.Add(link.Name, result);
            return result;
        }
        var known = BlockLibrary.Inspect(null).ToDictionary(p => p.Type);
        var directions = new HashSet<(string, string, bool)>();
        foreach (var c in index.Connections)
        {
            directions.Add((index.Objects[c.Source.ObjectId].Type, c.Source.Key, true));
            directions.Add((index.Objects[c.Target.ObjectId].Type, c.Target.Key, false));
        }
        SignalKind? Kind(XElement pin, bool output)
        {
            if (output && routes.Types.TryGetValue(U(pin), out var kind)) return kind;
            string type = Type(pin.Parent!), name = Key(pin);
            if (known.ContainsKey(type))
            {
                var spec = Primitive.Get(type).Block;
                var field = (output ? spec.Outputs : spec.Inputs).FirstOrDefault(f => f.Name == name);
                if (field?.Type is Scalar scalar) return scalar.Kind;
                if (field?.Type is FixedArray { Element: Scalar item }) return item.Kind;
            }
            if (!ReferencePort(type, name, output) && !directions.Contains((type, name, output)))
                throw new InvalidDataException($"Unknown signal direction on {type} · {name}.");
            return null;
        }
        var edited = new HashSet<string>();
        var implicitInputs = new HashSet<string>();
        foreach (var call in calls)
        foreach (var (name, driver) in call.Graph.PublishedDrivers)
        {
            implicitInputs.Add(call.Id + ".in." + name);
            if (call.Instance != null) continue; // Already emitted by the hardware-instance compiler.
            foreach (var token in call.Inputs.GetValueOrDefault(name) ?? [])
            {
                var pin = Require(pins, token);
                var keep = internalWires.GetValueOrDefault(token) ?? [];
                var previous = Drivers(pin).Except(keep).ToArray();
                if (previous.SequenceEqual([driver])) continue;
                if (previous.Length > 0 || keep.Contains(driver))
                    throw new InvalidDataException($"Page {label} · {call.Name}.{name} has an existing Config driver. Disconnect it before using the published default.");
                pin.Add(new XElement("In", new XAttribute("Input", driver)));
                pin.SetAttributeValue("Nc", Drivers(pin).Length);
                edited.Add(token);
            }
        }
        foreach (var (target, storedFeed) in design.Feeds)
        {
            var feed = storedFeed;
            var mappingCall = mappingPlan.Generated.TryGetValue(target, out var mappingId) ? calls.Single(c => c.Id == mappingId) : null;
            if (inactive.Contains(target))
            {
                // Reducing the interface size must not silently hide a connected
                // input (especially on an adopted native controller).
                if (feed.Sources.Length > 0 && calls.Any(c => target.StartsWith(c.Id + ".in.", StringComparison.Ordinal) &&
                        c.Definition.PortMinimums?.ContainsKey(target[(c.Id.Length + 1)..]) == true))
                    throw new InvalidDataException($"Page {label} · Disconnect {target.Split(".in.").Last()} before reducing the input count.");
                continue; // Keep ordinary disabled Studio wires for re-enabling.
            }
            if (implicitInputs.Contains(target)) continue;
            if (feed.Sources.FirstOrDefault(inactiveOutputs.Contains) is { } disabled)
                throw new InvalidDataException($"Page {label} · Disconnect {disabled.Split(".out.").Last()} before disabling this output.");
            var unresolved = inputs.GetValueOrDefault(target) is { Count: 0 } && !forwardedInputs.Contains(target) ? target :
                feed.Sources.FirstOrDefault(s => outputs.GetValueOrDefault(s) is { Count: 0 } && !forwards.ContainsKey(s));
            if (unresolved != null && !draft && feed.Sources.Length > 0)
            {
                var call = calls.First(c => unresolved.StartsWith(c.Id + ".", StringComparison.Ordinal));
                throw new InvalidDataException($"Page {label} · Wire {unresolved[(call.Id.Length + 1)..]} inside {call.Name} before exporting.");
            }
            var sources = feed.Sources.SelectMany(ResolveSource).ToArray();
            if (target.StartsWith(RoomAsset.Prefix, StringComparison.Ordinal))
            {
                var destination = RoomAsset.OutputTarget(design, program, project, id, target);
                inputs[target] = [destination];
                var asset = design.Assets![target.Split(".in.")[0]];
                if (asset.Kind == RoomAsset.Shade)
                {
                    if (sources.Length != 1 || !pins.TryGetValue(sources[0], out var driverPin))
                        throw new InvalidDataException($"Page {label} · Connect each motor direction to one local output.");
                    if (Type(driverPin.Parent!) == "AutoJalousie" &&
                        Key(driverPin) != (target.EndsWith(".down", StringComparison.Ordinal) ? "OutputDown" : "OutputUp"))
                        throw new InvalidDataException($"Page {label} · Match the shading output to the motor direction.");
                }
                else
                {
                    if (sources.Length == 0 && !draft || sources.Any(s => !pins.ContainsKey(s)) ||
                        sources.Length > 1 && sources.Except(feed.Previous).Any())
                        throw new InvalidDataException($"Page {label} · Choose one local driver for {asset.Name(program)}.");
                    foreach (var s in sources)
                    {
                        var driver = pins[s];
                        bool audio = Type(driver.Parent!) == "MusicPlayer" &&
                            Key(driver) is "OutAudio" or "OutAudioL" or "OutAudioR" or "OutAudioSub";
                        if (audio != (asset.Kind == "Audio"))
                            throw new InvalidDataException($"Page {label} · Connect a MusicPlayer audio output to a speaker.");
                        var device = index.Objects[index.Connectors[destination].ObjectId].ReferenceId!;
                        // Imported Config projects can already have a numeric
                        // output wired to a digital relay. Replacing the
                        // reference symbol with a room asset must preserve that
                        // exact driver. New numeric wiring still needs an analog
                        // channel; Previous is checked against the native pin below.
                        if (!audio && Kind(driver, true) == SignalKind.Number && !feed.Previous.Contains(s) &&
                            !project.Hardware.Channel(device, false, index.Objects[device].Type).Analog)
                            throw new InvalidDataException($"Page {label} · Choose an analog output for {asset.Name(program)}.");
                    }
                }
            }
            // External sources may survive edits to another wire on a shared
            // pin. Never add, remove or retarget them through the page editor.
            var local = sources.Where(pins.ContainsKey).ToArray();
            foreach (var source in local)
            {
                var driver = pins[source];
                if (Type(driver.Parent!) is "OutputRef" or "OutputRefLM")
                    throw new InvalidDataException("Device-side connections belong in Config.");
            }
            var tokens = inputs.GetValueOrDefault(target) ?? [target];
            if (mappingCall != null && tokens.Count > 0)
            {
                var current = tokens.Select(token => Drivers(Require(pins, token)).Except(internalWires.GetValueOrDefault(token) ?? []).ToArray()).ToArray();
                if (current.Any(previous => !previous.Order().SequenceEqual(current[0].Order())))
                    throw new InvalidDataException($"Page {label} · Mapping input has conflicting native drivers.");
                feed = feed with { Previous = current[0] };
            }
            foreach (var token in tokens)
            {
                var pin = Require(pins, token);
                SignalKind? kind = inputKinds.TryGetValue(target, out var publicKind) ? publicKind : Kind(pin, false);
                foreach (var s in local)
                {
                    var other = Kind(pins[s], true);
                    if (kind != null && other != null && kind != other)
                        throw new InvalidDataException($"Cannot connect {other} to {kind}.");
                }
                var keep = internalWires.GetValueOrDefault(token) ?? [];
                var previous = Drivers(pin).Except(keep).ToArray();
                // A public input can acquire additional native consumers when
                // an optional branch is enabled. New pins have no prior wiring.
                var expectedPrevious = added.Contains(pin.Parent!) ? [] : feed.Previous;
                if (!edited.Add(token) || Type(pin.Parent!) == "InputRef" ||
                    !previous.Where(s => !pins.ContainsKey(s)).ToHashSet().SetEquals(sources.Except(local)) ||
                    sources.Distinct().Count() != sources.Length ||
                    !previous.Order().SequenceEqual(expectedPrevious.Order()))
                    throw new InvalidDataException($"Conflicting or external wiring on {label} · {Key(pin)}. Check the original drivers.");
                if (mappingCall != null)
                    foreach (var driver in sources) mappingCall.MappingConnections.Add((driver, token));
                if (previous.SequenceEqual(sources)) continue;
                if (keep.Intersect(sources).Any()) throw new InvalidDataException("Duplicate internal driver.");
                pin.Elements("In").Where(w => previous.Except(sources).Contains((string)w.Attribute("Input")!)).Remove();
                foreach (var s in sources.Except(previous)) pin.Add(new XElement("In", new XAttribute("Input", s)));
                pin.SetAttributeValue("Nc", Drivers(pin).Length == 0 ? null : Drivers(pin).Length);
            }
        }
        foreach (var (key, light) in design.LightTargets ?? [])
        {
            var call = calls.FirstOrDefault(c => c.Id == key);
            var (name, members) = light.Resolve(program, id);
            string[] drivers;
            SignalKind signal;
            if (call != null)
            {
                if (!call.Definition.Outputs.TryGetValue(light.Output, out signal) ||
                    signal is not (SignalKind.Boolean or SignalKind.Number) || call.Graph.InactiveOutputs.Contains(light.Output))
                    throw new InvalidDataException($"Choose an active lighting output on {label}.");
                drivers = ResolveSource(key + ".out." + light.Output);
                if (drivers.Length != 1 || !pins.ContainsKey(drivers[0]))
                    throw new InvalidDataException($"Connect {call.Name}.{light.Output} to one local signal before selecting lights.");
                call.RoomTarget = name;
            }
            else
            {
                if (!nodes.TryGetValue(key, out var controller) || Type(controller) != "LightController2" ||
                    owned.Contains(key) || design.Removed.ContainsKey(key) ||
                    !light.Output.StartsWith("AQ", StringComparison.Ordinal) ||
                    controller.Elements("Co").SingleOrDefault(p => Key(p) == light.Output) is not { } output)
                    throw new InvalidDataException($"Choose an available lighting controller output on {label}.");
                drivers = [U(output)];
                signal = SignalKind.Boolean;
            }
            foreach (var member in members)
            {
                var target = light.Pin(member, project, id, signal);
                var pin = Require(pins, target);
                if (Drivers(pin).SequenceEqual(drivers)) continue;
                if (Drivers(pin).Length != 0)
                    throw new InvalidDataException($"{member.Name} already has a different driver. Check the output in the room Blueprint.");
                pin.Add(new XElement("In", new XAttribute("Input", drivers[0])));
                pin.SetAttributeValue("Nc", 1);
                edited.Add(target);
            }
        }
        var removedPins = new HashSet<string>();
        foreach (var (key, type) in design.Removed.Concat(optionalRemoved.Where(p => !design.Removed.ContainsKey(p.Key))))
        {
            if (restoredGroups.Contains(key)) continue;
            var item = Require(nodes, key);
            if (Type(item) != type || owned.Contains(key) || item.Attribute("Ref") != null || item.Elements("C").Any() ||
                index.Objects.Values.Any(o => o.ReferenceId == key))
                throw new InvalidDataException("Cannot remove a referenced block, a device or a function component.");
            removedPins.UnionWith(item.Elements("Co").Select(U));
            item.Remove();
        }
        if (removedPins.Count > 0)
        {
            if (index.Connections.Any(c => removedPins.Contains(c.Source.Id) &&
                index.Objects[c.Target.ObjectId].ParentId != id))
                throw new InvalidDataException($"A block on {label} feeds another page or device. Disconnect that link in Config first.");
            // Do this after applying page feeds, whose previous drivers still
            // refer to the unmodified source. Keep all other drivers and metadata.
            foreach (var pin in page.Elements("C").Elements("Co"))
            {
                var links = pin.Elements("In").Where(w => removedPins.Contains((string)w.Attribute("Input")!)).ToArray();
                if (links.Length == 0) continue;
                links.Remove();
                int count = pin.Elements("In").Count();
                pin.SetAttributeValue("Nc", count == 0 ? null : count);
                edited.Add(U(pin));
            }
        }
        if (edited.Count > 0)
        {
            var wires = pins.Values.Where(p => p.Parent!.Parent != null)
                .SelectMany(p => Drivers(p).Where(pins.ContainsKey)
                    .Select(s => new Wire(U(pins[s].Parent!) + ".out." + s, U(p.Parent!) + ".in." + U(p)))).ToArray();
            SubgraphCompiler.CheckGateCycles(page.Elements("C").Select(n =>
                new NativeNode(U(n), Type(n), null, null, [])).ToArray(), wires);
        }
        // Only prune during export. The editor keeps the original identities, settings and
        // outgoing wires so reconnecting a button restores its entire branch.
        var disconnected = edited.Where(p => !Drivers(pins[p]).Any()).Select(p => pins[p].Parent!);
        var omitted = draft ? 0 : OmitDisconnected(index, id, nodes, added.Concat(disconnected).Where(n => !constantBlocks.Contains(n)), owned);
        NativePageLayout.Place(page, added);
        if (draft) return 0;
        foreach (var item in added.Where(n => n.Parent != null))
        {
            var spec = Primitive.Get(Type(item));
            foreach (var port in spec.RequiredInputs)
                if (!item.Elements("Co").Any(c => Key(c) == port.Split('[')[0] &&
                    (c.Elements("In").Any() || constantBlocks.Contains(item) && c.Attribute("Def") != null)))
                    throw new InvalidDataException($"Page {label} · {Type(item)} needs a wire on {port}.");
            foreach (var (name, parameter) in spec.Parameters)
                if (parameter.Required &&
                    !item.Elements("Co").Any(c => Key(c) == name && c.Attribute("Def") != null))
                    throw new InvalidDataException($"Page {label} · {Type(item)} needs a value for {name}.");
        }
        return omitted;
    }

    private static int OmitDisconnected(ProjectIndex index, string pageId, Dictionary<string, XElement> nodes,
        IEnumerable<XElement> candidates, HashSet<string> owned)
    {
        static string U(XElement n) => (string)n.Attribute("U")!;
        var queue = new Queue<XElement>(candidates.Distinct());
        if (queue.Count == 0) return 0;

        // A page edit must never invalidate a reference or a consumer on a different page.
        var reserved = index.Objects.Values.Select(o => o.ReferenceId).OfType<string>()
            .Concat(index.Connections.Where(c => index.Objects[c.Source.ObjectId].PageId == pageId &&
                index.Objects[c.Target.ObjectId].ParentId != pageId).Select(c => c.Source.ObjectId))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var consumers = nodes.Values.Where(n => n.Parent != null).SelectMany(n => n.Elements("Co"))
            .SelectMany(p => p.Elements("In")).ToLookup(link => (string)link.Attribute("Input")!);
        int omitted = 0;
        while (queue.TryDequeue(out var item))
        {
            if (item.Parent == null || item.Attribute("Ref") != null || item.Elements("C").Any() ||
                reserved.Contains(U(item)) || item.Elements("Co").Elements("In").Any()) continue;
            var type = (string)item.Attribute("Type")!;
            if (!Creatable(type) || Primitive.Get(type).Block.Inputs.Count == 0) continue;

            foreach (var output in item.Elements("Co"))
                foreach (var link in consumers[U(output)])
                {
                    var input = link.Parent!;
                    var target = input.Parent!;
                    link.Remove();
                    int count = input.Elements("In").Count();
                    input.SetAttributeValue("Nc", count == 0 ? null : count);
                    // Follow the disconnected branch through expanded functions, but
                    // leave unrelated original Config blocks and other drivers intact.
                    if (count == 0 && (owned.Contains(U(target)) || !index.Objects.ContainsKey(U(target))))
                        queue.Enqueue(target);
                }
            item.Remove();
            omitted++;
        }
        return omitted;
    }

    // Config can express an OR with several drivers on a single pin. Only
    // collapse explicitly mapped OR gates when the source has the same wiring.
    private static PageGraph CombineOrInputs(PageGraph graph, Dictionary<string, string> mappings,
        Dictionary<string, XElement> nodes)
    {
        var merged = mappings.Where(pair => pair.Value == "@combine").Select(pair => pair.Key).ToHashSet();
        var wires = graph.Wires.ToList();
        InvalidDataException Mismatch() => new($"Check the combined OR wiring on {graph.Instance.Page}.");
        foreach (var gate in graph.Blocks.Where(b => merged.Contains(b.Path)))
        {
            if (gate.NativeType != "Or") throw Mismatch();
            var outputs = wires.Where(w => w.From == gate.Path + ".out.Q").ToArray();
            var inputs = wires.Where(w => w.To.StartsWith(gate.Path + ".in.", StringComparison.Ordinal)).ToArray();
            if (outputs.Length != 1 || inputs.Length < 2) throw Mismatch();
            wires.Remove(outputs[0]);
            foreach (var input in inputs)
            {
                wires.Remove(input);
                wires.Add(new(input.From, outputs[0].To));
            }
        }

        string Source(Wire w)
        {
            int split = w.From.LastIndexOf(".out.", StringComparison.Ordinal);
            if (split < 0 || !mappings.TryGetValue(w.From[..split], out var id) || !nodes.TryGetValue(id, out var node))
                throw Mismatch();
            return (string?)node.Elements("Co").SingleOrDefault(p => (string?)p.Attribute("K") == w.From[(split + 5)..])
                ?.Attribute("U") ?? throw Mismatch();
        }
        var remaining = graph.Blocks.Where(b => !merged.Contains(b.Path)).ToArray();
        foreach (var group in wires.GroupBy(w => w.To).Where(g => g.Count() > 1).ToArray())
        {
            if (group.Key.StartsWith("root.out.", StringComparison.Ordinal))
            {
                var ids = group.Select(Source).ToHashSet();
                if (ids.Count != group.Count() || !nodes.Values.SelectMany(n => n.Elements("Co")).Any(pin =>
                    ids.IsSubsetOf(pin.Elements("In").Select(i => (string)i.Attribute("Input")!)))) throw Mismatch();
                continue;
            }
            // Either native input of the same OR can carry the third driver.
            int split = group.Key.LastIndexOf(".in.", StringComparison.Ordinal);
            string path = group.Key[..split];
            // Both the HVAC and first-generation room controller have
            // a Boolean Stop input that can combine a floor limit and tariff.
            // Preserve that native OR when extracting the two signals; the
            // regular page-feed checks still validate the external driver.
            if (group.Key[(split + 4)..] == "Stop" &&
                remaining.Any(b => b.Path == path && b.NativeType is "HVACController" or "IRoomcontrol") &&
                mappings.TryGetValue(path, out var heatingId) && nodes.TryGetValue(heatingId, out var heating))
            {
                var stop = heating.Elements("Co").SingleOrDefault(p => (string?)p.Attribute("K") == "Stop");
                var external = group.Where(w => w.From.StartsWith("root.in.", StringComparison.Ordinal)).ToArray();
                var internalDrivers = group.Except(external).Select(Source).ToArray();
                var actualStopDrivers = stop?.Elements("In").Select(p => (string)p.Attribute("Input")!).ToArray() ?? [];
                if (stop == null || (string?)stop.Attribute("Inv") == "true" || external.Length != 1 ||
                    internalDrivers.Length == 0 || internalDrivers.Distinct().Count() != internalDrivers.Length ||
                    internalDrivers.Except(actualStopDrivers).Any() || actualStopDrivers.Except(internalDrivers).Count() > 1)
                    throw Mismatch();
                continue;
            }
            // A digital timer and manual switch can share one input of an AND.
            // Reuse it only if the graph represents every original driver.
            if (remaining.Any(b => b.Path == path && b.NativeType == "And") &&
                mappings.TryGetValue(path, out var andId) && nodes.TryGetValue(andId, out var and))
            {
                var input = and.Elements("Co").SingleOrDefault(p => (string?)p.Attribute("K") == group.Key[(split + 4)..]);
                var drivers = group.Select(Source).ToArray();
                if (input == null || (string?)input.Attribute("Inv") == "true" || drivers.Distinct().Count() != drivers.Length ||
                    !drivers.ToHashSet().SetEquals(input.Elements("In").Select(p => (string)p.Attribute("Input")!)))
                    throw Mismatch();
                continue;
            }
            if (!remaining.Any(b => b.Path == path && b.NativeType == "Or") ||
                !mappings.TryGetValue(path, out var id) || !nodes.TryGetValue(id, out var gate)) throw Mismatch();
            var feeds = wires.Where(w => w.To.StartsWith(path + ".in.", StringComparison.Ordinal)).ToArray();
            var actual = gate.Elements("Co").Where(p => (string?)p.Attribute("K") is "I1" or "I2").ToArray();
            if (feeds.Select(Source).Distinct().Count() != feeds.Length ||
                actual.Any(p => (string?)p.Attribute("Inv") == "true") ||
                actual.Sum(p => p.Elements("In").Count()) != feeds.Length) throw Mismatch();
            foreach (var feed in feeds)
            {
                string driver = Source(feed);
                var matches = actual.Where(p => p.Elements("In").Any(i => (string?)i.Attribute("Input") == driver)).ToArray();
                if (matches.Length != 1) throw Mismatch();
                wires.Remove(feed);
                wires.Add(new(feed.From, path + ".in." + (string?)matches[0].Attribute("K")));
            }
        }
        return graph with { Blocks = remaining, Wires = wires };
    }

    internal static string NativeId(string page, string key) =>
        NativeEmitter.StableId(page, $"page/{key}/native", "block");
}
