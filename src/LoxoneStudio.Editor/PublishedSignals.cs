using System.IO;
using System.Windows;
using System.Windows.Controls;
using LoxoneStudio.Core;
using LoxoneStudio.Loxone;
using static LoxoneStudio.Editor.Palette;
using static LoxoneStudio.Editor.StudioDialog;

namespace LoxoneStudio.Editor;

public partial class MainWindow
{
    private PageProjection SignalProjection() => projection != null && projected == (original, doc, doc.Revision)
        ? projection : PageCompiler.Build(original!, doc.Program);

    private NativeProject SignalProject() => SignalProjection().Build.Project;

    private ComboBox SignalPicker(SignalKind type, string? selected, string emptyCaption)
    {
        var choices = new Dictionary<string, string> { [""] = emptyCaption };
        foreach (var (id, signal) in (doc.Program.PublishedSignals ?? []).Where(p => p.Value.AvailableInBlueprint && p.Value.Type == type)
                     .OrderBy(p => p.Value.Path)) choices[id] = signal.Path;
        if (selected != null && !choices.ContainsKey(selected)) choices[selected] = "Missing publication · " + selected;
        var pick = new ComboBox { ItemsSource = choices, DisplayMemberPath = "Value", SelectedValuePath = "Key", SelectedValue = selected ?? "" };
        pick.SetResourceReference(StyleProperty, "HousePicker");
        return pick;
    }

    private Func<Dictionary<string, string>?> PublishedOverrideFields(Subgraph definition, Dictionary<string, string>? overrides)
    {
        var fields = new Dictionary<string, ComboBox>();
        if (definition.PublishedInputs is not { Count: > 0 } bindings) return () => null;
        Heading(Inspector, "Published signals");
        Explain("Use the function's default, choose another publication, or expose an individual input. An existing wire takes priority.");
        foreach (var (name, publication) in bindings)
        {
            Explain(name);
            string defaultName = doc.Program.PublishedSignals?.GetValueOrDefault(publication)?.Path ?? publication;
            var pick = SignalPicker(definition.Inputs[name], overrides?.GetValueOrDefault(name), "Individual input");
            var choices = new Dictionary<string, string>((Dictionary<string, string>)pick.ItemsSource);
            choices = new Dictionary<string, string> { ["@default"] = "Default · " + defaultName }.Concat(choices).ToDictionary();
            pick.ItemsSource = choices;
            pick.SelectedValue = overrides?.GetValueOrDefault(name) ?? "@default";
            pick.Tag = "published-override:" + name;
            pick.SelectionChanged += (_, _) => { pending = true; UpdateTitle(); };
            Inspector.Children.Add(pick);
            fields.Add(name, pick);
        }
        return () =>
        {
            var values = fields.Where(p => p.Value.SelectedValue is string value && value != "@default")
                .ToDictionary(p => p.Key, p => (string)p.Value.SelectedValue);
            return values.Count == 0 ? null : values;
        };
    }

    private void PublishOutput(string path)
    {
        Flush();
        if (Scene?.Ports.GetValueOrDefault(path) is not { Output: true } port) return;
        if (port.Members is { Length: 1 }) port = port.Members[0];
        if (port.Pins.Length == 0)
            throw new InvalidDataException($"Connect {port.Name} inside the function before publishing it.");
        if (port.Pins.Length != 1 || Scene.Project.PublishedType(port.Pins[0]) == null)
            throw new InvalidDataException("Publish a single Boolean or Number output. Use Individual pins to expand a group.");
        if (port.Publication != null)
        {
            EditPublished(port.PublicationId!);
            return;
        }
        var call = Scene.Blocks[port.Block].Call;
        if (call != null && !port.Address.StartsWith(call.Id + ".out.", StringComparison.Ordinal))
            throw new InvalidDataException("Expose this signal as an output in the shared function first.");
        EditPublished(port.Pins[0], call?.Id, call == null ? null : port.Address[(call.Id.Length + 5)..]);
    }

