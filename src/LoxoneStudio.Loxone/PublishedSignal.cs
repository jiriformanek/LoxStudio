using System.Text.Json.Serialization;
using System.Xml.Linq;
using LoxoneStudio.Core;

namespace LoxoneStudio.Loxone;

public sealed record PublishedSignal(string Name, string Namespace, string Room, string Page, SignalKind Type)
{
    public string? Description { get; init; }
    // The publication ID is stable across source changes. Older entries
    // use their original connector ID as both identity and source.
    public string? Call { get; init; }
    public string? Output { get; init; }
    public string? Source { get; init; }
    // Retain disabled publications from older workspaces. App presentation
    // belongs to the underlying native block and has its own settings.
    public bool? Blueprint { get; init; }
    [JsonIgnore] public bool AvailableInBlueprint => Blueprint != false;
    internal string ConnectorId(string publicationId) => Source ?? publicationId;
    [JsonIgnore] public string Path => string.Join(" / ", new[] { Namespace, Room, Name }.Where(s => !string.IsNullOrWhiteSpace(s)));
    internal const string Prefix = "published:";
    internal static string? Pin(string? reference) => reference?.StartsWith(Prefix, StringComparison.Ordinal) == true
        ? reference[Prefix.Length..] : null;
}

public sealed partial class NativeProject
{
    // Preview-only bookkeeping. The exported objects are ordinary Config blocks.
    internal PublishedRoutes? Routes { get; set; }
    private Dictionary<string, string?>? memoryTypes;
    public Dictionary<string, PublishedSignal> MemorySignals(string page, string group)
    {
        var result = new Dictionary<string, PublishedSignal>();
        string? Upstream(string block, string key)
        {
            if (Hardware.Port(block, key) is not { } pin) return null;
            var drivers = Hardware.Drivers(pin.Id).Take(2).ToArray();
            return drivers.Length == 1 ? drivers[0].Source.ObjectId : null;
        }
        string? Device(string block, string key) => Upstream(block, key) is string id &&
            Index.Objects[id].ReferenceId is string device ? Index.Objects[device].Title.Replace(@"\r\n", "").Trim() : null;
        foreach (var node in CopyPage(page).Elements("C").Where(n => (string?)n.Attribute("Type") == "Memory"))
        {
            string id = (string)node.Attribute("U")!;
            var output = Hardware.Port(id, (string?)node.Attribute("Tp") == "0" ? "Q" : "AQ");
            if (output == null || PublishedType(output.Id) is not { } kind) continue;
            string name = Index.Objects[id].Title.Trim();
            string room = Index.Objects.GetValueOrDefault(AppPresentation.Read(node, "Pr") ?? "")?.Title ?? "";
            string? detail = null;
            if (Upstream(id, "Input") is string source)
            {
                var on = Device(source, "InputTriggerOn");
                var off = Device(source, "InputTriggerOff");
                if (on != null && off != null)
                {
                    detail = on + " / " + off;
                    if (on.StartsWith("PG ") && on.EndsWith(" ON") && off == on[..^3] + " OFF")
                        name += " · " + on[..^3];
                }
                else if (Index.Objects[source].ReferenceId is string device) detail = Index.Objects[device].Title.Trim();
            }
            result[output.Id] = new(name, group, room, page, kind) { Description = detail };
        }
        return result;
    }

    internal SignalKind? PublishedType(string pin)
    {
        if (!Index.Connectors.TryGetValue(pin, out var output)) return null;
        var source = Index.Objects[output.ObjectId];
        if (IsAnalogConstant(pin)) return SignalKind.Number;
        if (source.PageId == null || source.ParentId != source.PageId) return null;
        if (source.Type == "Memory")
        {
            memoryTypes ??= root.Descendants("C").Where(c => (string?)c.Attribute("Type") == "Memory")
                .ToDictionary(c => (string)c.Attribute("U")!, c => (string?)c.Attribute("Tp"));
            return (memoryTypes.GetValueOrDefault(source.Id), output.Key) switch
            {
                ("0", "Q") => SignalKind.Boolean,
                ("1", "AQ") => SignalKind.Number,
                _ => null
            };
        }
        if (source.Type == "InputRef" && output.Key is "Q" or "AQ")
            return output.Key == "Q" || Hardware.Channels.Any(c => c.Id == source.ReferenceId && !c.Analog)
                ? SignalKind.Boolean : SignalKind.Number;
        if (!Primitive.Names.Contains(source.Type)) return null;
        var field = Primitive.Get(source.Type).Block.Outputs.FirstOrDefault(p => p.Name == output.Key);
        return field?.Type is Scalar { Kind: SignalKind.Boolean or SignalKind.Number } scalar ? scalar.Kind : null;
    }

