using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;
using LoxoneStudio.Loxone;
using static LoxoneStudio.Editor.Palette;
using static LoxoneStudio.Editor.StudioDialog;

namespace LoxoneStudio.Editor;

public partial class MainWindow
{
    private void DeviceAppLink(string selection, string? reference)
    {
        var project = Scene!.Project;
        if (reference == null || project.Index.Objects.GetValueOrDefault(reference)?.ReferenceId is not string id) return;
        AppSettingsLink(selection, id);
    }

    private void AppSettingsLink(string selection, string? id)
    {
        var project = Scene!.Project;
        if (id == null || !project.Index.Objects.TryGetValue(id, out var device) || project.PresentationOf(id) == null ||
            device.PageId == null && !project.Hardware.Channels.Any(c => c.Id == id)) return;
        var button = Btn(Inspector, "", () =>
        {
            Flush();
            NativeSettingsDialog(selection, id, true).ShowDialog();
        }, bg: "23313F", tip: "App presentation for the underlying signal in every room.");
        button.Tag = "device-app:" + id;
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Content = Text("App presentation  →  " + device.Title, Mint, 13);
    }

    private void NativeSettingsLinks(string selection, IEnumerable<string> ids)
    {
        var scene = Scene!;
        var wanted = ids.ToHashSet();
        var call = scene.Blocks[selection].Call;
        var exposed = call?.Graph.Blocks.Where(b => b.ConfigurationExposed && call.Blocks.ContainsKey(b.Path))
            .ToDictionary(b => call.Blocks[b.Path], b => b.ConfigurationCaption);
        if (exposed != null) wanted.IntersectWith(exposed.Keys);
        if (wanted.Count == 0) return;
        bool first = true;
        foreach (var node in scene.Project.CopyPage(PageId).Elements("C").Where(n => wanted.Contains((string)n.Attribute("U")!)))
        {
            var id = (string)node.Attribute("U")!;
            var obj = scene.Project.Index.Objects[id];
            bool app = node.Element("IoData") != null;
            bool timer = WeeklySchedule.Has(node);
            if (!app && !timer && !node.Elements("Co").Any(c => NativeProperties.Setting(obj.Type, (string)c.Attribute("K")!) != null)) continue;
            if (first) Heading(Inspector, call == null ? "Native settings & app" : "Exposed configuration");
            first = false;
            var caption = exposed?.GetValueOrDefault(id);
            var button = Btn(Inspector, "", () =>
            {
                Flush();
                if (Scene!.Owners.GetValueOrDefault(id) != selection)
                    throw new InvalidDataException("The selected controller changed. Select the block again.");
                NativeSettingsDialog(selection, id).ShowDialog();
            }, bg: "23313F", tip: obj.Title + "\nEdit this block only. Shared function definitions stay unchanged.");
            button.Tag = "settings:" + id;
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            var panel = new StackPanel();
            panel.Children.Add(Text((caption ?? BlockNames.Display(obj.Type)) + "   →", Mint, 13));
            if (selection != id || wanted.Count > 1)
                panel.Children.Add(Text(caption == null ? obj.Title : BlockNames.Display(obj.Type) + " · " + obj.Title, "C6D3E5", 12));
            if (app) panel.Children.Add(Text(AppPresentation.Read(node, "Visu") == "true" ? "Shown in app" : "Hidden in app", Gray, 12));
            button.Content = panel;
            if (timer)
            {
                var schedule = Btn(Inspector, "Weekly schedule…", () =>
                {
                    Flush();
                    if (Scene!.Owners.GetValueOrDefault(id) != selection)
                        throw new InvalidDataException("Select the controller again.");
                    ScheduleDialog(selection, id).ShowDialog();
                }, Mint, "23313F", "\uE787", "Edit this controller’s week. Special modes stay in Config.");
                schedule.Tag = "schedule:" + id;
            }
        }
    }

