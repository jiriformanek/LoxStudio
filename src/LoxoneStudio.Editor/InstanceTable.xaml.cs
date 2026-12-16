using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LoxoneStudio.Core;
using LoxoneStudio.Loxone;
using static LoxoneStudio.Editor.Palette;

namespace LoxoneStudio.Editor;

public partial class InstanceTable : Window
{
    private readonly InstanceBatch batch;
    private readonly Dictionary<InstanceBatch.Row, CheckBox> checks = [];
    private readonly Dictionary<InstanceBatch.Row, StackPanel> panels = [];
    private readonly Dictionary<InstanceBatch.Row, string> searchable = [];
    private readonly Dictionary<InstanceBatch.Row, TextBlock> states = [];
    private readonly Dictionary<InstanceBatch.Row, List<string>> missing = [];
    private readonly Dictionary<string, Button> headers = [];
    private readonly CheckBox all = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new(13, 0, 12, 0),
        ToolTip = "Select all visible instances" };
    private string? parameter;
    private int PageWidth => batch.Repeating ? 282 : 128;
    private const int PortWidth = 168, ValueWidth = 116;
    private const string Mint = "6CE4C5", Gray = "A8B6CA", Blue = "9FC4FF", Amber = "FFBF71";

    internal InstanceTable(Window? owner, InstanceBatch batch)
    {
        InitializeComponent();
        Owner = owner;
        this.batch = batch;
        FunctionName.Text = "FUNCTION    /    " + batch.Function;
        parameter = batch.Graph.Parameters.FirstOrDefault(p => p.Value.Default.ValueKind == JsonValueKind.Undefined).Key
            ?? batch.Graph.Parameters.Keys.FirstOrDefault();
        Bulk.Visibility = parameter == null ? Visibility.Collapsed : Visibility.Visible;
        Body.ScrollChanged += (_, e) =>
        {
            Head.ScrollToHorizontalOffset(e.HorizontalOffset);
            Head.Margin = new(0, 0, Body.ComputedVerticalScrollBarVisibility == Visibility.Visible ?
                SystemParameters.VerticalScrollBarWidth : 0, 0);
        };
        all.Click += (_, _) =>
        {
            foreach (var (row, box) in checks)
                if (panels[row].Visibility == Visibility.Visible) box.IsChecked = row.Selected = all.IsChecked == true;
            UpdateSelection();
        };
        SearchBox.Visibility = batch.Repeating ? Visibility.Visible : Visibility.Collapsed;
        Search.TextChanged += (_, _) => FilterRows();
        ClearSearch.Click += (_, _) => Search.Clear();
        ParameterButton.Click += (_, _) =>
        {
            var menu = new ContextMenu { Background = Ink("283343"), Foreground = Ink("ECF3FF") };
            foreach (var name in headers.Keys)
            {
                var item = new MenuItem { Header = name };
                item.Click += (_, _) => SelectParameter(name);
                menu.Items.Add(item);
            }
            menu.PlacementTarget = ParameterButton;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        };
        Set.Click += (_, _) => Try(() =>
        {
            if (string.IsNullOrWhiteSpace(Value.Text)) throw new InvalidDataException("Enter a value or click Clear override.");
            SetValues(Value.Text);
        });
        Clear.Click += (_, _) => Try(() => SetValues(""));
        Remove.Click += (_, _) => { batch.RemoveSelected(); Rebuild(); };
        Find.IsEnabled = batch.Source != null;
        if (batch.Repeating) Add.Visibility = Match.Visibility = Visibility.Collapsed;
        Find.Click += (_, _) => Try(() =>
        {
            var dialog = new FindPages(this, batch.Discovery());
            if (dialog.ShowDialog() != true) return;
            batch.ImportPages(dialog.Selection);
            Search.Clear();
            Rebuild();
            Body.ScrollToBottom();
            Notice($"Imported {dialog.Selection.Length} into the draft. Run Check all before applying changes.", Mint);
        });
        Import.Click += (_, _) => Try(() =>
        {
            var result = batch.MatchSelected(importSettings: true);
            Rebuild();
            Notice($"Imported {result.Matched}   ·   Skipped {result.Skipped}   " +
                (result.Reason ?? "Values matching the function defaults stay inherited."), result.Reason == null ? Mint : Amber);
        });
        Match.Click += (_, _) => Try(() =>
        {
            var result = batch.MatchSelected();
            Rebuild();
            Notice($"Matched {result.Matched}   ·   Skipped {result.Skipped}   " +
                (result.Reason ?? "Existing bindings and parameters were kept."), result.Reason == null ? Mint : Amber);
        });
        Add.Click += (_, _) => Try(() =>
        {
            var dialog = new AddPages(this, batch);
            if (dialog.ShowDialog() != true) return;
            Rebuild();
            Body.ScrollToBottom();
        });
        Check.Click += (_, _) => Try(CheckAll);
        Apply.Click += (_, _) => Try(() => { batch.Prepare(); DialogResult = true; });
        ConfigureColumns();
        Rebuild();
    }

    private static TextBlock Text(string text, string color, double size = 13) => new()
    {
        Text = text, Foreground = Ink(color), FontSize = size, VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis
    };

    private static StackPanel Pair(string title, string subtitle, string accent, string body = "EDF2FA")
    {
        var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var first = Text(title, body);
        first.FontWeight = FontWeights.SemiBold;
        panel.Children.Add(first);
        var second = Text(subtitle, accent, 11.5);
        second.Margin = new(0, 3, 0, 0);
        panel.Children.Add(second);
        return panel;
    }

    private void ConfigureColumns()
    {
        var first = new DockPanel { Width = PageWidth };
        first.Children.Add(all);
        first.Children.Add(Text(batch.Repeating ? "Page  ·  Instance" : "Page", "E2EAF6"));
        Columns.Children.Add(first);
        void Port(string key, string kind)
        {
            var header = Pair(key, kind, Mint);
            header.Width = PortWidth - 24;
            header.Margin = new(12, 0, 12, 0);
            header.ToolTip = key;
            Columns.Children.Add(header);
        }
        foreach (var key in batch.Graph.Inputs.Keys) Port(key, "INPUT");
        foreach (var key in batch.Graph.Outputs.Keys) Port(key, "OUTPUT");
        foreach (var (key, p) in batch.Graph.Parameters)
        {
            var button = new Button
            {
                Content = Pair(key, p.Type == SignalKind.Duration ? "SECONDS" : p.Type.ToString().ToUpperInvariant(), Blue),
                Width = ValueWidth, Padding = new(9, 0, 6, 0), HorizontalContentAlignment = HorizontalAlignment.Stretch,
                ToolTip = $"Select {key} for bulk editing"
            };
            headers.Add(key, button);
            button.Click += (_, _) => SelectParameter(key);
            Columns.Children.Add(button);
        }
        if (parameter != null) SelectParameter(parameter);
    }

    private void SelectParameter(string key)
    {
        parameter = key;
        ParameterButton.Content = key + "    ▾";
        Unit.Text = batch.Graph.Parameters[key].Type == SignalKind.Duration ? "seconds" :
            batch.Graph.Parameters[key].Type == SignalKind.Number ? "number" : "true / false";
        Value.Text = "";
        foreach (var (name, header) in headers)
            header.Background = name == key ? Ink("2B3E57") : Brushes.Transparent;
    }

    internal void SetValues(string text)
    {
        batch.SetSelected(parameter!, text);
        Rebuild();
    }

    private void Try(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or InvalidDataException or ArgumentException)
        { Notice(ex.Message, "FF989E"); }
    }

    private void Notice(string text, string color = Gray)
    {
        Message.Text = text;
        Message.ToolTip = text;
        Message.Foreground = Ink(color);
    }

    internal void CheckAll()
    {
        var program = batch.Prepare();
        var pages = batch.Source == null ? SubgraphCompiler.Preview(program) :
            SubgraphCompiler.Compile(batch.Source, program).Pages;
        string scope = batch.Source == null ? "Graph only" : "Graph and hardware";
        Notice($"{scope} checked   ·   {pages.Count} instances   ·   {pages.Sum(p => p.Blocks.Count)} native blocks   ·   {pages.Sum(p => p.Wires.Count)} wires", Mint);
    }

    private void FilterRows()
    {
        string query = Search.Text.Trim();
        Placeholder.Visibility = query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearSearch.Visibility = query.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        foreach (var (row, panel) in panels)
        {
            bool show = searchable[row].Contains(query, StringComparison.OrdinalIgnoreCase);
            panel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (!show) checks[row].IsChecked = row.Selected = false;
        }
        bool none = panels.Count > 0 && panels.Values.All(p => p.Visibility != Visibility.Visible);
        Empty.Visibility = panels.Count == 0 || none ? Visibility.Visible : Visibility.Collapsed;
        if (batch.Repeating)
            Empty.Text = none ? "No matching instances." : batch.Source == null ? "Load a project to find repeated blocks."
                : "Use Find matches to import multiple instances on the same page.";
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        int count = checks.Keys.Count(r => r.Selected);
        int shown = panels.Values.Count(p => p.Visibility == Visibility.Visible);
        Selection.Text = $"{count} selected";
        all.IsEnabled = shown != 0;
        all.IsChecked = count == 0 ? false : count == shown ? true : null;
        Remove.IsEnabled = Set.IsEnabled = Clear.IsEnabled = count > 0;
        Match.IsEnabled = batch.Source != null && checks.Keys.Any(r => r.Selected && r.Unbound && batch.CanBind(r));
        Import.IsEnabled = batch.Source != null && checks.Keys.Any(r => r.Selected && batch.CanBind(r));
    }

    private void UpdateRow(InstanceBatch.Row row)
    {
        var issues = new List<string>(missing[row]);
        foreach (string key in batch.Graph.Parameters.Keys)
            if (batch.ParameterIssue(row, key) is string issue) issues.Add($"{key} — {issue}");
        var state = states[row];
        state.Text = issues.Count == 0 ? "Filled" : $"{issues.Count} to fix";
        state.ToolTip = issues.Count == 0 ? "Use Check all to verify the program" : string.Join("\n", issues);
        if (row.MatchIssue != null)
        {
            state.Text = "Skipped";
            state.ToolTip = row.MatchIssue + "\n" + state.ToolTip;
        }
        state.Foreground = Ink(issues.Count == 0 && row.MatchIssue == null ? Mint : Amber);
        state.Tag = issues.Count;
    }

    private void UpdateSummary()
    {
        int count = states.Values.Count(t => t.Tag is int n && n > 0);
        int pages = batch.Repeating ? batch.Rows.Select(r => r.Call.Page).Distinct().Count() : states.Count;
        var prefix = batch.Repeating ? $"{states.Count} {(states.Count == 1 ? "instance" : "instances")}   ·   " : "";
        Summary.Text = $"{prefix}{pages} {(pages == 1 ? "page" : "pages")}   ·   {count} incomplete";
        Notice(count > 0 ? "Incomplete rows can be applied as a draft. Hover over the row status for details." :
            "Apply changes to update the blueprint in one undo step.");
    }

    internal void Rebuild()
    {
        Rows.Children.Clear();
        checks.Clear();
        panels.Clear();
        searchable.Clear();
        states.Clear();
        missing.Clear();
        foreach (var row in batch.Rows)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Height = 70,
                Background = Ink(checks.Count % 2 == 0 ? "161C25" : "131922") };
            var box = new CheckBox { VerticalAlignment = VerticalAlignment.Center, Margin = new(13, 0, 12, 0),
                IsChecked = row.Selected, ToolTip = "Select " + row.Call.DisplayName };
            box.Click += (_, _) => { row.Selected = box.IsChecked == true; UpdateSelection(); };
            checks.Add(row, box);
            panels.Add(row, panel);
            searchable[row] = row.Call.DisplayName;
            var first = new DockPanel { Width = PageWidth };
            first.Children.Add(box);
            var name = Pair(row.Call.DisplayName, "", Mint);
            name.ToolTip = row.Call.DisplayName;
            states.Add(row, (TextBlock)name.Children[1]);
            first.Children.Add(name);
            panel.Children.Add(first);
            missing[row] = [];
            if (batch.Source != null && !batch.CanBind(row)) missing[row].Add("No unique Config page");
            foreach (var key in batch.Graph.Inputs.Keys) AddPort(panel, row, key, true);
            foreach (var key in batch.Graph.Outputs.Keys) AddPort(panel, row, key, false);
            foreach (var (key, p) in batch.Graph.Parameters) AddValue(panel, row, key, p);
            UpdateRow(row);
            Rows.Children.Add(panel);
        }
        FilterRows();
        UpdateSummary();
    }

    private void AddPort(Panel panel, InstanceBatch.Row row, string key, bool input)
    {
        var binding = (input ? row.Call.Inputs : row.Call.Outputs).GetValueOrDefault(key);
        var current = batch.Current(row, key, input);
        bool unresolved = binding == null || batch.Source != null && current is not { Unavailable: null };
        if (unresolved) missing[row].Add($"Select {key}");
        var title = current != null ? HardwareSelection.DisplayName(current.Channel) :
            unresolved ? "Select channel…" : binding!.Type;
        var detail = binding == null ? "Unbound" : binding.Type + "  ·  " + binding.Pin;
        searchable[row] += "\n" + title + "\n" + detail;
        string color = unresolved ? Amber : current?.Channel.Virtual == true ? "C5ACFF" : Gray;
        var b = new Button
        {
            Content = Pair(title, detail, color, unresolved ? Amber : "E1E9F5"),
            Background = Ink("212A37"), Width = PortWidth - 10, Padding = new(8, 6, 8, 6),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center,
            Margin = new(5, 0, 5, 0), ToolTip = batch.CanBind(row) ? title + "\n" + detail :
                "Load a project and choose a matching Config page to bind hardware."
        };
        b.Click += (_, _) => Try(() =>
        {
            if (!batch.CanBind(row)) throw new InvalidDataException("Load a Config project with this page before binding hardware.");
            var dialog = new HardwarePicker(this, $"{batch.Function}    /    Page {row.Call.DisplayName}",
                $"Choose {(input ? "input" : "output")}   ·   {key}", batch.Options(row, key, input));
            if (dialog.ShowDialog() != true || dialog.Result?.Option is not { Unavailable: null } choice) return;
            batch.Bind(row, key, input, choice);
            Rebuild();
        });
        panel.Children.Add(b);
    }

    private void AddValue(Panel panel, InstanceBatch.Row row, string key, Parameter p)
    {
        var cell = new Grid { Width = ValueWidth - 12, Margin = new(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        var field = new TextBox { Text = row.Values.GetValueOrDefault(key, ""), MinHeight = 34,
            VerticalContentAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(field, $"{row.Call.DisplayName} {key}");
        var hint = Text(p.Default.ValueKind == JsonValueKind.Undefined ? "Required" : p.Default.GetRawText(), Gray);
        hint.Margin = new(10, 0, 0, 0);
        hint.IsHitTestVisible = false;
        void Sync()
        {
            string? issue = batch.ParameterIssue(row, key);
            hint.Visibility = field.Text.Trim().Length == 0 && !field.IsKeyboardFocused ? Visibility.Visible : Visibility.Hidden;
            hint.Foreground = Ink(issue == null ? Gray : Amber);
            field.BorderBrush = Ink(issue == null ? "394656" : "BF874C");
            field.ToolTip = issue ?? (p.Type == SignalKind.Duration ? "Positive seconds" : p.Type == SignalKind.Number ? "Number" : "true or false");
        }
        field.IsKeyboardFocusedChanged += (_, _) => Sync();
        field.TextChanged += (_, _) =>
        {
            row.Values[key] = field.Text;
            row.MatchIssue = null;
            Sync();
            UpdateRow(row);
            UpdateSummary();
        };
        Sync();
        cell.Children.Add(field);
        cell.Children.Add(hint);
        panel.Children.Add(cell);
    }
}