    private void PublishedLinks(PageBlock block)
    {
        var file = Scene!.Project;
        var published = block.Ports.Where(p => p.Publication != null).ToArray();
        if (published.Length > 0) Heading(Inspector, "Published outputs");
        foreach (var port in published)
        {
            string pin = port.Pins.Single();
            var connector = file.Index.Connectors[pin];
            var source = file.Index.Objects[connector.ObjectId];
            var signal = port.Publication!;
            Explain((signal.Output == null ? "" : signal.Output + "  →  ") + signal.Path);
            Explain($"Source   ·   {source.Title} · {source.Type}.{connector.Key}\n{signal.Type}   ·   {(signal.AvailableInBlueprint ? "Published" : "Disabled")}");
            var edit = Btn(Inspector, "Edit publication…", () => EditPublished(port.PublicationId!), Mint, "23313F", tip: signal.Path);
            edit.Tag = "published:" + port.PublicationId;
        }
        if (block.Call is { } call)
        {
            var outputs = block.Ports.Where(p => p.Output && p.Publication == null &&
                p.Address.StartsWith(call.Id + ".out.", StringComparison.Ordinal)).ToArray();
            if (outputs.Length > 0 && published.Length == 0) Heading(Inspector, "Published outputs");
            foreach (var port in outputs)
            {
                string output = port.Address[(call.Id.Length + 5)..];
                if (port.Pins.Length == 1 && file.PublishedType(port.Pins[0]) != null)
                {
                    var button = Btn(Inspector, $"Publish {port.Name}…",
                        () => EditPublished(port.Pins[0], call.Id, output), Mint,
                        "23313F", tip: "Publish this function instance's output throughout the house.");
                    button.Tag = "publish:" + output;
                }
                else
                {
                    string status = port.Pins.Length == 0 ? "Connect inside the function to publish." :
                        "Publish a single Boolean or Number output.";
                    var text = Text($"{port.Name}  ·  {status}", Gray, 12);
                    text.Tag = "unpublished:" + output;
                    Inspector.Children.Add(text);
                }
            }
            return;
        }
        var ids = block.Call?.Blocks.Values.AsEnumerable() ?? [block.Id];
        foreach (var id in ids)
        {
            if (file.Index.Objects[id].Type != "Memory") continue;
            var pin = new[] { "Q", "AQ" }.Select(k => file.Hardware.Port(id, k)?.Id)
                .FirstOrDefault(p => p != null && file.PublishedType(p) != null);
            if (pin == null) continue;
            if (doc.Program.PublishedSignals?.Any(p => p.Value.ConnectorId(p.Key) == pin) == true) continue;
            Btn(Inspector, "Publish memory…", () => EditPublished(pin), Mint, "23313F",
                tip: file.Index.Objects[id].Title + "\nPublish this Memory output.");
        }
    }

    private void RevealPublished(string pin)
    {
        var signal = doc.Program.PublishedSignals![pin];
        var entry = entries.FirstOrDefault(e => e.Id == signal.Page);
        if (entry == null)
        {
            var file = SignalProject();
            var source = file.Index.Connectors[signal.ConnectorId(pin)];
            var reference = file.Index.Objects.Values.FirstOrDefault(o => o.Type == "InputRef" &&
                o.ReferenceId == source.ObjectId && o.PageId != null && original!.Index.Objects.ContainsKey(o.Id) &&
                entries.Any(e => e.Id == o.PageId));
            if (reference == null)
            {
                Say("This signal is a house constant. Its source is in the Config Constants folder.", Mint);
                return;
            }
            // A global constant has no editable Config page of its own.
            // Reveal an existing reference in the read-only original page.
            ShowNative(entries.First(e => e.Id == reference.PageId));
            Inspect(reference.Id);
            NativeSurface.Reveal(reference.Id);
            return;
        }
        OpenPage(entry);
        if (Scene != null && Scene.Project.Index.Connectors.TryGetValue(signal.ConnectorId(pin), out var port) &&
            Scene.Owners.TryGetValue(port.ObjectId, out var owner))
        {
            InspectPage(owner);
            NativeSurface.Reveal(owner);
        }
    }

    private void EditPublished(string pin, string? call = null, string? output = null)
    {
        Flush();
        PublishedEditor(pin, call, output).ShowDialog();
    }

