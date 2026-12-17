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
            foreach (var section in RoomSections.Names)
            {
                var button = Btn(choices, section, () => SetBlockSections(ids, section), SectionIcons.Color(section), "212A36");
                SectionIcons.Decorate(button, section);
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
        var call = scene.Blocks[target.Block].Call;
        var index = scene.Project.Index;
        string[] Drivers(string pin) => index.Connections.Where(c => c.Target.Id == pin)
            .Select(c => c.Source.Id).Except(call?.InternalSources.GetValueOrDefault(pin) ?? []).Order().ToArray();
        var current = target.Pins.Length == 0 ? [] : Drivers(target.Pins[0]);
        if (target.Pins.Any(p => !Drivers(p).SequenceEqual(current)))
            throw new InvalidDataException("These function inputs have different drivers. Check the underlying wiring.");
        if (source is { Pins.Length: > 0 } && source.Pins.All(current.Contains) &&
            !scene.Wires.Any(w => w.To == to && scene.Ports[w.From].Pins.Length == 0)) return;
        var previous = Design.Feeds.GetValueOrDefault(target.Address)?.Previous ?? current;
        string[] desired = source == null ? [] : [source.Address];
        if (remove != null) desired = scene.Ports[remove].Pins.Length == 0 ? [] : current.Except(scene.Ports[remove].Pins).ToArray();
        else if (current.Length > 1)
            throw new InvalidDataException("This input has several drivers. Remove one connection in Details first.");
        ChangePage(d =>
        {
            if (source is not { Pins.Length: 0 } && previous.Order().SequenceEqual((source?.Pins ?? desired).Order()))
                d.Feeds.Remove(target.Address);
            else d.Feeds[target.Address] = new(previous, desired);
            doc.ForgetPageConnectors(scene.Wires.Where(w => w.To == to && (remove == null || w.From == remove))
                .Select(scene.ConnectorKey));
        });
        ShowBlueprint(nativePage!, target.Block, false);
    }

    private void OpenFunction(string id)
    {
        Flush();
        if (Scene?.Blocks.GetValueOrDefault(id)?.Call is not { } call) { Inspect(id); return; }
        ActivateBlock(id);
        if (call.Instance is int i) { ShowCall(i); return; }
        OpenDefinition(call.Name);
    }

    private void OpenDefinition(string name)
    {
        var entry = nativePage;
        doc.Active = name;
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
            var available = scene.Blocks.Values.Where(b => scene.Section(b.Id) == SectionId).ToArray();
            var functions = available.Where(b => b.Call != null).ToArray();
            if (functions.Length > 0) Heading(Inspector, $"Function calls  ·  {functions.Length}");
            foreach (var b in functions)
                Btn(Inspector, b.Title + "  " + b.Call!.Graph.Instance.Anchor?.Name, () => FocusBlock(b.Id), "D1B4FF");
            Heading(Inspector, "Native blocks");
            var filter = new TextBox { ToolTip = "Filter by name or type" };
            Inspector.Children.Add(filter);
            var list = new StackPanel();
            Inspector.Children.Add(list);
            void Filter()
            {
                list.Children.Clear();
                foreach (var item in available.Where(o => o.Call == null).OrderBy(o => o.Type).ThenBy(o => o.Title))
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
            foreach (var name in RoomSections.Names)
            {
                var choice = Btn(choices, name, () => SetBlockSection(id, name),
                    name == SectionId ? SectionIcons.Color(name) : "B8C8E5", name == SectionId ? "2E3A49" : "212A36");
                SectionIcons.Decorate(choice, name);
                choice.Margin = new(0, 3, 4, 0);
            }
            if (CurrentRoom?.BlockSections?.ContainsKey(id) == true)
                Btn(choices, "Auto", () => SetBlockSection(id, null), Mint);
            Inspector.Children.Add(choices);
        }
        if (block.Call is { } call)
        {
            Btn(Inspector, "Open shared function  →", () => OpenFunction(id), "D1B4FF", "302941");
            if (call.Instance is int i)
            {
                focusedCall = i;
                Btn(Inspector, "Edit hardware bindings…", () => ShowCall(i), Mint);
            }
            Explain("Overrides affect just this call. Clear a value to use its default.");
            var groups = new List<Action<PageDesign>>();
            var inherited = new Dictionary<string, string>();
            foreach (var (path, native) in call.Blocks)
            {
                var controller = index.Objects[native];
                if (controller.Type is not ("AutoJalousie" or "CentralShade")) continue;
                Heading(Inspector, BlockNames.Display(controller.Type));
                Explain(controller.Title);
                if (controller.Type == "CentralShade") groups.Add(ShadeGroup(native));
                if (!doc.Program.Functions[call.Name].Nodes.TryGetValue(path[5..], out var child)) continue;
                foreach (var (key, expression) in child.Args)
                    if (expression.ValueKind == System.Text.Json.JsonValueKind.String &&
                        expression.GetString() is ['$', .. var arg] &&
                        original!.Hardware.Port(native, key)?.DefaultValue is string setting)
                        inherited[arg] = setting;
            }
            var args = Arguments(doc.Program.Functions[call.Name].Parameters, call.Graph.Instance.Args, false, inherited: inherited);
            if (doc.Program.Functions[call.Name].Parameters.Count > 0 || groups.Count > 0)
                PageForm(d =>
                {
                    args(call.Instance is int idx ? doc.Program.Instances[idx].Args : d.Nodes[call.Id].Args);
                    foreach (var read in groups) read(d);
                });
        }
        else
        {
            var obj = index.Objects[id];
            if (obj.ReferenceId is string device && index.Objects.TryGetValue(device, out var hardware))
                Explain($"Device   ·   {hardware.Type}\n{hardware.Title}");
            var title = Field("Block title", obj.Title);
            var fields = new List<Action<PageDesign>>();
            if (obj.Type == "CentralShade") fields.Add(ShadeGroup(id));
            var node = scene.Project.CopyPage(PageId).Elements("C").Single(n => (string?)n.Attribute("U") == id);
            var spec = Primitive.Names.Contains(obj.Type) ? Primitive.Get(obj.Type) : null;
            foreach (var pin in node.Elements("Co"))
            {
                var key = (string)pin.Attribute("K")!;
                var token = (string)pin.Attribute("U")!;
                string? value = (string?)pin.Attribute("Def");
                if (decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _) ||
                    value == null && spec?.Parameters.ContainsKey(key) == true && key != "Remanence")
                {
                    var display = obj.Type == "AutoJalousie" && ShadingSettings.Fields.TryGetValue(key, out var option)
                        ? option.Caption + "  ·  " + key : key;
                    var box = Field(display, value ?? "");
                    fields.Add(d =>
                    {
                        if (box.Text == (value ?? "")) return;
                        if (box.Text.Trim() == "") d.Defaults.Remove(token);
                        else d.Defaults[token] = box.Text.Trim().Replace(',', '.');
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
            var remove = Btn(row, "×", () => WireOnPage(null, wire.To, wire.From), Red, tip: "Disconnect");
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
            if (scene.Owners.ContainsKey(peer.ObjectId)) continue;
            var item = index.Objects[peer.ObjectId];
            var dest = entries.FirstOrDefault(e => e.Id != null && e.Id == item.ParentId);
            string caption = (outgoing ? "→ " : "← ") + BlueprintCanvas.BlockTitle(index, item) + "." + peer.Key;
            if (dest == null) Explain(caption);
            else Btn(Inspector, dest.Title + "  " + caption, () =>
            {
                OpenPage(dest);
                var other = Scene!.Owners[item.Id];
                InspectPage(other);
                NativeSurface.Reveal(other);
            }, "B2D3F9");
        }
    }

    private void PageDeleteButton(string[] ids)
    {
        if (ids.Any(id => IsHardwareReference(Scene!, id)))
        {
            Explain("Hardware references are managed in Config. Deselect them to delete other blocks.");
            return;
        }
        var button = Btn(Inspector, ids.Length == 1 ? "Delete block" : $"Delete {ids.Length} blocks",
            DeletePageSelection, Red, icon: "\uE74D", tip: "Delete from this page   ·   Del   ·   Ctrl+Z to undo");
        button.HorizontalAlignment = HorizontalAlignment.Left;
    }

    private static bool IsHardwareReference(PageScene scene, string id) =>
        scene.Blocks[id].Call == null && scene.Project.Index.Objects[id].ReferenceId != null;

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
            throw new InvalidDataException("Deselect hardware references before deleting blocks. Manage hardware in Config.");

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
                    if (block.Call is { } call)
                    {
                        calls.Add(local);
                        if (call.Instance is int instance) instances.Add(instance);
                        else
                        {
                            design.Nodes.Remove(local);
                            design.Adoptions.Remove(local);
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
                        var key = design.Nodes.Keys.FirstOrDefault(k => PageCompiler.NativeId(source, k) == id);
                        if (key != null) design.Nodes.Remove(key);
                        parts.Add(id);
                    }
                }
                foreach (var part in parts)
                {
                    if (original!.Index.Objects.TryGetValue(part, out var native)) design.Removed[part] = native.Type;
                    design.Titles.Remove(part);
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
                    if (remaining.Order().SequenceEqual(feed.Previous.Order())) design.Feeds.Remove(target);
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

    private const string RoomShadeTemplate = "Room Shade";

    private Dictionary<string, Subgraph> ShadeTemplate()
    {
        var library = LoadTemplate("shade-control.json");
        var additions = new Dictionary<string, Subgraph>();
        void Include(string name)
        {
            if (doc.Program.Functions.ContainsKey(name) || !additions.TryAdd(name, library.Functions[name])) return;
            foreach (var child in library.Functions[name].Nodes.Values)
                if (child.Call != null) Include(child.Call);
        }
        Include(RoomShadeTemplate);
        return additions;
    }

    private void AddDefinitions(Dictionary<string, Subgraph> additions)
    {
        foreach (var (name, graph) in additions) doc.Program.Functions.Add(name, graph);
    }

    private void ConfigureCall(string name, NodePosition at, Point origin)
    {
        var additions = name == RoomShadeTemplate && !doc.Program.Functions.ContainsKey(name) ? ShadeTemplate() : [];
        var functions = doc.Program.Functions.Concat(additions).ToDictionary();
        var function = functions[name];
        var required = function.Parameters.Where(p => p.Value.Required).ToDictionary();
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
                Args = required.ToDictionary(p => p.Key, p => BlueprintDocument.Value(
                    p.Value.Type == Core.SignalKind.Boolean ? "false" : "1", p.Value.Type))
            };
            var graph = SubgraphCompiler.Preview(doc.Program with { Functions = functions, Instances = [probe], Optimize = false }, true).Single();
            foreach (var block in graph.Blocks.Where(b => Primitive.Get(b.NativeType).Imported))
            {
                var options = Scene!.Blocks.Values.Where(b => Scene.Sources[b.Id] == PageId && b.Call == null &&
                    b.Type == block.NativeType && (block.Adopt?.Id == null || b.Id == block.Adopt.Id) &&
                    (block.Adopt?.Title == null || b.Title == block.Adopt.Title)).ToArray();
                if (options.Length == 0)
                    throw new InvalidDataException($"No available {BlockNames.Display(block.NativeType)} on {nativePage.Title}. Choose another Config page or add a controller in Config.");
                choices.Add(block.Path, options);
            }
            if (required.Count == 0 && choices.Values.All(c => c.Length == 1))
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
            if (Scene!.Room != null && CurrentRoom is { } room && Scene.Captions.ContainsKey(SectionId))
            {
                string block = node.Call != null ? PageId + "/" + id : id;
                SetRoomView(room with {
                    BlockSections = new Dictionary<string, string>(room.BlockSections ?? []) { [block] = SectionId },
                    RoomLayout = new Dictionary<string, NodePosition>(room.RoomLayout ?? []) { [block] = at }
                });
            }
            else d.Layout[id] = at;
            if (bindings.Count > 0) d.Adoptions[key] = bindings;
        });
        string display = node.Call != null && (Scene!.Room != null || Scene.Captions.Count > 0) ? PageId + "/" + id : id;
        ShowBlueprint(nativePage!, display, false);
        NativeSurface.Reveal(display);
    }
}