    internal bool IsAnalogConstant(string pin) => Index.Connectors.TryGetValue(pin, out var output) && output.Key == "AQ" &&
        Index.Objects[output.ObjectId].Type == "Constant" &&
        root.Descendants("C").Any(c => (string?)c.Attribute("U") == output.ObjectId && (string?)c.Attribute("Analog") == "true");

    internal string? AnalogConstantValue(string id) =>
        root.Descendants("C").FirstOrDefault(c => (string?)c.Attribute("U") == id &&
            (string?)c.Attribute("Type") == "Constant" && (string?)c.Attribute("Analog") == "true")
            ?.Attribute("AnalogConstant")?.Value;

    // House constants live in a Constants caption outside the Config pages.
    // Their location remains identifiable without an artificial room-local source.
    internal string? PublishedContext(string pin)
    {
        if (!Index.Connectors.TryGetValue(pin, out var output)) return null;
        var source = Index.Objects[output.ObjectId];
        return source.PageId ?? (IsAnalogConstant(pin) ? source.ParentId : null);
    }
}

internal sealed class PublishedRoutes
{
    internal readonly HashSet<string> Helpers = [];
    internal readonly Dictionary<(string Page, string Address), string> Sources = [];
    internal readonly Dictionary<string, SignalKind> Types = [];
    private readonly Dictionary<string, List<XElement>> additions = [];
    internal IEnumerable<string> Pages => additions.Keys;

    internal void Attach(string id, XElement page)
    {
        if (additions.TryGetValue(id, out var list))
        {
            page.Add(list);
            NativePageLayout.Place(page, list);
        }
    }

    private void Add(string page, XElement node)
    {
        if (!Helpers.Add((string)node.Attribute("U")!)) return;
        if (!additions.TryGetValue(page, out var nodes)) additions[page] = nodes = [];
        nodes.Add(node);
    }

    internal static void Validate(NativeProject file, SubgraphProgram program)
    {
        var signals = program.PublishedSignals ?? [];
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var outputs = new HashSet<(string Page, string Call, string Output)>();
        foreach (var (id, signal) in signals)
        {
            if (string.IsNullOrWhiteSpace(signal.Name) || !names.Add(signal.Path))
                throw new InvalidDataException("Use a unique published name within each room and namespace.");
            if (signal.Call != null && signal.Output != null && !outputs.Add((signal.Page, signal.Call, signal.Output)))
                throw new InvalidDataException($"Output {signal.Output} already has a publication on this call.");
            string pin = signal.ConnectorId(id);
            if (file.PublishedType(pin) != signal.Type || file.PublishedContext(pin) != signal.Page)
                throw new InvalidDataException($"Missing or changed source for {signal.Path}. Check House → Published signals.");
        }
        void Check(Subgraph definition, string input, string publication)
        {
            if (publication.Length == 0) return;
            if (!definition.Inputs.TryGetValue(input, out var type) || !signals.TryGetValue(publication, out var signal) ||
                signal.Type != type || !signal.AvailableInBlueprint)
                throw new InvalidDataException($"Check the published signal for function input {input} before changing its publication.");
        }
        void CheckOverrides(string function, Dictionary<string, string>? overrides)
        {
            if (overrides == null) return;
            var definition = program.Functions[function];
            foreach (var (input, publication) in overrides)
            {
                if (definition.PublishedInputs?.ContainsKey(input) != true)
                    throw new InvalidDataException($"Remove the obsolete published input override on {function}.{input}.");
                Check(definition, input, publication);
            }
        }
        foreach (var definition in program.Functions.Values)
        {
            foreach (var (input, publication) in definition.PublishedInputs ?? []) Check(definition, input, publication);
            foreach (var node in definition.Nodes.Values.Where(n => n.Call != null)) CheckOverrides(node.Call!, node.PublishedOverrides);
        }
        foreach (var call in program.Instances) CheckOverrides(call.Function, call.PublishedOverrides);
        foreach (var node in (program.Pages ?? []).Values.SelectMany(d => d.Nodes.Values).Where(n => n.Call != null))
            CheckOverrides(node.Call!, node.PublishedOverrides);
        foreach (var room in program.StudioPages ?? [])
        foreach (var item in room.Items ?? [])
        {
            var reference = item.Kind == "Windows" ? item.OpenReference : item.Reference;
            if (PublishedSignal.Pin(reference) is string pin && (!signals.TryGetValue(pin, out var s) ||
                s.Type != (item.Kind == RoomAsset.Temperature ? SignalKind.Number : SignalKind.Boolean)))
                throw new InvalidDataException($"Check the published binding on {room.Name} · {item.Name}.");
        }
        foreach (var design in program.Pages?.Values.AsEnumerable() ?? [])
        foreach (var asset in design.Assets?.Values.AsEnumerable() ?? [])
            if (asset.Kind == RoomAsset.Published && !signals.ContainsKey(asset.Item))
                throw new InvalidDataException("Remove the Blueprint reference before unpublishing this signal.");
    }

