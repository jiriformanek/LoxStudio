using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using LoxoneStudio.Loxone;
using static LoxoneStudio.Editor.Palette;

namespace LoxoneStudio.Editor;

public partial class MainWindow
{
    internal PageScene? Scene { get; private set; }
    private ExplorerPage? returnPage;
    private PageProjection? projection;
    private (NativeProject?, BlueprintDocument?, long) projected;
    private string PageId => nativePage!.Id!;
    private PageDesign Design => doc.Program.Pages?.GetValueOrDefault(PageId) ?? new();

    private void ShowBlueprint(ExplorerPage entry, string? selection = null, bool fit = true)
    {
        if (original == null || entry.Id == null) return;
        if (projection == null || projected != (original, doc, doc.Revision))
        {
            projection = PageCompiler.Build(original, doc.Program);
            projected = (original, doc, doc.Revision);
        }
        var scene = ComposeScene(entry);
        scene.Present(doc.Program, individualPins);
        PinView.Visibility = scene.HasReferences || scene.HasTypedPins ? Visibility.Visible : Visibility.Collapsed;
        PinView.Content = individualPins ? "Compact view" : "Individual pins";
        PinView.ToolTip = individualPins ? "Combine room signals and hide unused I/O references." :
            "Show each signal and unused hardware ports for direct wiring.";
        PreviewFailure.Visibility = Visibility.Collapsed;
        NativeFit.Visibility = Visibility.Visible;
        HideLibrary();
        Scene = scene;
        browsing = true;
        nativePage = entry;
        returnPage = null;
        member = null;
        selected = null;
        page = focusedCall = -1;
        apply = null;
        Surface.Visibility = GraphBar.Visibility = ViewTools.Visibility = Visibility.Collapsed;
        NativeSurface.Visibility = NativeBar.Visibility = AddPageBlock.Visibility = Visibility.Visible;
        if (fit || activeSection == null || !scene.Captions.ContainsKey(activeSection) ||
            !SectionSources(activeSection).Contains(PageId))
            activeSection = scene.Captions.Keys.FirstOrDefault(k => SectionSources(k).Contains(PageId))
                ?? scene.Captions.Keys.FirstOrDefault();
        if (activeSection != null && !SectionSources(activeSection).Contains(PageId))
            nativePage = entries.Single(e => e.Id == SectionSources(activeSection)[0]);
        SectionButtons();
        NativeSurface.ShowScene(scene, Design, fit, doc.Program.Pages, doc.Program.PageConnectors);
        BackToBP.Content = "Original";
        EmptyPage.Visibility = scene.Blocks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Counts.Text = $"{scene.Blocks.Count} nodes    ·    {scene.Wires.Count} local wires";
        RefreshExplorer();
        UpdateTitle();
        InspectPage(selection != null && scene.Blocks.ContainsKey(selection) ? selection : null);
        Say("Shift-click or drag to select  ·  Middle-drag to pan  ·  Drag pins to wire  ·  Right-click to add or disconnect");
    }

    private void ChangePage(Action<PageDesign> change) => ChangePages(() => change(doc.Design(PageId)));

    private void ChangePages(Action change)
    {
        PageProjection? next = null;
        doc.Change(() =>
        {
            change();
            next = PageCompiler.Build(original!, doc.Program);
        });
        projection = next;
        projected = (original, doc, doc.Revision);
    }

    internal void MoveOnPage(string id, NodePosition pos)
    {
        Flush();
        ActivateBlock(id);
        if (Scene!.Room != null && CurrentRoom is { } room)
        {
            var destination = NativeSurface.Frames.FirstOrDefault(p => p.Value.Contains(new Point(pos.X + 100, pos.Y + 40))).Key;
            if (destination != null && destination != SectionId)
            {
                SetBlockSection(id, destination);
                return;
            }
            var layout = new Dictionary<string, NodePosition>(room.RoomLayout ?? []);
            foreach (var (key, at) in NativeSurface.SectionPositions(SectionId, false)) layout[key] = at;
            layout[id] = NativeSurface.InSection(SectionId, pos);
            doc.Change(() => SetRoomView(room with { RoomLayout = layout }));
            projected = (original, doc, doc.Revision);
            ShowBlueprint(nativePage!, id, false);
            return;
        }
        doc.Change(() =>
        {
            var design = doc.Design(PageId);
            foreach (var (name, at) in NativeSurface.SectionPositions(PageId, false)) design.Layout[name] = at;
            design.Layout[Scene.Key(id)] = NativeSurface.InSection(PageId, pos);
        });
        projected = (original, doc, doc.Revision);
        UpdateTitle();
    }

    private void MovePageGroup(string[] ids)
    {
        Flush();
        var scene = Scene!;
        // A marquee can span several Config pages. Store each position in its
        // original coordinate system and commit the entire drag as one edit.
        var positions = ids.Select(scene.Section).Distinct()
            .ToDictionary(section => section, section => NativeSurface.SectionPositions(section, false));
        doc.Change(() =>
        {
            if (scene.Room != null && CurrentRoom is { } room)
            {
                var layout = new Dictionary<string, NodePosition>(room.RoomLayout ?? []);
                foreach (var (key, pos) in positions.Values.SelectMany(p => p)) layout[key] = pos;
                SetRoomView(room with { RoomLayout = layout });
            }
            else
                foreach (var (source, section) in positions)
                {
                    var design = doc.Design(source);
                    foreach (var (key, pos) in section) design.Layout[key] = pos;
                }
        });
        projected = (original, doc, doc.Revision);
        ShowBlueprint(nativePage!, null, false);
        NativeSurface.Selection.UnionWith(ids);
        NativeSurface.ShowSelection();
    }

