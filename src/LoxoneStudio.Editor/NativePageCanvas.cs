using System.Windows;
using System.Windows.Media;
using LoxoneStudio.Core;
using LoxoneStudio.Loxone;

namespace LoxoneStudio.Editor;

internal sealed record PagePort(string Block, string Name, bool Output, string Address, string[] Pins)
{
    internal string? HardwareName { get; set; }
    internal PublishedSignal? Publication { get; set; }
    internal string? PublicationId { get; set; }
    internal string DisplayName => Publication == null ? Name :
        (Publication.AvailableInBlueprint ? "↗ " : "Disabled · ") +
        (Publication.Output == null ? Publication.Name : Name + " · " + Publication.Name);
    internal PagePort[]? Members { get; init; }
    internal string? ReferenceType { get; init; }
    internal string Path => Block + (Output ? ".out." : ".in.") + Address;
}
internal sealed record PageBlock(string Id, string Title, string Type, PageFunction? Call, NodePosition At)
{
    public RoomAsset? Asset { get; init; }
    public bool IsGlobal { get; init; }
    public List<PagePort> Ports { get; } = [];
}

internal sealed partial class PageScene
{
    internal SubgraphProgram? Program { get; }
    internal Dictionary<string, PageBlock> Blocks { get; } = [];
    internal Dictionary<string, PagePort> Ports { get; } = [];
    internal List<Wire> Wires { get; } = [];
    // Pin identities survive switching between the room and Config views.
    private string PinKey(string path)
    {
        var port = Ports[path];
        if (port.Members is { Length: 1 }) port = port.Members[0];
        return port.Pins.Length == 0 ? port.Path : string.Join("/", port.Pins.Order(StringComparer.Ordinal));
    }
    internal Wire ConnectorKey(Wire wire) => new(PinKey(wire.From), PinKey(wire.To));
    internal Dictionary<string, string> Owners { get; } = [];
    internal HashSet<string> Connected { get; } = [];
    internal NativeProject Project { get; }
    internal Dictionary<string, string> Sources { get; } = [];
    internal StudioPage? Room { get; set; }
    internal Dictionary<string, string> BlockSections { get; } = [];
    internal string Section(string id) => BlockSections.GetValueOrDefault(id, Sources[id]);
    internal Dictionary<string, string> Captions { get; } = [];
    internal string Key(string id) => Blocks[id].Call?.Id ?? id;
    internal void Include(PageScene other)
    {
        foreach (var (k, b) in other.Blocks) Blocks.Add(k, b);
        foreach (var (k, p) in other.Ports) Ports.Add(k, p);
        foreach (var (k, v) in other.Owners) Owners.Add(k, v);
        foreach (var (k, v) in other.Sources) Sources.Add(k, v);
        foreach (var (k, v) in other.Captions) Captions.Add(k, v);
        Connected.UnionWith(other.Connected);
        Wires.AddRange(other.Wires);
    }

    internal void LinkSections()
    {
        var portById = Ports.Values.SelectMany(p => p.Pins.Select(id => (id, p)))
            .ToLookup(x => (x.id, x.p.Output), x => x.p);
        var seen = new HashSet<Wire>();
        foreach (var c in Project.Index.Connections)
        {
            if (!Owners.TryGetValue(c.Source.ObjectId, out var a) || !Owners.TryGetValue(c.Target.ObjectId, out var b) ||
                Sources[a] == Sources[b]) continue;
            var from = portById[(c.Source.Id, true)].FirstOrDefault(port => port.Pins.Length == 1 ||
                port.Pins.All(pin => Project.Index.Connections.Any(link =>
                    link.Target.Id == c.Target.Id && link.Source.Id == pin)));
            var to = portById[(c.Target.Id, false)].FirstOrDefault();
            if (from != null && to != null && seen.Add(new(from.Path, to.Path))) Wires.Add(new(from.Path, to.Path));
        }
    }