    internal StudioDialog NativeSettingsDialog(string selection, string id, bool shared = false)
    {
        var scene = Scene!;
        var obj = scene.Project.Index.Objects[id];
        var page = obj.PageId;
        var node = shared ? scene.Project.PresentationOf(id)! :
            scene.Project.CopyPage(page!).Elements("C").Single(n => (string?)n.Attribute("U") == id);
        var baseline = HeatingUpgrade.Materialize(original!, doc.Program);
        var source = baseline.PresentationOf(id);
        var call = scene.Blocks[selection].Call;
        var controlled = call?.Graph.Blocks.Where(b => call.Blocks.GetValueOrDefault(b.Path) == id)
            .SelectMany(b => b.Settings.Keys).ToHashSet() ?? [];
        var fields = node.Elements("Co").Select(c => (Pin: c, Key: (string)c.Attribute("K")!))
            .Where(p => NativeProperties.Setting(obj.Type, p.Key) != null).ToArray();
        bool app = node.Element("IoData") != null;
        bool parameters = fields.Length > 0;
        var dialog = new StudioDialog(this, BlockNames.Display(obj.Type) + "   /   " + obj.Title,
            shared ? "Shared signal   ·   Changes affect this device everywhere it is used." :
            "Config page " + scene.Project.Index.Objects[page!].Title +
            (call == null ? "" : "   ·   " + call.Name) + "   ·   Changes apply to this block only.",
            app && parameters ? 980 : 590, 790);
        dialog.Status.Text = "Apply updates the Blueprint. Save keeps your changes.";
        var grid = new Grid();
        dialog.Body.Child = grid;
        StackPanel Column(string title, double weight)
        {
            var content = new StackPanel();
            content.Children.Add(Text(title, Mint, 17));
            var frame = new Border { Background = Ink("1D2632"), Padding = new(16, 10, 10, 14), CornerRadius = new(7),
                Margin = new(grid.Children.Count == 0 ? 0 : 12, 0, 0, 0), Child = Scroll(content) };
            Grid.SetColumn(frame, grid.Children.Count);
            grid.ColumnDefinitions.Add(new() { Width = new(weight, GridUnitType.Star) });
            grid.Children.Add(frame);
            return content;
        }

        var save = new List<Action<PageDesign>>();
        var presentation = new List<Action<Dictionary<string, string>>>();
        var reset = new List<Action>();
        if (app)
        {
            var left = Column("App presentation", .86);
            void Field(string key, string tip, Dictionary<string, string>? options = null, bool flag = false)
            {
                var before = AppPresentation.Read(node, key) ?? "";
                string inherited = source == null ? "" : AppPresentation.Read(source, key) ?? "";
                var caption = AppPresentation.Fields[key];
                Control control;
                Func<string> read;
                if (flag)
                {
                    var toggle = new CheckBox { Content = caption, IsChecked = before == "true", Foreground = Ink("EBF2FF"),
                        FontSize = 14, Margin = new(0, 12, 0, 6) };
                    control = toggle;
                    read = () => toggle.IsChecked == true ? "true" : "";
                    reset.Add(() => toggle.IsChecked = inherited == "true");
                }
                else
                {
                    var label = Text(caption, "B6C2D3", 13);
                    label.Margin = new(0, 9, 0, 5);
                    label.ToolTip = tip;
                    left.Children.Add(label);
                    if (options != null)
                    {
                        options.TryAdd(before, "Config · " + before);
                        options.TryAdd(inherited, "Config · " + inherited);
                        var pick = new ComboBox { ItemsSource = options, DisplayMemberPath = "Value", SelectedValuePath = "Key",
                            SelectedValue = before, MinHeight = 32 };
                        pick.SetResourceReference(StyleProperty, "HousePicker");
                        control = pick;
                        read = () => (string?)pick.SelectedValue ?? before;
                        reset.Add(() => pick.SelectedValue = inherited);
                    }
                    else
                    {
                        var input = new TextBox { Text = before };
                        control = input;
                        read = () => input.Text;
                        reset.Add(() => input.Text = inherited);
                    }
                }
                control.Tag = "App." + key;
                control.ToolTip = tip;
                left.Children.Add(control);
                presentation.Add(entries =>
                {
                    var value = read();
                    if (value == before || flag && before == "false" && value == "") return;
                    string name = page == null ? key : "App." + key;
                    if (value == inherited) entries.Remove(name);
                    else entries[name] = value;
                });
            }

            Dictionary<string, string> Assignments(string type)
            {
                var options = new Dictionary<string, string> { [""] = "Unassigned" };
                foreach (var item in scene.Project.Index.Objects.Values.Where(n => n.Type == type).OrderBy(n => n.Title))
                    options.Add(item.Id, item.Title);
                return options;
            }
            Field("Visu", "Include this control in the Loxone app. Existing access permissions still apply.", flag: true);
            Field("Desc", "Description used in the app. Clear to use the native block title.");
            left.Children.Add(Text("Block title   ·   " + obj.Title, Gray, 12));
            Field("Pr", "Room from the Config project, independent of Studio pages.", Assignments("Place"));
            Field("Cr", "Category used by the app to group this control.", Assignments("Category"));
            var icons = new Dictionary<string, string> { [""] = "Default icon" };
            foreach (var (icon, name) in baseline.AppIcons.OrderBy(p => p.Value))
                icons[icon] = name + "   ·   " + icon[..Math.Min(8, icon.Length)];
            Field("IconV", "Reuse a project icon. Each entry names an existing example or a custom icon.", icons);
            Field("UseInFav", "Include this control in favourites.", flag: true);
            var ratings = new Dictionary<string, string> { [""] = "Default" };
            for (int i = 0; i <= 10; i++) ratings[i.ToString(CultureInfo.InvariantCulture)] = i.ToString(CultureInfo.InvariantCulture);
            Field("Rating", "Native Config rating from 0 to 10. Higher ratings have greater priority.", ratings);
            if (node.Element("Display") != null)
            {
                Field("Unit", "Native display template, for example <v.1> °C. Leave the existing template for custom displays.");
                Field("StateOnly", "Display the state without controls. Turning this off may allow direct device control.", flag: true);
            }
            left.Children.Add(Text("User and group permissions stay in Config.", Gray, 12));
        }

        if (parameters)
        {
            var right = Column("Controller settings", 1.14);
            right.Children.Add(Text("Clear a value to use Config. Hover a label for units and details.", Gray, 12));
            var filter = new TextBox { ToolTip = "Filter by setting name or Config key", Margin = new(0, 6, 6, 9) };
            right.Children.Add(Text("Find a setting", "B6C2D3", 12));
            right.Children.Add(filter);
            var rows = new List<(DockPanel Row, string Search)>();
            foreach (var (pin, key) in fields)
            {
                var spec = NativeProperties.Setting(obj.Type, key)!;
                var token = (string)pin.Attribute("U")!;
                string value = (string?)pin.Attribute("Def") ?? "";
                string inherited = baseline.Index.Connectors.GetValueOrDefault(token)?.DefaultValue ?? "";
                bool wired = pin.Elements("In").Any();
                bool locked = wired || controlled.Contains(key);
                var row = new DockPanel { Margin = new(0, 4, 6, 4) };
                rows.Add((row, spec.Caption + " " + key));
                right.Children.Add(row);
                var panel = new DockPanel { Width = spec.Options != null ? 188 : 140, VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(panel, Dock.Right);
                row.Children.Add(panel);
                if (spec.Unit != "")
                {
                    var unit = Text(spec.Unit, Gray, 12);
                    unit.Margin = new(6, 0, 0, 0);
                    unit.MinWidth = 34;
                    DockPanel.SetDock(unit, Dock.Right);
                    panel.Children.Add(unit);
                }
                var box = PropertyInput.Create(key, spec, value, _ => { });
                box.IsEnabled = !locked;
                panel.Children.Add(box);
                var labels = new StackPanel();
                labels.Children.Add(Text(spec.Caption, "DCE8F6", 13));
                var hint = wired ? "Wired in Config" : locked ? "Set by function" : inherited == "" ? "Config default" : "Config · " + spec.Format(inherited);
                labels.Children.Add(Text(hint, Gray, 11));
                labels.ToolTip = spec.Hint(key);
                row.Children.Add(labels);
                if (locked) continue;
                var before = PropertyInput.Read(box);
                reset.Add(() =>
                {
                    if (box is ComboBox combo) combo.SelectedValue = "";
                    else ((TextBox)box).Text = inherited;
                });
                save.Add(d =>
                {
                    var next = PropertyInput.Read(box).Replace(',', '.');
                    if (next == before) return;
                    if (next == "" || next == inherited) d.Defaults.Remove(token);
                    else
                    {
                        if (!decimal.TryParse(next, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                            throw new InvalidDataException($"Enter a number for {spec.Caption}.");
                        spec.Validate(key, number);
                        d.Defaults[token] = next;
                    }
                });
            }
            filter.TextChanged += (_, _) =>
            {
                foreach (var (row, search) in rows)
                    row.Visibility = search.Contains(filter.Text.Trim(), StringComparison.OrdinalIgnoreCase) ? Visibility.Visible : Visibility.Collapsed;
            };
        }

        dialog.ActionButton(dialog.Actions, "Reset to Config", () => { foreach (var restore in reset) restore(); });
        dialog.ActionButton(dialog.Actions, "Apply", () =>
        {
            ChangePages(() =>
            {
                if (page == null)
                {
                    var changes = new Dictionary<string, string>(doc.Program.DevicePresentation?.GetValueOrDefault(id) ?? []);
                    foreach (var edit in presentation) edit(changes);
                    doc.SetDevicePresentation(id, changes);
                    return;
                }
                var design = doc.Design(page);
                var values = new Dictionary<string, string>(design.BlockProperties?.GetValueOrDefault(id) ?? []);
                foreach (var edit in presentation) edit(values);
                if (values.Count > 0) (design.BlockProperties ??= [])[id] = values;
                else if (design.BlockProperties?.Remove(id) == true && design.BlockProperties.Count == 0)
                    design.BlockProperties = null;
                foreach (var edit in save) edit(design);
            });
            dialog.Close();
            ShowBlueprint(nativePage!, selection, false);
        }, true);
        return dialog;
    }
}
