using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using LoxoneStudio.Core;
using LoxoneStudio.Loxone;
using static LoxoneStudio.Editor.Palette;
using static LoxoneStudio.Editor.StudioDialog;

namespace LoxoneStudio.Editor;

public partial class MainWindow
{
    private void OpenStudio(object sender, RoutedEventArgs e)
    {
        var menu = new StackPanel { Margin = new(7) };
        var popup = new Popup { PlacementTarget = (Button)sender, Placement = PlacementMode.Bottom,
            StaysOpen = false, Child = new Border { Background = Ink("222B38"), BorderBrush = Ink("455265"),
                BorderThickness = new(1), Child = Scroll(menu), MaxHeight = Math.Min(650, ActualHeight - 80) } };
        void Option(string caption, Action run)
        {
            var b = Btn(menu, caption, () => { popup.IsOpen = false; Flush(); run(); });
            b.HorizontalContentAlignment = HorizontalAlignment.Left;
        }
        Option("Extract function…", () => ExtractNodes(Surface.Selection.Count > 0 ? Surface.Selection :
            selected != null && member == null && doc.Graph.Nodes.ContainsKey(selected) ? [selected] : []));
        Option("Find patterns…", Patterns);
        Option("Reconstruct project…", Reconstruct);
        Option("Block library…", BrowseBlocks);
        Option("Sync hardware…", SyncHardware);
        Option("Function code     Ctrl+E", CodePanel);
        Option("Data types…", TypePanel);
        Option("Window tables…", () => EditWindowTables());
        Option("Test scenarios     Ctrl+T", TestPanel);
        Option("Optimization…", OptimizePanel);
        Option("Simulate offline…", Simulate);
        Option("Review compilation…", () =>
        {
            if (original == null && !LoadProject()) return;
            Review(this, original!, BuildProject().Project);
        });
        Option("Arrange graph     Ctrl+L", ArrangeGraph);
        Option("Group / comment     Ctrl+G", GroupSelection);
        Option("Reroute wire     Ctrl+R", InsertReroute);
        Option("Find references     Ctrl+F", References);
        Option("Bookmarks     Ctrl+B", Bookmarks);
        Option(Surface.MapEnabled ? "Hide minimap" : "Show minimap", () =>
        {
            Surface.MapEnabled = !Surface.MapEnabled;
            Surface.InvalidateVisual();
        });
        popup.IsOpen = true;
    }

    private void ExtractNodes(IEnumerable<string> selection)
    {
        var picked = selection.ToHashSet();
        var dialog = new StudioDialog(this, "Extract function",
            "Select blocks here or Ctrl-click on the canvas. Wires crossing the selection become pins. Settings become parameters.", 580, 600);
        var name = new TextBox { Text = BlueprintDocument.Unique(doc.Active + "Part", doc.Program.Functions.Keys) };
        dialog.Header.Children.Add(Text("New function", Mint));
        dialog.Header.Children.Add(name);
        var list = new StackPanel();
        dialog.Body.Child = Scroll(list);
        var checks = new Dictionary<string, CheckBox>();
        foreach (var (key, node) in doc.Graph.Nodes)
        {
            var box = new CheckBox { Content = $"{key}     ·     {node.Native ?? node.Call}", IsChecked = picked.Contains(key),
                Foreground = Ink("DFE8F7"), Margin = new(6, 8, 0, 7), FontSize = 15 };
            checks.Add(key, box);
            list.Children.Add(box);
        }
        dialog.ActionButton(dialog.Actions, "Extract", () =>
        {
            var keys = checks.Where(c => c.Value.IsChecked == true).Select(c => c.Key).ToArray();
            Edit(() => doc.Extract(keys, name.Text.Trim()), true);
            dialog.DialogResult = true;
        }, true);
        if (dialog.ShowDialog() == true)
        {
            Surface.Selection.Clear();
            Surface.Fit();
            Say("Created " + name.Text.Trim() + ". Double-click the call to edit it. Ctrl+Z undoes extraction.", Mint);
        }
    }