    internal StudioDialog PublishedEditor(string pin, string? call = null, string? output = null)
    {
        var current = SignalProjection();
        var project = current.Build.Project;
        var signals = new Dictionary<string, PublishedSignal>(doc.Program.PublishedSignals ?? []);
        string publicationId = pin;
        if (call != null && output != null)
        {
            string sourcePage = project.Index.Objects[project.Index.Connectors[pin].ObjectId].PageId!;
            var existing = signals.FirstOrDefault(p => p.Value.Page == sourcePage &&
                p.Value.Call == call && p.Value.Output == output);
            publicationId = existing.Key ?? (signals.ContainsKey(pin) ? Guid.NewGuid().ToString("N") : pin);
        }
        bool exists = signals.TryGetValue(publicationId, out var signal);
        string sourceId = exists ? signal!.ConnectorId(publicationId) : pin;
        var type = project.PublishedType(sourceId) ?? throw new InvalidDataException("Choose a Boolean or Number signal.");
        var connector = project.Index.Connectors[sourceId];
        var source = project.Index.Objects[connector.ObjectId];
        string page = project.PublishedContext(sourceId) ?? throw new InvalidDataException("This signal has no native source location.");
        if (!exists && source.Type == "Memory")
            signal = project.MemorySignals(page, "House").GetValueOrDefault(sourceId);
        string? selectedCall = call ?? signal?.Call;
        string? selectedOutput = output ?? signal?.Output;
        var dialog = new StudioDialog(this, exists ? "Published signal" : "Publish signal",
            $"{project.Index.Objects[page].Title}   /   {(selectedOutput == null ? "" : selectedOutput + " → ")}{source.Title} · {connector.Key}   /   {type}", 630, 710);
        var fields = new StackPanel();
        dialog.Body.Child = Scroll(fields);
        ComboBox? outputPicker = null;
        Dictionary<string, string> outputSources = [];
        if (selectedCall != null && selectedOutput != null &&
            current.Calls.GetValueOrDefault(page)?.SingleOrDefault(c => c.Id == selectedCall) is { } instance)
        {
            foreach (var (candidateOutput, connectors) in instance.Outputs)
            {
                if (instance.Graph.InactiveOutputs.Contains(candidateOutput) || connectors.Count != 1 ||
                    project.PublishedType(connectors[0]) != type ||
                    signals.Any(p => p.Key != publicationId && p.Value.Page == page &&
                        p.Value.Call == selectedCall && p.Value.Output == candidateOutput)) continue;
                outputSources.Add(candidateOutput, connectors[0]);
            }
            fields.Children.Add(Text("Function output", "C7D6E8", 13));
            outputPicker = new ComboBox
            {
                ItemsSource = outputSources.Keys.ToArray(), SelectedItem = selectedOutput,
                Tag = "published-output", Margin = new(0, 0, 0, 10),
                ToolTip = "Connected outputs of the same signal type that are available for this publication."
            };
            outputPicker.SetResourceReference(FrameworkElement.StyleProperty, "HousePicker");
            fields.Children.Add(outputPicker);
            fields.Children.Add(Text("Changing the output keeps this publication's name and room bindings. Connect any missing outputs inside the function.", Gray, 12));
        }
        TextBox Entry(string title, string initial)
        {
            fields.Children.Add(Text(title, "C7D6E8", 13));
            var box = new TextBox { Text = initial, Tag = title, Margin = new(0, 0, 0, 10) };
            fields.Children.Add(box);
            return box;
        }
        string defaultName = signal?.Name ?? (source.Title.Length > 0 ? source.Title + " · " : "") + connector.Key;
        if (!exists && signals.Values.Any(s => s.Name == defaultName))
            defaultName = BlueprintDocument.Unique(defaultName + (selectedOutput == null ? "" : " · " + selectedOutput),
                signals.Values.Select(s => s.Name));
        var name = Entry("Name", defaultName);
        var group = Entry("Namespace", signal?.Namespace ?? "House");
        var room = Entry("Room · optional", signal?.Room ?? CurrentRoom?.Name ?? "");
        var description = Entry("Description · optional", signal?.Description ?? "");
        fields.Children.Add(Text("Published signals are reusable Blueprint inputs. App presentation is configured in the native block settings.", Gray, 12));
        if (exists && signal?.AvailableInBlueprint == false)
            fields.Children.Add(Text("This legacy publication is disabled. Apply to enable it for Blueprint logic.", Gray, 12));
        void SaveSignal(bool remove)
        {
            if (remove) signals.Remove(publicationId);
            else
            {
                string? chosenOutput = outputPicker == null ? selectedOutput : outputPicker.SelectedItem as string;
                string chosenSource = sourceId;
                if (outputPicker != null && (chosenOutput == null || !outputSources.TryGetValue(chosenOutput, out chosenSource!)))
                    throw new InvalidDataException("Choose a connected function output.");
                signals[publicationId] = new(name.Text.Trim(), group.Text.Trim(), room.Text.Trim(), page, type)
                {
                    Description = description.Text.Trim() is { Length: > 0 } text ? text : null,
                    Call = selectedCall, Output = chosenOutput,
                    Source = chosenSource == publicationId ? null : chosenSource
                };
            }
            ChangePages(() => doc.SetPublished(signals));
            dialog.Close();
            if (nativePage != null && NativeSurface.PageEditable) ShowBlueprint(nativePage, NativeSurface.Selected, false);
            else RefreshExplorer();
            UpdateTitle();
        }
        if (exists) dialog.ActionButton(dialog.Actions, "Unpublish", () => SaveSignal(true)).ToolTip =
            "Unlink all room bindings and page references first. The original source stays in Config.";
        dialog.ActionButton(dialog.Actions, exists ? "Apply" : "Publish", () => SaveSignal(false), true);
        return dialog;
    }

