using System.IO;
using System.Windows;
using System.Windows.Controls;
using LoxoneStudio.Loxone;
using static LoxoneStudio.Editor.Palette;
using static LoxoneStudio.Editor.StudioDialog;

namespace LoxoneStudio.Editor;

public partial class MainWindow
{
    private void AddMappingInput()
    {
        Flush();
        var type = MappingType.All(doc.Program).Keys.First();
        Edit(() => doc.Program.Functions[doc.Active] = doc.Graph with { MappingInput = new(type + " mapping", type) });
        Pick(MappingExpansion.Port, Member.Input);
    }

    private void MappingInputDetails()
    {
        var current = MappingExpansion.InputOf(doc.Graph)!;
        TitleLine(current.Name, "Compile-time mapping input");
        var name = Field("Name", current.Name);
        Heading(Inspector, "Mapping type");
        var type = Pick(MappingType.All(doc.Program).Keys, current.Type);
        type.SelectionChanged += (_, _) => { pending = true; UpdateTitle(); };
        Inspector.Children.Add(type);
        Explain("This room mapping supplies typed actions and targets. Expand Mapping automatically creates the corresponding signal arrays.");
        Form(() =>
        {
            if (string.IsNullOrWhiteSpace(name.Text) || type.SelectedItem is not string selectedType)
                throw new InvalidDataException("Choose a name and mapping type.");
            var graph = doc.Graph;
            if (MappingExpansion.Find(graph, false) is { } expand && expand.Expansion.Type != selectedType)
                graph = MappingExpansion.AutoConfigure(doc.Program, graph, expand.Key, selectedType);
            doc.Program.Functions[doc.Active] = graph with { MappingInput = new(name.Text.Trim(), selectedType) };
        }, "Remove mapping input", () => Edit(() => doc.RemoveMappingInput(), true));
    }

    private void WireMapping(PagePort? source, PagePort target)
    {
        var call = Scene!.Blocks[target.Block].Call;
        if (call == null || !MappingExpansion.IsPort(target.Address) || MappingExpansion.Find(call.Definition) is not { } expand)
            throw new InvalidDataException("Connect a room mapping to a function's matching mapping input.");
        if (source != null)
        {
            var asset = Scene.Blocks[source.Block].Asset;
            if (asset is not { Kind: RoomAsset.Mapping } || asset.FindRoom(doc.Program)?.Mappings?.SingleOrDefault(m => m.Id == asset.Item)?.Type != expand.Expansion.Type)
                throw new InvalidDataException($"Choose a {expand.Expansion.Type} room mapping.");
        }
        ChangePage(d =>
        {
            if (source == null) d.MappingBindings?.Remove(call.Id);
            else (d.MappingBindings ??= [])[call.Id] = source.Address.Split(".out.")[0];
            doc.ForgetPageConnectors(Scene.Wires.Where(w => w.To == target.Path).Select(Scene.ConnectorKey));
        });
        ShowBlueprint(nativePage!, target.Block, false);
    }

