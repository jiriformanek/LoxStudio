using System.Globalization;
using System.IO;
using System.Text.Json;
using LoxoneStudio.Core;
using LoxoneStudio.Loxone;

namespace LoxoneStudio.Editor;

internal enum Member { Input, Output, Parameter }

internal sealed class BlueprintDocument
{
    private sealed record Snapshot(byte[] Bytes, string Active);
    private readonly List<Snapshot> undo = [], redo = [];
    private byte[] saved;
    public SubgraphProgram Program { get; private set; }
    public string Active { get; set; }
    public Subgraph Graph => Program.Functions[Active];
    // Compile-time routes share the wire editor, but never enter the signal graph.
    public IEnumerable<string> WindowReceivers => Graph.Nodes
        .Where(p => RoomAsset.AcceptsWindow(Program, p.Value)).Select(p => p.Key);
    public IReadOnlyList<Wire> DisplayWires => new FunctionPins(this).Wires;
    public bool Dirty { get; private set; }
    public long Revision { get; private set; }
    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;

    public BlueprintDocument(SubgraphProgram program)
    {
        ReferencePort.Upgrade(program);
        Program = program;
        Active = program.Functions.Keys.FirstOrDefault() ?? throw new InvalidDataException("No functions in this file.");
        saved = program.ToJson();
    }

    public static BlueprintDocument Blank() => new(new(new() { ["Function"] = Empty() }, []));
    internal void SetSecurity(SecurityPlan? plan) => Program = Program with { Security = plan };
    internal void SetCategories(Dictionary<string, string> rooms, string[] functions) =>
        Program = Program with { RoomCategories = rooms, FunctionCategories = functions };
    private static Subgraph Empty() => new([], [], [], []);
    private Snapshot Capture() => new(Program.ToJson(), Active);
    private void Restore(Snapshot state)
    {
        Program = SubgraphProgram.Parse(state.Bytes);
        Active = state.Active;
        Dirty = !saved.AsSpan().SequenceEqual(state.Bytes);
    }

    public void MarkUnsaved()
    {
        saved = [];
        Dirty = true;
    }

