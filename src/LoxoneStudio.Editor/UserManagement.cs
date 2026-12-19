using System.IO;
using System.Windows;
using System.Windows.Controls;
using LoxoneStudio.Loxone;
using static LoxoneStudio.Editor.Palette;

namespace LoxoneStudio.Editor;

public partial class MainWindow
{
    private void SaveSecurity(SecurityPrincipal[] desired)
    {
        var baseline = CheckedSource().ReadSecurity();
        bool changed = baseline.Length != desired.Length ||
            baseline.Any(p => !NativeProject.SamePrincipal(p, desired.FirstOrDefault(d => d.Id == p.Id)));
        Edit(() => doc.SetSecurity(changed ? new SecurityPlan(baseline, desired) : null));
    }

    private SecurityPrincipal[] UserDraft(NativeProject source)
    {
        var baseline = source.ReadSecurity();
        return doc.Program.Security is { } plan
            ? NativeProject.MergeSecurity(plan, baseline, name => MessageBox.Show(this,
                $"Permissions for {name} changed in Config and Studio. Keep Studio's changes for this entry?\nChoose No to keep Config's version.",
                "Review permission conflict", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            : baseline;
    }

    private void ShowUsers()
    {
        Flush();
        if (original == null && !LoadProject()) return;
        var source = CheckedSource();
        var desired = UserDraft(source);
        if (desired.Length == 0) throw new InvalidDataException("This project has no users or groups.");
        var result = PermissionInspector.Show(this, source.SecurityTargets(), desired, null, true);
        if (result.Draft == null) return;
        source.ApplySecurity(new(source.ReadSecurity(), result.Draft));
        SaveSecurity(result.Draft);
        if (result.ManageGroups) ManageUsers();
    }

    private void ManageUsers()
    {
        Flush();
        var source = CheckedSource();
        var baseline = source.ReadSecurity();
        var desired = UserDraft(source);
        if (desired.Length == 0) throw new InvalidDataException("This project has no users or groups.");
        var people = desired.ToDictionary(p => p.Id);
        var targets = source.SecurityTargets();
        var dialog = new StudioDialog(this, "Users & groups",
            "Manage groups, memberships and access in the workspace. Create user accounts and configure credentials in Loxone Config.", 850, 690);
        var layout = new DockPanel();
        dialog.Body.Child = layout;
        var top = new StackPanel();
        DockPanel.SetDock(top, Dock.Top);
        layout.Children.Add(top);
        var principal = new ComboBox { ItemsSource = desired.OrderBy(p => p.Name).ToArray(),
            DisplayMemberPath = "Name", Margin = new(0, 4, 0, 9) };
        top.Children.Add(StudioDialog.Text("User or group"));
        top.Children.Add(principal);
        var create = new DockPanel { Margin = new(0, 0, 0, 8) };
        var groupName = new TextBox { ToolTip = "Name for a new group", MinWidth = 160 };
        var add = new Button { Content = "Add group", Margin = new(8, 0, 0, 0) };
        DockPanel.SetDock(add, Dock.Right);
        create.Children.Add(add);
        create.Children.Add(groupName);
        top.Children.Add(create);
        add.Click += (_, _) =>
        {
            string name = groupName.Text.Trim();
            if (name.Length == 0 || name.Contains(',') || name.Any(char.IsControl) ||
                people.Values.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                dialog.Status.Text = "Enter a unique group name without commas or control characters.";
                return;
            }
            string id = NativeEmitter.StableId("security", Guid.NewGuid().ToString("N"), "group");
            people.Add(id, new(id, name, true, [], new()));
            principal.ItemsSource = people.Values.OrderBy(p => p.Name).ToArray();
            principal.SelectedItem = people[id];
            groupName.Clear();
            dialog.Status.Text = "New group added to the draft.";
        };
        var section = new ComboBox { ItemsSource = new[] { "Membership", "Rooms", "Categories", "Rights" },
            SelectedIndex = 0, Margin = new(0, 4, 0, 8) };
        top.Children.Add(section);
        var filter = new TextBox { Margin = new(0, 0, 0, 8), ToolTip = "Filter entries" };
        top.Children.Add(filter);
        var rows = new StackPanel();
        layout.Children.Add(StudioDialog.Scroll(rows));
        SecurityPrincipal? Selected() => principal.SelectedItem is SecurityPrincipal p ? people[p.Id] : null;
        void Refresh()
        {
            rows.Children.Clear();
            if (Selected() is not { } p) return;
            string query = filter.Text.Trim();
            if ((string)section.SelectedItem == "Membership")
            {
                rows.Children.Add(StudioDialog.Text(p.Group ? "Members of this group" : "Groups containing this user", "9BB4D7"));
                foreach (var other in people.Values.Where(q => q.Id != p.Id && (p.Group || q.Group))
                    .OrderBy(q => q.Name).Where(q => q.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)))
                {
                    var group = p.Group ? p : other;
                    string child = p.Group ? other.Id : p.Id;
                    var check = new CheckBox { Content = other.Name + (other.Group ? "  ·  Group" : "  ·  User"),
                        Foreground = Ink("E2EBF5"), IsChecked = group.Members.Contains(child), Margin = new(5) };
                    check.Click += (_, _) =>
                    {
                        var current = people[group.Id];
                        var members = current.Members.ToHashSet();
                        if (check.IsChecked == true) members.Add(child); else members.Remove(child);
                        people[group.Id] = current with { Members = members.Order().ToArray() };
                    };
                    rows.Children.Add(check);
                }
                return;
            }
            string kind = (string)section.SelectedItem;
            foreach (var target in targets.Where(t => t.Kind == kind && t.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase))
                .OrderBy(t => t.Name))
            {
                var row = new DockPanel { Margin = new(3, 3, 3, 3), LastChildFill = true };
                var choice = new ComboBox { Width = 165, ItemsSource = new[] { "Inherited / unset", "Internal", "External", "Both", "Restricted" } };
                choice.IsEnabled = !p.FullAccess;
                choice.SelectedIndex = p.Permissions.GetValueOrDefault(target.Id) switch { 1 => 1, 2 => 2, 3 => 3, 16 => 4, _ => 0 };
                choice.ToolTip = "Direct permission. Group permissions may also apply.";
                choice.SelectionChanged += (_, _) =>
                {
                    var current = people[p.Id];
                    var permissions = new Dictionary<string, int>(current.Permissions);
                    int value = choice.SelectedIndex switch { 1 => 1, 2 => 2, 3 => 3, 4 => 16, _ => 0 };
                    if (value == 0) permissions.Remove(target.Id); else permissions[target.Id] = value;
                    people[p.Id] = current with { Permissions = permissions };
                };
                DockPanel.SetDock(choice, Dock.Right);
                row.Children.Add(choice);
                row.Children.Add(StudioDialog.Text(target.Name));
                rows.Children.Add(row);
            }
        }
        principal.SelectionChanged += (_, _) => Refresh();
        section.SelectionChanged += (_, _) => Refresh();
        filter.TextChanged += (_, _) => Refresh();
        principal.SelectedIndex = 0;
        dialog.ActionButton(dialog.Actions, "Permission hierarchy", () =>
        {
            var result = PermissionInspector.Show(dialog, targets, people.Values.ToArray(), Selected()?.Id);
            if (result.Draft == null) return;
            foreach (var p in result.Draft) people[p.Id] = p;
            Refresh();
        });
        dialog.ActionButton(dialog.Actions, "Save permissions", () =>
        {
            var result = people.Values.OrderBy(p => p.Id, StringComparer.Ordinal).ToArray();
            var candidate = new SecurityPlan(baseline, result);
            // Validate native references and group cycles before saving.
            source.ApplySecurity(candidate);
            SaveSecurity(result);
            dialog.DialogResult = true;
        }, true);
        dialog.ShowDialog();
    }
}