    private void MappingExpansionDetails(string key, Node node)
    {
        TitleLine("Expand Mapping", "Compile time");
        Explain("Assign existing function inputs to each mapping action and outputs to target slots. Routes become ordinary wires during compilation.");
        var types = MappingType.All(doc.Program);
        var type = new ComboBox { ItemsSource = types.Keys, SelectedItem = node.Expansion?.Type ?? types.Keys.First(), Margin = new(0, 6, 0, 6) };
        type.SetResourceReference(StyleProperty, "HousePicker");
        Heading(Inspector, "Mapping type");
        Inspector.Children.Add(type);
        Btn(Inspector, "Generate pins from mapping type", () =>
        {
            var selectedType = (string)type.SelectedItem;
            pending = false;
            Edit(() => doc.Program.Functions[doc.Active] = MappingExpansion.AutoConfigure(doc.Program, doc.Graph, key, selectedType), true);
        }, Mint);
        var routePanel = new StackPanel();
        Inspector.Children.Add(routePanel);
        var routes = new Dictionary<string, TextBox>();
        TextBox Route(Panel panel, string label, string value)
        {
            panel.Children.Add(Text(label, "B6C2D3", 12));
            var input = new TextBox { Text = value, MinHeight = 32, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 6) };
            input.TextChanged += (_, _) => { pending = true; UpdateTitle(); };
            panel.Children.Add(input);
            return input;
        }
        void RefreshActions()
        {
            routePanel.Children.Clear();
            routes.Clear();
            foreach (var (action, addressed) in types[(string)type.SelectedItem].Actions)
                routes.Add(action, Route(routePanel, action + (addressed ? " · input pins by slot" : " · shared input pin"),
                    string.Join(", ", node.Expansion?.Sources.GetValueOrDefault(action) ?? [])));
        }
        type.SelectionChanged += (_, _) => { RefreshActions(); pending = true; UpdateTitle(); };
        RefreshActions();
        var targets = Route(Inspector, "Target output pins by slot", string.Join(", ", node.Expansion?.Targets ?? []));
        var sourceCount = Route(Inspector, "Input count parameter · optional", node.Expansion?.SourceCount ?? "");
        var targetCount = Route(Inspector, "Output count parameter · optional", node.Expansion?.TargetCount ?? "");
        Explain("Separate pin names with commas. Add the pins in the function interface first.");
        Explain("Inputs · " + string.Join(", ", doc.Graph.Inputs.Keys));
        Explain("Outputs · " + string.Join(", ", doc.Graph.Outputs.Keys));
        string[] Split(string text) => text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Form(() =>
        {
            string selectedType = (string)type.SelectedItem;
            if (node.Expansion?.Type != selectedType)
            {
                doc.Program.Functions[doc.Active] = MappingExpansion.AutoConfigure(doc.Program, doc.Graph, key, selectedType);
                return;
            }
            var expansion = new MappingExpansion(selectedType,
                routes.Where(p => !string.IsNullOrWhiteSpace(p.Value.Text)).ToDictionary(p => p.Key, p => Split(p.Value.Text)), Split(targets.Text))
            { SourceCount = string.IsNullOrWhiteSpace(sourceCount.Text) ? null : sourceCount.Text.Trim(),
                TargetCount = string.IsNullOrWhiteSpace(targetCount.Text) ? null : targetCount.Text.Trim() };
            doc.Program.Functions[doc.Active] = MappingExpansion.Embed(doc.Program, doc.Graph, key, expansion);
        }, "Remove block");
    }

    private RoomMapping? EditRoomMapping(StudioPage room, RoomMapping? existing)
    {
        Flush();
        var types = MappingType.All(doc.Program);
        var custom = new Dictionary<string, MappingType>(doc.Program.MappingTypes ?? []);
        var dialog = new StudioDialog(this, "Room mapping · " + room.Name,
            "Choose a mapping type, assign room targets, and associate individual contacts with actions.", 1030, 780);
        var container = new DockPanel();
        var header = new StackPanel();
        DockPanel.SetDock(header, Dock.Top);
        container.Children.Add(header);
        header.Children.Add(Text("Mapping name", "B7C7DA", 12));
        var name = new TextBox { Text = existing?.Name ?? BlueprintDocument.Unique("Lighting mapping", (room.Mappings ?? []).Select(m => m.Name)) };
        header.Children.Add(name);
        header.Children.Add(Text("Mapping type", "B7C7DA", 12));
        var typeBar = new DockPanel();
        header.Children.Add(typeBar);
        var type = Pick(types.Keys, existing?.Type ?? MappingType.Lighting);
        // Use the room's mapping collection as the single source of names and membership.
        var targets = (existing?.Targets ?? []).ToList();
        var rows = (existing?.Rows ?? []).ToList();
        int capacity = existing?.Slots ?? 0;
        var body = new StackPanel();
        container.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        dialog.Body.Child = container;
        RoomMapping? saved = null;

        MappingType Schema() => types[(string)type.SelectedItem];
        string EndpointName(MappingEndpoint endpoint, bool source) => (source ? RoomMapping.Sources(room, Schema()) : RoomMapping.TargetChoices(room, Schema()))
            .FirstOrDefault(p => p.Endpoint == endpoint).Name ?? "Missing asset";
        void Refresh()
        {
            body.Children.Clear();
            var schema = Schema();
            body.Children.Add(Text("TARGETS", Mint, 13));
            foreach (var target in targets.OrderBy(t => t.Slot))
            {
                var line = new DockPanel { Margin = new(0, 3, 0, 3) };
                var remove = new StackPanel();
                DockPanel.SetDock(remove, Dock.Right);
                line.Children.Add(remove);
                dialog.ActionButton(remove, "Remove", () => { targets.Remove(target); rows.RemoveAll(r => r.Slot == target.Slot); Refresh(); });
                line.Children.Add(Text($"Slot {target.Slot}   ·   {EndpointName(target.Endpoint, false)}"));
                body.Children.Add(line);
            }
            var available = RoomMapping.TargetChoices(room, schema).Where(p => targets.All(t => t.Endpoint != p.Endpoint)).ToArray();
            var addTarget = new DockPanel();
            var addTargetButton = new StackPanel();
            DockPanel.SetDock(addTargetButton, Dock.Right);
            addTarget.Children.Add(addTargetButton);
            var targetPicker = EndpointPicker(available, available.FirstOrDefault().Endpoint);
            dialog.ActionButton(addTargetButton, "+ Target", () =>
            {
                if (targetPicker.SelectedValue is not MappingEndpoint endpoint) throw new InvalidDataException("Choose a target asset.");
                int slot = Enumerable.Range(1, targets.Count + 1).First(n => targets.All(t => t.Slot != n));
                capacity = Math.Max(capacity, slot);
                targets.Add(new(slot, endpoint));
                Refresh();
            }).IsEnabled = available.Length > 0;
            addTarget.Children.Add(targetPicker);
            body.Children.Add(addTarget);
            body.Children.Add(Text("CONTACT / ACTION / TARGET", Mint, 13));
            var sourceChoices = RoomMapping.Sources(room, schema).ToArray();
            var targetSlots = targets.OrderBy(t => t.Slot).ToDictionary(t => t.Slot, t => EndpointName(t.Endpoint, false));
            for (int i = 0; i < rows.Count; i++)
            {
                int index = i;
                var row = rows[i];
                var line = new Grid { Margin = new(0, 4, 0, 4) };
                line.ColumnDefinitions.Add(new() { Width = new(2, GridUnitType.Star) });
                line.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
                line.ColumnDefinitions.Add(new() { Width = new(2, GridUnitType.Star) });
                line.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                void Add(UIElement element, int col) { Grid.SetColumn(element, col); line.Children.Add(element); }
                var from = EndpointPicker(sourceChoices, row.Source);
                var action = Pick(schema.Actions.Keys, row.Action);
                var target = new ComboBox { ItemsSource = targetSlots, DisplayMemberPath = "Value", SelectedValuePath = "Key", SelectedValue = row.Slot, Margin = new(3, 0, 3, 0), IsEnabled = schema.Actions.GetValueOrDefault(row.Action) };
                target.SetResourceReference(StyleProperty, "HousePicker");
                from.SelectionChanged += (_, _) => { if (from.SelectedValue is MappingEndpoint endpoint) rows[index] = rows[index] with { Source = endpoint }; };
                action.SelectionChanged += (_, _) =>
                {
                    if (action.SelectedItem is not string selected) return;
                    bool addressed = schema.Actions[selected];
                    rows[index] = rows[index] with { Action = selected, Slot = addressed ? rows[index].Slot ?? targets.FirstOrDefault()?.Slot : null };
                    target.IsEnabled = addressed;
                    target.SelectedValue = rows[index].Slot;
                };
                target.SelectionChanged += (_, _) => { if (target.SelectedValue is int slot && target.IsEnabled) rows[index] = rows[index] with { Slot = slot }; };
                var remove = new StackPanel();
                dialog.ActionButton(remove, "×", () => { rows.RemoveAt(index); Refresh(); });
                Add(from, 0); Add(action, 1); Add(target, 2); Add(remove, 3);
                body.Children.Add(line);
            }
            dialog.ActionButton(body, "+ Assignment", () =>
            {
                var selected = sourceChoices.FirstOrDefault().Endpoint ?? throw new InvalidDataException("Add a compatible source asset in Room layout.");
                var action = schema.Actions.FirstOrDefault(p => !p.Value || targets.Count > 0);
                if (action.Key == null) throw new InvalidDataException("Add a target first.");
                rows.Add(new(selected, action.Key, action.Value ? targets[0].Slot : null));
                Refresh();
            });
        }
        var controls = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(controls, Dock.Right);
        typeBar.Children.Add(controls);
        dialog.ActionButton(controls, "+ Mapping type…", () =>
        {
            if (targets.Count > 0 || rows.Count > 0) throw new InvalidDataException("Remove the existing entries before changing to a new type.");
            if (DefineMappingType(types) is not { } definition) return;
            types.Add(definition.Name, definition.Type);
            custom.Add(definition.Name, definition.Type);
            type.ItemsSource = types.Keys.ToArray();
            type.SelectedItem = definition.Name;
        });
        dialog.ActionButton(controls, "Edit type…", () =>
        {
            string key = (string)type.SelectedItem;
            if (DefineMappingType(types, key) is not { } definition) return;
            types[key] = definition.Type;
            custom[key] = definition.Type;
            Refresh();
        });
        typeBar.Children.Add(type);
        type.SelectionChanged += (_, _) =>
        {
            if (type.SelectedItem is not string) return;
            Refresh();
        };
        Refresh();
        dialog.ActionButton(dialog.Actions, "Apply", () =>
        {
            var mapping = new RoomMapping(existing?.Id ?? Guid.NewGuid().ToString("N"), name.Text.Trim(), (string)type.SelectedItem,
                targets.ToArray(), rows.ToArray()) { Capacity = capacity };
            if ((room.Mappings ?? []).Any(m => m.Id != mapping.Id && m.Name.Equals(mapping.Name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Choose a unique room mapping name.");
            mapping.Validate(room, Schema());
            ChangePages(() =>
            {
                doc.SetMappingTypes(custom);
                SetRoomView(room with { Mappings = [.. (room.Mappings ?? []).Where(m => m.Id != mapping.Id), mapping] });
                foreach (var mappedRoom in doc.Program.StudioPages ?? [])
                    foreach (var entry in mappedRoom.Mappings ?? []) entry.Validate(mappedRoom, MappingType.Get(doc.Program, entry.Type));
                foreach (var function in doc.Program.Functions.Values)
                    if (MappingExpansion.Find(function, false) is { } expansion)
                        expansion.Expansion.Validate(function, MappingType.Get(doc.Program, expansion.Expansion.Type));
            });
            saved = mapping;
            dialog.Close();
            ShowBlueprint(nativePage!, NativeSurface.Selected, false);
        }, true);
        dialog.ShowDialog();
        return saved;
    }

    private ComboBox Pick(IEnumerable<string> values, string? selected)
    {
        var pick = new ComboBox { ItemsSource = values.ToArray(), SelectedItem = selected, Margin = new(3, 0, 3, 0) };
        pick.SetResourceReference(StyleProperty, "HousePicker");
        return pick;
    }

    private ComboBox EndpointPicker(IEnumerable<(MappingEndpoint Endpoint, string Name)> values, MappingEndpoint? selected)
    {
        var options = values.ToDictionary(p => p.Endpoint, p => p.Name);
        if (selected != null && !options.ContainsKey(selected)) options.Add(selected, "Missing asset");
        var pick = new ComboBox { ItemsSource = options, DisplayMemberPath = "Value", SelectedValuePath = "Key", SelectedValue = selected, Margin = new(3, 0, 3, 0) };
        pick.SetResourceReference(StyleProperty, "HousePicker");
        return pick;
    }

    private (string Name, MappingType Type)? DefineMappingType(Dictionary<string, MappingType> existing, string? edit = null)
    {
        var dialog = new StudioDialog(this, "Mapping type", "Define the asset types and named actions supported by a function.", 650, 540);
        var panel = new StackPanel();
        TextBox FieldBox(string label, string initial)
        {
            panel.Children.Add(Text(label, "B7C7DA", 12));
            var box = new TextBox { Text = initial, Margin = new(0, 0, 0, 9) };
            panel.Children.Add(box);
            return box;
        }
        var current = edit == null ? null : existing[edit];
        var name = FieldBox("Type name", edit ?? "");
        name.IsReadOnly = edit != null;
        panel.Children.Add(Text("Source asset types", Mint, 13));
        CheckBox[] Checks(string[] options)
        {
            var row = new WrapPanel();
            var boxes = options.Select(o => new CheckBox { Content = o, Margin = new(0, 3, 12, 3) }).ToArray();
            foreach (var box in boxes) row.Children.Add(box);
            panel.Children.Add(row);
            return boxes;
        }
        var sources = Checks(["Buttons", "Motion", "Temperature", "Windows"]);
        panel.Children.Add(Text("Target asset types", Mint, 13));
        var targets = Checks(["Lights", RoomMapping.LightGroupKind, "Heat", "Audio", RoomAsset.Shade]);
        foreach (var box in sources) box.IsChecked = current?.SourceKinds.Contains((string)box.Content) == true;
        foreach (var box in targets) box.IsChecked = current?.TargetKinds.Contains((string)box.Content) == true;
        var addressed = FieldBox("Target actions · comma-separated", current == null ? "Toggle" : string.Join(", ", current.Actions.Where(a => a.Value).Select(a => a.Key)));
        var shared = FieldBox("Shared actions · comma-separated", current == null ? "" : string.Join(", ", current.Actions.Where(a => !a.Value).Select(a => a.Key)));
        dialog.Body.Child = new ScrollViewer { Content = panel };
        (string Name, MappingType Type)? result = null;
        dialog.ActionButton(dialog.Actions, edit == null ? "Create" : "Apply", () =>
        {
            string key = name.Text.Trim();
            string[] Selected(CheckBox[] boxes) => boxes.Where(b => b.IsChecked == true).Select(b => (string)b.Content).ToArray();
            string[] Split(string value) => value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var actions = Split(addressed.Text).Select(a => (a, true)).Concat(Split(shared.Text).Select(a => (a, false))).ToDictionary(p => p.a, p => p.Item2);
            if (key.Length == 0 || edit == null && existing.ContainsKey(key) || Selected(sources).Length == 0 || actions.Count == 0 ||
                actions.ContainsValue(true) && Selected(targets).Length == 0)
                throw new InvalidDataException("Choose a unique type name, source types, target types and actions.");
            result = (key, new(Selected(sources), Selected(targets), actions));
            dialog.Close();
        }, true);
        dialog.ShowDialog();
        return result;
    }
}