    private void InspectPageGroup(string[] ids)
    {
        Inspector.Children.Clear();
        InspectorScroll.ScrollToTop();
        apply = null;
        TitleLine($"{ids.Length} blocks selected", "Page Blueprint");
        Explain("Drag any selected block to move them together. Shift-click to add or remove a block.");
        if (Scene!.Room != null)
        {
            Heading(Inspector, "Move to section");
            var choices = new WrapPanel();
            foreach (var section in RoomSections.Categories(doc.Program).Keys)
            {
                var label = RoomSections.Label(doc.Program, section);
                var button = Btn(choices, label, () => SetBlockSections(ids, section), SectionIcons.Color(label), "212A36");
                SectionIcons.Decorate(button, label);
                button.Margin = new(0, 3, 4, 0);
            }
            Btn(choices, "Auto", () => SetBlockSections(ids, null), Mint);
            Inspector.Children.Add(choices);
        }
        PageDeleteButton(ids);
        Heading(Inspector, "Selected blocks");
        foreach (var id in ids)
            Btn(Inspector, Scene.Blocks[id].Title, () => { InspectPage(id); NativeSurface.Reveal(id); }, "B2D3F9");
    }

    internal void WireOnPage(string? from, string to, string? remove = null)
    {
        Flush();
        var scene = Scene!;
        var target = scene.Ports[to];
        var source = from == null ? null : scene.Ports[from];
        ActivateBlock(target.Block);
        if (source != null && scene.Sources[source.Block] != PageId ||
            remove != null && scene.Sources[scene.Ports[remove].Block] != PageId)
            throw new InvalidDataException("Edit links between different native pages in Config.");
        if (target.Output || source is { Output: false } || source?.Block == target.Block)
            throw new InvalidDataException("Choose an output and an input on different nodes.");
        if (RoomAsset.IsWindow(target.Address) || source != null && RoomAsset.IsWindow(source.Address))
        {
            WireWindow(source, target);
            return;
        }
        if (MappingExpansion.IsPort(target.Address) || source != null && MappingExpansion.IsPort(source.Address))
        {
            WireMapping(source, target);
            return;
        }
        // A single-channel reference can also connect directly to a native pin.
        if (target.Members?.Length == 1 || source?.Members?.Length == 1)
        {
            if (source?.Members != null && target.Members != null && source.ReferenceType != target.ReferenceType)
                throw new InvalidDataException("Connect matching room port types or use Individual pins.");
            var old = remove == null ? null : scene.Ports[remove];
            if (source?.Members?.Length == 1) source = source.Members[0];
            if (target.Members?.Length == 1) target = target.Members[0];
            if (old?.Members?.Length == 1) remove = old.Members[0].Path;
        }
        if (target.Members != null || source?.Members != null)
        {
            if (target.Members == null || source != null && (source.Members == null || source.ReferenceType != target.ReferenceType))
                throw new InvalidDataException("Connect matching diamond pins or choose Individual pins to wire one signal.");
            var old = remove == null ? null : scene.Ports[remove].Members;
            var changes = target.Members.Select((pin, i) => PrepareWire(source?.Members?[i], pin, old?[i])).ToArray();
            ChangePage(d =>
            {
                foreach (var change in changes) change(d);
                doc.ForgetPageConnectors(scene.Wires.Where(w => w.To == to).Select(scene.ConnectorKey));
            });
        }
        else ChangePage(PrepareWire(source, target, remove == null ? null : scene.Ports[remove]));
        ShowBlueprint(nativePage!, target.Block, false);
    }

    private Action<PageDesign> PrepareWire(PagePort? source, PagePort target, PagePort? removing)
    {
        var scene = Scene!;
        var to = target.Path;
        var logical = scene.IndividualWires ?? scene.Wires;
        var call = scene.Blocks[target.Block].Call;
        var index = scene.Project.Index;
        bool mapped = scene.Blocks[target.Block].Asset?.IsOutput == true;
        string physical = target.Address;
        if (mapped)
        {
            if (source == null && !Design.Feeds.ContainsKey(target.Address)) return _ => { };
            physical = RoomAsset.OutputTarget(Design, doc.Program, original!, PageId, target.Address);
            target = target with { Pins = [physical] };
        }
        // A room reference and its direct port are two views of the same
        // destination. Transfer the existing feed, including its original drivers.
        var alias = mapped || scene.Blocks[target.Block].Type == "OutputRef"
            ? scene.Ports.Values.FirstOrDefault(p => scene.Blocks[p.Block].Asset?.IsOutput == true &&
                p.Pins.Contains(physical)) : null;
        var previousAddress = alias?.Address ?? physical;
        if (mapped && alias != null && alias.Address != target.Address)
            throw new InvalidDataException("This output belongs to another room item. Disconnect its wire first.");
        if (alias != null && !mapped && source == null) return _ => { };
        string[] Drivers(string pin) => index.Connections.Where(c => c.Target.Id == pin)
            .Select(c => c.Source.Id).Except(call?.InternalSources.GetValueOrDefault(pin) ?? []).Order().ToArray();
        var current = target.Pins.Length == 0 ? [] : Drivers(target.Pins[0]);
        if (target.Pins.Any(p => !Drivers(p).SequenceEqual(current)))
            throw new InvalidDataException("These function inputs have different drivers. Check the underlying wiring.");
        if (mapped && alias == null && current.Length > 0 && source != null && !source.Pins.Order().SequenceEqual(current))
            throw new InvalidDataException("This output already has a different driver. Check its direct wire first.");
        if (previousAddress == target.Address && source is { Pins.Length: > 0 } && source.Pins.All(current.Contains) &&
            !logical.Any(w => w.To == to && scene.Ports[w.From].Pins.Length == 0)) return _ => { };
        if ((mapped || scene.Blocks[target.Block].Type == "OutputRef") && Design.LightTargets != null)
            foreach (var link in Design.LightTargets.Values)
            {
                var (name, members) = link.Resolve(doc.Program, PageId);
                if (members.Any(m => LightTarget.Reference(m, index) == index.Connectors[physical].ObjectId))
                    throw new InvalidDataException($"This wire belongs to {name}. Choose Existing wiring only under Light or group before editing the wire.");
            }
        var previous = Design.Feeds.GetValueOrDefault(previousAddress)?.Previous ?? current;
        string[] desired = source == null ? [] : [source.Address];
        if (removing != null) desired = removing.Pins.Length == 0 ? [] : current.Except(removing.Pins).ToArray();
        else if (current.Length > 1)
            throw new InvalidDataException("This input has several drivers. Remove one connection in Details first.");
        return d =>
        {
            d.Feeds.Remove(previousAddress);
            if (mapped && desired.Length > 0 || source is { Pins.Length: 0 } ||
                !previous.Order().SequenceEqual((source?.Pins ?? desired).Order()))
                d.Feeds[desired.Length == 0 ? physical : target.Address] = new(previous, desired);
            doc.ForgetPageConnectors(logical.Where(w => w.To == to && (removing == null || w.From == removing.Path))
                .Select(scene.ConnectorKey));
        };
    }