    internal PageScene(NativeProject project, string pageId, List<PageFunction>? calls = null, NativeProject? original = null,
        string? caption = null, PageDesign? design = null, SubgraphProgram? program = null)
    {
        Project = project;
        Program = program;
        if (caption != null) Captions[pageId] = caption;
        var index = project.Index;
        var xml = project.CopyPage(pageId);
        var members = xml.Elements("C").Select((n, i) => new
        {
            Id = (string)n.Attribute("U")!,
            At = new NodePosition(int.TryParse((string?)n.Attribute("Px"), out var x) ? x / 5.2 : i % 4 * 342,
                int.TryParse((string?)n.Attribute("Py"), out var y) ? y / 4.0 : i / 4 * 170)
        }).ToDictionary(p => p.Id, p => p.At);
        var sides = new Dictionary<(string, bool), PagePort>();
        PagePort Add(PageBlock block, string label, bool output, string address, params string[] ids)
        {
            var port = new PagePort(block.Id, label, output, address, ids);
            block.Ports.Add(port);
            Ports.Add(port.Path, port);
            if (!output || ids.Length == 1)
                foreach (var id in ids) sides.TryAdd((id, output), port);
            return port;
        }
        foreach (var call in calls ?? [])
        {
            var points = call.Blocks.Values.Select(id => members[id]).ToArray();
            var at = points.Length == 0 ? new NodePosition(0, 0) : new(points.Average(p => p.X), points.Min(p => p.Y));
            var block = new PageBlock(caption == null ? call.Id : pageId + "/" + call.Id, call.Name, "Function  ·  " + (call.RoomTarget ?? call.Graph.Instance.Anchor?.Name ??
                $"{points.Length} blocks"), call, at);
            Blocks.Add(block.Id, block);
            foreach (var id in call.Blocks.Values) Owners.Add(id, block.Id);
            foreach (var (name, pins) in call.Inputs)
                if (call.Definition.Inputs.ContainsKey(name) &&
                    (!PublishedInputs.IsDefault(call.Definition, name, call.Graph.Instance.PublishedOverrides) || PublishedInputs.IsWired(call.Graph.Instance, name)) &&
                    (!call.Graph.InactiveInputs.Contains(name) || call.Definition.Parameters.Values.Any(p => p.ConnectedInput == name)))
                    Add(block, name, false, call.Id + ".in." + name, pins.ToArray());
            if (call.Instance == null && MappingExpansion.Find(call.Definition) is { } mapping)
                Add(block, "◇ " + (MappingExpansion.InputOf(call.Definition)?.Name ?? mapping.Expansion.Type + " mapping"), false, call.Id + "." + MappingExpansion.Input);
            var windowPort = ReferencePort.List(call.Definition, true).FirstOrDefault(p => p.Type == "Window");
            if (call.Instance == null && (windowPort != null || design?.WindowRooms?.ContainsKey(call.Id) == true ||
                design?.WindowTables?.ContainsKey(call.Id) == true ||
                call.Graph.Blocks.Count(b => b.NativeType is "AutoJalousie" or "CentralShade") == 1))
                Add(block, windowPort?.Label ?? RoomAsset.WindowName, false, call.Id + "." + RoomAsset.Input);
            foreach (var (name, pins) in call.Outputs)
                if (!call.Graph.InactiveOutputs.Contains(name))
                    Add(block, call.Graph.WindowOutputs.GetValueOrDefault(name) ?? name, true, call.Id + ".out." + name, pins.ToArray());
        }
        var directions = new HashSet<(string, string, bool)>();
        void Observe(ProjectIndex data)
        {
            foreach (var c in data.Connections)
            {
                directions.Add((data.Objects[c.Source.ObjectId].Type, c.Source.Key, true));
                directions.Add((data.Objects[c.Target.ObjectId].Type, c.Target.Key, false));
            }
        }
        Observe(index);
        if (original != null && original.Index != index) Observe(original.Index);
        var byObject = index.Connectors.Values.Where(c => members.ContainsKey(c.ObjectId)).ToLookup(c => c.ObjectId);
        foreach (var (id, at) in members)
        {
            if (project.Routes?.Helpers.Contains(id) == true) continue;
            if (Owners.ContainsKey(id)) continue;
            Owners.Add(id, id);
            var obj = index.Objects[id];
            var global = HouseReference.Supported(obj) ? program?.HouseIo?.GetValueOrDefault(obj.ReferenceId!) : null;
            var block = new PageBlock(id, global ?? BlueprintCanvas.BlockTitle(index, obj), obj.Type, null, at)
                { IsGlobal = global != null };
            Blocks.Add(id, block);
            if (calls == null) continue;
            var spec = Primitive.Names.Contains(obj.Type) ? Primitive.Get(obj.Type).Block : null;
            foreach (var p in byObject[id].OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                if (obj.Type != "InputRef" && (spec?.Inputs.Any(i => i.Name == p.Key) == true ||
                    PageCompiler.ReferencePort(obj.Type, p.Key, false) || directions.Contains((obj.Type, p.Key, false))))
                    Add(block, p.Key, false, p.Id, p.Id);
                if (obj.Type is not ("OutputRef" or "OutputRefLM") && (spec?.Outputs.Any(i => i.Name == p.Key) == true ||
                    PageCompiler.ReferencePort(obj.Type, p.Key, true) || directions.Contains((obj.Type, p.Key, true))))
                    Add(block, p.Key, true, p.Id, p.Id);
            }
        }
        // Prefer the declared function output selected on the instance.
        // Older workspaces may still contain direct native-pin publications.
        foreach (var (publicationId, signal) in program?.PublishedSignals ?? [])
        {
            string pinId = signal.ConnectorId(publicationId);
            if (signal.Page != pageId || !index.Connectors.TryGetValue(pinId, out var native) ||
                !Owners.TryGetValue(native.ObjectId, out var owner)) continue;
            var block = Blocks[owner];
            var port = signal.Call != null && signal.Output != null
                ? block.Ports.SingleOrDefault(p => p.Output && p.Address == signal.Call + ".out." + signal.Output)
                : sides.GetValueOrDefault((pinId, true));
            port ??= Add(block, native.Key, true, pinId, pinId);
            port.Publication = signal;
            port.PublicationId = publicationId;
        }
        if (program != null && design?.Assets != null)
        foreach (var (id, asset) in design.Assets)
        {
            bool Available(string? reference) => PublishedSignal.Pin(reference) is not string key ||
                program.PublishedSignals?.GetValueOrDefault(key)?.AvailableInBlueprint == true;
            if (asset.Kind == RoomAsset.Published &&
                program.PublishedSignals?.GetValueOrDefault(asset.Item)?.AvailableInBlueprint != true) continue;
            if (asset.Kind is RoomAsset.Motion or RoomAsset.Temperature &&
                !Available(asset.FindItem(program)?.Reference)) continue;
            var title = asset.Name(program) ?? "Missing room item";
            var type = "◇ " + asset.Label;
            var block = new PageBlock(id, title, type, null, new(0, 0)) { Asset = asset };
            Blocks.Add(id, block);
            string HardwareName(string? reference) => PublishedSignal.Pin(reference) is string pin
                ? program.PublishedSignals?.GetValueOrDefault(pin)?.Path ?? "Missing published signal"
                : reference != null && index.Objects.TryGetValue(reference, out var slot)
                ? BlueprintCanvas.BlockTitle(index, slot) : "Unmapped";
            if (asset.Kind == RoomAsset.Mapping)
            {
                var mapping = asset.FindRoom(program)?.Mappings?.FirstOrDefault(m => m.Id == asset.Item);
                Add(block, "◇ " + (mapping?.Type ?? "Mapping"), true, id + ".out." + MappingExpansion.Port);
                foreach (var input in Blocks.Values.Where(b => b.Call?.Mapping?.Asset == id)
                    .SelectMany(b => b.Ports).Where(p => !p.Output && MappingExpansion.IsPort(p.Address)))
                {
                    Wires.Add(new(block.Ports[0].Path, input.Path));
                    Connected.Add(block.Ports[0].Path);
                    Connected.Add(input.Path);
                }
            }
            else if (asset.Kind == RoomAsset.Published)
            {
                Add(block, program.PublishedSignals![asset.Item].Type.ToString(), true, id + ".out.1");
                block.Ports[^1].HardwareName = title;
            }
            else if (asset.IsInput)
            {
                if (asset.FindItem(program) is not { } item) continue;
                var contacts = RoomAsset.Contacts(item);
                for (int i = 0; i < contacts.Length; i++)
                {
                    Add(block, contacts[i], true, id + ".out." + (i + 1));
                    block.Ports[^1].HardwareName = HardwareName(RoomAsset.Contact(item, i + 1)) +
                        (asset.Kind == RoomAsset.Motion && item.InvertContact == true ? " · inverted" : "");
                }
            }
            else if (asset.DeviceType is { } deviceType)
            {
                var baseline = original ?? project;
                var address = id + ".in.signal";
                var token = design.Feeds.ContainsKey(address)
                    ? RoomAsset.OutputTarget(design, program, baseline, pageId, address) : null;
                Add(block, ReferencePort.Names(deviceType)[0], false, address, token == null ? [] : [token]);
                var input = block.Ports[^1];
                input.HardwareName = HardwareName(asset.DeviceReference(program, baseline.Index));
                if (token != null) sides[(token, false)] = input;
            }
            else if (asset.Kind == RoomAsset.Shade)
            {
                var baseline = original ?? project;
                foreach (var direction in new[] { "up", "down" })
                {
                    var address = id + ".in." + direction;
                    var token = design.Feeds.ContainsKey(address)
                        ? RoomAsset.MotorTarget(design, program, baseline, pageId, address) : null;
                    Add(block, "Motor " + direction, false, address, token == null ? [] : [token]);
                    var input = block.Ports[^1];
                    input.HardwareName = HardwareName(asset.MotorReference(program, baseline.Index, direction == "down"));
                    if (token != null) sides[(token, false)] = input;
                }
            }
            else
            {
                Add(block, RoomAsset.WindowName, true, id + ".out." + RoomAsset.Window);
                if (asset.Kind == "Windows" && asset.FindItem(program) is { OpenReference: { } reference } window && Available(reference))
                {
                    Add(block, "Open", true, id + ".out.open");
                    block.Ports[^1].HardwareName = HardwareName(reference) + (window.InvertContact == true ? " · inverted" : "");
                }
                foreach (var input in Blocks.Values.Where(b => b.Call != null && asset.Selected(design, b.Call.Id))
                             .SelectMany(b => b.Ports).Where(p => !p.Output && RoomAsset.IsWindow(p.Address)))
                {
                    Wires.Add(new(block.Ports[0].Path, input.Path));
                    Connected.Add(block.Ports[0].Path);
                    Connected.Add(input.Path);
                }
            }
        }
        foreach (var key in Blocks.Keys) Sources[key] = pageId;
        var combined = Ports.Values.Where(p => p.Output && p.Pins.Length > 1)
            .SelectMany(p => p.Pins.Select(id => (id, p))).ToLookup(pair => pair.id, pair => pair.p);
        var targets = combined.Count == 0 ? null : index.Connections.ToLookup(c => c.Target.Id, c => c.Source.Id);
        PagePort? Show(Connector pin, bool output, string? target = null)
        {
            if (!Owners.TryGetValue(pin.ObjectId, out var owner)) return null;
            // A separate branch may use just one of the underlying signals.
            if (target != null && targets != null)
                foreach (var group in combined[pin.Id])
                    if (group.Pins.All(targets[target].Contains))
                    {
                        Connected.Add(group.Path);
                        return group;
                    }
            if (!sides.TryGetValue((pin.Id, output), out var port))
            {
                var block = Blocks[owner];
                string name = pin.Key;
                if (block.Call != null)
                {
                    var path = block.Call.Blocks.Single(p => p.Value == pin.ObjectId).Key.Split('.');
                    name = (path.Length > 2 ? path[^2] : path[^1]) + " · " + pin.Key;
                }
                Add(block, name, output, pin.Id, pin.Id);
                port = sides[(pin.Id, output)];
            }
            Connected.Add(port.Path);
            return port;
        }
        // The native connection bypasses the function. Studio must only draw the
        // user's two logical wires, without hiding other uses of the same signal.
        var bypasses = new HashSet<(string Source, string Target)>();
        if (program != null && design?.Assets != null)
            foreach (var (target, feed) in design.Feeds)
            foreach (var source in feed.Sources)
                if (source.StartsWith(RoomAsset.Prefix, StringComparison.Ordinal) &&
                    Ports.Values.Any(p => !p.Output && p.Address == target) &&
                    (project.Routes?.Sources.GetValueOrDefault((pageId, source)) ??
                     RoomAsset.ContactSource(design, program, original?.Index ?? index, pageId, source, index)) is string contact)
                    bypasses.Add((contact, target));
        if (design != null && calls?.Any(c => c.ForwardedDrivers.Count > 0) == true)
        {
            var drivers = calls.SelectMany(c => c.ForwardedDrivers.Select(p =>
                (Address: c.Id + ".out." + p.Key, p.Value))).ToDictionary(p => p.Address, p => p.Value);
            foreach (var (target, feed) in design.Feeds)
            foreach (var address in feed.Sources)
                if (drivers.TryGetValue(address, out var ids))
                    foreach (var driver in ids) bypasses.Add((driver, target));
        }
        var seen = new HashSet<(string, string)>();
        var implicitLinks = (calls ?? []).SelectMany(call => call.Graph.PublishedDrivers.SelectMany(binding =>
            (call.Inputs.GetValueOrDefault(binding.Key) ?? []).Select(target => (Source: binding.Value, Target: target)))).ToHashSet();
        implicitLinks.UnionWith((calls ?? []).SelectMany(call => call.MappingConnections));
        foreach (var link in index.Connections)
        {
            if (implicitLinks.Contains((link.Source.Id, link.Target.Id))) continue;
            if (project.Routes is { } routes && (routes.Helpers.Contains(link.Source.ObjectId) ||
                routes.Helpers.Contains(link.Target.ObjectId))) continue;
            if (Owners.TryGetValue(link.Source.ObjectId, out var from) &&
                Owners.GetValueOrDefault(link.Target.ObjectId) == from && Blocks[from].Call != null &&
                Blocks[from].Call!.InternalSources.GetValueOrDefault(link.Target.Id)?.Contains(link.Source.Id) == true) continue;
            if (calls != null &&
                (!Owners.ContainsKey(link.Source.ObjectId) && index.Objects[link.Target.ObjectId].Type == "InputRef" ||
                 !Owners.ContainsKey(link.Target.ObjectId) && index.Objects[link.Source.ObjectId].Type is "OutputRef" or "OutputRefLM"))
                continue;
            if (bypasses.Count > 0 && bypasses.Contains((link.Source.Id,
                sides.GetValueOrDefault((link.Target.Id, false))?.Address ?? link.Target.Id))) continue;
            var a = Show(link.Source, true, link.Target.Id);
            var b = Show(link.Target, false);
            if (a != null && b != null && seen.Add((a.Path, b.Path))) Wires.Add(new(a.Path, b.Path));
        }
        // Forwarded and unfinished ports have no native endpoint of their own.
        if (design != null && Ports.Values.Any(p => p.Pins.Length == 0))
        {
            var addresses = Ports.Values.ToLookup(p => (p.Address, p.Output));
            foreach (var (target, feed) in design.Feeds)
            foreach (var source in feed.Sources)
            {
                var a = addresses[(source, true)].FirstOrDefault();
                var b = addresses[(target, false)].FirstOrDefault();
                if (a == null || b == null || a.Pins.Length > 0 && b.Pins.Length > 0 || !seen.Add((a.Path, b.Path))) continue;
                Wires.Add(new(a.Path, b.Path));
                Connected.Add(a.Path);
                Connected.Add(b.Path);
            }
        }
    }
}

