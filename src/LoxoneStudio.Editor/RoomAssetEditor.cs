using System.IO;
using System.Windows;
using System.Windows.Controls;
using LoxoneStudio.Loxone;
using static LoxoneStudio.Editor.Palette;

namespace LoxoneStudio.Editor;

public partial class MainWindow
{
    private void HardwareMenu(NodePosition position)
    {
        var scene = Scene!;
        var index = scene.Project.Index;
        var choices = scene.Blocks.Keys.Concat(scene.HiddenIo.Keys)
            .Select(k => index.Objects.GetValueOrDefault(k)).OfType<NativeObject>()
            .Where(n => n.Type is "InputRef" or "OutputRef" or "OutputRefLM")
            .OrderByDescending(n => scene.HiddenIo.ContainsKey(n.Id)).ThenBy(n => BlueprintCanvas.BlockTitle(index, n))
            .GroupBy(n => n.Type == "InputRef" ? "InputRef" : "OutputRef").OrderBy(g => g.Key).ToArray();
        if (choices.Length == 0) return;
        Heading(LibraryList, "Hardware ports");
        foreach (var group in choices)
        {
            var button = Btn(LibraryList, group.Key + "…", () =>
            {
                LibraryList.Children.Clear();
                NodeSearch.Text = "";
                Heading(LibraryList, group.Key + " · choose a port");
                var routes = group.Key == "InputRef"
                    ? index.Connections.ToLookup(c => c.Source.ObjectId, c => c.Target)
                    : index.Connections.ToLookup(c => c.Target.ObjectId, c => c.Source);
                foreach (var item in group)
                {
                    var title = BlueprintCanvas.BlockTitle(index, item);
                    var page = index.Objects[item.ParentId!].Title;
                    bool hidden = scene.HiddenIo.ContainsKey(item.Id);
                    string route = string.Join(", ", routes[item.Id].Where(p => p.ObjectId != item.ReferenceId)
                        .Select(p => p.Key).Distinct());
                    string detail = page + " · " + HardwareSelection.ShortId(item.ReferenceId ?? item.Id)
                        + (route.Length == 0 ? "" : " · " + route);
                    var entry = Btn(LibraryList, "", () =>
                    {
                        HideLibrary();
                        if (!NativeSurface.PageEditable) return;
                        if (hidden)
                        {
                            ActivateSource(scene.HiddenIo[item.Id], SectionId);
                            ChangePage(d =>
                            {
                                d.HiddenReferences?.Remove(item.Id);
                                (d.ShownReferences ??= []).Add(item.Id);
                                PlacePosition(d, item.Id, item.Id, position);
                            });
                            ShowBlueprint(nativePage!, item.Id, false);
                        }
                        else InspectPage(item.Id);
                        NativeSurface.Reveal(item.Id);
                    }, hidden ? Mint : "B2D3F9", tip: (hidden ? "Place " : "Locate ") + title + "\n" + detail);
                    var row = new StackPanel();
                    row.Children.Add(Label((hidden ? "＋ " : "→ ") + title, hidden ? Mint : "B2D3F9"));
                    row.Children.Add(Label(detail, Gray, 11));
                    entry.Content = row;
                    entry.Tag = item.Type + " " + title + " " + detail + " " + item.Id;
                    entry.HorizontalContentAlignment = HorizontalAlignment.Left;
                }
                NodeScroll.ScrollToTop();
                NodeSearch.Focus();
            }, group.Key == "InputRef" ? Mint : "FFB663", tip: "Place a hidden reference or locate an existing one.");
            button.Tag = group.Key + " hardware";
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
        }
    }