    private void OpenFunction(string id)
    {
        Flush();
        if (Scene?.Blocks.GetValueOrDefault(id)?.Call is not { } call) { Inspect(id); return; }
        preferredLivePage = Scene.Sources[id];
        preferredLiveCall = call.Id;
        selectedLiveInstances.Remove(call.Name);
        ActivateBlock(id);
        if (call.Instance is int i) { ShowCall(i); return; }
        OpenDefinition(call.Name);
    }

    private void OpenDefinition(string name)
    {
        CaptureEditorTab();
        var entry = nativePage;
        doc.Active = name;
        browsing = false;
        Reset();
        returnPage = entry;
        RefreshExplorer();
        Say("Editing the shared function. Changes apply to every call.", Mint);
    }

    private void PageForm(Action<PageDesign> change)
    {
        apply = () => ChangePage(change);
        var bar = new WrapPanel { Margin = new(0, 14, 0, 6) };
        Btn(bar, "Apply", Flush, Mint, "234038", "\uE73E");
        Btn(bar, "Cancel", () => { pending = false; InspectPage(NativeSurface.Selected); });
        Inspector.Children.Add(bar);
    }

    private Action<PageDesign> ShadeGroup(string id)
    {
        var index = Scene!.Project.Index;
        var source = original!.CopyPage(PageId).Elements("C").Single(n => (string?)n.Attribute("U") == id);
        var originalMembers = ((string?)source.Attribute("rec") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
        var members = Design.ShadeGroups?.GetValueOrDefault(id) ?? originalMembers;
        var list = new StackPanel();
        var choices = new Dictionary<string, CheckBox>();
        foreach (var blind in index.Objects.Values.Where(n => n.Type == "AutoJalousie" && n.PageId != null)
            .OrderBy(n => index.Objects[n.PageId!].Title).ThenBy(n => n.Title))
        {
            var box = new CheckBox { Content = index.Objects[blind.PageId!].Title + " · " + blind.Title,
                IsChecked = members.Contains(blind.Id), Foreground = Ink("CFDCED"), Margin = new(0, 4, 0, 4) };
            box.Click += (_, _) => { pending = true; UpdateTitle(); };
            choices.Add(blind.Id, box);
            list.Children.Add(box);
        }
        Inspector.Children.Add(new Expander { Header = $"Assigned blinds  ·  {members.Length}", Content = list,
            Foreground = Ink(Mint), Margin = new(0, 9, 0, 6) });
        return design =>
        {
            var selected = choices.Where(p => p.Value.IsChecked == true).Select(p => p.Key).ToHashSet();
            if (members.ToHashSet().SetEquals(selected)) return;
            if (originalMembers.ToHashSet().SetEquals(selected)) design.ShadeGroups?.Remove(id);
            else (design.ShadeGroups ??= [])[id] = members.Where(selected.Contains).Concat(selected.Except(members)).ToArray();
        };
    }

    private void InspectPage(string? id)
    {
        var scene = Scene!;
        var index = scene.Project.Index;
        if (id != null) ActivateBlock(id);
        NativeSurface.PageWire = null;
        NativeSurface.Selection.Clear();
        NativeSurface.Selected = id;
        NativeSurface.InvalidateVisual();
        Inspector.Children.Clear();
        InspectorScroll.ScrollToTop();
        apply = null;
        StudioPageName = null;
        void FocusBlock(string key) { Flush(); InspectPage(key); NativeSurface.Reveal(key); }
        if (id == null)
        {
            if (CurrentRoom is { } room) RoomNameField(room);
            else TitleLine(CurrentRoom?.Name ?? nativePage!.Title, "Page Blueprint");
            if (scene.Captions.Count != 0) Explain("Nodes in  ·  " + scene.Captions[SectionId] + "  /  Config " + string.Join(", ", SectionSources(SectionId).Select(k => entries.Single(e => e.Id == k).Title)));
            Explain("Select a node to edit its settings. Double-click a purple function to edit its shared logic.");
            if (scene.HiddenIo.Count > 0)
                Btn(Inspector, $"Show hidden I/O ({scene.HiddenIo.Count})", RestoreIo, Mint);
            var available = scene.Blocks.Values.Where(b => scene.Section(b.Id) == SectionId).ToArray();
            var functions = available.Where(b => b.Call != null).ToArray();
            if (functions.Length > 0) Heading(Inspector, $"Function calls  ·  {functions.Length}");
            foreach (var b in functions)
                Btn(Inspector, b.Title + "  " + b.Call!.Graph.Instance.Anchor?.Name, () => FocusBlock(b.Id), "D1B4FF");
            var assets = available.Where(b => b.Asset != null).ToArray();
            if (assets.Length > 0) Heading(Inspector, "◇ Room references");
            foreach (var b in assets) Btn(Inspector, b.Type + " · " + b.Title, () => FocusBlock(b.Id), "F4CA78");
            Heading(Inspector, "Native blocks");
            var filter = new TextBox { ToolTip = "Filter by name or type" };
            Inspector.Children.Add(filter);
            var list = new StackPanel();
            Inspector.Children.Add(list);
            void Filter()
            {
                list.Children.Clear();
                foreach (var item in available.Where(o => o.Call == null && o.Asset == null).OrderBy(o => o.Type).ThenBy(o => o.Title))
                {
                    string label = item.Title + "   ·   " + BlockNames.Display(item.Type);
                    if (!(label + " " + BlockNames.Search(item.Type)).Contains(filter.Text.Trim(), StringComparison.CurrentCultureIgnoreCase)) continue;
                    var b = Btn(list, "", () => FocusBlock(item.Id), tip: label);
                    b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                    b.Content = Label(label, "BFD4F1", 12);
                }
            }
            filter.TextChanged += (_, _) => Filter();
            Filter();
            return;
        }
        var block = scene.Blocks[id];
        Btn(Inspector, "←  Page nodes", () => { Flush(); InspectPage(null); }, Mint);
        TitleLine(block.Title, BlockNames.Display(block.Type));
        PageDeleteButton([id]);
        if (scene.Room != null)
        {
            Explain("Section  ·  " + SectionId + "     /     Config " + nativePage!.Title);
            var choices = new WrapPanel();
            foreach (var name in RoomSections.Categories(doc.Program).Keys)
            {
                var label = RoomSections.Label(doc.Program, name);
                var choice = Btn(choices, label, () => SetBlockSection(id, name),
                    name == SectionId ? SectionIcons.Color(label) : "B8C8E5", name == SectionId ? "2E3A49" : "212A36");
                SectionIcons.Decorate(choice, label);
                choice.Margin = new(0, 3, 4, 0);
            }
            if (CurrentRoom?.BlockSections?.ContainsKey(id) == true)
                Btn(choices, "Auto", () => SetBlockSection(id, null), Mint);
            Inspector.Children.Add(choices);
        }
        if (block.Asset == null) PublishedLinks(block);
        if (block.Asset != null) InspectAsset(block.Asset);
        else if (block.Call is { } call)
        {
            Btn(Inspector, "Open shared function  →", () => OpenFunction(id), "D1B4FF", "302941");
            if (call.Instance is int i)
            {
                focusedCall = i;
                Btn(Inspector, "Edit hardware bindings…", () => ShowCall(i), Mint);
            }
            NativeSettingsLinks(id, call.Blocks.Values);
            Explain("Overrides affect just this call. Clear a value to use its default.");
            var groups = new List<Action<PageDesign>>();
            var function = doc.Program.Functions[call.Name];
            if (call.Mapping == null && LightChoice(call) is { } light) groups.Add(light);
            if (call.Mapping != null && Design.Assets?.GetValueOrDefault(call.Mapping.Asset) is { } mappingAsset)
                Explain("Room mapping · " + mappingAsset.Name(doc.Program) + " assigns contacts and circuits automatically.");
            if (call.Instance == null)
            {
                var bind = ControllerChoices(function, call.Id);
                if (bind != null) groups.Add(d => bind(d.Adoptions[call.Id] = new(d.Adoptions.GetValueOrDefault(call.Id) ?? [])));
                if (Design.WindowTables?.ContainsKey(call.Id) == true || Design.WindowRooms?.ContainsKey(call.Id) == true ||
                    call.Graph.Blocks.Count(b => b.NativeType is "AutoJalousie" or "CentralShade") == 1)
                    groups.Add(WindowTableChoice(call.Id));
            }
            foreach (var (path, branch) in call.Graph.Choices)
                Explain(path[5..] + "   ·   " + branch);
            var inherited = new Dictionary<string, string>();
            foreach (var (path, native) in call.Blocks)
            {
                var controller = index.Objects[native];
                if (controller.Type is "AutoJalousie" or "CentralShade")
                {
                    Heading(Inspector, BlockNames.Display(controller.Type));
                    Explain(controller.Title);
                }
                if (controller.Type == "CentralShade" && Design.WindowTables?.ContainsKey(call.Id) != true &&
                    Design.WindowRooms?.ContainsKey(call.Id) != true)
                {
                    if (original!.Index.Objects.ContainsKey(native)) groups.Add(ShadeGroup(native));
                    else Explain("Select a room, shading group or table under For each window before export.");
                }
                if (!function.Nodes.TryGetValue(path[5..].Split('[')[0], out var child)) continue;
                foreach (var (key, expression) in child.Args)
                    if (expression.ValueKind == System.Text.Json.JsonValueKind.String &&
                        expression.GetString() is ['$', .. var arg] &&
                        original!.Hardware.Port(native, key)?.DefaultValue is string setting)
                        inherited[arg] = inherited.TryGetValue(arg, out var previous) && previous != setting ? "varies by block" : setting;
            }
            var storedArgs = call.Instance is int instanceIndex ? doc.Program.Instances[instanceIndex].Args :
                Design.Nodes.GetValueOrDefault(call.Id)?.Args ?? call.Graph.Instance.Args;
            var storedSignals = call.Instance is int signalIndex ? doc.Program.Instances[signalIndex].PublishedOverrides :
                Design.Nodes.GetValueOrDefault(call.Id)?.PublishedOverrides;
            var signalOverrides = PublishedOverrideFields(function, storedSignals);
            var parameters = WindowCallParameters(call, function, storedArgs);
            if (call.Mapping != null && MappingExpansion.Find(function) is { } mapped)
                parameters = parameters.Where(p => p.Key != mapped.Expansion.SourceCount && p.Key != mapped.Expansion.TargetCount).ToDictionary();
            var args = Arguments(parameters, storedArgs,
                false, inherited: inherited);
            if (function.Parameters.Count > 0 || groups.Count > 0 || function.PublishedInputs?.Count > 0)
                PageForm(d =>
                {
                    args(call.Instance is int idx ? doc.Program.Instances[idx].Args : d.Nodes[call.Id].Args);
                    if (function.PublishedInputs?.Count > 0)
                    {
                        if (call.Instance is int instance) doc.SetPage(instance, doc.Program.Instances[instance] with { PublishedOverrides = signalOverrides() });
                        else d.Nodes[call.Id] = d.Nodes[call.Id] with { PublishedOverrides = signalOverrides() };
                    }
                    foreach (var read in groups) read(d);
                });
        }
        else
        {
            var obj = index.Objects[id];
            InspectHouseIo(obj);
            if (HouseReference.Supported(obj)) DeviceAppLink(id, id);
            NativeSettingsLinks(id, [id]);
            if (obj.ReferenceId is string device && index.Objects.TryGetValue(device, out var hardware))
            {
                Explain($"Device   ·   {hardware.Type}\n{hardware.Title}");
                if (hardware.Type == "Constant" && scene.Project.AnalogConstantValue(device) is { } value)
                {
                    Heading(Inspector, "Source constant");
                    Explain(value + "  ·  Config Constants folder");
                    Explain("This reference uses the original project's constant. Edit the source in Loxone Config and reload the project to update all references.");
                }
            }
            var title = Field("Block title", obj.Title);
            var fields = new List<Action<PageDesign>>();
            if (obj.Type == "CentralShade") fields.Add(ShadeGroup(id));
            if (obj.Type == "LightController2" && LightChoice(id, block.Ports.Where(p => p.Output &&
                p.Name.StartsWith("AQ", StringComparison.Ordinal)).Select(p => p.Name).ToArray(), true) is { } light)
                fields.Add(light);
            var node = scene.Project.CopyPage(PageId).Elements("C").Single(n => (string?)n.Attribute("U") == id);
            void AttributeField(string key, string caption, string initial, string tip)
            {
                var input = Field(caption, initial);
                input.Tag = key;
                input.ToolTip = tip;
                fields.Add(d =>
                {
                    if (input.Text == initial) return;
                    var settings = d.BlockProperties ??= [];
                    if (!settings.TryGetValue(id, out var values)) settings.Add(id, values = []);
                    values[key] = input.Text.Trim();
                });
            }
            if (obj.Type == "PulseAt")
            {
                Heading(Inspector, "Schedule");
                if (NativeProperties.Daily(node))
                    AttributeField("Sec", "Time of day", TimeOnly.FromTimeSpan(TimeSpan.FromSeconds((int?)node.Attribute("Sec") ?? 0))
                        .ToString("HH:mm:ss", CultureInfo.InvariantCulture), "Local time in 24-hour format, for example 22:00 or 22:00:30.");
                else Explain("This schedule uses a date or special event. Edit its trigger in Loxone Config.");
            }
            if (obj.Type == "Radio") Heading(Inspector, "Radio buttons");
            var spec = Primitive.Names.Contains(obj.Type) ? Primitive.Get(obj.Type) : null;
            foreach (var pin in node.Elements("Co"))
            {
                var key = (string)pin.Attribute("K")!;
                var token = (string)pin.Attribute("U")!;
                string? value = (string?)pin.Attribute("Def");
                var option = NativeProperties.Setting(obj.Type, key);
                if (decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _) ||
                    value == null && (spec?.Parameters.ContainsKey(key) == true || option != null && obj.Type != "AutoJalousie") && key != "Remanence")
                {
                    var box = option == null ? Field(key, value ?? "") : PropertyField(key, option,
                        option.Options == null ? value ?? "" : Design.Defaults.GetValueOrDefault(token) ?? "",
                        original!.Index.Connectors.GetValueOrDefault(token)?.DefaultValue ??
                            (obj.Type == "Radio" ? key == "Mode" ? "0" : "8" : null));
                    if (option != null && pin.Elements("In").Any())
                    {
                        box.IsEnabled = false;
                        Explain("Wired in Config · edit the driver.");
                    }
                    var before = PropertyInput.Read(box);
                    fields.Add(d =>
                    {
                        var next = PropertyInput.Read(box);
                        if (next == before) return;
                        if (next == "") d.Defaults.Remove(token);
                        else d.Defaults[token] = next.Replace(',', '.');
                    });
                }
                if (key == "Remanence" || pin.Attribute("Inv") != null ||
                    obj.ReferenceId == null && block.Ports.Any(p => !p.Output && p.Address == token))
                {
                    bool previous = (string?)pin.Attribute("Inv") == "true";
                    var check = new CheckBox { Content = key == "Remanence" ? key : "Invert " + key,
                        Foreground = Ink("BED2EB"), Margin = new(0, 8, 0, 0), IsChecked = previous };
                    check.Click += (_, _) => { pending = true; UpdateTitle(); };
                    Inspector.Children.Add(check);
                    fields.Add(d => { if (previous != check.IsChecked) d.Inverted[token] = check.IsChecked == true; });
                }
            }
            if (obj.Type == "Radio")
            {
                Heading(Inspector, "Output labels");
                for (int n = 1; n <= 9; n++)
                    AttributeField("T" + n, n == 9 ? "All off" : "Output " + n, (string?)node.Attribute("T" + n) ?? "",
                        "Name shown in the Loxone app. Clear to remove this label.");
            }
            PageForm(d =>
            {
                if (obj.Title != title.Text) d.Titles[id] = title.Text;
                foreach (var read in fields) read(d);
            });
        }
        Heading(Inspector, "Connections");
        foreach (var wire in scene.Wires)
        {
            var a = scene.Ports[wire.From];
            var b = scene.Ports[wire.To];
            if (a.Block != id && b.Block != id) continue;
            bool output = a.Block == id;
            var peer = output ? b : a;
            string text = (output ? a.Name + " → " : b.Name + " ← ") + scene.Blocks[peer.Block].Title + "." + peer.Name;
            var row = new DockPanel();
            Inspector.Children.Add(row);
            var remove = Btn(row, "×", () => WireOnPage(null, wire.To, wire.From), Red,
                tip: b.Members != null ? "Disconnect all signals in this port" : "Disconnect");
            if (scene.Sources[a.Block] != scene.Sources[b.Block]) remove.Visibility = Visibility.Collapsed;
            DockPanel.SetDock(remove, Dock.Right);
            var link = Btn(row, "", () => FocusBlock(peer.Block), tip: text);
            link.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            link.Content = Label(text, "B2D3F9", 12);
        }
        foreach (var wire in index.Connections)
        {
            bool outgoing = scene.Owners.GetValueOrDefault(wire.Source.ObjectId) == id;
            if (!outgoing && scene.Owners.GetValueOrDefault(wire.Target.ObjectId) != id) continue;
            var peer = outgoing ? wire.Target : wire.Source;
            if (scene.Owners.ContainsKey(peer.ObjectId) || scene.HiddenIo.ContainsKey(peer.ObjectId)) continue;
            var item = index.Objects[peer.ObjectId];
            var dest = entries.FirstOrDefault(e => e.Id != null && e.Id == item.ParentId);
            string caption = (outgoing ? "→ " : "← ") + BlueprintCanvas.BlockTitle(index, item) + "." + peer.Key;
            if (dest == null) Explain(caption);
            else Btn(Inspector, dest.Title + "  " + caption, () =>
            {
                OpenPage(dest);
                if (!Scene!.Owners.TryGetValue(item.Id, out var other)) return;
                InspectPage(other);
                NativeSurface.Reveal(other);
            }, "B2D3F9");
        }
    }