    internal PublishedRoutes(NativeProject file, SubgraphProgram program, bool includePageFeeds = true)
    {
        var index = file.Index;
        if (file.Routes is { } existing)
        {
            Helpers.UnionWith(existing.Helpers);
            foreach (var (pin, type) in existing.Types) Types[pin] = type;
        }
        if (!includePageFeeds) return;
        foreach (var (page, design) in program.Pages ?? [])
        foreach (var address in design.Feeds.Values.SelectMany(f => f.Sources).Distinct())
        {
            if (!address.StartsWith(RoomAsset.Prefix, StringComparison.Ordinal)) continue;
            var parts = address.Split(".out.");
            if (parts.Length != 2 || design.Assets?.GetValueOrDefault(parts[0]) is not { } asset) continue;
            string? source;
            bool invert = false;
            if (asset.Kind == RoomAsset.Published && parts[1] == "1") source = asset.Item;
            else
            {
                if (asset.FindItem(program) is not { } item || asset.FindRoom(program)?.Sections.ContainsKey(page) != true) continue;
                bool window = asset.Kind == "Windows" && parts[1] == "open";
                if (!window && !(asset.Kind is RoomAsset.Motion or RoomAsset.Temperature && parts[1] == "1")) continue;
                source = PublishedSignal.Pin(window ? item.OpenReference : item.Reference);
                invert = item.InvertContact == true && asset.Kind != RoomAsset.Temperature;
                if (source == null && !invert) continue;
            }
            string local;
            SignalKind type = SignalKind.Boolean;
            if (source == null)
                local = RoomAsset.ContactSource(design, program, index, page, address)!;
            else
            {
                type = program.PublishedSignals?.GetValueOrDefault(source)?.Type ?? SignalKind.Boolean;
                local = Resolve(file, program, page, new(source, type));
            }
            if (invert)
            {
                string Id(string key) => NativeEmitter.StableId(page, "published/not/" + local, key);
                var gate = NativeEmitter.Create(Primitive.Get("Not"), Id, 0);
                gate.SetAttributeValue("Title", "Invert contact");
                Wire(gate, "I", local);
                Add(page, gate);
                local = Id("Q");
            }
            Sources.Add((page, address), local);
            Types[local] = type;
        }
    }

    internal string Resolve(NativeProject file, SubgraphProgram program, string page, PublishedInputBinding binding)
    {
        if (program.PublishedSignals?.GetValueOrDefault(binding.Publication) is not { } signal)
            throw new InvalidDataException("Missing published signal. Check the function or room binding.");
        if (!signal.AvailableInBlueprint)
            throw new InvalidDataException($"Disconnect {signal.Path} from Blueprint logic before disabling its Blueprint publication.");
        if (signal.Type != binding.Type)
            throw new InvalidDataException($"Check the signal type for {signal.Path}.");
        var address = PublishedSignal.Prefix + binding.Publication;
        if (Sources.TryGetValue((page, address), out var prior)) return prior;
        string source = signal.ConnectorId(binding.Publication);
        string local = signal.Page == page ? source : Import(file, page, source, signal);
        Sources.Add((page, address), local);
        Types[local] = binding.Type;
        return local;
    }