    private void RoomAssetMenu(NodePosition position)
    {
        foreach (var room in Rooms.Where(r => CurrentRoom != null ? r.Id == CurrentRoom.Id : r.Sections.ContainsKey(PageId)))
        {
            var assets = (room.Items ?? []).Where(i => i.Kind == "Windows" || RoomAsset.IsInputKind(i.Kind) &&
                    (PublishedSignal.Pin(i.Reference) is not string signalId ||
                        doc.Program.PublishedSignals?.GetValueOrDefault(signalId)?.AvailableInBlueprint == true) ||
                    i.Kind is "Lights" or "Audio" or "Heat" && (i.Symbol != null || i.Reference != null || i.Block == null))
                .SelectMany(i => i.Kind == "Windows"
                    ? new[] { new RoomAsset(room.Id, i.Id, i.Kind), new RoomAsset(room.Id, i.Id, RoomAsset.Shade) }
                    : [new RoomAsset(room.Id, i.Id, i.Kind)])
                .Concat((room.ShadingGroups ?? []).Select(g => new RoomAsset(room.Id, g.Id, RoomAsset.Group)))
                .Concat((room.Mappings ?? []).Select(m => new RoomAsset(room.Id, m.Id, RoomAsset.Mapping))).ToArray();
            Heading(LibraryList, "◇ Room references · " + room.Name);
            var mapping = Btn(LibraryList, "+ Room mapping…", () =>
            {
                HideLibrary();
                if (!NativeSurface.PageEditable) return;
                if (NodeSource.SelectedItem is ExplorerPage { Id: { } source }) ActivateSource(source, SectionId);
                var created = EditRoomMapping(room, null);
                if (created != null) PlaceAsset(new(room.Id, created.Id, RoomAsset.Mapping), position);
            }, Mint, tip: "Define typed asset and action assignments for a reusable function.");
            mapping.Tag = "room mapping asset " + room.Name;
            var bound = assets.Where(a => (a.DeviceType != null || a.IsInput) &&
                a.FindItem(doc.Program)?.Reference != null && BoundPage(a) != null &&
                !Scene!.Blocks.Values.Any(b => b.Asset == a)).ToArray();
            if (bound.Length > 0)
            {
                var all = Btn(LibraryList, $"＋ Add bound devices ({bound.Length})", () =>
                {
                    HideLibrary();
                    if (NativeSurface.PageEditable) AddBoundDevices(bound);
                }, Mint, tip: "Place mapped lights, speakers, heating sources, sensors and buttons in their room sections. Keep existing wires.");
                all.Tag = "Add bound devices room bindings";
            }
            foreach (var asset in assets)
            {
                string title = asset.Label + " · " + asset.Name(doc.Program);
                var button = Btn(LibraryList, "◇ " + title, () =>
                {
                    HideLibrary();
                    if (!NativeSurface.PageEditable) return;
                    if (NodeSource.SelectedItem is ExplorerPage { Id: { } source }) ActivateSource(source, SectionId);
                    PlaceAsset(asset, position);
                }, "F4CA78", tip: asset.Kind switch
                {
                    "Buttons" => "Wire individual contacts to function inputs.",
                    RoomAsset.Temperature => "Wire a numeric temperature reading to the room logic.",
                    RoomAsset.Motion => "Wire a motion detector to the room logic.",
                    "Lights" => "Connect a Light port or a native lighting output.",
                    "Audio" => "Connect an Audio port or a MusicPlayer audio output.",
                    "Heat" => "Connect a Heating port or a native heating output.",
                    RoomAsset.Shade => "Connect the two motor outputs here or wire hardware ports directly.",
                    RoomAsset.Mapping => "Connect the typed mapping pin to a function with Expand Mapping.",
                    _ => "Connect to ◇ Window on a shading function."
                });
                button.HorizontalContentAlignment = HorizontalAlignment.Left;
                button.Tag = title + " room asset reference " + room.Name + " " + asset.DeviceType +
                    (asset.Kind == RoomAsset.Temperature ? " heat thermometer" : asset.Kind == RoomAsset.Motion ? " movement PIR" : "");
            }
        }
    }