    private void PageDeleteButton(string[] ids)
    {
        if (ids.Any(id => IsHardwareReference(Scene!, id)))
        {
            if (ids.All(Scene!.UnusedIo))
                Btn(Inspector, "Hide in Studio", DeletePageSelection, Mint, tip: "Hide unused references without changing hardware or Config wiring. Del");
            else Explain("Only unused I/O references can be hidden. Disconnect direct wires or select unused references separately.");
            return;
        }
        var button = Btn(Inspector, ids.Length == 1 ? "Delete block" : $"Delete {ids.Length} blocks",
            DeletePageSelection, Red, icon: "\uE74D", tip: "Delete from this page   ·   Del   ·   Ctrl+Z to undo");
        button.HorizontalAlignment = HorizontalAlignment.Left;
    }

    private static bool IsHardwareReference(PageScene scene, string id) =>
        scene.Blocks[id].Call == null && (scene.Blocks[id].Type is "InputRef" or "OutputRef" or "OutputRefLM" ||
            scene.Project.Index.Objects.GetValueOrDefault(id)?.ReferenceId != null);

    internal void DeletePageSelection()
    {
        if (Scene == null || !NativeSurface.PageEditable) return;
        if (NativeSurface.PageWire != null) { DeleteEdge(); return; }
        string[] ids = NativeSurface.Selection.Count > 0 ? NativeSurface.Selection.ToArray() :
            NativeSurface.Selected is string single ? [single] : [];
        if (ids.Length == 0) return;
        Flush();
        var scene = Scene!;
        if (ids.Any(id => IsHardwareReference(scene, id)))
        {
            HideIo(ids);
            return;
        }

        var selectedIds = ids.ToHashSet();
        var layoutKeys = new HashSet<string>();
        var instances = new List<int>();
        ChangePages(() =>
        {
            doc.ForgetPageConnectors(scene.Wires.Where(w => selectedIds.Contains(scene.Ports[w.From].Block) ||
                selectedIds.Contains(scene.Ports[w.To].Block)).Select(scene.ConnectorKey));
            foreach (var group in ids.GroupBy(id => scene.Sources[id]))
            {
                string source = group.Key;
                var design = doc.Design(source);
                var parts = new HashSet<string>();
                var calls = new HashSet<string>();
                foreach (string id in group)
                {
                    var block = scene.Blocks[id];
                    string local = scene.Key(id);
                    design.Layout.Remove(local);
                    layoutKeys.Add(block.Call == null ? id : source + "/" + local);
                    if (block.Asset is { } asset)
                    {
                        design.Assets?.Remove(id);
                        if (asset.Kind == RoomAsset.Mapping && design.MappingBindings != null)
                            foreach (var key in design.MappingBindings.Where(p => p.Value == id).Select(p => p.Key).ToArray())
                                design.MappingBindings.Remove(key);
                        calls.Add(id);
                        if (asset.Kind is "Windows" or RoomAsset.Group)
                            foreach (var key in design.Nodes.Keys.Where(key => asset.Selected(design, key)))
                                RoomAsset.ClearWindow(design, key);
                        continue;
                    }
                    if (block.Call is { } call)
                    {
                        calls.Add(local);
                        design.LightTargets?.Remove(local);
                        design.MappingBindings?.Remove(local);
                        if (call.Instance is int instance) instances.Add(instance);
                        else
                        {
                            design.Nodes.Remove(local);
                            design.Adoptions.Remove(local);
                            RoomAsset.ClearWindow(design, local);
                        }
                        // A call can wrap existing controllers. Release those back to
                        // Config and delete the logic it owns, including adopted gates.
                        foreach (var part in call.Blocks.Values)
                        {
                            string type = scene.Project.Index.Objects[part].Type;
                            if (original!.Index.Objects.ContainsKey(part) && Primitive.Get(type).Imported) continue;
                            parts.Add(part);
                        }
                    }
                    else
                    {
                        design.LightTargets?.Remove(id);
                        var key = design.Nodes.Keys.FirstOrDefault(k => PageCompiler.NativeId(source, k) == id);
                        if (key != null) design.Nodes.Remove(key);
                        parts.Add(id);
                    }
                }
                foreach (var part in parts)
                {
                    if (original!.Index.Objects.TryGetValue(part, out var native)) design.Removed[part] = native.Type;
                    design.Titles.Remove(part);
                    design.BlockProperties?.Remove(part);
                    design.Schedules?.Remove(part);
                    design.ShadeGroups?.Remove(part);
                    design.Layout.Remove(part);
                    layoutKeys.Add(part);
                }
                var pins = scene.Project.Index.Connectors.Values.Where(p => parts.Contains(p.ObjectId))
                    .Select(p => p.Id).ToHashSet();
                foreach (string pin in pins) { design.Defaults.Remove(pin); design.Inverted.Remove(pin); }
                bool Removed(string address, string direction) => pins.Contains(address) ||
                    calls.Any(call => address.StartsWith(call + direction, StringComparison.Ordinal));
                foreach (var (target, feed) in design.Feeds.ToArray())
                {
                    if (Removed(target, ".in.")) { design.Feeds.Remove(target); continue; }
                    var remaining = feed.Sources.Where(s => !Removed(s, ".out.")).ToArray();
                    if (remaining.Length == feed.Sources.Length) continue;
                    if (remaining.Length == 0 && target.StartsWith(RoomAsset.Prefix, StringComparison.Ordinal) ||
                        remaining.Order().SequenceEqual(feed.Previous.Order())) design.Feeds.Remove(target);
                    else design.Feeds[target] = feed with { Sources = remaining };
                }
            }
            foreach (int i in instances.OrderDescending()) doc.SetPage(i, null);
            foreach (var room in doc.Program.StudioPages ?? [])
                foreach (var key in layoutKeys)
                {
                    room.RoomLayout?.Remove(key);
                    room.BlockSections?.Remove(key);
                }
        });
        ShowBlueprint(nativePage!, null, false);
        NativeSurface.Focus();
        Say(ids.Length == 1 ? "Block deleted   ·   Ctrl+Z to undo" : $"{ids.Length} blocks deleted   ·   Ctrl+Z to undo", Mint);
    }

