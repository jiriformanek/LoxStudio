using LoxoneStudio.Core;

namespace LoxoneStudio.Loxone;

// A Blueprint call explicitly opts into driving lights. Resolve the saved IDs
// on every build so renames and edits to group membership remain live.
public sealed record LightTarget(string Room, string Item, bool Group, string Output)
{
    internal (string Name, RoomItem[] Members) Resolve(SubgraphProgram program, string page)
    {
        var room = program.StudioPages?.SingleOrDefault(r => r.Id == Room && r.Sections.ContainsKey(page))
            ?? throw new InvalidDataException("Clear the light target before removing the room mapping.");
        var group = Group ? room.LightGroups?.SingleOrDefault(g => g.Id == Item)
            ?? throw new InvalidDataException($"Choose another light group on the {room.Name} call first.") : null;
        string[] ids = group?.LightIds ?? [Item];
        var lights = (room.Items ?? []).Where(i => i.Kind == "Lights" && ids.Contains(i.Id)).ToArray();
        if (lights.Length == 0 || lights.Length != ids.Length || ids.Distinct().Count() != ids.Length)
            throw new InvalidDataException($"Choose existing lights in {room.Name} before applying this call.");
        return (group?.Name ?? lights.Single().Name, lights);
    }

    internal static string? Reference(RoomItem light, ProjectIndex index)
    {
        if (light.Reference != null || light.Block == null) return light.Reference;
        var outputs = index.Connections.Where(c => c.Source.ObjectId == light.Block &&
                index.Objects[c.Target.ObjectId].Type == "OutputRef")
            .Select(c => c.Target.ObjectId).Distinct().Take(2).ToArray();
        return outputs.Length == 1 ? outputs[0] : null;
    }

    internal string Pin(RoomItem light, NativeProject project, string page, SignalKind signal)
    {
        var index = project.Index;
        if (Reference(light, index) is not string id ||
            index.Objects.GetValueOrDefault(id) is not { Type: "OutputRef", ReferenceId: { } device, ParentId: { } owner } ||
            page != owner || index.Objects[device].Type == "Memory")
            throw new InvalidDataException($"Link {light.Name} to a light output on this Config page in Room layout.");
        var hardware = project.Hardware;
        if (signal == SignalKind.Number && !hardware.Channel(device, false, index.Objects[device].Type).Analog)
            throw new InvalidDataException($"Choose an analog output for {light.Name}.");
        return RoomAsset.OutputPin(project, id, light.Name);
    }
}
