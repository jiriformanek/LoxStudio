using System.Windows;
using System.Windows.Controls;
using LoxoneStudio.Core;
using LoxoneStudio.Loxone;
using static LoxoneStudio.Editor.Palette;
using static LoxoneStudio.Editor.StudioDialog;

namespace LoxoneStudio.Editor;

public partial class MainWindow
{
    private Action<PageDesign>? LightChoice(PageFunction call)
    {
        var outputs = call.Definition.Outputs.Where(p => p.Value is SignalKind.Boolean or SignalKind.Number &&
            !call.Graph.InactiveOutputs.Contains(p.Key)).Select(p => p.Key).ToArray();
        bool lighting = call.Definition.Category?.Equals("Lighting", StringComparison.OrdinalIgnoreCase) == true ||
            call.Graph.Blocks.Any(b => RoomSections.Controller(b.NativeType) == "Lights");
        if (!lighting && call.Graph.Blocks.Any(b => b.NativeType is "AutoJalousie" or "CentralShade")) return null;
        return LightChoice(call.Id, outputs, lighting);
    }

    private Action<PageDesign>? LightChoice(string id, string[] outputs, bool lighting)
    {
        if (outputs.Length == 0) return null;
        var current = Design.LightTargets?.GetValueOrDefault(id);
        var choices = new Dictionary<string, string> { [""] = "Existing wiring only" };
        var targets = new Dictionary<string, (LightTarget Link, RoomItem[] Members)>();
        string initial = "";
        foreach (var room in Rooms.Where(r => r.Sections.ContainsKey(PageId)))
        {
            void Add(string id, bool group)
            {
                var link = new LightTarget(room.Id, id, group, "");
                var (name, members) = link.Resolve(doc.Program, PageId);
                var key = (group ? "group:" : "light:") + room.Id + "/" + id;
                choices[key] = (group ? "Group · " : "Light · ") + name + "  /  " + room.Name;
                targets[key] = (link, members);
                if (current?.Room == room.Id && current.Item == id && current.Group == group) initial = key;
            }
            foreach (var light in (room.Items ?? []).Where(i => i.Kind == "Lights")) Add(light.Id, false);
            foreach (var group in room.LightGroups ?? []) Add(group.Id, true);
        }
        if (targets.Count == 0 && !lighting) return null;
        var panel = new StackPanel();
        var box = new Expander { Header = "Light or group", IsExpanded = lighting || current != null,
            Content = panel, Margin = new(0, 9, 0, 6), Foreground = Ink(Mint) };
        Inspector.Children.Add(box);
        if (targets.Count == 0)
        {
            panel.Children.Add(Text("Place lights and apply Room layout to select a light or group here.", Gray, 12));
            return null;
        }
        var pick = new ComboBox { ItemsSource = choices, DisplayMemberPath = "Value", SelectedValuePath = "Key",
            SelectedValue = initial, Tag = "Light target", Margin = new(0, 6, 0, 0) };
        var port = new ComboBox { ItemsSource = outputs, SelectedItem = current?.Output ?? outputs.First(),
            ToolTip = "Output to send to every selected light" };
        foreach (var combo in new[] { pick, port })
        {
            combo.SetResourceReference(StyleProperty, "HousePicker");
            combo.SelectionChanged += (_, _) => { pending = true; UpdateTitle(); };
        }
        panel.Children.Add(pick);
        var preview = new StackPanel();
        panel.Children.Add(preview);
        void Preview(bool suggest)
        {
            preview.Children.Clear();
            if (pick.SelectedValue is not string key || !targets.TryGetValue(key, out var selection)) return;
            preview.Children.Add(Text("Send this output to each light", Mint, 12));
            preview.Children.Add(port);
            var matches = new HashSet<string>();
            foreach (var light in selection.Members)
            {
                var index = Scene!.Project.Index;
                string? slot = LightTarget.Reference(light, index);
                string target = slot == null || !index.Objects.TryGetValue(slot, out var obj) ? "Link in Room layout" :
                    obj.ParentId != PageId ? "Different Config page" : BlueprintCanvas.BlockTitle(index, obj);
                if (slot != null && NativeSurface.Selected is string selected && Scene.Blocks.TryGetValue(selected, out var block))
                {
                    var drivers = index.Connections.Where(c => c.Target.ObjectId == slot).Select(c => c.Source.Id).ToHashSet();
                    var existing = block.Ports.FirstOrDefault(p => p.Output && outputs.Contains(p.Name) && p.Pins.Any(drivers.Contains));
                    if (existing != null)
                    {
                        target += "   ·   " + existing.Name;
                        matches.Add(existing.Name);
                    }
                }
                preview.Children.Add(Text(light.Name + " → " + target, Gray, 12));
            }
            if (suggest && matches.Count == 1) port.SelectedItem = matches.Single();
            preview.Children.Add(matches.Count > 1
                ? Text("These lights already use different outputs. Review the wiring before applying.", "FFC279", 12)
                : Text("Adds wiring at compile time. Existing drivers are preserved.", Gray, 12));
        }
        pick.SelectionChanged += (_, _) => Preview(true);
        Preview(false);
        return design =>
        {
            if (pick.SelectedValue is string name && targets.TryGetValue(name, out var selection))
                (design.LightTargets ??= [])[id] = selection.Link with { Output = (string)port.SelectedItem };
            else design.LightTargets?.Remove(id);
        };
    }
}