    private static readonly Dictionary<string, (string File, string Keywords, string Tip)> RoomTemplates = new()
    {
        ["Room Shade"] = ("shade-control.json", "Shading blinds", "Two buttons and two motor outputs. Uses an existing Automatic Shading controller."),
        ["Room Lighting"] = ("room-lighting.json", "lights timer auto off motion presence", "Configurable button contacts and lighting circuits with timed or motion-aware shutoff. Uses an existing Lighting Controller."),
        ["Wall Heating"] = ("wall-heating.json", "heater radiator towel rail boost heating", "Scheduled and manual wall heating with optional floor dependency and timed fast heating.")
    };

    private Dictionary<string, Subgraph> TemplateDefinitions(string root)
    {
        var library = LoadTemplate(RoomTemplates[root].File);
        var additions = new Dictionary<string, Subgraph>();
        void Include(string name)
        {
            if (doc.Program.Functions.ContainsKey(name) || !additions.TryAdd(name, library.Functions[name])) return;
            foreach (var child in library.Functions[name].Nodes.Values)
                if (child.Call != null) Include(child.Call);
        }
        Include(root);
        return additions;
    }

    private void AddDefinitions(Dictionary<string, Subgraph> additions)
    {
        foreach (var (name, graph) in additions) doc.Program.Functions.Add(name, graph);
        ReferencePort.Upgrade(doc.Program);
    }