internal sealed partial class BlueprintCanvas
{
    internal Action<string?>? InspectNative { get; set; }
    internal Action<string>? PublishPort { get; set; }
    internal Action<string, NodePosition>? MovePage { get; set; }
    internal Action<string?, string>? WirePage { get; set; }
    internal bool PageEditable { get; private set; }
    internal PageScene? DisplayedScene { get; private set; }
    private IReadOnlyList<Wire>? pageWires;
    internal int InternalLinks => lines.Count;
    internal int BlockCount => cards.Count;
    internal IEnumerable<Rect> CardBounds => cards.Select(c => c.Box);
    internal IEnumerable<Geometry> WirePaths => lines.Select(line => line.Curve);

    internal static string BlockTitle(ProjectIndex index, NativeObject item)
    {
        if (!string.IsNullOrWhiteSpace(item.Title)) return item.Title == item.Type ? BlockNames.Display(item.Type) : item.Title;
        if (item.ReferenceId != null && index.Objects.TryGetValue(item.ReferenceId, out var device) &&
            !string.IsNullOrWhiteSpace(device.Title)) return device.Title;
        return BlockNames.Display(item.Type);
    }

    internal void ShowNative(NativeProject source, string pageId) => ShowScene(new(source, pageId), null, true);

    // Closing a five-block function can leave a large empty area between
    // input and output references. Pack short signal chains into columns.
    private static Dictionary<string, NodePosition> Compact(PageScene scene)
    {
        var levels = scene.Blocks.Keys.ToDictionary(k => k, _ => 0);
        if (levels.Count > 14) return [];
        for (int pass = 0; pass <= levels.Count; pass++)
        {
            bool changed = false;
            foreach (var wire in scene.Wires)
            {
                string a = scene.Ports[wire.From].Block, b = scene.Ports[wire.To].Block;
                if (levels[b] > levels[a]) continue;
                levels[b] = levels[a] + 1;
                changed = true;
            }
            if (!changed) break;
            if (pass == levels.Count) return [];
        }
        if (levels.Values.Distinct().Count() < 2) return [];
        var result = new Dictionary<string, NodePosition>();
        double x = 0;
        foreach (var column in scene.Blocks.Values.GroupBy(b => levels[b.Id]).OrderBy(g => g.Key))
        {
            static double Height(PageBlock b) => 108 + 28 * Math.Max(1, Math.Max(
                b.Ports.Count(p => p.Output), b.Ports.Count(p => !p.Output)));
            double top = -column.Sum(Height) / 2;
            foreach (var b in column.OrderBy(b => b.At.Y).ThenBy(b => b.At.X))
            {
                result[b.Id] = new(x, top);
                top += Height(b);
            }
            x += column.Max(b => WidthOf(b)) + 84;
        }
        return result;
    }

