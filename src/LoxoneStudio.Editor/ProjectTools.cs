using System.IO;
using System.Windows;
using System.Windows.Controls;
using LoxoneStudio.Loxone;
using Microsoft.Win32;
using static LoxoneStudio.Editor.Palette;
using static LoxoneStudio.Editor.StudioDialog;

namespace LoxoneStudio.Editor;

public partial class MainWindow
{
    private void Reconstruct()
    {
        if (original == null && !LoadProject()) return;
        var source = CheckedSource();
        var library = SubgraphProgram.Parse(doc.Program.ToJson());
        foreach (var fileName in new[] { "lighting.json", "shading.json", "stored-switch.json" })
            foreach (var (name, graph) in SubgraphProgram.Load(Path.Combine(AppContext.BaseDirectory, fileName)).Functions)
                library.Functions.TryAdd(name, graph);
        var dialog = new StudioDialog(this, "Reconstruct project",
            "Find reusable logic in Config. This opens a new, unsaved Blueprint. Unmatched logic stays in the original project.", 960, 730);
        var list = new StackPanel();
        dialog.Body.Child = Scroll(list);
        var rows = new List<(CheckBox Box, MigrationGroup Group)>();
        MigrationPlan? plan = null;
        SubgraphProgram? draft = null;
        using var request = new CancellationTokenSource();
        var start = dialog.ActionButton(dialog.Actions, "Open selected groups", () =>
        {
            draft = plan!.Select(CheckedSource(), rows.Where(r => r.Box.IsChecked == true).SelectMany(r => r.Group.Calls));
            dialog.DialogResult = true;
        }, true);
        start.IsEnabled = false;
        dialog.Status.Text = "Scanning the project and recompiling candidates…";
        dialog.Closed += (_, _) => request.Cancel();
        dialog.Loaded += async (_, _) =>
        {
            var token = request.Token;
            try
            {
                plan = await Task.Run(() => HouseMigration.Scan(source, library, token), token);
                token.ThrowIfCancellationRequested();
                foreach (var group in plan.Groups)
                {
                    var box = new CheckBox { Content = $"{group.Function}     ·     {group.Calls.Length} instances",
                        IsChecked = true, Foreground = Ink(Mint), Margin = new(0, 12, 0, 3), FontSize = 16 };
                    rows.Add((box, group));
                    list.Children.Add(box);
                    list.Children.Add(Text(group.Detail, Gray, 12));
                    foreach (var values in group.Calls.GroupBy(c => string.Join(", ", c.Args.Select(k => $"{k.Key}={k.Value}"))))
                        list.Children.Add(Text((values.Key.Length == 0 ? "Defaults" : values.Key) +
                            "    ·    " + string.Join(", ", values.Select(c => c.DisplayName)), "D1DFEF", 13));
                }
                list.Children.Add(Text($"Review separately    ·    {plan.Review.Length}", "FFBD79", 16));
                foreach (var reason in plan.Review) list.Children.Add(Text(reason, Gray, 13));
                dialog.Status.Text = $"{plan.Groups.Sum(g => g.Calls.Length)} verified instances. No changes to native settings or wiring.";
                start.IsEnabled = rows.Count != 0;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { dialog.Status.Text = ex.Message; }
        };
        if (dialog.ShowDialog() != true || draft == null || !MayLeave()) return;
        doc = new(draft);
        file = null;
        doc.MarkUnsaved();
        Reset();
        Say("Reconstructed a private Blueprint. Use Save to choose a new JSON file.", Mint);
    }

    private void SyncHardware()
    {
        if (original == null && !LoadProject()) return;
        var pick = new OpenFileDialog { Filter = ProjectFilter, Title = "Choose the updated Config project", FileName = originalPath ?? "" };
        if (pick.ShowDialog(this) != true) return;
        var updated = NativeProject.Load(pick.FileName);
        var plan = HardwareSync.Compare(original!, updated, doc.Program);
        var dialog = new StudioDialog(this, "Sync hardware",
            "Match pages, references and devices by ID. Conflicts require review in Config or the instance table. No device commands are sent.");
        var list = new StackPanel();
        dialog.Body.Child = Scroll(list);
        foreach (var change in plan.Changes.OrderByDescending(c => c.Conflict))
        {
            list.Children.Add(Text($"{change.Category}    ·    {change.Item}", change.Conflict ? Red : Mint));
            list.Children.Add(Text(change.Detail, Gray, 13));
        }
        dialog.Status.Text = plan.Changes.Length == 0 ? "No hardware or binding changes." :
            $"{plan.Changes.Length} changes    ·    {plan.Changes.Count(c => c.Conflict)} conflicts";
        dialog.ActionButton(dialog.Actions, "Accept updated project", () =>
        {
            if (!File.ReadAllBytes(pick.FileName).AsSpan().SequenceEqual(updated.ToBytes()))
                throw new InvalidDataException("Config changed during review. Run sync again.");
            Edit(() => doc.Replace(plan.Program), true);
            SetSource(updated, pick.FileName);
            dialog.DialogResult = true;
        }, true).IsEnabled = plan.CanApply;
        dialog.ShowDialog();
    }

    private void BrowseBlocks()
    {
        var items = BlockLibrary.Inspect(original);
        var dialog = new StudioDialog(this, "Block library",
            "Existing blocks require Config objects. Inventory lists observed pins including unsupported ones. Only modelled pins appear on the canvas.", 920, 730);
        var search = new TextBox { Margin = new(0, 8, 0, 0), ToolTip = "Search types or connector keys" };
        dialog.Header.Children.Add(search);
        var list = new StackPanel();
        dialog.Body.Child = Scroll(list);
        void Refresh()
        {
            list.Children.Clear();
            foreach (var item in items)
            {
                var fields = new[] { item.Type, item.Mode }.Concat(item.Inputs).Concat(item.Outputs).Concat(item.OtherConnectors);
                if (!fields.Any(k => k.Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase))) continue;
                var panel = new StackPanel { Margin = new(12, 8, 12, 8) };
                list.Children.Add(new Border { Background = Ink("202937"), Margin = new(0, 0, 0, 6), Child = panel });
                var heading = new DockPanel();
                if (item.Mode != "Inventory")
                {
                    var button = dialog.ActionButton(heading, "Add", () =>
                    {
                        dialog.Close();
                        InsertBlock(item.Type, false, Surface.Center);
                    });
                    DockPanel.SetDock(button, Dock.Right);
                }
                heading.Children.Add(Text($"{item.Type}     ·     {item.Mode}     ·     {item.Count} on pages", Mint, 16));
                panel.Children.Add(heading);
                if (item.Inputs.Length != 0) panel.Children.Add(Text("Inputs    " + string.Join("   ", item.Inputs), "BCD5F5", 13));
                if (item.Outputs.Length != 0) panel.Children.Add(Text("Outputs    " + string.Join("   ", item.Outputs), "D6C1FD", 13));
                if (item.OtherConnectors.Length != 0) panel.Children.Add(Text("Other    " + string.Join("   ", item.OtherConnectors), Gray, 12));
            }
        }
        search.TextChanged += (_, _) => Refresh();
        Refresh();
        dialog.Status.Text = $"{items.Count(p => p.Count > 0)} native types on pages   ·   {items.Count(p => p.Mode != "Inventory")} available blocks";
        dialog.ShowDialog();
    }