    internal void SetWindowTable(string name, WindowRow[]? rows)
    {
        var tables = new Dictionary<string, WindowRow[]>(Program.WindowTables ?? []);
        if (rows == null)
        {
            if (Program.Pages?.Values.Any(p => p.WindowTables?.ContainsValue(name) == true) == true)
                throw new InvalidDataException("Detach this table from its page calls first.");
            tables.Remove(name);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(name)) throw new InvalidDataException("Enter a window table name.");
            WindowExpansion.Validate(rows);
            tables[name] = rows;
        }
        Program = Program with { WindowTables = tables.Count == 0 ? null : tables };
    }

    public void Save(string file)
    {
        var data = Program.ToJson();
        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, data);
            File.Move(temp, file, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        saved = data;
        Dirty = false;
    }

    public void Change(Action edit)
    {
        var before = Capture();
        try
        {
            edit();
            var bytes = Program.ToJson();
            if (before.Bytes.AsSpan().SequenceEqual(bytes)) return;
            Revision++;
            undo.Add(before);
            if (undo.Count > 80) undo.RemoveAt(0);
            redo.Clear();
            Dirty = !saved.AsSpan().SequenceEqual(bytes);
        }
        catch { Restore(before); throw; }
    }

    public void History(bool forward)
    {
        var from = forward ? redo : undo;
        if (from.Count == 0) return;
        (forward ? undo : redo).Add(Capture());
        Revision++;
        Restore(from[^1]);
        from.RemoveAt(from.Count - 1);
    }

    private static void CheckName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(['.', '[', ']']) >= 0 ||
            name.Any(char.IsControl) || name.StartsWith('$'))
            throw new InvalidDataException("Enter a name without dots, brackets or a leading $.");
    }

    public static string Unique(string name, IEnumerable<string> names)
    {
        var used = names.ToHashSet();
        if (!used.Contains(name)) return name;
        int n = 2;
        while (used.Contains(name + n)) n++;
        return name + n;
    }

    public void Extract(IEnumerable<string> selected, string name) =>
        Program = FunctionExtraction.Extract(Program, Active, selected, name);

    internal bool CanAddCentralOption => Graph.Nodes.Values.Count(n => n.Native == "AutoJalousie" && n.When == null) == 1 &&
        Graph.Nodes.Values.All(n => n.Native != "CentralShade");

    internal bool CanAddMorning => Graph.Nodes.Values.Any(n => n.Native == "AutoJalousie") &&
        Graph.Nodes.Values.Count(n => n.Call == "ShadeControl") == 1 &&
        Program.Functions.TryGetValue("ShadeControl", out var buttons) && buttons.Outputs.TryGetValue("morning", out var type) &&
        type == SignalKind.Boolean && !Graph.Outputs.ContainsKey("morning");

    internal void AddMorningOption()
    {
        var source = Graph.Nodes.Single(p => p.Value.Call == "ShadeControl").Key;
        var key = Unique("morningSignal", Graph.Nodes.Keys);
        var option = Unique("EnableMorning", Graph.Parameters.Keys);
        var parameters = new Dictionary<string, Parameter> { [option] = new(SignalKind.Boolean, JsonSerializer.SerializeToElement(false)) };
        foreach (var (name, p) in Graph.Parameters) parameters.Add(name, p);
        var at = Graph.Layout?.GetValueOrDefault(source) ?? new NodePosition(330, 0);
        Program.Functions[Active] = Graph with
        {
            Parameters = parameters,
            Outputs = new(Graph.Outputs) { ["morning"] = SignalKind.Boolean },
            PortTooltips = new(Graph.PortTooltips ?? []) { ["out.morning"] = "Triple-click Up. Available when $" + option + " is true." },
            Nodes = new(Graph.Nodes) { [key] = new("Reroute") { When = new(option, true) } },
            Wires = [.. Graph.Wires, new(source + ".out.morning", key + ".in.Value"), new(key + ".out.Value", "out.morning")],
            Layout = new(Graph.Layout ?? []) { [key] = new(at.X + 315, at.Y + 500) }
        };
    }

    internal void AddCentralOption()
    {
        var (key, blind) = Graph.Nodes.Single(p => p.Value.Native == "AutoJalousie" && p.Value.When == null);
        var central = Unique("central", Graph.Nodes.Keys);
        var option = Unique("UseCentral", Graph.Parameters.Keys);
        var parameters = new Dictionary<string, Parameter> { [option] = new(SignalKind.Boolean, JsonSerializer.SerializeToElement(false)) };
        foreach (var (name, p) in Graph.Parameters) parameters.Add(name, p);
        var pins = Primitive.Get("CentralShade").Block.Inputs.Select(p => key + ".in." + p.Name).ToHashSet();
        var commands = Graph.Wires.Where(w => pins.Contains(w.To)).Select(w => new Wire(w.From, central + w.To[key.Length..]));
        var at = Graph.Layout?.GetValueOrDefault(key) ?? new NodePosition(840, 0);
        Program.Functions[Active] = Graph with
        {
            Parameters = parameters,
            Nodes = new(Graph.Nodes)
            {
                [key] = blind with { When = new(option, false) },
                [central] = new("CentralShade") { When = new(option, true) }
            },
            Wires = [.. Graph.Wires, .. commands],
            Layout = new(Graph.Layout ?? []) { [central] = new(at.X, at.Y + 780) }
        };
    }

    public void NewFunction()
    {
        Active = Unique("Function", Program.Functions.Keys);
        Program.Functions.Add(Active, Empty());
    }

    public void RenameFunction(string name)
    {
        CheckName(name);
        if (name == Active) return;
        if (Program.Functions.ContainsKey(name)) throw new InvalidDataException("Function already exists.");
        foreach (var graph in Program.Functions.Values)
            foreach (var (key, node) in graph.Nodes.Where(p => p.Value.Call == Active).ToArray())
                graph.Nodes[key] = node with { Call = name };
        foreach (var design in Program.Pages?.Values.AsEnumerable() ?? [])
            foreach (var (key, node) in design.Nodes.Where(n => n.Value.Call == Active).ToArray())
                design.Nodes[key] = node with { Call = name };
        Program = Program with
        {
            Functions = Program.Functions.ToDictionary(p => p.Key == Active ? name : p.Key, p => p.Value),
            Instances = Program.Instances.Select(p => p.Function == Active ? p with { Function = name } : p).ToArray(),
            Scenarios = Program.Scenarios?.ToDictionary(p => p.Key, p =>
                p.Value.Function == Active ? p.Value with { Function = name } : p.Value)
        };
        Active = name;
    }

    public void RemoveFunction()
    {
        if (Program.Functions.Count == 1 || Program.Functions.Values.Any(g => g.Nodes.Values.Any(n => n.Call == Active))
            || Program.Instances.Any(p => p.Function == Active) ||
            Program.Pages?.Values.Any(d => d.Nodes.Values.Any(n => n.Call == Active)) == true)
            throw new InvalidDataException("Keep at least one function. Remove its calls and page instances first.");
        Program.Functions.Remove(Active);
        Active = Program.Functions.Keys.First();
    }

    public void SetPage(int index, PageCall? page)
    {
        var pages = Program.Instances.ToList();
        if (index >= 0) pages.RemoveAt(index);
        if (page != null)
        {
            pages.Insert(index < 0 ? pages.Count : index, page);
            PageCall.ValidatePages(pages);
        }
        Program = Program with { Instances = pages };
    }

    internal void SetDevicePresentation(string id, Dictionary<string, string> fields)
    {
        var devices = new Dictionary<string, Dictionary<string, string>>(Program.DevicePresentation ?? []);
        if (fields.Count == 0) devices.Remove(id);
        else devices[id] = fields;
        Program = Program with { DevicePresentation = devices.Count == 0 ? null : devices };
    }

    internal void SetPublished(Dictionary<string, PublishedSignal> entries) =>
        Program = Program with { PublishedSignals = entries.Count == 0 ? null : entries };

    internal void SetMappingTypes(Dictionary<string, MappingType> types) =>
        Program = Program with { MappingTypes = types.Count == 0 ? null : types };

    internal string AddPublishedInput(string publication)
    {
        var signal = Program.PublishedSignals?.GetValueOrDefault(publication)
            ?? throw new InvalidDataException("Choose a published signal.");
        string title = new(signal.Name.Where(c => c is not ('.' or '[' or ']' or '$') && !char.IsControl(c)).ToArray());
        string name = Unique(string.IsNullOrWhiteSpace(title) ? "signal" : title, Graph.Inputs.Keys.Concat(Graph.InputGroups?.Keys.AsEnumerable() ?? []));
        SetMember(Member.Input, null, name, new(signal.Type));
        SetPublishedInput(name, publication);
        return name;
    }

    internal void SetPublishedInput(string name, string? publication)
    {
        var bindings = new Dictionary<string, string>(Graph.PublishedInputs ?? []);
        if (publication == null)
        {
            bindings.Remove(name);
            foreach (var node in Program.Functions.Values.SelectMany(g => g.Nodes.Values).Concat(
                         (Program.Pages ?? []).Values.SelectMany(d => d.Nodes.Values)).Where(n => n.Call == Active))
                node.PublishedOverrides?.Remove(name);
            foreach (var call in Program.Instances.Where(c => c.Function == Active)) call.PublishedOverrides?.Remove(name);
        }
        else
        {
            var signal = Program.PublishedSignals?.GetValueOrDefault(publication);
            if (signal == null || !signal.AvailableInBlueprint || Graph.Inputs.GetValueOrDefault(name) != signal.Type)
                throw new InvalidDataException("Choose a compatible published signal for this input.");
            bindings[name] = publication;
        }
        Program.Functions[Active] = Graph with { PublishedInputs = bindings.Count == 0 ? null : bindings };
    }

    internal void SetHouseIo(Dictionary<string, string> entries)
    {
        var names = entries.ToDictionary(p => p.Key, p => p.Value.Trim());
        if (names.Values.Any(string.IsNullOrEmpty) || names.Values.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Count)
            throw new InvalidDataException("Give each global input and output a unique name.");
        Program = Program with { HouseIo = names.Count > 0 ? names : null };
    }

    public void SetStudioPages(StudioPage[] pages, HouseAccessory[]? accessories = null)
    {
        var ids = pages.Select(p => p.Id).ToHashSet();
        foreach (var (page, design) in Program.Pages ?? [])
            foreach (var room in design.WindowRooms?.Values.AsEnumerable() ?? [])
                if (!pages.Any(r => r.Id == room && r.Sections.ContainsKey(page)))
                    throw new InvalidDataException("Detach the room's window source in Blueprint Details before removing its page mapping.");
        string[] Links(string[] links) => links.Where(ids.Contains).Distinct().ToArray();
        var assets = accessories ?? Program.Accessories;
        if (assets != null && (assets.Any(a => string.IsNullOrWhiteSpace(a.Name)) ||
            assets.Select(a => a.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != assets.Length))
            throw new InvalidDataException("Give each accessory a unique name.");
        Program = Program with
        {
            StudioPages = pages.Select(p => p.LinkedRooms == null ? p : p with { LinkedRooms = Links(p.LinkedRooms) }).ToArray(),
            Accessories = assets is { Length: > 0 } ? assets.Select(a => a with { Pages = Links(a.Pages) }).ToArray() : null
        };
    }

    internal void ToggleConnector(Wire key, bool onPage, WireConnector? replacement = null)
    {
        var current = (onPage ? Program.PageConnectors : Graph.Connectors) ?? [];
        var next = current.Where(c => c.From != key.From || c.To != key.To).ToList();
        if (replacement != null)
        {
            if (next.Count == current.Length) return;
            next = current.Select(c => c.From == key.From && c.To == key.To ? replacement : c).ToList();
        }
        else if (next.Count == current.Length)
        {
            var used = next.Select(c => c.Number).ToHashSet();
            int number = 1;
            while (used.Contains(number)) number++;
            next.Add(new(key.From, key.To, number));
        }
        WireConnector[]? result = next.Count == 0 ? null : next.ToArray();
        if (onPage) Program = Program with { PageConnectors = result };
        else Program.Functions[Active] = Graph with { Connectors = result };
    }

    internal void ForgetPageConnectors(IEnumerable<Wire> removed)
    {
        if (Program.PageConnectors == null) return;
        var keys = removed.ToHashSet();
        var keep = Program.PageConnectors.Where(c => !keys.Contains(new(c.From, c.To))).ToArray();
        Program = Program with { PageConnectors = keep.Length == 0 ? null : keep };
    }

    public PageDesign Design(string id)
    {
        if (Program.Pages == null) Program = Program with { Pages = [] };
        if (!Program.Pages.TryGetValue(id, out var design)) Program.Pages.Add(id, design = new());
        return design;
    }

    public void Replace(SubgraphProgram program)
    {
        Program = SubgraphProgram.Parse(program.ToJson());
        if (!Program.Functions.ContainsKey(Active)) Active = Program.Functions.Keys.First();
    }

    public void ReplaceInstances(SubgraphProgram draft)
    {
        var copy = SubgraphProgram.Parse(draft.ToJson());
        Program = Program with { Instances = copy.Instances };
    }

    public void Move(string id, NodePosition pos)
    {
        var layout = Graph.Layout ?? [];
        layout[id] = pos;
        Program.Functions[Active] = Graph with { Layout = layout };
    }

    public void Wire(string source, string target)
    {
        if (MappingExpansion.IsPort(source) || MappingExpansion.IsPort(target))
        {
            if (source == MappingExpansion.Input && target.EndsWith(".in." + MappingExpansion.Port, StringComparison.Ordinal))
            {
                string native = target[..^(".in." + MappingExpansion.Port).Length];
                if (DirectLightingMapping.Supports(Program, Graph, native))
                {
                    Program.Functions[Active] = DirectLightingMapping.Connect(Program, Graph, native);
                    return;
                }
            }
            var expand = MappingExpansion.Find(Graph, false);
            if (source != MappingExpansion.Input || expand == null || target != expand.Value.Key + ".in." + MappingExpansion.Port)
                throw new InvalidDataException("Connect the typed mapping input to Expand Mapping.");
            Program.Functions[Active] = Graph with { Wires = [.. Graph.Wires.Where(w => w.To != target), new Wire(source, target)] };
            return;
        }
        if (source.Contains(".$ref:") || target.Contains(".$ref:"))
        {
            var groups = new FunctionPins(this).Groups;
            if (!groups.TryGetValue(source, out var a) || !groups.TryGetValue(target, out var b) ||
                !a.Source || b.Source || a.Port.Type != b.Port.Type && !(a.MappingArray && b.MappingArray) || a.Members.Length != b.Members.Length)
                throw new InvalidDataException("Connect matching reference types, or split the pin to wire individual signals.");
            if (a.Members.Zip(b.Members).Any(pair => FunctionExtraction.Kind(Program, Graph, pair.First) != FunctionExtraction.Kind(Program, Graph, pair.Second)))
                throw new InvalidDataException("Array signals must have matching types in each slot.");
            foreach (var (sourceField, targetField) in a.Members.Zip(b.Members)) Wire(sourceField, targetField);
            return;
        }
        if (RoomAsset.IsWindow(source) || RoomAsset.IsWindow(target))
        {
            if (source != RoomAsset.Input || !RoomAsset.IsWindow(target))
                throw new InvalidDataException("Connect ◇ Window only to a gold ◇ Window input.");
            SetWindowRoute(target, true);
            return;
        }
        var from = FunctionExtraction.Kind(Program, Graph, source);
        var to = FunctionExtraction.Kind(Program, Graph, target);
        if (from != to) throw new InvalidDataException($"Cannot connect {from} to {to}. Add a conversion block.");
        var wires = Graph.Wires.Where(w => w.To != target).ToList();
        wires.Add(new(source, target));
        Program.Functions[Active] = Graph with { Wires = wires,
            Connectors = Graph.Connectors?.Where(c => c.To != target || c.From == source).ToArray() };
    }

    private void SetWindowRoute(string target, bool connected)
    {
        var key = WindowReceivers.FirstOrDefault(k => target == k + "." + RoomAsset.Input)
            ?? throw new InvalidDataException("Choose a shading controller for this window.");
        Graph.Nodes[key] = Graph.Nodes[key] with { WindowInput = connected ? null : false };
    }

    public void Disconnect(string target)
    {
        if (DirectLightingMapping.Find(Program, Graph) is { } direct && target == direct.Port) target = direct.DetailPort;
        if (target.Contains(".$ref:") && new FunctionPins(this).Groups.TryGetValue(target, out var group))
        {
            foreach (var member in group.Members) Disconnect(member);
        }
        if (RoomAsset.IsWindow(target)) SetWindowRoute(target, false);
        Program.Functions[Active] = Graph with
            { Wires = Graph.Wires.Where(w => w.To != target).ToArray(),
              Connectors = Graph.Connectors?.Where(c => c.To != target).ToArray() };
    }

    internal void ToggleDirectMapping(string path)
    {
        var split = new HashSet<string>(Graph.SplitPins ?? []);
        if (!split.Remove(path)) split.Add(path);
        Program.Functions[Active] = Graph with { SplitPins = split.Count == 0 ? null : split };
    }

    public void SetNode(string old, string? name, Node? node)
    {
        if (name != null)
        {
            CheckName(name);
            if (name is "in" or "out" || (name != old && Graph.Nodes.ContainsKey(name)))
                throw new InvalidDataException("Choose a unique node name other than in or out.");
            Graph.Nodes[old] = node!;
        }
        if (old == name) return;
        ReKey(Graph.Nodes, old, name);
        if (Graph.Comments is { } groups)
            foreach (var (note, ids) in groups.ToArray())
            {
                var next = ids.Select(n => n == old ? name : n).OfType<string>().ToArray();
                if (next.Length == 0) groups.Remove(note);
                else groups[note] = next;
            }
        if (Graph.Layout != null) ReKey(Graph.Layout, old, name);
        Remap(Active, s => s.StartsWith(old + ".", StringComparison.Ordinal)
            ? name == null ? null : name + s[old.Length..] : s);
    }

    private void Remap(string function, Func<string, string?> map)
    {
        var graph = Program.Functions[function];
        var wires = new List<Wire>();
        foreach (var wire in graph.Wires)
            if (map(wire.From) is string from && map(wire.To) is string to)
                wires.Add(wire with { From = from, To = to });
        var connectors = graph.Connectors?.Select(c => (From: map(c.From), To: map(c.To), Connector: c))
            .Where(c => c.From != null && c.To != null)
            .Select(c => c.Connector with { From = c.From!, To = c.To! }).ToArray();
        Program.Functions[function] = graph with { Wires = wires, Connectors = connectors };
    }

    private static void ReKey<T>(Dictionary<string, T> map, string old, string? name)
    {
        if (name == old || !map.Remove(old, out var item)) return;
        if (name != null) map.Add(name, item);
    }

    internal void ToggleSplit(string path)
    {
        var view = new FunctionPins(this);
        if (!view.Groups.TryGetValue(path, out var group)) return;
        var split = new HashSet<string>(Graph.SplitPins ?? []);
        if (view.Expanded.Contains(path))
        {
            split.Remove(path);
            foreach (var wire in Graph.Wires)
            {
                var other = group.Source ? wire.To : wire.From;
                if (group.Members.Contains(group.Source ? wire.From : wire.To) && view.Fields.TryGetValue(other, out var peer))
                    split.Remove(peer);
            }
        }
        else split.Add(path);
        Program.Functions[Active] = Graph with { SplitPins = split.Count == 0 ? null : split };
        if (view.Expanded.Contains(path) && new FunctionPins(this).Expanded.Contains(path))
            throw new InvalidDataException("This pin uses individual wires. Connect matching typed pins to recombine them.");
    }

    internal void SetReference(Member kind, string? old, string? name, string type, string? tooltip = null, ProjectIndex? index = null)
    {
        bool input = kind == Member.Input;
        string prefix = input ? "in." : "out.";
        if (kind == Member.Parameter || !ReferencePort.BuiltIn(type) || Program.Types?.ContainsKey(type) == true ||
            !input && type == "Window") throw new InvalidDataException("Choose a supported reference type.");
        var ports = input ? Graph.Inputs : Graph.Outputs;
        var groups = new Dictionary<string, string>((input ? Graph.InputGroups : Graph.OutputGroups) ?? []);
        var current = ReferencePort.List(Graph, input).FirstOrDefault(p => p.Name == old);
        if (current != null && current.Type != type)
            throw new InvalidDataException("Add a new typed port before replacing this one.");
        if (name != null && (string.IsNullOrWhiteSpace(name) || !char.IsLetter(name[0]) || name.Contains("__") ||
            name.Any(c => !char.IsLetterOrDigit(c) && c != '_') ||
            name != old && (ports.ContainsKey(name) || groups.ContainsKey(name))))
            throw new InvalidDataException("Choose a unique port name using letters, numbers and single underscores.");
        if (current == null && old != null)
        {
            string key = prefix + old;
            bool BoundOnPage(string id, PageDesign design)
            {
                var page = index?.Pages.FirstOrDefault(p => p.Id == id)?.Title;
                var calls = design.Nodes.Where(n => n.Value.Call == Active).Select(n => n.Key)
                    .Concat(Program.Instances.Where(c => c.Function == Active && c.Page == page)
                        .Select(c => "call:" + (c.Anchor?.Id ?? "root")));
                return calls.Any(call => input ? design.Feeds.ContainsKey(call + "." + key) :
                    design.Feeds.Values.Any(f => f.Sources.Any(s => s == call + "." + key ||
                        s.StartsWith(call + "." + key + "[", StringComparison.Ordinal))));
            }
            if (Graph.Wires.Any(w => w.From == key || w.To == key) ||
                Program.Functions.Values.Any(g => g.Nodes.Any(n => n.Value.Call == Active &&
                    g.Wires.Any(w => w.From == n.Key + "." + key || w.To == n.Key + "." + key))) ||
                Program.Instances.Any(c => c.Function == Active && (input ? c.Inputs : c.Outputs).ContainsKey(old)) ||
                Program.Pages?.Any(d => BoundOnPage(d.Key, d.Value)) == true)
                throw new InvalidDataException("Add a new port or disconnect the existing signal before changing its type.");
            SetMember(kind, old, null, index: index);
        }
        var aliases = new Dictionary<string, string[]>(Graph.GroupFields ?? []);
        var tips = new Dictionary<string, string>(Graph.PortTooltips ?? []);
        if (current != null)
        {
            groups.Remove(current.Name);
            aliases.Remove(prefix + current.Name);
            tips.Remove(prefix + current.Name);
        }
        if (name != null)
        {
            if (type == "Window" && groups.Values.Contains(type))
                throw new InvalidDataException("A function accepts one Window input.");
            groups.Add(name, type);
            if (current != null && current.Fields.Length > 0) aliases[prefix + name] = current.Fields;
            if (!string.IsNullOrWhiteSpace(tooltip)) tips[prefix + name] = tooltip.Trim();
            if (current == null)
                foreach (var field in ReferencePort.Names(type))
                    if (!ports.TryAdd(name + "__" + field, ReferencePort.FieldKind(type)))
                        throw new InvalidDataException("A field with this name already exists.");
        }
        var graph = Graph with { GroupFields = aliases.Count == 0 ? null : aliases,
            PortTooltips = tips.Count == 0 ? null : tips };
        Program.Functions[Active] = input ? graph with { InputGroups = groups.Count == 0 ? null : groups } :
            graph with { OutputGroups = groups.Count == 0 ? null : groups };
        if (current != null && name == null)
            foreach (var field in current.Fields) SetMember(kind, field, null, index: index);
    }

    public void SetMember(Member kind, string? old, string? name, Parameter? parameter = null,
        string? tooltip = null, ProjectIndex? index = null)
    {
        if (kind == Member.Input && old == MappingExpansion.Port && name == null)
        {
            RemoveMappingInput();
            return;
        }
        bool param = kind == Member.Parameter, input = kind == Member.Input;
        if (old != null && old != name && MappingExpansion.Find(Graph, false) is { } mapping &&
            (param ? mapping.Expansion.SourceCount == old || mapping.Expansion.TargetCount == old :
                (input ? mapping.Expansion.SourcePins : mapping.Expansion.Targets).Contains(old)))
            throw new InvalidDataException("Change the corresponding Expand Mapping route before renaming or removing this port.");
        if (!param && old != null && ReferencePort.List(Graph, input).FirstOrDefault(p => p.Name == old) is { } reference)
        {
            SetReference(kind, old, name, reference.Type, tooltip, index);
            return;
        }
        if (!param && name != null && (input ? Graph.InputGroups : Graph.OutputGroups)?.ContainsKey(name) == true)
            throw new InvalidDataException("A structured port already has this name.");
        if (param && old != null && (name == null || parameter?.Type != Graph.Parameters[old].Type) &&
            (Graph.Nodes.Values.Any(n => n.When?.Parameter == old || Primitive.IsChoice(n.Native) &&
                n.Args.Values.Any(v => v.ValueKind == JsonValueKind.String && v.GetString() == "$" + old)) ||
             Graph.PortMinimums?.Values.Any(p => p.Parameter == old) == true))
            throw new InvalidDataException("Change the compile conditions using $" + old + " first.");
        var ports = input ? Graph.Inputs : Graph.Outputs;
        if (!param && old != null && PortGroups.Member(Graph, input, old) &&
            (name != old || parameter?.Type != ports[old]))
            throw new InvalidDataException("Edit structured fields with Studio → Function code or Data types.");
        if (name != null)
        {
            CheckName(name);
            if (name != old && (param ? Graph.Parameters.ContainsKey(name) : ports.ContainsKey(name)))
                throw new InvalidDataException("This name already exists.");
            if (param) Graph.Parameters[name] = parameter!;
            else ports[name] = parameter?.Type ?? (old != null ? ports[old] : SignalKind.Boolean);
        }
        string direction = input ? "in." : "out.";
        if (!param && old != null && Graph.PortMinimums?.ContainsKey(direction + old) == true)
            ReKey(Graph.PortMinimums, direction + old, name == null ? null : direction + name);
        if (param && old != null && name != null && old != name && Graph.PortMinimums is { } minimums)
            foreach (var key in minimums.Where(p => p.Value.Parameter == old).Select(p => p.Key).ToArray())
                minimums[key] = minimums[key] with { Parameter = name };
        if (!param && (Graph.PortTooltips != null || !string.IsNullOrWhiteSpace(tooltip)))
        {
            var tips = Graph.PortTooltips ?? [];
            if (old != null) ReKey(tips, direction + old, name == null ? null : direction + name);
            if (name != null && tooltip != null)
            {
                if (string.IsNullOrWhiteSpace(tooltip)) tips.Remove(direction + name);
                else tips[direction + name] = tooltip.Trim();
            }
            Program.Functions[Active] = Graph with { PortTooltips = tips.Count == 0 ? null : tips };
        }
        if (old == null || name == old) return;
        if (input && Graph.PublishedInputs?.ContainsKey(old) == true)
        {
            ReKey(Graph.PublishedInputs, old, name);
            foreach (var node in Program.Functions.Values.SelectMany(g => g.Nodes.Values).Concat(
                         (Program.Pages ?? []).Values.SelectMany(d => d.Nodes.Values)).Where(n => n.Call == Active))
                if (node.PublishedOverrides != null) ReKey(node.PublishedOverrides, old, name);
            foreach (var call in Program.Instances.Where(c => c.Function == Active))
                if (call.PublishedOverrides != null) ReKey(call.PublishedOverrides, old, name);
        }
        if (input)
            foreach (var (key, p) in Graph.Parameters.Where(p => p.Value.ConnectedInput == old).ToArray())
                Graph.Parameters[key] = p with { ConnectedInput = name };
        if (kind == Member.Output && index != null && Program.PublishedSignals is { } published)
        {
            foreach (var (pin, signal) in published.ToArray())
            {
                if (signal.Output != old || signal.Call == null) continue;
                bool matches = Program.Pages?.GetValueOrDefault(signal.Page)?.Nodes.GetValueOrDefault(signal.Call)?.Call == Active ||
                    Program.Instances.Any(c => c.Function == Active &&
                        index.Objects.GetValueOrDefault(signal.Page)?.Title == c.Page &&
                        signal.Call == "call:" + (c.Anchor?.Id ?? "root"));
                if (!matches) continue;
                if (name == null) throw new InvalidDataException("Unpublish " + signal.Path + " before removing its output.");
                published[pin] = signal with { Output = name };
            }
        }
        if (param)
        {
            Graph.Parameters.Remove(old);
            foreach (var (id, node) in Graph.Nodes.ToArray())
                if (node.When is { } guard && guard.Parameter == old)
                    Graph.Nodes[id] = node with { When = guard with { Parameter = name! } };
            foreach (var node in Graph.Nodes.Values)
                foreach (var (key, value) in node.Args.ToArray())
                    if (value.ValueKind == JsonValueKind.String && value.GetString() == "$" + old)
                    {
                        if (name == null) node.Args.Remove(key);
                        else node.Args[key] = JsonSerializer.SerializeToElement("$" + name);
                    }
        }
        else ports.Remove(old);

        // Update both sides of the function boundary, including every page binding.
        void Update(string fn, string prefix) => Remap(fn, s => s != prefix + old ? s :
            name == null ? null : prefix + name);
        if (!param) Update(Active, direction);
        foreach (var (fn, graph) in Program.Functions.ToArray())
            foreach (var (key, node) in graph.Nodes.Where(p => p.Value.Call == Active))
                if (param) ReKey(node.Args, old, name);
                else Update(fn, key + "." + direction);
        void UpdateFeeds(PageDesign design, string id)
        {
            if (!input && design.LightTargets?.GetValueOrDefault(id) is { } targetLight && targetLight.Output == old)
            {
                if (name == null) design.LightTargets.Remove(id);
                else design.LightTargets[id] = targetLight with { Output = name };
            }
            var prefix = id + "." + direction;
            if (input) ReKey(design.Feeds, prefix + old, name == null ? null : prefix + name);
            else foreach (var (target, feed) in design.Feeds.ToArray())
            {
                bool Match(string s) => s == prefix + old || s.StartsWith(prefix + old + "[", StringComparison.Ordinal);
                if (!feed.Sources.Any(Match)) continue;
                var sources = feed.Sources.Select(s => !Match(s) ? s : name == null ? null : prefix + name + s[(prefix.Length + old.Length)..])
                    .OfType<string>().ToArray();
                if (sources.Order().SequenceEqual(feed.Previous.Order()) ||
                    sources.Length == 0 && target.StartsWith(RoomAsset.Prefix, StringComparison.Ordinal)) design.Feeds.Remove(target);
                else design.Feeds[target] = feed with { Sources = sources };
            }
        }
        foreach (var (id, design) in Program.Pages ?? [])
        {
            foreach (var (key, node) in design.Nodes.Where(n => n.Value.Call == Active))
                if (param) ReKey(node.Args, old, name);
                else UpdateFeeds(design, key);
            if (!param && index?.Pages.FirstOrDefault(p => p.Id == id) is { } source)
                foreach (var call in Program.Instances.Where(p => p.Function == Active && p.Page == source.Title))
                    UpdateFeeds(design, "call:" + (call.Anchor?.Id ?? "root"));
        }
        foreach (var page in Program.Instances.Where(p => p.Function == Active))
            if (param) ReKey(page.Args, old, name);
            else ReKey(input ? page.Inputs : page.Outputs, old, name);
    }

    internal void RemoveMappingInput()
    {
        if (MappingExpansion.Find(Graph, false) != null)
            throw new InvalidDataException("Remove Expand Mapping before removing its mapping input.");
        Program.Functions[Active] = Graph with { MappingInput = null };
    }

    public static JsonElement Value(string text, SignalKind type, Subgraph? scope = null)
    {
        text = text.Trim();
        if (text == "") return default;
        if (scope != null && text.StartsWith('$') && scope.Parameters.TryGetValue(text[1..], out var p) && p.Type == type)
            return JsonSerializer.SerializeToElement(text);
        if (type == SignalKind.Boolean && bool.TryParse(text, out bool flag))
            return JsonSerializer.SerializeToElement(flag);
        if (type is SignalKind.Duration or SignalKind.Number &&
            decimal.TryParse(text.Replace(',', '.'), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture, out decimal seconds) && (type == SignalKind.Number || seconds > 0))
            return JsonSerializer.SerializeToElement(seconds);
        throw new InvalidDataException($"Invalid {type} value '{text}'. Use a matching parameter, a number, positive seconds or true/false.");
    }
}