    private static double WidthOf(PageBlock block)
    {
        double width = block.Call != null ? 322 :
            block.Type is "AutoJalousie" or "CentralShade" ? 340 :
            block.Type is "InputRef" or "OutputRef" ? 236 : 294;
        if (block.Ports.Any(p => p.Publication?.Output != null)) return Math.Max(440, width);
        return block.Ports.Any(p => p.Publication != null) ? Math.Max(360, width) : width;
    }

    internal void ShowScene(PageScene scene, PageDesign? design, bool fit, Dictionary<string, PageDesign>? designs = null,
        WireConnector[]? connectors = null)
    {
        Cancel();
        PageEditable = design != null;
        DisplayedScene = scene;
        pageWires = scene.Wires;
        BindConnectors(pageWires, connectors, scene.ConnectorKey);
        cards.Clear();
        pins.Clear();
        linked.Clear();
        linked.UnionWith(scene.Connected);
        signalColors.Clear();
        PageWire = null;
        Selected = SelectedTarget = hover = null;
        var compact = design == null ? [] : Compact(scene);
        var appVisible = scene.Project.AppVisibleIds;
        foreach (var block in scene.Blocks.Values.OrderByDescending(b => design?.Layout.ContainsKey(b.Id) == true)
                     .ThenBy(b => b.At.Y).ThenBy(b => b.At.X))
        {
            var left = block.Ports.Where(p => !p.Output && !scene.Folded.Contains(p.Path)).ToArray();
            var right = block.Ports.Where(p => p.Output && !scene.Folded.Contains(p.Path)).ToArray();
            int rows = Math.Max(1, Math.Max(left.Length, right.Length));
            var saved = design?.Layout.GetValueOrDefault(block.Id);
            var pos = saved ?? compact.GetValueOrDefault(block.Id) ?? block.At;
            var area = new Rect(pos.X, pos.Y, WidthOf(block), 58 + 28 * rows);
            if (saved == null && scene.Captions.Count == 0)
                foreach (var other in cards.OrderBy(c => c.Box.Top))
                {
                    var margin = other.Box;
                    margin.Inflate(28, 17);
                    if (margin.IntersectsWith(area)) area.Y = margin.Bottom + 1;
                }
            var ports = new List<Pin>();
            void Side(PagePort[] side, bool output)
            {
                for (int i = 0; i < side.Length; i++)
                {
                    var p = side[i];
                    var pin = new Pin(p.Path, output, new(output ? area.Right : area.Left, area.Top + 63 + i * 28),
                        p.DisplayName, i < Math.Min(left.Length, right.Length) ? area.Width / 2 - 20 : area.Width - 32);
                    ports.Add(pin);
                    pins.Add(pin.Path, pin);
                    signalColors[pin.Path] = p.Publication != null ? p.Publication.AvailableInBlueprint ? "6BE6C5" : "C79FFF" :
                        RoomAsset.IsWindow(p.Address) || MappingExpansion.IsPort(p.Address) ? "F4CA78" : p.Members != null ? "86C9FF" : "6DB3E8";
                }
            }
            Side(left, false);
            Side(right, true);
            var color = block.Asset != null ? "F4CA78" : block.Call != null ? "C79FFF" : block.Type switch
            {
                "InputRef" => "6BE6C5", "OutputRef" or "OutputRefLM" => "FFB663", _ => "76B5FF"
            };
            string subtitle = block.IsGlobal ? "House  ·  " + block.Type : block.Type;
            if (block.Ports.Any(p => p.Publication?.AvailableInBlueprint == true)) subtitle += "  ·  Published";
            else if (block.Ports.Any(p => p.Publication != null)) subtitle += "  ·  Disabled publication";
            bool AssetVisible()
            {
                if (block.Asset == null || scene.Program == null || block.Asset.FindItem(scene.Program) is not { } item)
                    return false;
                return new[] { item.Reference, item.DownReference, item.OpenReference, item.AppStatusReference }
                    .OfType<string>().Any(id => appVisible.Contains(id) ||
                        scene.Project.Index.Objects.GetValueOrDefault(id)?.ReferenceId is string deviceId && appVisible.Contains(deviceId));
            }
            bool shown = AssetVisible() || appVisible.Contains(block.Id) ||
                scene.Project.Index.Objects.GetValueOrDefault(block.Id)?.ReferenceId is string device && appVisible.Contains(device) ||
                block.Call?.Blocks.Values.Any(appVisible.Contains) == true;
            cards.Add(new(block.Id, area, block.Title, subtitle, color, ports.ToArray(), []) { AppVisible = shown });
        }
        PackSections(scene, designs);
        if (PageEditable) OrderInputs(scene);
        Rewire();
        if (fit) Fit();
        InvalidateVisual();
    }

