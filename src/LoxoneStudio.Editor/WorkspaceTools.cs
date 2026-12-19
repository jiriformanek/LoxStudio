using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using LoxoneStudio.Loxone;
using static LoxoneStudio.Editor.Palette;
using static LoxoneStudio.Editor.StudioDialog;

namespace LoxoneStudio.Editor;

public partial class MainWindow
{
    private Subgraph? copied;
    private BlueprintDocument? lastTested;
    private long revision = -1;
    private CancellationTokenSource? scheduled;
    private string testSummary = "";

    private void FilterLibrary()
    {
        string query = NodeSearch.Text.Trim();
        FrameworkElement? heading = null;
        foreach (FrameworkElement row in LibraryList.Children)
        {
            if (row is not Button) { heading = row; heading.Visibility = Visibility.Collapsed; continue; }
            bool match = row.Tag is string name && name.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                (query.Length > 0 || row.Uid != "published-search-result");
            row.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
            if (heading != null && match) heading.Visibility = Visibility.Visible;
        }
        NodeScroll.ScrollToTop();
    }

    private string[] SelectedBlocks() => Surface.Selection.Count > 0 ? Surface.Selection.ToArray() :
        selected != null && member == null && doc.Graph.Nodes.ContainsKey(selected) ? [selected] : [];

    private void CopySelection()
    {
        Flush();
        copied = GraphEdits.Copy(doc.Graph, SelectedBlocks(), Surface.Positions);
        Say($"Copied {copied.Nodes.Count} blocks with internal wiring. Ctrl+V pastes at the view center.", Mint);
    }

    private void PasteSelection()
    {
        if (copied == null) throw new InvalidDataException("Copy blocks first.");
        Flush();
        var before = doc.Graph.Nodes.Keys.ToHashSet();
        Edit(() => doc.Program.Functions[doc.Active] = GraphEdits.Paste(doc.Graph, copied, Surface.Center), true);
        Surface.Selection.Clear();
        Surface.Selection.UnionWith(doc.Graph.Nodes.Keys.Except(before));
        Surface.InvalidateVisual();
        Say("Pasted blocks. Review variable names, parameters and imported block selectors.", Mint);
    }

    private void ArrangeGraph()
    {
        Flush();
        var positions = Surface.AutoPositions();
        bool current = projected == (original, doc, doc.Revision);
        Edit(() => doc.Program.Functions[doc.Active] = doc.Graph with { Layout = positions }, true);
        if (current) projected = (original, doc, doc.Revision);
        Surface.Fit();
    }

    private void InsertReroute()
    {
        Flush();
        string target = Surface.SelectedTarget ?? throw new InvalidDataException("Select a wire first.");
        if (RoomAsset.IsWindow(target)) throw new InvalidDataException("Use a connector on a window reference wire. Reroute blocks carry signals.");
        if (target.Contains(".$ref:", StringComparison.Ordinal))
            throw new InvalidDataException("Split this port into raw pins before inserting a reroute.");
        var position = Surface.WireCenter(target);
        Edit(() => doc.Program.Functions[doc.Active] = GraphEdits.Reroute(doc.Program, doc.Active, target, position), true);
    }

    private void GroupSelection()
    {
        var ids = SelectedBlocks();
        var dialog = new StudioDialog(this, "Comments and groups",
            "Ctrl-click blocks to select them. Click a group heading on the canvas to select its members.", 600, 440);
        var input = new TextBox { Margin = new(0, 8, 0, 0) };
        dialog.Header.Children.Add(input);
        var list = new StackPanel();
        dialog.Body.Child = Scroll(list);
        foreach (var (note, members) in doc.Graph.Comments ?? [])
        {
            var row = new DockPanel();
            var remove = dialog.ActionButton(row, "Remove", () =>
            {
                Edit(() => doc.Graph.Comments!.Remove(note));
                dialog.Close();
            });
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(Text(note + "   ·   " + string.Join(", ", members)));
            list.Children.Add(row);
        }
        dialog.ActionButton(dialog.Actions, "Group " + ids.Length + " blocks", () =>
        {
            if (ids.Length == 0 || string.IsNullOrWhiteSpace(input.Text))
                throw new InvalidDataException("Select blocks and enter a comment.");
            var notes = new Dictionary<string, string[]>(doc.Graph.Comments ?? []);
            if (!notes.TryAdd(input.Text.Trim(), ids)) throw new InvalidDataException("Choose a unique comment.");
            Edit(() => doc.Program.Functions[doc.Active] = doc.Graph with { Comments = notes });
            dialog.Close();
        }, true);
        dialog.ShowDialog();
    }

