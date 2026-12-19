namespace LoxoneStudio.Loxone;

// A Blueprint reference keeps the room and item identities, never a copy of the
// layout values. Only the resolved Config connectors are emitted.
public sealed record RoomAsset(string Room, string Item, string Kind)
{
    internal const string Window = "$window";
    internal const string Input = "in." + Window;
    internal const string WindowName = "◇ Window";
    internal const string Shade = "Shade";
    internal const string Prefix = "asset:";
    internal const string Group = "ShadingGroup";
    internal const string Temperature = "Temperature";
    internal const string Motion = "Motion";
    internal const string Published = "Published";
    internal const string Mapping = "Mapping";
    internal static bool IsInputKind(string kind) => kind is "Buttons" or Temperature or Motion;
    internal bool IsInput => IsInputKind(Kind);
    internal string? DeviceType => Kind switch
    {
        "Lights" => "Light", "Heat" => "Heating", "Audio" => "Audio", _ => null
    };
    internal bool IsOutput => Kind == Shade || DeviceType != null;
    internal string Label => Kind switch
    {
        "Windows" => "Window", "Buttons" => "Button", Group => "Shading group",
        Temperature => "Temperature sensor", Motion => "Motion sensor", Published => "Published signal", Mapping => "Room mapping",
        "Audio" => "Speaker", "Heat" => "Heating source", _ => DeviceType ?? Kind
    };
    internal static bool IsWindow(string path) => path.EndsWith("." + Window, StringComparison.Ordinal);

    internal StudioPage? FindRoom(SubgraphProgram program) => program.StudioPages?.FirstOrDefault(r => r.Id == Room);
    internal RoomItem? FindItem(SubgraphProgram program) =>
        FindRoom(program)?.Items?.FirstOrDefault(i => i.Id == Item && i.Kind == (Kind == Shade ? "Windows" : Kind));
    internal string? Name(SubgraphProgram program) => Kind == Mapping
        ? FindRoom(program)?.Mappings?.FirstOrDefault(m => m.Id == Item)?.Name : Kind == Published
        ? program.PublishedSignals?.GetValueOrDefault(Item)?.Path : Kind == Group
        ? FindRoom(program)?.ShadingGroups?.FirstOrDefault(g => g.Id == Item)?.Name : FindItem(program)?.Name;

    internal static string[] Contacts(RoomItem item) => item.Kind switch
    {
        Temperature => ["Temperature"], Motion => ["Motion"],
        _ => ButtonContacts(item)
    };

    private static string[] ButtonContacts(RoomItem item) => item.ContactCount switch
    {
        4 => ["1 · Top left", "2 · Top right", "3 · Bottom left", "4 · Bottom right"],
        2 when item.SideBySide == true => ["1 · Left", "2 · Right"],
        2 => ["1 · Top", "2 · Bottom"], _ => ["Input"]
    };

    internal static string? Contact(RoomItem item, int number) =>
        number == 1 ? item.Reference : item.OtherContacts?.GetValueOrDefault(number);