    private static void Wire(XElement node, string key, string source)
    {
        var pin = node.Elements("Co").Single(p => (string?)p.Attribute("K") == key);
        pin.SetAttributeValue("Nc", 1);
        pin.Add(new XElement("In", new XAttribute("Input", source)));
    }

    private static XElement Symbol(string type, string name, Func<string, string> id, params string[] keys)
    {
        var node = new XElement("C", new XAttribute("Type", type), new XAttribute("V", 179),
            new XAttribute("U", id("block")), new XAttribute("Title", name),
            new XAttribute("Px", 0), new XAttribute("Py", 0), new XAttribute("Px2", 2112), new XAttribute("Py2", 192),
            new XAttribute("Cl", type == "Memory" ? "238,238,238" : "0,0,0"),
            new XAttribute("Nio", keys.Length), new XAttribute("WF", type == "Memory" ? 16400 : 18432));
        foreach (var key in keys)
            node.Add(new XElement("Co", new XAttribute("K", key), new XAttribute("U", id(key))));
        return node;
    }

    private string Import(NativeProject file, string page, string source, PublishedSignal signal)
    {
        var index = file.Index;
        string device, output;
        int referenceType = 320;
        string key = signal.Type == SignalKind.Boolean ? "Q" : "AQ";
        if (index.Connectors.GetValueOrDefault(source) is { } pin &&
            index.Objects[pin.ObjectId].Type is "Memory" or "Constant")
        {
            device = pin.ObjectId;
            if (index.Objects[device].Type == "Constant")
            {
                if (signal.Type != SignalKind.Number || !file.IsAnalogConstant(pin.Id))
                    throw new InvalidDataException($"Check the numeric constant on {signal.Path}.");
                referenceType = 17;
            }
            output = file.Hardware.Port(device, "AQ")?.Id ??
                throw new InvalidDataException($"Missing native output on {signal.Path}.");
            // Config 285 connects a Memory or analog Constant's AQ to InputRef.AI.
            foreach (var slot in index.Objects.Values.Where(s => s.ParentId == page && s.Type == "InputRef" &&
                         s.ReferenceId == device).OrderBy(s => s.Id))
            {
                if (file.Hardware.Port(slot.Id, "AI") is { } input &&
                    file.Hardware.Drivers(input.Id).Select(c => c.Source.Id).SequenceEqual([output]) &&
                    file.Hardware.Port(slot.Id, key) is { } existing &&
                    !file.CopyPage(page).Elements("C").Single(n => (string?)n.Attribute("U") == slot.Id)
                        .Elements("Co").Any(c => (string?)c.Attribute("Inv") == "true")) return existing.Id;
            }
        }
        else
        {
            string Id(string part) => NativeEmitter.StableId(signal.Page, "published/memory/" + source, part);
            var store = Symbol("Memory", signal.Name, Id, "Input", "AQ", "Q");
            store.SetAttributeValue("Tp", signal.Type == SignalKind.Boolean ? 0 : 1);
            Wire(store, "Input", source);
            store.Add(new XElement("IoData"), new XElement("Display", new XAttribute("Unit", "<v.1>"), new XAttribute("StateOnly", "true")));
            if (!file.Index.Objects.ContainsKey(Id("block"))) Add(signal.Page, store);
            device = Id("block");
            output = Id("AQ");
        }
        string Ref(string part) => NativeEmitter.StableId(page, "published/ref/" + source, part);
        var symbol = Symbol("InputRef", signal.Name, Ref, "AI", "I", "AQ", "Q");
        symbol.SetAttributeValue("Ref", device);
        if (signal.Type == SignalKind.Number) symbol.SetAttributeValue("Analog", "true");
        symbol.SetAttributeValue("LinkRefType", referenceType);
        Wire(symbol, "AI", output);
        if (!file.Index.Objects.ContainsKey(Ref("block"))) Add(page, symbol);
        return Ref(key);
    }
}