    internal void PlaceAsset(RoomAsset asset, NodePosition at)
    {
        Flush();
        string? publishedId = asset.Kind == RoomAsset.Published ? asset.Item :
            asset.IsInput ? PublishedSignal.Pin(asset.FindItem(doc.Program)?.Reference) : null;
        if (publishedId != null && doc.Program.PublishedSignals?.GetValueOrDefault(publishedId)?.AvailableInBlueprint != true)
            throw new InvalidDataException("This publication is disabled. Enable it in Published signals to wire it.");
        if (BoundPage(asset) is { } page && page != PageId)
            ActivateSource(page, Scene!.Room == null ? page : SectionId);
        if (Design.Assets?.FirstOrDefault(p => p.Value == asset).Key is string existing)
        {
            InspectPage(existing);
            NativeSurface.Reveal(existing);
            return;
        }
        string id = RoomAsset.Prefix + Guid.NewGuid().ToString("N");
        ChangePage(d =>
        {
            (d.Assets ??= []).Add(id, asset);
            if (BoundPage(asset) != null)
                UseExistingWires(d, PageId, asset, id);
            if (Scene!.Room == null || asset.DeviceType == null || asset.Kind == SectionId)
                PlacePosition(d, id, id, at);
        });
        ShowBlueprint(nativePage!, id, false);
        NativeSurface.Reveal(id);
    }

    private string? BoundPage(RoomAsset asset)
    {
        var index = original!.Index;
        if (asset.FindItem(doc.Program) is not { } item) return null;
        string? reference = asset.DeviceType != null ? asset.DeviceReference(doc.Program, index) :
            asset.IsInput ? item.Reference : null;
        if (reference == null || (asset.IsInput ? Scene!.Project.Index : index).Objects.GetValueOrDefault(reference)?.ParentId is not string page ||
            asset.FindRoom(doc.Program)?.Sections.ContainsKey(page) != true) return null;
        return page == PageId || CurrentRoom?.Sections.ContainsKey(page) == true ? page : null;
    }

    private void AddBoundDevices(RoomAsset[] assets)
    {
        Flush();
        ChangePages(() =>
        {
            foreach (var asset in assets)
            {
                if (BoundPage(asset) is not { } page) continue;
                var design = doc.Design(page);
                if (design.Assets?.ContainsValue(asset) == true) continue;
                var id = RoomAsset.Prefix + Guid.NewGuid().ToString("N");
                (design.Assets ??= []).Add(id, asset);
                UseExistingWires(design, page, asset, id);
            }
        });
        ShowBlueprint(nativePage!);
        Say("Added room bindings. Existing signal routes are preserved. Ctrl+Z to undo.", Mint);
    }

    // Adopt only unambiguous local wiring. Keep the original connector IDs and
    // their ordering so displaying existing bindings cannot change the export.
    private void UseExistingWires(PageDesign design, string page, RoomAsset asset, string id)
    {
        var index = original!.Index;
        var scene = Scene!;
        var item = asset.FindItem(doc.Program)!;
        if (asset.IsInput)
        {
            int count = RoomAsset.Contacts(item).Length;
            for (int n = 1; n <= count; n++)
            {
                if (RoomAsset.Contact(item, n) is not { } slot ||
                    index.Objects.GetValueOrDefault(slot)?.ParentId != page) continue;
                string address = id + ".out." + n;
                string? pin = RoomAsset.ContactSource(design, doc.Program, index, page, address);
                foreach (var link in index.Connections.Where(c => c.Source.Id == pin))
                {
                    if (!scene.Owners.TryGetValue(link.Target.ObjectId, out var owner) ||
                        !scene.Blocks.TryGetValue(owner, out var block) ||
                        scene.Sources[block.Id] != page || block.Type is "OutputRef" or "OutputRefLM" ||
                        original.Hardware.Drivers(link.Target.Id).Count() != 1) continue;
                    // A sensor may already be wired to an adopted thermostat.
                    // Keep the public function input so the wire stays editable.
                    var input = block.Ports.FirstOrDefault(p => !p.Output && p.Pins.Length == 1 && p.Pins[0] == link.Target.Id);
                    if (input == null || design.Feeds.ContainsKey(link.Target.Id) ||
                        !scene.Project.Hardware.Drivers(link.Target.Id).Select(c => c.Source.Id).SequenceEqual([pin])) continue;
                    design.Feeds.TryAdd(input.Address, new([link.Source.Id], [address]));
                }
            }
            return;
        }
        var reference = asset.DeviceReference(doc.Program, index)!;
        if (design.LightTargets?.Values.Any(target => target.Resolve(doc.Program, page).Members
            .Any(m => LightTarget.Reference(m, index) == reference)) == true) return;
        var target = id + ".in.signal";
        var physical = RoomAsset.OutputTarget(design, doc.Program, original, page, target);
        if (design.Feeds.Keys.Any(k => k.StartsWith(RoomAsset.Prefix, StringComparison.Ordinal) &&
            RoomAsset.OutputTarget(design, doc.Program, original, page, k) == physical)) return;
        if (design.Feeds.TryGetValue(physical, out var feed))
        {
            if (feed.Sources.Length == 0) return;
            design.Feeds.Remove(physical);
            design.Feeds.Add(target, feed);
            return;
        }
        var drivers = original.Hardware.Drivers(physical).Select(c => c.Source.Id).ToArray();
        if (drivers.Length == 0 || !scene.Project.Hardware.Drivers(physical).Select(c => c.Source.Id).SequenceEqual(drivers) ||
            drivers.Any(pin => index.Objects[index.Connectors[pin].ObjectId].ParentId != page)) return;
        design.Feeds.Add(target, new(drivers, drivers));
    }