    internal static string? ContactSource(PageDesign design, SubgraphProgram program, ProjectIndex index,
        string page, string address, ProjectIndex? preview = null)
    {
        if (!address.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        var parts = address.Split(".out.");
        if (parts.Length != 2 || design.Assets?.GetValueOrDefault(parts[0]) is not { } asset ||
            asset.FindItem(program) is not { } item)
            throw new InvalidDataException("This room input is missing. Restore it in Room layout or disconnect its wire.");
        bool window = asset.Kind == "Windows" && parts[1] == "open";
        int number = 1;
        if (!window && (!asset.IsInput || !int.TryParse(parts[1], out number) || number < 1 || number > Contacts(item).Length))
            throw new InvalidDataException("This room input is missing. Restore it in Room layout or disconnect its wire.");
        var reference = window ? item.OpenReference : Contact(item, number);
        // A newly placed global input only exists in the compiled preview.
        if (preview != null && reference != null && !index.Objects.ContainsKey(reference)) index = preview;
        if (reference != null && asset.FindRoom(program)!.Sections.ContainsKey(page) &&
            index.Objects.GetValueOrDefault(reference) is { Type: "InputRef" } input && input.ParentId == page)
        {
            var pins = index.Connectors.Values.Where(p => p.ObjectId == reference && p.Key is "Q" or "AQ").ToArray();
            if (asset.Kind == Temperature)
                return pins.FirstOrDefault(p => p.Key == "AQ")?.Id ??
                    throw new InvalidDataException($"Choose a numeric temperature input for {item.Name} in Room layout.");
            // Tree motion sensors route the detector through AI → AQ. I → Q
            // can be a separate error signal on the same reference.
            if ((asset.Kind == Motion || window) && index.Connections.Any(c => c.Target.ObjectId == reference &&
                c.Target.Key == "AI" && c.Source.Key == "Q" && c.Source.ObjectId == input.ReferenceId) &&
                pins.FirstOrDefault(p => p.Key == "AQ") is { } motion) return motion.Id;
            // Preserve the project's choice of digital or universal output.
            var used = pins.Where(p => index.Connections.Any(c => c.Source.Id == p.Id)).ToArray();
            if (used.Length == 1) return used[0].Id;
            if ((pins.FirstOrDefault(p => p.Key == "Q") ?? pins.FirstOrDefault()) is { } pin) return pin.Id;
        }
        var label = asset.Kind == "Buttons" ? $"{item.Name} · contact {number}" : item.Name;
        throw new InvalidDataException($"Map {label} to an input on this Config page in Room layout.");
    }

    internal string? MotorReference(SubgraphProgram program, ProjectIndex index, bool down)
    {
        if (FindItem(program) is not { } window) return null;
        if ((down ? window.DownReference : window.Reference) is string mapped) return mapped;
        var controllers = WindowExpansion.Targets(program, FindRoom(program)!, window);
        if (controllers.Length != 1) return null;
        var outputs = index.Connections.Where(c => c.Source.ObjectId == controllers[0] &&
                c.Source.Key == (down ? "OutputDown" : "OutputUp") && index.Objects[c.Target.ObjectId].Type == "OutputRef")
            .Select(c => c.Target.ObjectId).Distinct().Take(2).ToArray();
        return outputs.Length == 1 ? outputs[0] : null;
    }

    internal string? DeviceReference(SubgraphProgram program, ProjectIndex index) =>
        FindItem(program) is { } item ? LightTarget.Reference(item, index) : null;

    internal static string OutputTarget(PageDesign design, SubgraphProgram program, NativeProject project,
        string page, string address)
    {
        var parts = address.Split(".in.");
        if (parts.Length != 2 || design.Assets?.GetValueOrDefault(parts[0]) is not { IsOutput: true } asset)
            throw new InvalidDataException("Restore the room output or disconnect its wire.");
        if (asset.Kind == Shade) return MotorTarget(design, program, project, page, address);
        var index = project.Index;
        if (parts[1] != "signal" || asset.FindRoom(program)?.Sections.ContainsKey(page) != true ||
            asset.DeviceReference(program, index) is not string reference ||
            index.Objects.GetValueOrDefault(reference) is not { Type: "OutputRef", ReferenceId: { } device, ParentId: { } owner } ||
            owner != page || !index.Objects.TryGetValue(device, out var channel) || channel.Type == "Memory" ||
            (asset.Kind == "Audio") != (channel.Type is "AudioOut" or "AudioGroup"))
            throw new InvalidDataException($"Choose a compatible {asset.Label} output for {asset.Name(program)} on this Config page in Room layout.");
        return OutputPin(project, reference, asset.Name(program)!);
    }

    internal static string OutputPin(NativeProject project, string reference, string name)
    {
        var hw = project.Hardware;
        var pins = new[] { hw.Port(reference, "AI"), hw.Port(reference, "I") }.OfType<Connector>().ToArray();
        var driven = pins.Where(p => hw.Drivers(p.Id).Any()).ToArray();
        if (pins.Length == 0 || driven.Length > 1)
            throw new InvalidDataException($"Check the output reference pins for {name}.");
        return (driven.FirstOrDefault() ?? pins[0]).Id;
    }

    // Resolve against the source project, so a newly compiled wire can't
    // become its own inferred hardware binding on the next preview.
    internal static string MotorTarget(PageDesign design, SubgraphProgram program, NativeProject project,
        string page, string address)
    {
        var parts = address.Split(".in.");
        if (parts.Length != 2 || parts[1] is not ("up" or "down") ||
            design.Assets?.GetValueOrDefault(parts[0]) is not { Kind: Shade } shade ||
            shade.FindItem(program) is not { } window || !shade.FindRoom(program)!.Sections.ContainsKey(page))
            throw new InvalidDataException("Restore the shade in Room layout or disconnect its motor wires.");
        bool down = parts[1] == "down";
        var index = project.Index;
        var reference = shade.MotorReference(program, index, down);
        if (reference == null || index.Objects.GetValueOrDefault(reference) is not
            { Type: "OutputRef", ReferenceId: { } device, ParentId: { } owner } || owner != page ||
            index.Objects[device].Type is "Memory" or "AudioOut" or "AudioGroup")
            throw new InvalidDataException($"Choose Motor {parts[1]} for {window.Name} on this Config page in Room layout.");
        var other = shade.MotorReference(program, index, !down);
        if (other != null && index.Objects.GetValueOrDefault(other)?.ReferenceId == device)
            throw new InvalidDataException($"Choose different up and down outputs for {window.Name}.");
        return OutputPin(project, reference, window.Name);
    }

    internal static bool AcceptsWindow(SubgraphProgram program, Node node)
    {
        var seen = new HashSet<string>();
        bool Visit(Node part) => part.Native is "AutoJalousie" or "CentralShade" ||
            part.Call is string call && seen.Add(call) && program.Functions.TryGetValue(call, out var graph) &&
            (graph.InputGroups?.ContainsValue("Window") == true || graph.Nodes.Values.Any(Visit));
        return Visit(node);
    }

    internal static bool ReceivesWindow(SubgraphProgram program, string function, string path)
    {
        var graph = program.Functions[function];
        foreach (var key in path.Split('.').Skip(1))
        {
            if (!graph.Nodes.TryGetValue(key, out var node)) break;
            if (node.WindowInput == false) return false;
            if (node.Call == null) break;
            graph = program.Functions[node.Call];
        }
        return true;
    }

    internal bool Selected(PageDesign design, string call) =>
        design.WindowRooms?.GetValueOrDefault(call) == Room &&
        (Kind == Group ? design.WindowGroups : design.WindowItems)?.GetValueOrDefault(call) == Item;

    internal static void ClearWindow(PageDesign design, string call)
    {
        design.WindowTables?.Remove(call);
        design.WindowRooms?.Remove(call);
        design.WindowGroups?.Remove(call);
        design.WindowItems?.Remove(call);
        design.WindowBindings?.Remove(call);
    }
}