    // Keep parallel commands in the same order on both sides. Function
    // interfaces retain their declared order and only native inputs move.
    private void OrderInputs(PageScene scene)
    {
        var drivers = scene.Wires.ToLookup(w => w.To, w => w.From);
        var bundles = scene.Wires.GroupBy(w => (scene.Ports[w.From].Block, scene.Ports[w.To].Block))
            .Where(group => group.Count() >= 3)
            .SelectMany(group => group.Select(w => (w.From, w.To, Y: group.Average(e => pins[e.From].At.Y))))
            .ToLookup(item => item.To);
        for (int i = 0; i < cards.Count; i++)
        {
            var card = cards[i];
            if (scene.Blocks[card.Id].Call != null) continue;
            var inputs = card.Pins.Where(p => !p.Source).ToArray();
            if (inputs.Length < 2) continue;
            var sorted = inputs.OrderBy(p => bundles.Contains(p.Path) ? bundles[p.Path].First().Y :
                    drivers[p.Path].Select(s => pins[s].At.Y).DefaultIfEmpty(double.PositiveInfinity).Average())
                .ThenBy(p => bundles.Contains(p.Path) ? pins[bundles[p.Path].First().From].At.Y : p.At.Y).ToArray();
            var ports = card.Pins.ToArray();
            for (int j = 0; j < inputs.Length; j++)
                pins[sorted[j].Path] = ports[j] = sorted[j] with { At = inputs[j].At, LabelWidth = inputs[j].LabelWidth };
            cards[i] = card with { Pins = ports };
        }
    }

    private void RouteWires(IEnumerable<Wire> connections)
    {
        var boxes = cards.Select(c => c.Box).Concat(Frames.Values.Select(FrameHeader))
            .Concat(tags.Select(t => t.Box)).ToArray();
        var wires = connections.Where(w => !connectors.ContainsKey(w) && pins.ContainsKey(w.From) && pins.ContainsKey(w.To))
            .OrderByDescending(w => Math.Abs(pins[w.From].At.X - pins[w.To].At.X)).ToArray();
        var shared = boxes.Length <= 160 ? new WireRouter(boxes, pins.Values.Select(p => p.At)) : null;
        foreach (var wire in wires)
        {
            var a = pins[wire.From].At;
            var b = pins[wire.To].At;
            var router = shared;
            if (router == null)
            {
                var area = Rect.Inflate(new Rect(a, b), 180, 240);
                router = new WireRouter(boxes.Where(area.IntersectsWith), [a, b]);
            }
            var path = router.Route(a, b);
            lines.Add((wire, path == null ? Curve(a, b) : WireRouter.Rounded(path)));
        }
    }
}