    private Action<Dictionary<string, string>>? ControllerChoices(Subgraph function, string? callId)
    {
        var choices = new Dictionary<string, ComboBox>();
        var current = callId == null ? null : Design.Adoptions.GetValueOrDefault(callId);
        foreach (var (key, node) in function.Nodes)
        {
            if (node.Native == null || !Primitive.Get(node.Native).Imported ||
                node.When == null && node.Native != "CentralShade") continue;
            string path = "root." + key;
            var saved = current?.GetValueOrDefault(path);
            var options = new Dictionary<string, string> { [""] = "Unassigned" };
            foreach (var obj in original!.Index.Objects.Values.Where(o => o.ParentId == PageId && o.Type == node.Native &&
                         (node.Adopt?.Id == null || node.Adopt.Id == o.Id) && (node.Adopt?.Title == null || node.Adopt.Title == o.Title)))
            {
                if (Design.Removed.ContainsKey(obj.Id))
                {
                    if (node.Native == "CentralShade") options["@reuse:" + obj.Id] = "Reuse removed group · " + obj.Title;
                }
                else if (obj.Id == saved || Scene!.Blocks.GetValueOrDefault(obj.Id) is { Call: null })
                    options[obj.Id] = obj.Title;
            }
            if (node.Native == "CentralShade" && node.Adopt?.Id == null && node.Adopt?.Title == null)
                options[PageCompiler.NewShadingGroup] = "+ New Central Shading";
            Heading(Inspector, (node.When is { } guard ? guard.Parameter + " = " + (guard.Value ? "true" : "false") :
                key) + " · " + BlockNames.Display(node.Native));
            var pick = new ComboBox { ItemsSource = options, DisplayMemberPath = "Value", SelectedValuePath = "Key",
                SelectedValue = saved ?? (options.Count == 2 && !options.Last().Key.StartsWith('@') ? options.Last().Key : "") };
            pick.SetResourceReference(StyleProperty, "HousePicker");
            if (callId != null) pick.SelectionChanged += (_, _) => { pending = true; UpdateTitle(); };
            Inspector.Children.Add(pick);
            if (options.Keys.Any(k => k.StartsWith("@reuse:", StringComparison.Ordinal)))
                Explain("Reusing a removed group keeps its assigned blinds and clears its old commands.");
            if (options.ContainsKey(PageCompiler.NewShadingGroup))
                Explain("For a new group, assign windows under For each window after placing the call.");
            choices.Add(path, pick);
        }
        if (choices.Count == 0) return null;
        return bindings =>
        {
            foreach (var (path, pick) in choices)
                if (pick.SelectedValue is string { Length: > 0 } id) bindings[path] = id;
                else bindings.Remove(path);
        };
    }

