using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using LoxoneStudio.Core;
using LoxoneStudio.Loxone;
using static LoxoneStudio.Editor.Palette;
using static LoxoneStudio.Editor.StudioDialog;

namespace LoxoneStudio.Editor;

internal static class SimulationView
{
    internal static StudioDialog Create(Window? owner, GraphSimulation simulation)
    {
        var dialog = new StudioDialog(owner, "Offline simulation",
            "Set inputs, then apply at the current time or step forward. Return a trigger to 0 before its next rising edge. " +
            "Click timing is approximate. Mock outputs stand in for Config controllers.", 1040, 740);
        var toolbar = new WrapPanel { Margin = new(0, 9, 0, 0) };
        dialog.Header.Children.Add(toolbar);
        var time = Text("", "72E5C8", 18);
        time.MinWidth = 110;
        toolbar.Children.Add(time);
        var step = new TextBox { Text = "0.1", Width = 70, Margin = new(8, 2, 4, 2) };
        var grid = new Grid();
        dialog.Body.Child = grid;
        foreach (var size in new[] { 1.1, 1, 1.3 }) grid.ColumnDefinitions.Add(new() { Width = new(size, GridUnitType.Star) });
        StackPanel Column(int column, string title)
        {
            var pane = new DockPanel { Margin = new(0, 0, 9, 0), Background = Ink("1E2633") };
            var heading = Text(title, "AAC0DD", 12);
            heading.Margin = new(12, 12, 6, 8);
            DockPanel.SetDock(heading, Dock.Top);
            pane.Children.Add(heading);
            var stack = new StackPanel { Margin = new(12, 2, 12, 12) };
            pane.Children.Add(Scroll(stack));
            Grid.SetColumn(pane, column);
            grid.Children.Add(pane);
            return stack;
        }
        var inputs = Column(0, "INPUTS  /  MOCKS");
        var outputs = Column(1, "OUTPUTS");
        var signals = Column(2, "NATIVE SIGNALS");
        var boxes = new Dictionary<SimulationPin, TextBox>();
        var displays = new List<(int Page, string Pin, TextBlock Text)>();
        for (int i = 0; i < simulation.Pages.Count; i++)
        {
            var graph = simulation.Pages[i];
            foreach (var panel in new[] { inputs, outputs, signals })
                panel.Children.Add(Text(graph.Instance.DisplayName + "   /   " + graph.Instance.Function, "78E2C7"));
            foreach (var pin in simulation.Inputs.Where(p => p.Instance == i))
            {
                var field = new TextBox { Text = "0", Width = 78, VerticalAlignment = VerticalAlignment.Center };
                boxes[pin] = field;
                var row = new DockPanel { Margin = new(0, 4, 0, 4) };
                inputs.Children.Add(row);
                DockPanel.SetDock(field, Dock.Right);
                row.Children.Add(field);
                if (pin.Type == SignalKind.Number) row.Children.Add(Text(pin.Path[8..], "FBC37B"));
                else
                {
                    var toggle = dialog.ActionButton(row, (pin.Mock ? "Mock " + pin.Path[5..] : pin.Path[8..]),
                        () => field.Text = field.Text == "1" ? "0" : "1");
                    toggle.Margin = new(0, 0, 6, 0);
                    toggle.HorizontalContentAlignment = HorizontalAlignment.Left;
                    toggle.ToolTip = "Toggle 0 / 1";
                }
            }
            void Show(Panel panel, string path, string name)
            {
                var row = new DockPanel { Margin = new(0, 4, 0, 4) };
                var display = Text("", "E6F3FF", 15);
                display.FontFamily = new("Consolas");
                display.MaxWidth = 110;
                DockPanel.SetDock(display, Dock.Right);
                row.Children.Add(display);
                row.Children.Add(Text(name, "D4DFEF", 13));
                panel.Children.Add(row);
                displays.Add((i, path, display));
            }
            foreach (var wire in graph.Wires.Where(w => w.To.StartsWith("root.out.", StringComparison.Ordinal)))
                Show(outputs, wire.To, wire.To[9..]);
            foreach (var node in graph.Blocks)
                foreach (var port in Primitive.Get(node.NativeType).Block.Outputs)
                    Show(signals, node.Path + ".out." + port.Name, node.Path[5..] + "." + port.Name);
        }
        void Refresh()
        {
            time.Text = simulation.Time.ToString("0.####", CultureInfo.InvariantCulture) + " s";
            foreach (var (page, pin, display) in displays)
            {
                var value = simulation.Read(page, pin);
                display.Text = value.ToString("G10", CultureInfo.InvariantCulture);
                display.Foreground = Ink(value == 0 ? "93A5C2" : "7EF3CF");
            }
            dialog.Status.Text = "No device connection   ·   " + simulation.Pages.Count + " simulated instances";
        }
        static decimal Number(TextBox field) =>
            decimal.TryParse(field.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                ? value : throw new InvalidDataException("Enter a number in every field.");
        void Apply(decimal dt)
        {
            if (dt < 0) throw new InvalidDataException("Time cannot run backwards.");
            simulation.Apply(boxes.Select(p => (p.Key.Instance, p.Key.Path, Number(p.Value))).ToArray());
            simulation.Advance(dt);
            Refresh();
        }
        void Reset(bool retain)
        {
            foreach (var field in boxes.Values) field.Text = "0";
            simulation.Restart(retain);
            Refresh();
        }
        dialog.ActionButton(toolbar, "Apply inputs", () => Apply(0), true);
        toolbar.Children.Add(step);
        toolbar.Children.Add(Text("seconds"));
        dialog.ActionButton(toolbar, "Step →", () => Apply(Number(step)), true);
        dialog.ActionButton(toolbar, "Restart with remanence", () => Reset(true));
        dialog.ActionButton(toolbar, "Clear state", () => Reset(false));
        Refresh();
        return dialog;
    }
}
