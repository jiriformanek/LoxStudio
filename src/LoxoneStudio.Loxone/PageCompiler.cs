using System.Globalization;
using LoxoneStudio.Core;
using System.Xml;
using System.Xml.Linq;

namespace LoxoneStudio.Loxone;

// A page only stores differences from Config. Unedited fields and devices stay in the source.
public sealed record PageDesign
{
    public Dictionary<string, Node> Nodes { get; init; } = [];
    public Dictionary<string, Dictionary<string, string>> Adoptions { get; init; } = [];
    public Dictionary<string, NodePosition> Layout { get; init; } = [];
    public Dictionary<string, string> Titles { get; init; } = [];
    public Dictionary<string, string> Defaults { get; init; } = [];
    public Dictionary<string, bool> Inverted { get; init; } = [];
    public Dictionary<string, PageFeed> Feeds { get; init; } = [];
    public Dictionary<string, string> Removed { get; init; } = [];
    public Dictionary<string, string[]>? ShadeGroups { get; set; }
}

public sealed record PageFeed(string[] Previous, string[] Sources);

internal sealed record PageFunction(string Id, int? Instance, PageGraph Graph, Dictionary<string, string> Blocks,
    Subgraph Definition)
{
    internal string Name => Graph.Instance.Function;
    // The interface exists even before a public port reaches a native connector.
    internal Dictionary<string, List<string>> Inputs { get; private init; } = Definition.Inputs.Keys.ToDictionary(k => k, _ => new List<string>());
    internal Dictionary<string, List<string>> Outputs { get; private init; } = Definition.Outputs.Keys.ToDictionary(k => k, _ => new List<string>());

    internal PageFunction WithInterface(Subgraph definition) => this with
    {
        Definition = definition,
        Inputs = definition.Inputs.Keys.ToDictionary(k => k, k => Inputs.GetValueOrDefault(k) ?? []),
        Outputs = definition.Outputs.Keys.ToDictionary(k => k, k => Outputs.GetValueOrDefault(k) ?? [])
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
        var compiled = SubgraphCompiler.CompileCalls(source, program, trace, draft);
        var project = compiled.Project;
        var calls = project.Index.Pages.ToDictionary(p => p.Id, _ => new List<PageFunction>());
        foreach (var (graph, i) in compiled.Pages.Select((graph, i) => (graph, i)))
        {
            var id = project.Index.Pages.Single(p => p.Title == graph.Instance.Page).Id;
            calls[id].Add(new("call:" + (graph.Instance.Anchor?.Id ?? "root"), i, graph, trace[graph.Instance], program.Functions[graph.Instance.Function]));
        }
        var changes = new Dictionary<string, Action<XElement>>();
        int omitted = 0;
        foreach (var (id, design) in program.Pages ?? [])
        {
            if (!calls.ContainsKey(id)) throw new InvalidDataException("A modified page is missing from this project.");
            changes.Add(id, page => omitted += Apply(program, project.Index, page, id, design, calls[id], draft));
        }
        if (changes.Count > 0)
            compiled = compiled with { Project = project.RewritePages(changes), OmittedBlocks = omitted };
        if (program.Pages?.Values.Any(d => d.ShadeGroups?.Count > 0 ||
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
        foreach (var (id, group) in calls.Where(p => p.Value.Count > 0 && !changes.ContainsKey(p.Key)))
        {
            var page = project.CopyPage(id);
            foreach (var call in group) call.Resolve(page);
        }
        return new(compiled, calls);
    }

    private static int Apply(SubgraphProgram program, ProjectIndex index, XElement page, string id, PageDesign design,
        List<PageFunction> calls, bool draft)
    {
        static string U(XElement n) => (string)n.Attribute("U")!;
        static string Type(XElement n) => (string)n.Attribute("Type")!;
        static string Key(XElement n) => (string)n.Attribute("K")!;
        static string[] Drivers(XElement n) => n.Elements("In").Select(x => (string)x.Attribute("Input")!).ToArray();
        static XElement Require(Dictionary<string, XElement> map, string key) =>
            map.GetValueOrDefault(key) ?? throw new InvalidDataException($"Missing page block or pin {key}. Check the source project.");
        var owned = calls.SelectMany(c => c.Blocks.Values).ToHashSet();
        var nodes = page.Elements("C").ToDictionary(U);
        var added = new List<XElement>();
        var label = (string?)page.Attribute("Title") ?? id;
        int position = 0;
        foreach (var (key, node) in design.Nodes)
        {
            XElement Create(string type, string path, string? title)
            {
                if (!Creatable(type))
                    throw new InvalidDataException($"{type} needs an existing Config block. Use a matched hardware instance.");
                string Stable(string part) => NativeEmitter.StableId(id, $"page/{key}/{path}", part);
                var item = NativeEmitter.Create(Primitive.Get(type), Stable, position++);
                item.SetAttributeValue("Title", title ?? type);
                nodes.Add(U(item), item);
                added.Add(item);
                page.Add(item);
                return item;
            }
            if (node.Native != null && node.Call == null)
            {
                var item = Create(node.Native, "native", node.Label);
                foreach (var (name, setting) in Primitive.Get(node.Native).Parameters)
                    if (setting.Default.ValueKind == System.Text.Json.JsonValueKind.Number)
                        item.Elements("Co").Single(p => Key(p) == name)
                            .SetAttributeValue("Def", XmlConvert.ToString(setting.Default.GetDecimal()));
                continue;
            }
            if (node.Call == null || node.Native != null)
                throw new InvalidDataException("Choose a native block or a function.");
            var instance = new PageCall(label, node.Call, [], []) { Args = node.Args };
            var graph = SubgraphCompiler.Preview(program with { Instances = [instance], Optimize = false }, true, draft).Single();
            if (design.Adoptions.TryGetValue(key, out var existing) &&
                existing.Keys.Except(graph.Blocks.Select(b => b.Path)).Any())
                throw new InvalidDataException($"The existing {node.Call} block mapping on {label} no longer matches the function.");
            if (existing != null && existing.ContainsValue("@combine"))
                graph = CombineOrInputs(graph, existing, nodes);
            var parts = new Dictionary<string, XElement>();
            foreach (var block in graph.Blocks)
            {
                XElement item;
                var native = design.Adoptions.GetValueOrDefault(key)?.GetValueOrDefault(block.Path);
                if (Primitive.Get(block.NativeType).Imported || native != null)
                {
                    if (native == null ||
                        !nodes.TryGetValue(native, out item!) || Type(item) != block.NativeType || owned.Contains(native))
                        throw new InvalidDataException($"Choose a distinct {block.NativeType} on this page.");
                    if (block.NativeType == "Memory" && (string?)item.Attribute("Tp") != "0")
                        throw new InvalidDataException("Choose a digital Memory block.");
                }
                else item = Create(block.NativeType, block.Path, block.Label ?? node.Call + " · " + block.Path[5..]);
                parts.Add(block.Path, item);
                owned.Add(U(item));
                foreach (var (setting, value) in block.Settings)
                {
                    var pin = item.Elements("Co").SingleOrDefault(p => Key(p) == setting)
                        ?? throw new InvalidDataException($"{block.NativeType} on {label} has no {setting} setting.");
                    if (block.NativeType == "AutoJalousie" && pin.Elements("In").Any())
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
                    throw new InvalidDataException($"{Key(target)} already has a driver. Choose a free controller.");
                target.Add(new XElement("In", new XAttribute("Input", driver)));
                target.SetAttributeValue("Nc", Drivers(target).Length);
            }
            if (parts.Count == 0 && graph.Wires.Count == 0)
                throw new InvalidDataException($"Page {label} · {node.Call} has no blocks or connected outputs.");
            calls.Add(new(key, null, graph, parts.ToDictionary(p => p.Key, p => U(p.Value)), program.Functions[node.Call]));
        }
        foreach (var call in calls) call.Resolve(page);
        var pins = nodes.Values.SelectMany(n => n.Elements("Co")).ToDictionary(U);
        foreach (var (key, members) in design.ShadeGroups ?? [])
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
        foreach (var (key, value) in design.Defaults)
        {
            var pin = Require(pins, key);
            if (owned.Contains(U(pin.Parent!)) || !decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                throw new InvalidDataException($"Invalid native value for {Key(pin)}.");
            var type = Type(pin.Parent!);
            if (Primitive.Names.Contains(type) && Primitive.Get(type).Parameters.GetValueOrDefault(Key(pin))?.Type == SignalKind.Duration && number <= 0)
                throw new InvalidDataException($"{Key(pin)} requires a positive duration.");
            if (type == "AutoJalousie") ShadingSettings.Validate(Key(pin), number);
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
        var outputs = calls.SelectMany(c => c.Outputs.Select(p => (Name: c.Id + ".out." + p.Key, p.Value)))
            .ToDictionary(p => p.Name, p => p.Value);
        var internalWires = calls.SelectMany(c => c.InternalSources).ToDictionary(p => p.Key, p => p.Value);
        var forwards = calls.SelectMany(c => c.Forwarded.Select(p =>
            (Output: c.Id + ".out." + p.Key, Input: c.Id + ".in." + p.Value, Call: c, Name: p.Key)))
            .ToDictionary(f => f.Output);
        var forwardedInputs = forwards.Values.Select(f => f.Input).ToHashSet();
        var resolving = new HashSet<string>();
        string[] ResolveSource(string address)
        {
            if (!forwards.TryGetValue(address, out var link))
                return outputs.TryGetValue(address, out var connectors) ? connectors.ToArray() : [address];
            var call = link.Call;
            if (call.ForwardedDrivers.TryGetValue(link.Name, out var result)) return result;
            var input = call.Forwarded[link.Name];
            if (!resolving.Add(address) || resolving.Count > 256)
                throw new InvalidDataException($"Page {label} · Check the forwarding chain at {call.Name}.{link.Name} for a loop or excessive depth.");
            if (design.Feeds.TryGetValue(link.Input, out var feed))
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
        foreach (var (target, feed) in design.Feeds)
        {
            var unresolved = inputs.GetValueOrDefault(target) is { Count: 0 } && !forwardedInputs.Contains(target) ? target :
                feed.Sources.FirstOrDefault(s => outputs.GetValueOrDefault(s) is { Count: 0 } && !forwards.ContainsKey(s));
            if (unresolved != null && !draft && feed.Sources.Length > 0)
            {
                var call = calls.First(c => unresolved.StartsWith(c.Id + ".", StringComparison.Ordinal));
                throw new InvalidDataException($"Page {label} · Wire {unresolved[(call.Id.Length + 1)..]} inside {call.Name} before exporting.");
            }
            var sources = feed.Sources.SelectMany(ResolveSource).ToArray();
            // External sources may survive edits to another wire on a shared
            // pin. Never add, remove or retarget them through the page editor.
            var local = sources.Where(pins.ContainsKey).ToArray();
            foreach (var source in local)
            {
                var driver = pins[source];
                if (Type(driver.Parent!) is "OutputRef" or "OutputRefLM")
                    throw new InvalidDataException("Device-side connections belong in Config.");
            }
            foreach (var token in inputs.GetValueOrDefault(target) ?? [target])
            {
                var pin = Require(pins, token);
                var kind = Kind(pin, false);
                foreach (var s in local)
                {
                    var other = Kind(pins[s], true);
                    if (kind != null && other != null && kind != other)
                        throw new InvalidDataException($"Cannot connect {other} to {kind}.");
                }
                var keep = internalWires.GetValueOrDefault(token) ?? [];
                var previous = Drivers(pin).Except(keep).ToArray();
                if (!edited.Add(token) || Type(pin.Parent!) == "InputRef" ||
                    !previous.Where(s => !pins.ContainsKey(s)).ToHashSet().SetEquals(sources.Except(local)) ||
                    sources.Distinct().Count() != sources.Length ||
                    !previous.Order().SequenceEqual(feed.Previous.Order()))
                    throw new InvalidDataException($"Conflicting or external wiring on {label} · {Key(pin)}. Check the original drivers.");
                if (previous.SequenceEqual(sources)) continue;
                if (keep.Intersect(sources).Any()) throw new InvalidDataException("Duplicate internal driver.");
                pin.Elements("In").Where(w => previous.Except(sources).Contains((string)w.Attribute("Input")!)).Remove();
                foreach (var s in sources.Except(previous)) pin.Add(new XElement("In", new XAttribute("Input", s)));
                pin.SetAttributeValue("Nc", Drivers(pin).Length == 0 ? null : Drivers(pin).Length);
            }
        }
        var removedPins = new HashSet<string>();
        foreach (var (key, type) in design.Removed)
        {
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
        var omitted = draft ? 0 : OmitDisconnected(index, id, nodes, added.Concat(disconnected), owned);
        NativePageLayout.Place(page, added);
        if (draft) return 0;
        foreach (var item in added.Where(n => n.Parent != null))
        {
            var spec = Primitive.Get(Type(item));
            foreach (var port in spec.RequiredInputs)
                if (!item.Elements("Co").Any(c => Key(c) == port.Split('[')[0] && c.Elements("In").Any()))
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