    private void OptimizePanel()
    {
        var program = doc.Program;
        bool isolated = program.Instances.Count == 0;
        if (isolated) program = program with { Instances = [new("Test", doc.Active, [], [])] };
        var estimate = GraphOptimizer.Estimate(program);
        var dialog = new StudioDialog(this, "Compiler optimization",
            "Fold constants, simplify Boolean gates, share expressions and remove unused calculations. Named, adopted and stateful blocks stay separate.", 680, 500);
        var rows = new StackPanel();
        dialog.Body.Child = rows;
        void Row(string header, ResourceEstimate cost)
        {
            rows.Children.Add(Text(header, Mint, 17));
            rows.Children.Add(Text($"{cost.Blocks} blocks     ·     {cost.Connections} wires     ·     {cost.Connectors} known connectors"));
            rows.Children.Add(Text($"{cost.Stateful} stateful helpers     ·     {cost.Imported} imported or adopted blocks", Gray, 13));
        }
        Row("Unoptimized", estimate.Before);
        Row("Optimized", estimate.After);
        rows.Children.Add(Text(isolated ? "Estimate for the active function." : "Estimate across all page instances.", Gray));
        rows.Children.Add(Text("Use a clean Config source when changing optimization. Previously emitted objects are never automatically deleted.", "FFC68B", 13));
        var active = doc.Program.Optimize == true;
        dialog.Status.Text = active ? "Optimization enabled" : "Optimization disabled";
        dialog.ActionButton(dialog.Actions, active ? "Disable" : "Enable", () =>
        {
            Edit(() => doc.Replace(doc.Program with { Optimize = active ? null : true }), true);
            dialog.Close();
        }, true);
        dialog.ShowDialog();
    }
}