    internal StudioDialog PublishedDialog()
    {
        var dialog = new StudioDialog(this, "Published signals",
            "Right-click a function instance’s output or a native output to publish it. Bind it in Room layout or another Blueprint.", 930, 740);
        var search = new TextBox { Margin = new(0, 4, 0, 12) };
        dialog.Header.Children.Add(Text("Search by namespace, room, signal, source or PG", Mint, 13));
        dialog.Header.Children.Add(search);
        var rows = new StackPanel();
        var scroll = Scroll(rows);
        dialog.Body.Child = scroll;
        void List()
        {
            rows.Children.Clear();
            var file = SignalProject();
            var index = file.Index;
            string? section = null;
            int count = 0;
            foreach (var (pin, signal) in (doc.Program.PublishedSignals ?? []).OrderBy(p => p.Value.Path))
            {
                var connector = index.Connectors[signal.ConnectorId(pin)];
                var block = index.Objects[connector.ObjectId];
                string detail = $"{(signal.AvailableInBlueprint ? "Published" : "Disabled")}   ·   {signal.Type}   ·   {index.Objects[signal.Page].Title}   /   {block.Title} · {connector.Key}";
                if (signal.Description != null) detail += "   ·   " + signal.Description;
                if (!(signal.Path + " " + detail).Contains(search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase)) continue;
                if (section != signal.Namespace)
                {
                    section = signal.Namespace;
                    rows.Children.Add(Text(section == "" ? "House" : section, Mint, 16));
                }
                var row = new DockPanel { Background = Ink(count++ % 2 == 0 ? "1B2430" : "212C39"), Margin = new(0, 1, 7, 0) };
                rows.Children.Add(row);
                var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 7, 8, 7) };
                DockPanel.SetDock(actions, Dock.Right);
                row.Children.Add(actions);
                dialog.ActionButton(actions, "Source →", () => { dialog.Close(); RevealPublished(pin); });
                dialog.ActionButton(actions, "Edit", () =>
                {
                    var editor = PublishedEditor(pin);
                    editor.Owner = dialog;
                    editor.ShowDialog();
                    List();
                });
                var info = new StackPanel { Margin = new(12, 4, 0, 4) };
                info.Children.Add(Text((signal.Room.Length > 0 ? signal.Room + "   /   " : "") + signal.Name));
                info.Children.Add(Text(detail, Gray, 12));
                row.Children.Add(info);
            }
            if (count == 0) rows.Children.Add(Text("No matching signals. Publish an output pin or select a Memory in Details.", Gray));
            dialog.Status.Text = $"{count} signals   ·   Renaming keeps existing wires.";
        }
        search.TextChanged += (_, _) => { List(); scroll.ScrollToTop(); };
        List();
        return dialog;
    }

    private void PublishedMenu(NodePosition position, bool onPage = true)
    {
        var signals = (doc.Program.PublishedSignals ?? []).Where(p => p.Value.AvailableInBlueprint).ToDictionary();
        void Result(string key, PublishedSignal signal, bool searchOnly)
        {
            var button = Btn(LibraryList, "", () =>
            {
                HideLibrary();
                if (!onPage)
                {
                    string? input = null;
                    Edit(() => input = doc.AddPublishedInput(key));
                    Pick(input, Member.Input);
                    return;
                }
                if (!NativeSurface.PageEditable) return;
                if (NodeSource.SelectedItem is ExplorerPage { Id: { } source }) ActivateSource(source, SectionId);
                PlaceAsset(new("", key, RoomAsset.Published), position);
            }, tip: signal.Path + "\n" + signal.Description);
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            var row = new StackPanel();
            row.Children.Add(Label("↗ " + signal.Name, Mint));
            row.Children.Add(Label(string.Join("   ·   ", new[] { signal.Namespace, signal.Room, signal.Type.ToString() }
                .Where(s => s.Length > 0)), Gray, 11));
            button.Content = row;
            button.Tag = "Published signal " + signal.Path + " " + signal.Description + " " + signal.Type;
            if (searchOnly) button.Uid = "published-search-result";
        }
        var menu = Btn(LibraryList, $"Published signals  ·  {signals.Count}   →", () =>
        {
            LibraryList.Children.Clear();
            NodeSearch.Text = "";
            Btn(LibraryList, "Manage published signals…", () => { HideLibrary(); PublishedDialog().ShowDialog(); }, Mint)
                .Tag = "published signals manage";
            foreach (var group in signals.OrderBy(p => p.Value.Path).GroupBy(p => p.Value.Namespace))
            {
                Heading(LibraryList, group.Key == "" ? "House" : group.Key);
                foreach (var (key, signal) in group) Result(key, signal, false);
            }
            NodeScroll.ScrollToTop();
            NodeSearch.Focus();
        }, Mint);
        menu.Tag = "published signals house EZS PG";
        Heading(LibraryList, "Published signals");
        foreach (var (key, signal) in signals.OrderBy(p => p.Value.Path)) Result(key, signal, true);
    }
}