    private void PlacePosition(PageDesign design, string local, string display, NodePosition at)
    {
        if (Scene!.Room != null && CurrentRoom is { } room && Scene.Captions.ContainsKey(SectionId))
            SetRoomView(room with {
                BlockSections = new Dictionary<string, string>(room.BlockSections ?? []) { [display] = SectionId },
                RoomLayout = new Dictionary<string, NodePosition>(room.RoomLayout ?? []) { [display] = at }
            });
        else design.Layout[local] = at;
    }

    private void WireWindow(PagePort? source, PagePort target)
    {
        var scene = Scene!;
        var call = scene.Blocks[target.Block].Call;
        if (call == null || !RoomAsset.IsWindow(target.Address) || source != null && !RoomAsset.IsWindow(source.Address))
            throw new InvalidDataException("Connect a window or shading group to the gold ◇ Window input on a shading function.");
        var asset = source == null ? null : scene.Blocks[source.Block].Asset;
        if (asset?.Selected(Design, call.Id) == true) return;
        ChangePage(d =>
        {
            RoomAsset.ClearWindow(d, call.Id);
            doc.ForgetPageConnectors(scene.Wires.Where(w => w.To == target.Path).Select(scene.ConnectorKey));
            if (asset == null) return;
            var room = asset.FindRoom(doc.Program) ?? throw new InvalidDataException("This room is missing.");
            (d.WindowRooms ??= [])[call.Id] = room.Id;
            bool group = asset.Kind == RoomAsset.Group;
            if (group) (d.WindowGroups ??= [])[call.Id] = asset.Item;
            else (d.WindowItems ??= [])[call.Id] = asset.Item;
            var rows = WindowExpansion.FromRoom(room, group ? asset.Item : null, group ? null : asset.Item);
            var hardware = new Dictionary<string, string>();
            foreach (var row in rows)
            {
                var window = room.Items!.Single(i => i.Id == row.Id);
                var controller = window.Block;
                if (controller == null && !group)
                    controller = call.Blocks.Values.FirstOrDefault(id => scene.Project.Index.Objects[id].Type == "AutoJalousie");
                hardware[row.Id] = controller ?? throw new InvalidDataException(
                    $"Choose a controller for {window.Name} under For each window in Details.");
            }
            (d.WindowBindings ??= [])[call.Id] = hardware;
        });
        ShowBlueprint(nativePage!, target.Block, false);
    }

