using System.IO;
using System.Windows;
using LoxoneStudio.Core;
using LoxoneStudio.Loxone;
using static LoxoneStudio.Editor.Palette;

namespace LoxoneStudio.Editor;

internal sealed partial class PageScene
{
    internal HashSet<string> Folded { get; } = [];
    internal List<Wire>? IndividualWires { get; private set; }
    internal Dictionary<string, string> HiddenIo { get; } = [];
    internal bool HasReferences => Blocks.Values.Any(b => b.Asset != null);
    internal bool HasTypedPins => Blocks.Values.Any(b => b.Call != null &&
        new[] { true, false }.Any(input => ReferencePort.List(b.Call.Definition, input).Any(p => p.Fields.Length > 0)));

    internal bool UnusedIo(string id) => Blocks[id].Type is "InputRef" or "OutputRef" or "OutputRefLM" &&
        Blocks[id].Ports.All(p => p.Publication == null && !Connected.Contains(p.Path)) &&
        !Wires.Any(w => Ports[w.From].Block == id || Ports[w.To].Block == id);

    internal void Present(SubgraphProgram program, bool individual)
    {
        bool compact = HasReferences && !individual;
        foreach (var id in Blocks.Keys.ToArray())
        {
            var design = program.Pages?.GetValueOrDefault(Sources[id]);
            if (design?.ShownReferences?.Contains(id) == true ||
                !compact && design?.HiddenReferences?.Contains(id) != true) continue;
            if (!UnusedIo(id)) continue;
            HiddenIo.Add(id, Sources[id]);
            foreach (var pin in Blocks[id].Ports) Ports.Remove(pin.Path);
            Blocks.Remove(id);
            Sources.Remove(id);
            Owners.Remove(id);
            BlockSections.Remove(id);
        }
        if (Room != null)
            foreach (var name in Captions.Keys.Where(n => !BlockSections.ContainsValue(n)).ToArray())
                Captions.Remove(name);
        if (individual || !HasTypedPins && !HasReferences) return;
        IndividualWires = [.. Wires];
        var connectors = (program.PageConnectors ?? []).Select(c => new Wire(c.From, c.To)).ToHashSet();
        GroupPorts(connectors);
        foreach (var block in Blocks.Values.Where(b => b.Call?.Mapping != null))
        {
            var call = block.Call!;
            var mapping = call.Mapping!;
            bool Mapped(PagePort pin) => pin.Members == null
                ? (pin.Output ? mapping.Outputs : mapping.Inputs).Contains(pin.Address.Split(pin.Output ? ".out." : ".in.").Last())
                : pin.Members.All(p => Mapped(p));
            foreach (var pin in block.Ports.Where(p => Mapped(p) && !Connected.Contains(p.Path))) Folded.Add(pin.Path);
        }
    }