    private void Patterns()
    {
        var active = PatternDiscovery.Scan(doc.Graph, doc.Active);
        var native = original == null ? [] : PatternDiscovery.Scan(CheckedSource());
        var dialog = new StudioDialog(this, "Find patterns",
            "Groups share a block type and neighbouring pins. Compare settings and wiring variants before reuse. Drafts must reproduce the selected native wiring.", 940, 740);
        var search = new TextBox { Margin = new(0, 8, 0, 4), ToolTip = "Search type, settings, page or pin" };
        dialog.Header.Children.Add(search);
        var list = new StackPanel();
        var scroll = Scroll(list);
        dialog.Body.Child = scroll;
        string[]? extract = null;
        string? draftName = null;
        void RenderGroups()
        {
            list.Children.Clear();
            void Section(string title, PatternGroup[] groups, bool canExtract)
            {
                bool Has(string value) => value.Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase);
                var filtered = groups.Where(g => Has(g.Type) || Has(g.Wiring) ||
                    g.Matches.Any(m => Has(m.Location) || Has(m.Center) || Has(m.Settings))).ToArray();
                list.Children.Add(Text($"{title}     ·     {filtered.Length} groups", Mint, 16));
                foreach (var g in filtered)
                {
                    var card = new StackPanel { Margin = new(14, 8, 14, 10) };
                    list.Children.Add(new Border { Background = Ink("212936"), CornerRadius = new(6),
                        Margin = new(0, 5, 0, 5), Child = card });
                    card.Children.Add(Text($"{g.Type}     × {g.Matches.Length}      ·      {g.Variants} wiring variants", "E2ECFC", 16));
                    card.Children.Add(Text(g.Wiring, "ABC1DF", 13));
                    if (!canExtract && Primitive.Names.Contains(g.Type))
                    {
                        var button = dialog.ActionButton(card, "Draft function from first match", () =>
                        {
                            var graph = PatternDraft.Create(CheckedSource(), g.Matches[0]);
                            draftName = BlueprintDocument.Unique(g.Type + "Pattern", doc.Program.Functions.Keys);
                            Edit(() =>
                            {
                                doc.Program.Functions.Add(draftName, graph);
                                doc.Active = draftName;
                            }, true);
                            dialog.DialogResult = true;
                        });
                        button.HorizontalAlignment = HorizontalAlignment.Left;
                    }
                    foreach (var group in g.Matches.GroupBy(m => m.Settings))
                    {
                        if (group.Key.Length > 0) card.Children.Add(Text($"{group.Count()} ×   {group.Key}", "FFC78A", 13));
                        if (canExtract)
                        {
                            foreach (var match in group)
                            {
                                var b = dialog.ActionButton(card, "Extract   ·   " + string.Join(" + ", match.Nodes),
                                    () => { extract = match.Nodes; dialog.DialogResult = true; });
                                b.HorizontalAlignment = HorizontalAlignment.Left;
                            }
                        }
                        else card.Children.Add(Text(string.Join("   ·   ", group.Select(m =>
                            m.Location + " [" + m.Center[..Math.Min(8, m.Center.Length)] + "]")), Gray, 12));
                    }
                }
            }
            Section(doc.Active, active, true);
            if (original != null) Section("Config project", native, false);
            else list.Children.Add(Text("Load a Config project to include its native pages.", Gray));
            scroll.ScrollToTop();
        }
        search.TextChanged += (_, _) => RenderGroups();
        RenderGroups();
        dialog.Status.Text = "Filter above by type, page, setting or pin.";
        if (dialog.ShowDialog() != true) return;
        if (extract != null) ExtractNodes(extract);
        else if (draftName != null)
        {
            Surface.Fit();
            Say("Created " + draftName + ". Use Instances → Find matches to review and import page bindings.", Mint);
        }
    }

    private void Simulate()
    {
        var calls = doc.Program.Instances.Where(c => c.Function == doc.Active).ToArray();
        var choose = new StudioDialog(this, "Simulate " + doc.Active,
            "Test this function with temporary parameters or run all page instances together for global variables.", 610, 520);
        var fields = new Dictionary<string, TextBox>();
        var form = new StackPanel();
        choose.Body.Child = Scroll(form);
        var presets = new WrapPanel();
        form.Children.Add(presets);
        void Preset(PageCall? call)
        {
            foreach (var (key, field) in fields)
                field.Text = Display(call?.Args.GetValueOrDefault(key, doc.Graph.Parameters[key].Default) ?? doc.Graph.Parameters[key].Default);
        }
        choose.ActionButton(presets, "Defaults", () => Preset(null));
        foreach (var call in calls)
            choose.ActionButton(presets, call.DisplayName, () => Preset(call));
        foreach (var (key, spec) in doc.Graph.Parameters)
        {
            form.Children.Add(Text($"{key}   ·   {spec.Type}"));
            fields[key] = new();
            form.Children.Add(fields[key]);
        }
        Preset(calls.FirstOrDefault(c => doc.Program.Instances.ElementAtOrDefault(page) == c) ?? calls.FirstOrDefault());
        void Start(SubgraphProgram program)
        {
            var simulation = new GraphSimulation(program);
            SimulationView.Create(choose, simulation).ShowDialog();
        }
        if (doc.Program.Instances.Count != 0)
            choose.ActionButton(choose.Actions, "All instances", () => Start(doc.Program));
        choose.ActionButton(choose.Actions, "Run function", () =>
        {
            var call = new PageCall("Test", doc.Active, [], []);
            foreach (var (key, field) in fields)
            {
                var value = BlueprintDocument.Value(field.Text, doc.Graph.Parameters[key].Type);
                if (value.ValueKind != JsonValueKind.Undefined) call.Args.Add(key, value);
            }
            Start(doc.Program with { Instances = [call] });
        }, true);
        choose.ShowDialog();
    }
}