    private void Bookmarks()
    {
        var dialog = new StudioDialog(this, "Bookmarks", "Save the center of this view, or jump to a saved location.", 630, 520);
        var field = new TextBox { Margin = new(0, 8, 0, 0) };
        dialog.Header.Children.Add(field);
        var list = new StackPanel();
        dialog.Body.Child = Scroll(list);
        foreach (var (function, graph) in doc.Program.Functions)
            foreach (var (name, point) in graph.Bookmarks ?? [])
            {
                var row = new DockPanel();
                var remove = dialog.ActionButton(row, "Remove", () =>
                {
                    Edit(() => graph.Bookmarks!.Remove(name));
                    dialog.Close();
                });
                DockPanel.SetDock(remove, Dock.Right);
                dialog.ActionButton(row, function + "    /    " + name, () =>
                {
                    dialog.Close();
                    if (doc.Active != function) Switch(function);
                    Surface.Jump(point);
                });
                list.Children.Add(row);
            }
        dialog.ActionButton(dialog.Actions, "Save location", () =>
        {
            var name = field.Text.Trim();
            var map = new Dictionary<string, NodePosition>(doc.Graph.Bookmarks ?? []);
            if (name.Length == 0 || !map.TryAdd(name, Surface.ViewCenter))
                throw new InvalidDataException("Enter a new bookmark name.");
            Edit(() => doc.Program.Functions[doc.Active] = doc.Graph with { Bookmarks = map });
            dialog.Close();
        }, true);
        dialog.ShowDialog();
    }