    private void GroupPorts(HashSet<Wire> connectors)
    {
        var pairs = new Dictionary<string, PagePort>();
        void Add(PageBlock block, string type, string name, PagePort[] members)
        {
            var a = members[0];
            var group = new PagePort(block.Id, "◇ " + name, a.Output, "$ref:" + name, [])
                { Members = members, ReferenceType = type };
            block.Ports.Insert(block.Ports.IndexOf(a), group);
            Ports.Add(group.Path, group);
            pairs.Add(a.Path, group);
        }
        foreach (var block in Blocks.Values.Where(b => b.Call != null))
        foreach (bool input in new[] { true, false })
        foreach (var port in ReferencePort.List(block.Call!.Definition, input))
        {
            if (port.Fields.Length == 0) continue;
            var prefix = block.Call.Id + (input ? ".in." : ".out.");
            var members = port.Fields.Select(key => block.Ports.FirstOrDefault(p => p.Address == prefix + key))
                .OfType<PagePort>().ToArray();
            if (members.Length == port.Fields.Length && members.All(p => p.Publication == null))
                Add(block, port.Type, port.Name, members);
        }
        var buttons = Blocks.Values.Where(b => b.Asset?.Kind == "Buttons" && b.Ports.Count == 2)
            .Select(b => Sources[b.Id]).ToHashSet();
        foreach (var block in Blocks.Values.Where(b => buttons.Contains(Sources[b.Id])))
        {
            // A horizontal volume rocker uses left for quieter and right for louder.
            // Display the actual order on the pin and leave custom wiring expanded.
            if (ReferencePort.ControllerButton(block.Type) is not { } button) continue;
            var pins = button.Fields.Select(k => block.Ports.FirstOrDefault(p => !p.Output && p.Name == k)).OfType<PagePort>().ToArray();
            if (pins.Length == 2 && pins.All(p => !Connected.Contains(p.Path) ||
                    Wires.Any(w => w.To == p.Path && Blocks[Ports[w.From].Block].Asset?.Kind == "Buttons")))
                Add(block, button.Type, button.Name, pins);
        }
        foreach (var device in Blocks.Values.Where(b => b.Asset?.DeviceType != null && b.Ports.Count == 1))
            Add(device, device.Asset!.DeviceType!, device.Asset.DeviceType!, device.Ports.ToArray());
        var compatible = pairs.Values.Select(p => (Sources[p.Block], p.ReferenceType, !p.Output)).ToHashSet();
        foreach (var device in Blocks.Values.Where(b => b.Asset?.Kind is "Buttons" or RoomAsset.Shade && b.Ports.Count >= 2))
        {
            string type = device.Asset!.Kind == RoomAsset.Shade ? "Shade" : device.Ports.Count == 4 ? "Button4" : "Button";
            if (compatible.Contains((Sources[device.Id], type, device.Ports[0].Output)))
                Add(device, type, type, device.Ports.ToArray());
        }
        if (pairs.Count == 0) return;
        // Single-channel ports can connect to ordinary native pins and branch.
        // Keep the underlying wire identities for edit operations and connectors.
        var single = new Dictionary<string, string>();
        foreach (var port in pairs.Values.Where(p => p.Members!.Length == 1).ToArray())
        {
            var raw = port.Members![0];
            pairs.Remove(raw.Path);
            single.Add(raw.Path, port.Path);
            Folded.Add(raw.Path);
            if (Connected.Contains(raw.Path)) Connected.Add(port.Path);
        }
        for (int i = 0; i < Wires.Count && single.Count > 0; i++)
        {
            var w = Wires[i];
            Wires[i] = w with { From = single.GetValueOrDefault(w.From, w.From), To = single.GetValueOrDefault(w.To, w.To) };
        }
        // Only fold complete pairs in the declared order. Crossed wires,
        // fan-out, partial bindings and individual connectors stay inspectable.
        var byPin = Wires.SelectMany(w => new[] { w.From, w.To }).ToLookup(p => p);
        var links = Wires.ToHashSet();
        foreach (var wire in Wires.ToArray())
        {
            if (!pairs.TryGetValue(wire.From, out var from) || !pairs.TryGetValue(wire.To, out var to)) continue;
            if (from.ReferenceType != to.ReferenceType) continue;
            var signals = from.Members!.Zip(to.Members!, (a, b) => new Wire(a.Path, b.Path)).ToArray();
            if (signals.Any(w => !links.Contains(w) || connectors.Contains(ConnectorKey(w)) ||
                byPin[w.From].Count() != 1 || byPin[w.To].Count() != 1)) continue;
            foreach (var signal in signals) Wires.Remove(signal);
            Wires.Add(new(from.Path, to.Path));
            Connected.Add(from.Path);
            Connected.Add(to.Path);
        }
        foreach (var pair in pairs.Values)
        {
            var members = pair.Members!;
            if (Connected.Contains(pair.Path) || members.All(p => !Connected.Contains(p.Path) && !byPin.Contains(p.Path)))
                foreach (var p in members) Folded.Add(p.Path);
            else if (members.Any(p => Wires.Any(w => (w.From == p.Path || w.To == p.Path) &&
                         (Blocks[Ports[w.From].Block].Asset != null || Blocks[Ports[w.To].Block].Asset != null))))
                Folded.Add(pair.Path);
        }
    }
}

public partial class MainWindow
{
    private bool individualPins;
    private void TogglePins()
    {
        if (Scene == null || !NativeSurface.PageEditable) return;
        Flush();
        var section = SectionId;
        individualPins = !individualPins;
        ShowBlueprint(nativePage!, NativeSurface.Selected, false);
        if (Scene.Captions.ContainsKey(section)) NativeSurface.FitSection(section);
        else NativeSurface.Fit();
    }

    private void RestoreIo()
    {
        Flush();
        var hidden = Scene!.HiddenIo.Where(p =>
            doc.Program.Pages?.GetValueOrDefault(p.Value)?.HiddenReferences?.Contains(p.Key) == true).ToArray();
        if (hidden.Length > 0)
            doc.Change(() =>
            {
                foreach (var (id, page) in hidden) doc.Design(page).HiddenReferences?.Remove(id);
            });
        individualPins = true;
        ShowBlueprint(nativePage!);
    }

    private void HideIo(string[] ids)
    {
        if (!ids.All(Scene!.UnusedIo))
            throw new InvalidDataException("Only unused I/O references can be hidden. Disconnect direct wires or select unused references separately.");
        doc.Change(() =>
        {
            foreach (var id in ids)
            {
                var design = doc.Design(Scene.Sources[id]);
                design.ShownReferences?.Remove(id);
                (design.HiddenReferences ??= []).Add(id);
            }
        });
        ShowBlueprint(nativePage!, null, false);
        Say("Hidden in Studio. Hardware and Config wiring are unchanged. Ctrl+Z restores the references.", Mint);
    }
}
