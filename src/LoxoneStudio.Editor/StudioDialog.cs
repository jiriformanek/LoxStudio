using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LoxoneStudio.Loxone;
using static LoxoneStudio.Editor.Palette;

namespace LoxoneStudio.Editor;

internal sealed class StudioDialog : Window
{
    internal StackPanel Header { get; } = new();
    internal StackPanel Actions { get; } = new() { Orientation = Orientation.Horizontal };
    internal TextBlock Status { get; } = Text("", "A9B6C8");
    internal Border Body { get; } = new() { Margin = new(0, 14, 0, 10) };

    internal StudioDialog(Window? owner, string title, string description, int width = 870, int height = 660)
    {
        if (owner?.IsLoaded == true) Owner = owner;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Title = title + "   ·   LoxoneStudio";
        Width = Math.Min(width, SystemParameters.WorkArea.Width);
        Height = Math.Min(height, SystemParameters.WorkArea.Height);
        MinWidth = 480;
        MinHeight = 370;
        Background = Ink("161B23");
        Foreground = Ink("E2EBF5");
        FontFamily = new("Segoe UI");
        FontSize = 14;
        var root = new DockPanel { Margin = new(22, 16, 22, 16) };
        Content = root;
        DockPanel.SetDock(Header, Dock.Top);
        root.Children.Add(Header);
        Header.Children.Add(Text(title, "E8EEF8", 23));
        Header.Children.Add(Text(description, "A5B6CE"));
        var bottom = new DockPanel { Margin = new(0, 8, 0, 0) };
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);
        DockPanel.SetDock(Actions, Dock.Right);
        bottom.Children.Add(Actions);
        bottom.Children.Add(Status);
        root.Children.Add(Body);
        ActionButton(Actions, "Close", Close).IsCancel = true;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    internal static TextBlock Text(string text, string color = "E0E7F2", double size = 14) => new()
    {
        Text = text, Foreground = Ink(color), FontSize = size, TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 3, 10, 4)
    };

    internal Button ActionButton(Panel panel, string label, Action click, bool primary = false)
    {
        var b = new Button { Content = label, Margin = new(4, 2, 0, 2),
            Foreground = Ink(primary ? "102922" : "D9E5F4"), Background = Ink(primary ? "70E4C5" : "293340") };
        b.Click += (_, _) =>
        {
            Status.Foreground = Ink("A9B6C8");
            try { click(); }
            catch (Exception ex) { Status.Foreground = Ink("FF929C"); Status.Text = ex.Message; }
        };
        panel.Children.Add(b);
        return b;
    }

    internal static ScrollViewer Scroll(UIElement content) =>
        new() { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

    internal static bool Review(Window owner, NativeProject source, NativeProject result, string? action = null) =>
        Diff(owner, source.CompareTo(result), action).ShowDialog() == true;

    internal static StudioDialog Diff(Window? owner, IReadOnlyList<NativeChange> changes, string? action)
    {
        var dialog = new StudioDialog(owner, "Review compilation",
            $"{changes.Count} changes   ·   {changes.Count(c => c.Change == "Add block")} new blocks   ·   " +
            $"{changes.Count(c => c.Change.StartsWith("Disconnect"))} disconnected wires   ·   " +
            $"{changes.Count(c => c.Change.StartsWith("Connect"))} new wires   ·   " +
            $"{changes.Count(c => c.Change == "Remove block")} removed blocks", 1160, 750);
        if (action != null)
            dialog.Header.Children.Add(Text(action == "Continue to export" ?
                "To see the new wiring in Loxone Config, close the existing project tab before opening the export." :
                "Review these changes against the currently running Miniserver program before continuing.", "FFCA83", 13));
        var search = new TextBox { Margin = new(0, 12, 0, 6), ToolTip = "Filter by page, block, pin or value" };
        dialog.Header.Children.Add(search);
        var rows = new StackPanel();
        var scroll = Scroll(rows);
        void Row(Panel panel, NativeChange c, bool heading)
        {
            var grid = new Grid { Background = Ink(heading ? "303B4C" :
                panel.Children.Count % 2 == 0 ? "1D2430" : "222B38"),
                Margin = new(0, 1, heading ? 17 : 0, 0) };
            int column = 0;
            void Cell(string value, double weight, string color)
            {
                grid.ColumnDefinitions.Add(new() { Width = new(weight, GridUnitType.Star) });
                var text = Text(value, heading ? "ACBCD3" : color, heading ? 12 : 13);
                text.Margin = new(9, 8, 8, 8);
                Grid.SetColumn(text, column++);
                grid.Children.Add(text);
            }
            Cell(c.Page, 1, "9BB4D7");
            Cell(c.Block, 2, "E2EAF4");
            Cell(c.Change, 1.4, "F8C57C");
            Cell(c.Before, 2, "FFAAA7");
            Cell(c.After, 2, "73E6C7");
            panel.Children.Add(grid);
        }
        Row(dialog.Header, new("PAGE", "BLOCK", "CHANGE", "BEFORE", "AFTER"), true);
        int page = 0;
        var controls = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(controls, Dock.Bottom);
        var content = new DockPanel();
        content.Children.Add(controls);
        content.Children.Add(scroll);
        dialog.Body.Child = content;
        const int size = 80;
        void Update()
        {
            var filtered = changes.Where(c => c.ToString().Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
            page = Math.Clamp(page, 0, Math.Max(0, filtered.Length - 1) / size);
            rows.Children.Clear();
            foreach (var c in filtered.Skip(page * size).Take(size)) Row(rows, c, false);
            dialog.Status.Text = filtered.Length == 0 ? changes.Count == 0 ? "No block or wiring changes." : "No matches." :
                $"Showing {page * size + 1}–{Math.Min(filtered.Length, (page + 1) * size)} of {filtered.Length}";
            scroll.ScrollToTop();
        }
        dialog.ActionButton(controls, "Previous", () => { page--; Update(); });
        dialog.ActionButton(controls, "Next", () => { page++; Update(); });
        controls.Children.Add(Text("   Filter above by page, block, pin or value", "9BB4D7", 12));
        search.TextChanged += (_, _) => { page = 0; Update(); };
        if (action != null) dialog.ActionButton(dialog.Actions, action, () => dialog.DialogResult = true, true);
        Update();
        return dialog;
    }
}