    private void References()
    {
        Flush();
        var target = selected != null && member == null ? doc.Graph.Nodes.GetValueOrDefault(selected)?.Call : null;
        var dialog = new StudioDialog(this, "Find references", "Search all functions, calls, native nodes and page instances.", 730, 580);
        var search = new TextBox { Text = target ?? doc.Active, Margin = new(0, 8, 0, 0) };
        dialog.Header.Children.Add(search);
        var list = new StackPanel();
        dialog.Body.Child = Scroll(list);
        void Refresh()
        {
            list.Children.Clear();
            void Link(string text, string function, string? node = null, int instance = -1)
            {
                if (!text.Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase)) return;
                var button = dialog.ActionButton(list, text, () =>
                {
                    dialog.Close();
                    Switch(function);
                    Pick(node, instance: instance);
                    if (node != null) Surface.Reveal(node);
                });
                button.HorizontalContentAlignment = HorizontalAlignment.Left;
            }
            foreach (var (name, graph) in doc.Program.Functions)
            {
                Link("Function    /    " + name, name);
                foreach (var (key, node) in graph.Nodes)
                    Link($"{name}   /   {key}    →    {node.Call ?? node.Native}   {node.Variable} {node.Label}", name, key);
            }
            foreach (var (call, i) in doc.Program.Instances.Select((p, i) => (p, i)))
                Link($"Page   /   {call.DisplayName}    →    {call.Function}", call.Function, instance: i);
        }
        search.TextChanged += (_, _) => Refresh();
        Refresh();
        dialog.Loaded += (_, _) => { search.Focus(); search.SelectAll(); };
        dialog.ShowDialog();
    }

    private async void ScheduleTests()
    {
        if (lastTested == doc && revision == doc.Revision)
        {
            Counts.Text += testSummary;
            return;
        }
        lastTested = doc;
        revision = doc.Revision;
        scheduled?.Cancel();
        testSummary = "";
        Counts.ToolTip = null;
        Counts.Foreground = Ink(Gray);
        if (doc.Program.Scenarios is not { Count: > 0 }) return;
        using var request = new CancellationTokenSource();
        scheduled = request;
        var token = request.Token;
        try
        {
            await Task.Delay(350, token);
            var snapshot = doc.Program.ToJson();
            var tests = await Task.Run(() => ScenarioRunner.Run(SubgraphProgram.Parse(snapshot), token), token);
            token.ThrowIfCancellationRequested();
            testSummary = $"    ·    {tests.Count(t => t.Passed)}/{tests.Length} tests passed";
            Counts.Text = $"{doc.Graph.Nodes.Count} blocks    ·    {doc.DisplayWires.Count} wires" + testSummary;
            Counts.Foreground = Ink(tests.All(t => t.Passed) ? Mint : Red);
            Counts.ToolTip = string.Join("\n", tests.Select(t => t.Name + "   ·   " + t.Detail));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Say(ex.Message, Red); }
        finally { if (scheduled == request) scheduled = null; }
    }

    private static TextBox CodeBox(string text) => new()
    {
        Text = text, AcceptsReturn = true, AcceptsTab = true, FontFamily = new("Consolas"),
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Padding = new(12), FontSize = 14
    };

    private void TextPanel(string title, string hint, string initial, Func<string, SubgraphProgram> parse, bool tests = false)
    {
        Flush();
        var dialog = new StudioDialog(this, title, hint, 990, 760);
        var source = CodeBox(initial);
        dialog.Body.Child = source;
        var output = Text("", "A9BDD7", 13);
        dialog.Header.Children.Add(output);
        dialog.ActionButton(dialog.Actions, tests ? "Run tests" : "Check", () =>
        {
            var candidate = parse(source.Text);
            var results = ScenarioRunner.Run(candidate);
            var errors = results.Where(t => !t.Passed).Select(t => $"{t.Name} at {t.Time}s — {t.Detail}").ToArray();
            output.Foreground = Ink(errors.Length > 0 ? Red : Mint);
            output.Text = errors.Length > 0 ? string.Join("\n", errors.Take(4)) :
                results.Length == 0 ? "Parsed successfully. No scenarios defined." :
                    $"{results.Length} passed   ·   {results.Sum(t => t.Assertions)} assertions";
            dialog.Status.Text = "";
        });
        dialog.ActionButton(dialog.Actions, "Apply", () =>
        {
            var next = parse(source.Text);
            Edit(() => doc.Replace(next), true);
            dialog.Close();
            Surface.Fit();
        }, true);
        dialog.ShowDialog();
    }

    private void CodePanel()
    {
        Flush();
        TextPanel(doc.Active + "   /   Function code",
            "Declare input, output and param. Add block or call, then arg name = value and wire source -> target. Apply redraws the Blueprint.",
            BlueprintCode.Write(doc.Program, doc.Active), code => BlueprintCode.Read(doc.Program, doc.Active, code));
    }

    private static Dictionary<string, T> JsonMap<T>(string text)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        var reader = new Utf8JsonReader(bytes);
        while (reader.Read()) if (reader.TokenType == JsonTokenType.Null) throw new InvalidDataException("Omit null fields.");
        return JsonSerializer.Deserialize<Dictionary<string, T>>(bytes, SubgraphProgram.Options)
            ?? throw new InvalidDataException("Expected a JSON object.");
    }

    private void TypePanel() => TextPanel("Data types",
        "Define reusable fields in JSON. Use input room Room or output lamps Boolean[4] in Function code. Connect all matching fields with wire in.room.* -> call.in.room.*.",
        JsonSerializer.Serialize(doc.Program.Types ?? new() { ["Room"] = new()
            { ["temperature"] = "Number", ["lights"] = "Boolean[4]" } }, SubgraphProgram.Options),
        text => PortGroups.WithTypes(doc.Program, JsonMap<Dictionary<string, string>>(text)));

    private void TestPanel()
    {
        Flush();
        var seed = new TestScenario(doc.Active, [new(doc.Graph.Inputs.Keys.ToDictionary(k => k, _ => 0m), 0,
            doc.Graph.Outputs.Keys.ToDictionary(k => k, _ => 0m))])
        {
            Args = doc.Graph.Parameters.Where(p => p.Value.Required)
                .ToDictionary(p => p.Key, p => p.Value.Type == Core.SignalKind.Boolean ?
                    JsonSerializer.SerializeToElement(false) : JsonSerializer.SerializeToElement(1))
        };
        TextPanel("Test scenarios",
            "Set inputs, advance time in seconds and expect outputs. Use 0 and 1 for digital signals. Saved tests rerun after edits.",
            JsonSerializer.Serialize(doc.Program.Scenarios ?? new() { ["Initial state"] = seed }, SubgraphProgram.Options),
            text => doc.Program with { Scenarios = JsonMap<TestScenario>(text) }, true);
    }
}