    private void InspectAsset(RoomAsset asset)
    {
        if (asset.Kind == RoomAsset.Published)
        {
            var signal = doc.Program.PublishedSignals![asset.Item];
            Explain(signal.Path + "\n" + signal.Type + "   ·   " + Scene!.Project.Index.Objects[signal.Page].Title);
            if (signal.Description != null) Explain(signal.Description);
            Btn(Inspector, "Edit published signal…", () => EditPublished(asset.Item), Mint);
            Btn(Inspector, "Go to source  →", () => RevealPublished(asset.Item), Mint);
            return;
        }
        var room = asset.FindRoom(doc.Program);
        if (room == null || asset.Name(doc.Program) == null)
        {
            Explain("Missing room item. Remove this node or restore the item in Room layout.");
            return;
        }
        Explain(room.Name);
        if (asset.Kind == RoomAsset.Mapping)
        {
            var mapping = room.Mappings!.Single(m => m.Id == asset.Item);
            Explain(mapping.Type + " · " + mapping.Rows.Length + " assignments · " + mapping.Targets.Length + " targets");
            foreach (var row in mapping.Rows)
                Explain(RoomMapping.NameOf(room, row.Source) + " → " + (row.Slot is int slot
                    ? RoomMapping.NameOf(room, mapping.Targets.Single(t => t.Slot == slot).Endpoint) + " · " + row.Action : row.Action));
            Btn(Inspector, "Edit mapping…", () => EditRoomMapping(room, mapping), Mint);
            return;
        }
        if (asset.IsInput || asset.IsOutput)
        {
            Explain(asset.Kind switch
            {
                "Buttons" => "Drag a contact to a signal input. Each wire follows the mapping in Room layout.",
                RoomAsset.Temperature => "Connect Temperature to a numeric input such as Room Heating → temperature.",
                RoomAsset.Motion => "Connect Motion to a digital input. The signal follows the detector in Room layout.",
                RoomAsset.Shade => "Connect motorUp and motorDown here. Wire either output directly to its hardware port to switch back.",
                "Audio" => "Connect ◇ Audio or a MusicPlayer audio output. Change the speaker mapping in Room layout.",
                _ => $"Connect ◇ {asset.DeviceType} or a native output. Change its mapping in Room layout."
            });
            foreach (var port in Scene!.Blocks[NativeSurface.Selected!].Ports.Where(p => p.Members == null))
                Explain(port.Name + "   ·   " + port.HardwareName);
            if (asset.FindItem(doc.Program) is { } item)
            {
                if (asset.IsInput)
                    for (int n = 1; n <= RoomAsset.Contacts(item).Length; n++)
                        DeviceAppLink(NativeSurface.Selected!, RoomAsset.Contact(item, n));
                else if (asset.Kind == RoomAsset.Shade)
                {
                    DeviceAppLink(NativeSurface.Selected!, asset.MotorReference(doc.Program, original!.Index, false));
                    DeviceAppLink(NativeSurface.Selected!, asset.MotorReference(doc.Program, original!.Index, true));
                }
                else DeviceAppLink(NativeSurface.Selected!, asset.DeviceReference(doc.Program, original!.Index));
            }
        }
        else
        {
            Explain("Drag the gold pin to ◇ Window on a shading function. The window settings are applied at compile time.");
            if (asset.Kind == "Windows")
            {
                Explain("Open  ·  " + (Scene!.Blocks[NativeSurface.Selected!].Ports.FirstOrDefault(p => p.Name == "Open")?.HardwareName
                    ?? "Choose Open contact in Room layout to expose a Boolean output."));
                AppSettingsLink(NativeSurface.Selected!, asset.FindItem(doc.Program)?.AppStatusReference);
            }
            if (asset.FindItem(doc.Program) is { } window)
                foreach (var (key, value) in WindowExpansion.Settings(room, window))
                    if (ShadingSettings.Fields.TryGetValue(key, out var field))
                        Explain(field.Caption + "   " + field.Format(value.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }
        Btn(Inspector, "Edit in Room layout…", () =>
        {
            var dialog = RoomLayoutDialog(room);
            if (asset.Kind != RoomAsset.Group) ((RoomDesigner)dialog.Tag).Canvas.Select(asset.Item);
            dialog.ShowDialog();
        }, Mint);
    }
}