    private void ConfigureCall(string name, NodePosition at, Point origin)
    {
        var additions = RoomTemplates.ContainsKey(name) && !doc.Program.Functions.ContainsKey(name) ? TemplateDefinitions(name) : [];
        var functions = doc.Program.Functions.Concat(additions).ToDictionary();
        var function = functions[name];
        // A guarded native controller may require a different Config binding.
        // Ordinary guarded logic can use its parameter defaults on placement.
        var guards = function.Nodes.Values.Where(n => n.When != null && n.Native != null && Primitive.Get(n.Native).Imported)
            .Select(n => n.When!.Parameter).ToHashSet();
        var required = function.Parameters.Where(p => p.Value.Required || guards.Contains(p.Key)).ToDictionary();
        var choices = new Dictionary<string, PageBlock[]>();
        void Header()
        {
            InspectPage(null);
            Inspector.Children.Clear();
            apply = null;
            Btn(Inspector, "←  Add node", () => ShowLibrary(origin, at, true), Mint);
            TitleLine(name, "Add function call");
            Explain("Config page  ·  " + nativePage!.Title);
        }
        void Error(string message)
        {
            var line = Label(message, Red);
            line.TextWrapping = TextWrapping.Wrap;
            Inspector.Children.Add(line);
            Say(message, Red);
            InspectorScroll.ScrollToBottom();
        }
        try
        {
            // Probe the structure only. Never persist placeholder parameter values.
            var probe = new PageCall(nativePage!.Title, name, [], [])
            {
                Args = required.Where(p => p.Value.Required).ToDictionary(p => p.Key, p => BlueprintDocument.Value(
                    p.Value.Type == Core.SignalKind.Boolean ? "false" : "1", p.Value.Type))
            };
            var graph = SubgraphCompiler.Preview(doc.Program with { Functions = functions, Instances = [probe], Optimize = false }, true).Single();
            foreach (var block in graph.Blocks.Where(b => Primitive.Get(b.NativeType).Imported && !b.CreateConfigurable))
            {
                if (function.Nodes.GetValueOrDefault(block.Path[5..]) is { } child &&
                    (child.When != null || child.Native == "CentralShade")) continue;
                var options = Scene!.Blocks.Values.Where(b => Scene.Sources[b.Id] == PageId && b.Call == null &&
                    b.Type == block.NativeType && (block.Adopt?.Id == null || b.Id == block.Adopt.Id) &&
                    (block.Adopt?.Title == null || b.Title == block.Adopt.Title)).ToArray();
                if (options.Length == 0)
                    throw new InvalidDataException($"No available {BlockNames.Display(block.NativeType)} on {nativePage.Title}. Choose another Config page or add a controller in Config.");
                choices.Add(block.Path, options);
            }
            if (required.Count == 0 && choices.Values.All(c => c.Length == 1) &&
                !function.Nodes.Values.Any(n => n.Native == "CentralShade"))
            {
                Place(new(Call: name), at, choices.ToDictionary(p => p.Key, p => p.Value[0].Id), additions);
                Say($"Added {name}. Edit overrides in Details. Ctrl+Z undoes placement.", Mint);
                return;
            }
        }
        catch (InvalidDataException ex)
        {
            Header();
            Btn(Inspector, "Edit function →", () =>
            {
                if (additions.Count != 0) doc.Change(() => AddDefinitions(additions));
                OpenDefinition(name);
            }, Mint);
            Error(ex.Message);
            return;
        }
        Header();
        var node = new Node(Call: name);
        var args = Arguments(required, node.Args, false);
        var controllers = ControllerChoices(function, null);
        foreach (var field in Inspector.Children.OfType<TextBox>())
            field.TextChanged += (_, _) => { pending = false; UpdateTitle(); };
        var bindings = new Dictionary<string, ComboBox>();
        foreach (var (path, options) in choices)
        {
            Heading(Inspector, BlockNames.Display(options[0].Type) + " · " + path[5..]);
            var choice = new ComboBox { ItemsSource = options, DisplayMemberPath = "Title", SelectedIndex = options.Length == 1 ? 0 : -1 };
            Inspector.Children.Add(choice);
            bindings.Add(path, choice);
        }
        Say("Complete the required fields in Details to add " + name + ".", Mint);
        Btn(Inspector, "Add to page", () =>
        {
            try
            {
                args(node.Args);
                var selected = bindings.ToDictionary(p => p.Key, p => (p.Value.SelectedItem as PageBlock)?.Id ??
                    throw new InvalidDataException("Choose the matching native controller."));
                controllers?.Invoke(selected);
                Place(node, at, selected, additions);
            }
            catch (InvalidDataException ex) { Error(ex.Message); }
        }, Mint, "234038").Margin = new(0, 14, 0, 0);
    }

    internal void Place(Node node, NodePosition at, Dictionary<string, string> bindings, Dictionary<string, Subgraph>? additions = null)
    {
        string key = "added:" + Guid.NewGuid().ToString("N");
        string id = node.Call != null ? key : PageCompiler.NativeId(PageId, key);
        ChangePage(d =>
        {
            if (additions != null) AddDefinitions(additions);
            d.Nodes.Add(key, node);
            PlacePosition(d, id, node.Call != null ? PageId + "/" + id : id, at);
            if (bindings.Count > 0) d.Adoptions[key] = bindings;
        });
        string display = node.Call != null && (Scene!.Room != null || Scene.Captions.Count > 0) ? PageId + "/" + id : id;
        ShowBlueprint(nativePage!, display, false);
        NativeSurface.Reveal(display);
    }
}
