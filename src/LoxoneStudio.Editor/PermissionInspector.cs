using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using LoxoneStudio.Loxone;
using static LoxoneStudio.Editor.Palette;

namespace LoxoneStudio.Editor;

internal static class PermissionInspector
{
    internal sealed record Result(SecurityPrincipal[]? Draft, bool ManageGroups);
    private sealed record Option(string Label, int Value);
    private sealed record TargetRow(SecurityTarget Target)
    {
        public string Label => Target.Kind + " · " +
            (string.IsNullOrWhiteSpace(Target.Name) ? Target.Id : Target.Name);
    }

    internal static Result Show(Window owner, SecurityTarget[] targets, SecurityPrincipal[] directory, string? selected,
        bool offerGroupManagement = false, string? selectedTarget = null)
    {
        var people = directory.ToDictionary(p => p.Id);
        bool manageGroups = false;
        var dialog = new StudioDialog(owner, "Permission hierarchy",
            "Inspect each assignment and its membership path. Values are the native settings in the current draft.", 1050, 730);
        var layout = new Grid();
        layout.ColumnDefinitions.Add(new() { Width = new(0.9, GridUnitType.Star) });
        layout.ColumnDefinitions.Add(new() { Width = new(1.3, GridUnitType.Star) });
        dialog.Body.Child = layout;
        var left = new DockPanel { Margin = new(0, 0, 12, 0) };
        var right = new DockPanel();
        Grid.SetColumn(right, 1);
        layout.Children.Add(left);
        layout.Children.Add(right);
        var filters = new StackPanel();
        DockPanel.SetDock(filters, Dock.Top);
        left.Children.Add(filters);
        filters.Children.Add(StudioDialog.Text("User or group", "A8BDD9"));
        var principals = CollectionViewSource.GetDefaultView(directory.OrderBy(p => p.Group)
            .ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToArray());
        principals.GroupDescriptions.Add(new PropertyGroupDescription(nameof(SecurityPrincipal.Kind)));
        var principal = new ComboBox { ItemsSource = principals, DisplayMemberPath = "Name", Margin = new(0, 3, 0, 8) };
        var groupHeader = new FrameworkElementFactory(typeof(TextBlock));
        groupHeader.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Name"));
        groupHeader.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        groupHeader.SetValue(TextBlock.MarginProperty, new Thickness(6, 8, 4, 3));
        principal.GroupStyle.Add(new GroupStyle { HeaderTemplate = new DataTemplate { VisualTree = groupHeader } });
        filters.Children.Add(principal);
        var scope = new ComboBox { Margin = new(0, 3, 0, 6) };
        filters.Children.Add(scope);
        var advanced = new CheckBox { Content = "Show individual function overrides", Foreground = Ink("A8BDD9"),
            Margin = new(0, 0, 0, 6) };
        filters.Children.Add(advanced);
        void SetScopes(string preferred)
        {
            scope.ItemsSource = advanced.IsChecked == true
                ? new[] { "All scopes", "Rooms", "Categories", "Rights", "Functions" }
                : new[] { "Rooms", "Categories", "Rights" };
            scope.SelectedItem = preferred;
            if (scope.SelectedIndex < 0) scope.SelectedIndex = 0;
        }
        SetScopes(targets.FirstOrDefault(t => t.Id == selectedTarget)?.Kind ?? "Rooms");
        var search = new TextBox { ToolTip = "Filter permissions", Margin = new(0, 3, 0, 8) };
        filters.Children.Add(search);
        var list = new ListBox { DisplayMemberPath = nameof(TargetRow.Label), Background = Ink("202A35"),
            Foreground = Ink("E2EBF5") };
        left.Children.Add(list);
        var heading = StudioDialog.Text("Select a permission", "E2EBF5", 17);
        DockPanel.SetDock(heading, Dock.Top);
        right.Children.Add(heading);
        var resultPanel = new Border { Background = Ink("19232D"), BorderBrush = Ink("354657"),
            BorderThickness = new(1), CornerRadius = new(8), Padding = new(12), Margin = new(0, 3, 0, 10) };
        DockPanel.SetDock(resultPanel, Dock.Top);
        right.Children.Add(resultPanel);
        var tree = new TreeView { Background = Ink("202A35"), Foreground = Ink("E2EBF5") };
        right.Children.Add(tree);
        var lookup = targets.ToDictionary(t => t.Id);
        var web = targets.FirstOrDefault(t => t.PermissionType == 3);
        static string Outcome(int value) => value switch { 1 => "Allowed", -1 => "Restricted", _ => "No access" };
        static string OutcomeColor(int value) => value == 1 ? "70E4A1" : value == -1 ? "FF929C" : "F4BA78";
        SecurityTarget[] ControlsIn(SecurityTarget target) => targets.Where(t => t.Kind == "Functions" &&
            (target.Kind == "Rooms" ? t.RoomTarget : t.CategoryTarget) == target.Id).OrderBy(t => t.Name).ToArray();
        int ControlOutcome(SecurityTarget target, SecurityPrincipal person, SecurityPrincipal[] people, bool external)
        {
            if (web != null)
            {
                int prerequisite = NativeProject.Access(web.Id, person, people, external);
                if (prerequisite != 1) return prerequisite;
            }
            return NativeProject.ControlAccess(target, person, people, external);
        }
        void ResultPanel(SecurityTarget target, SecurityPrincipal person, SecurityPrincipal[] people)
        {
            if (target.Kind is "Rooms" or "Categories" && ControlsIn(target) is { Length: > 0 } controls)
            {
                var inside = controls.Select(t => ControlOutcome(t, person, people, false)).ToArray();
                var outside = controls.Select(t => ControlOutcome(t, person, people, true)).ToArray();
                static string Summary(int[] values)
                {
                    int allowed = values.Count(v => v == 1);
                    return allowed == values.Length ? "Allowed" : allowed > 0 ? "Partial access" :
                        values.Contains(-1) ? "Restricted" : "No access";
                }
                static string SummaryColor(int[] values) => values.All(v => v == 1) ? "70E4A1" :
                    values.Any(v => v == 1) ? "F4BA78" : values.Contains(-1) ? "FF929C" : "F4BA78";
                var panel = new StackPanel();
                string controlTitle = inside.All(v => v == 1) && outside.All(v => v == 1) ? "All controls allowed" :
                    inside.Any(v => v == 1) || outside.Any(v => v == 1) ? "Partial access" :
                    inside.Contains(-1) || outside.Contains(-1) ? "Controls restricted" : "No control access";
                panel.Children.Add(StudioDialog.Text("CONTROL RESULT  ·  " + controlTitle,
                    controlTitle == "All controls allowed" ? "70E4A1" : controlTitle == "Controls restricted" ? "FF929C" : "F4BA78", 20));
                panel.Children.Add(StudioDialog.Text($"Internal  ·  {Summary(inside)}  ·  {inside.Count(v => v == 1)} / {controls.Length} controls",
                    SummaryColor(inside), 16));
                panel.Children.Add(StudioDialog.Text($"External  ·  {Summary(outside)}  ·  {outside.Count(v => v == 1)} / {controls.Length} controls",
                    SummaryColor(outside), 16));
                string ScopeResult(bool external) => Outcome(NativeProject.Access(target.Id, person, people, external));
                panel.Children.Add(StudioDialog.Text($"Selected {target.Kind.TrimEnd('s').ToLowerInvariant()} permission  ·  Internal {ScopeResult(false)}  ·  External {ScopeResult(true)}",
                    "B8C8DC", 13));
                panel.Children.Add(StudioDialog.Text("Room and category restrictions block matching controls in Studio's estimate. Expand Control results below.", "B8C8DC", 13));
                panel.Children.Add(StudioDialog.Text("Studio estimate · verify native deny behavior in Config.", "FFCA83", 12));
                resultPanel.Child = panel;
                return;
            }
            bool control = target.Kind == "Functions";
            int Evaluate(bool external) => control ? ControlOutcome(target, person, people, external) :
                NativeProject.Access(target.Id, person, people, external);
            int internalResult = Evaluate(false), externalResult = Evaluate(true);
            var content = new StackPanel();
            string title = internalResult != externalResult && (internalResult == 1 || externalResult == 1) ? "Partial access" :
                internalResult == 1 ? "Access allowed" : internalResult == -1 || externalResult == -1 ? "Access restricted" : "No access";
            content.Children.Add(StudioDialog.Text("RESULT  ·  " + title, OutcomeColor(
                internalResult == externalResult ? internalResult : 0), 20));
            var outcomes = new StackPanel { Orientation = Orientation.Horizontal };
            outcomes.Children.Add(StudioDialog.Text("Internal  ·  " + Outcome(internalResult), OutcomeColor(internalResult), 16));
            outcomes.Children.Add(StudioDialog.Text("External  ·  " + Outcome(externalResult), OutcomeColor(externalResult), 16));
            content.Children.Add(outcomes);
            content.Children.Add(StudioDialog.Text(control
                ? "Control result includes web access, function, room and category assignments."
                : "Result for this " + target.Kind.TrimEnd('s').ToLowerInvariant() +
                  " permission. Individual controls may have additional access paths.", "B8C8DC", 13));
            content.Children.Add(StudioDialog.Text("Studio estimate · verify native deny behavior in Config.", "FFCA83", 12));
            resultPanel.Child = content;
        }
        void Trace()
        {
            tree.Items.Clear();
            if (principal.SelectedItem is not SecurityPrincipal p || list.SelectedItem is not TargetRow row)
            {
                resultPanel.Child = StudioDialog.Text("Select a permission to see its result.", "A5B6CE");
                return;
            }
            p = people[p.Id];
            var currentDirectory = people.Values.ToArray();
            var (paths, truncated) = NativeProject.PermissionPaths(p, currentDirectory);
            var target = row.Target;
            heading.Text = row.Label;
            ResultPanel(target, p, currentDirectory);
            var scopes = new List<SecurityTarget> { target };
            foreach (string? id in new[] { target.RoomTarget, target.CategoryTarget,
                targets.FirstOrDefault(t => t.PermissionType == 3)?.Id })
                if (id != null && lookup.TryGetValue(id, out var related) && !scopes.Any(t => t.Id == id))
                    scopes.Add(related);
            foreach (var t in scopes)
            {
                string Estimate(bool external) => NativeProject.Access(t.Id, p, currentDirectory, external) switch
                {
                    1 => "allowed", -1 => "restricted", _ => "unset"
                };
                var result = new StackPanel { Orientation = Orientation.Horizontal };
                result.Children.Add(StudioDialog.Text(t.Kind + " · " + t.Name + "   ·   Scope permission ", "DCE8F6"));
                foreach (bool external in new[] { false, true })
                {
                    string value = Estimate(external);
                    result.Children.Add(StudioDialog.Text((external ? "External " : "Internal ") + value,
                        value == "allowed" ? "70E4A1" : value == "restricted" ? "FF929C" : "A5B6CE"));
                }
                var branch = new TreeViewItem { Header = result, IsExpanded = true };
                tree.Items.Add(branch);
                var nodes = new Dictionary<string, TreeViewItem>();
                foreach (var path in paths)
                {
                    var chain = path.Principals;
                    string key = string.Join("/", chain.Select(x => x.Id));
                    var current = people[chain[^1].Id];
                    string? parentKey = chain.Length > 1 ? string.Join("/", chain.Take(chain.Length - 1).Select(x => x.Id)) : null;
                    int raw = current.Permissions.GetValueOrDefault(t.Id);
                    var header = new StackPanel { Orientation = Orientation.Horizontal };
                    header.Children.Add(StudioDialog.Text((chain.Length == 1 ? "Selected · " : "Parent group · ") +
                        current.Name + (current.FullAccess ? " · full access" : "") + (path.Cycle ? " · cycle" : ""),
                        raw == 16 ? "FF929C" : raw is 1 or 2 or 3 ? "70E4A1" : "A5B6CE"));
                    var options = new List<Option> { new("Unset", 0), new("Internal", 1), new("External", 2),
                        new("Both", 3), new("Restricted", 16) };
                    if (!options.Any(o => o.Value == raw)) options.Add(new("Unknown (" + raw + ")", raw));
                    var choice = new ComboBox { ItemsSource = options, DisplayMemberPath = "Label", Width = 110,
                        Margin = new(0, 2, 4, 2), IsEnabled = !current.FullAccess,
                        SelectedItem = options.First(o => o.Value == raw),
                        ToolTip = chain.Length == 1 ? "Direct setting" : "Changes this group for all its members" };
                    choice.SelectionChanged += (_, _) =>
                    {
                        if (choice.SelectedItem is not Option option || option.Value == raw) return;
                        var latest = people[current.Id];
                        var permissions = new Dictionary<string, int>(latest.Permissions);
                        if (option.Value == 0) permissions.Remove(t.Id); else permissions[t.Id] = option.Value;
                        people[current.Id] = latest with { Permissions = permissions };
                        Trace();
                    };
                    header.Children.Add(choice);
                    var item = new TreeViewItem
                    {
                        Header = header,
                        IsExpanded = true,
                        Foreground = Ink("E2EBF5")
                    };
                    if (parentKey != null && nodes.TryGetValue(parentKey, out var parent)) parent.Items.Add(item);
                    else branch.Items.Add(item);
                    nodes[key] = item;
                }
            }
            if (target.Kind is "Rooms" or "Categories")
            {
                var controls = ControlsIn(target);
                var results = controls.Select(t => (Target: t, Internal: ControlOutcome(t, p, currentDirectory, false),
                    External: ControlOutcome(t, p, currentDirectory, true))).ToArray();
                var branch = new TreeViewItem { Header = $"Control results · {results.Count(r => r.Internal == 1)} internal allowed / {results.Length} controls",
                    IsExpanded = false, Foreground = Ink("DCE8F6") };
                tree.Items.Add(branch);
                foreach (var r in results.Take(250))
                {
                    var item = new TreeViewItem { Header = StudioDialog.Text(
                        $"{r.Target.Name}  ·  Internal {Outcome(r.Internal)}  ·  External {Outcome(r.External)}",
                        OutcomeColor(r.Internal), 13), ToolTip = "Double-click to inspect this control" };
                    if (r.Target.RoomTarget is string room && NativeProject.Access(room, p, currentDirectory) < 0)
                        item.ToolTip = "Room restriction blocks this control. Double-click to inspect.";
                    else if (r.Target.CategoryTarget is string category && NativeProject.Access(category, p, currentDirectory) < 0)
                        item.ToolTip = "Category restriction blocks this control. Double-click to inspect.";
                    item.MouseDoubleClick += (_, e) =>
                    {
                        e.Handled = true;
                        search.Text = "";
                        scope.SelectedItem = "Functions";
                        list.SelectedItem = list.Items.Cast<TargetRow>().FirstOrDefault(x => x.Target.Id == r.Target.Id);
                        list.ScrollIntoView(list.SelectedItem);
                    };
                    branch.Items.Add(item);
                }
                if (results.Length > 250) branch.Items.Add(StudioDialog.Text("First 250 controls shown.", "FFCA83"));
            }
            if (truncated) tree.Items.Add(StudioDialog.Text("Some paths were omitted because the hierarchy is very large.", "FFCA83"));
            tree.Items.Add(StudioDialog.Text("Parent edits affect all group members. Results are Studio estimates. Verify native deny behavior in Config.", "FFCA83"));
        }
        void Filter()
        {
            string kind = (string)scope.SelectedItem;
            string query = search.Text.Trim();
            list.ItemsSource = targets.Where(t => kind == "All scopes" || t.Kind == kind)
                .Select(t => new TargetRow(t)).Where(r => r.Label.Contains(query, StringComparison.CurrentCultureIgnoreCase))
                .OrderBy(r => r.Label).ToArray();
            list.SelectedIndex = list.Items.Count > 0 ? 0 : -1;
            Trace();
        }
        principal.SelectionChanged += (_, _) => Trace();
        list.SelectionChanged += (_, _) => Trace();
        scope.SelectionChanged += (_, _) => Filter();
        void ChangeAdvanced()
        {
            string preferred = scope.SelectedItem as string ?? "Rooms";
            SetScopes(preferred);
            Filter();
        }
        advanced.Checked += (_, _) => ChangeAdvanced();
        advanced.Unchecked += (_, _) => ChangeAdvanced();
        search.TextChanged += (_, _) => Filter();
        principal.SelectedItem = directory.FirstOrDefault(p => p.Id == selected) ?? directory.FirstOrDefault();
        Filter();
        if (selectedTarget != null)
            list.SelectedItem = list.Items.Cast<TargetRow>().FirstOrDefault(r => r.Target.Id == selectedTarget) ?? list.SelectedItem;
        dialog.ActionButton(dialog.Actions, "Reset function overrides…", () =>
        {
            var current = people.Values.ToArray();
            var reset = NativeProject.ResetFunctionPermissions(current, targets);
            int count = current.Sum(p => p.Permissions.Count - reset.First(q => q.Id == p.Id).Permissions.Count);
            if (count == 0) { dialog.Status.Text = "No editable function overrides to reset."; return; }
            if (MessageBox.Show(dialog, $"Clear {count} individual function assignments for all users and groups?\n" +
                "Room, category and web permissions will remain unchanged. Full-access groups are preserved.",
                "Reset function overrides", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            foreach (var p in reset) people[p.Id] = p;
            Trace();
            dialog.Status.Text = $"Cleared {count} assignments in the draft. Save draft to keep the changes.";
        });
        dialog.ActionButton(dialog.Actions, "Save draft", () => { dialog.DialogResult = true; }, true);
        if (offerGroupManagement)
            dialog.ActionButton(dialog.Actions, "Manage groups", () => { manageGroups = true; dialog.DialogResult = true; });
        return dialog.ShowDialog() == true
            ? new(people.Values.ToArray(), manageGroups) : new(null, false);
    }
}
