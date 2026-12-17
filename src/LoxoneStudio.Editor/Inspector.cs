using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LoxoneStudio.Core;
using LoxoneStudio.Loxone;
using static LoxoneStudio.Editor.Palette;

namespace LoxoneStudio.Editor;

public partial class MainWindow
{
    private void Heading(Panel panel, string title, Action? add = null)
    {
        var row = new DockPanel { Margin = new(6, 12, 0, 3), Height = 25 };
        if (add != null)
        {
            var b = Btn(row, "+", add, "C5D1E2", tip: "Add to " + title);
            b.Padding = new(8, 0, 8, 0);
            b.FontSize = 17;
            DockPanel.SetDock(b, Dock.Right);
        }
        var label = Label(title.ToUpperInvariant(), "8796AC", 11.5);
        label.FontWeight = FontWeights.SemiBold;
        row.Children.Add(label);
        panel.Children.Add(row);
    }

    private void Row(string name, string detail, string icon, string color, bool highlight, Action pick, Panel? parent = null)
    {
        var b = Btn(parent ?? Browser, "", pick, bg: highlight ? "253E40" : "00111111", tip: name);
        b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        var panel = new DockPanel();
        var glyph = Label(icon, color, 14);
        glyph.FontFamily = new("Segoe MDL2 Assets");
        glyph.Margin = new(0, 0, 9, 0);
        panel.Children.Add(glyph);
        var value = Label(detail, highlight ? Mint : Gray, 12);
        value.MaxWidth = 72;
        DockPanel.SetDock(value, Dock.Right);
        panel.Children.Add(value);
        panel.Children.Add(Label(name, highlight ? Mint : "E0E6F0"));
        b.Content = panel;
    }

    private static string Display(JsonElement value) => value.ValueKind == JsonValueKind.Undefined ? "" :
        value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText();

    private IEnumerable<IGrouping<string, string>> FunctionGroups(string? except = null) =>
        doc.Program.Functions.Where(p => p.Key != except).OrderBy(p => p.Key, StringComparer.CurrentCultureIgnoreCase)
            .GroupBy(p => p.Value.Category?.Trim() ?? "", p => p.Key, StringComparer.CurrentCultureIgnoreCase)
            .OrderBy(g => g.Key.Length == 0).ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase);

    private void ChangeMember(Member kind, string? old, Action change)
    {
        // Adding a port and naming it should not rebuild the entire native house.
        // Fall back to the compiler if the old port participates in any logic.
        bool input = kind == Member.Input;
        bool reuse = kind != Member.Parameter && projection != null && projected == (original, doc, doc.Revision) &&
            (old == null || !doc.Graph.Wires.Any(w => input ? w.From == "in." + old : w.To == "out." + old) &&
                !doc.Program.Instances.Any(c => c.Function == doc.Active && (input ? c.Inputs : c.Outputs).ContainsKey(old)) &&
                !doc.Program.Functions.Values.Any(g => g.Nodes.Values.Any(n => n.Call == doc.Active)));
        doc.Change(change);
        if (!reuse) return;
        foreach (var calls in projection!.Calls.Values)
            for (int i = 0; i < calls.Count; i++)
                if (calls[i].Name == doc.Active) calls[i] = calls[i].WithInterface(doc.Graph);
        projected = (original, doc, doc.Revision);
    }

    private void AddMember(Member kind)
    {
        Flush();
        var names = kind == Member.Parameter ? doc.Graph.Parameters.Keys.AsEnumerable() :
            (kind == Member.Input ? doc.Graph.Inputs : doc.Graph.Outputs).Keys;
        string key = BlueprintDocument.Unique(kind.ToString().ToLowerInvariant(), names);
        ChangeMember(kind, null, () => doc.SetMember(kind, null, key, kind == Member.Parameter ? new(SignalKind.Duration) : null));
        Pick(key, kind);
    }

    private void BuildBrowser()
    {
        Browser.Children.Clear();
        FunctionLibrary.Children.Clear();
        FunctionProperties.Content = Label(doc.Active + "   ·   Properties", Mint, 14);
        foreach (var category in FunctionGroups())
        {
            if (category.Key.Length > 0 || doc.Program.Functions.Values.Any(f => !string.IsNullOrWhiteSpace(f.Category)))
                Heading(FunctionLibrary, category.Key.Length == 0 ? "Uncategorized" : category.Key);
            foreach (var name in category)
                Row(name, "", "\uE8F1", Mint, doc.Active == name, () => Switch(name), FunctionLibrary);
        }
        if (!doc.Program.Functions.ContainsKey(RoomShadeTemplate))
        {
            Heading(FunctionLibrary, "Templates");
            Btn(FunctionLibrary, RoomShadeTemplate, () =>
            {
                Flush();
                var additions = ShadeTemplate();
                Edit(() => AddDefinitions(additions), true);
                Switch(RoomShadeTemplate);
                Surface.Fit();
            }, "A7C9FF", icon: "\uE710", tip: "Add an editable shading function with two buttons and two motor outputs");
        }
        void List(Member kind, string title, IEnumerable<string> names, string icon)
        {
            Heading(Browser, title, () => AddMember(kind));
            foreach (var key in names)
            {
                string detail = kind == Member.Parameter ? "" :
                    (kind == Member.Input ? doc.Graph.Inputs : doc.Graph.Outputs)[key].ToString();
                if (kind == Member.Parameter)
                {
                    var p = doc.Graph.Parameters[key];
                    detail = p.Default.ValueKind == JsonValueKind.Undefined ? (p.Required ? "required" : "Config") :
                        Display(p.Default) + (p.Type == SignalKind.Duration ? " s" : "");
                }
                Row(key, detail, icon, kind == Member.Parameter ? "8DBAFF" : Mint,
                    selected == key && member == kind, () => Pick(key, kind));
            }
        }
        List(Member.Input, "Inputs", doc.Graph.Inputs.Keys, "\uE72A");
        List(Member.Output, "Outputs", doc.Graph.Outputs.Keys, "\uE72B");
        List(Member.Parameter, "Parameters", doc.Graph.Parameters.Keys, "\uE9D9");
        Heading(Browser, "Page instances", () =>
        {
            Flush();
            if (doc.Program.Repeats(doc.Active))
            {
                Instances.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                return;
            }
            int idx = doc.Program.Instances.Count;
            Edit(() => doc.SetPage(-1, new(BlueprintDocument.Unique("Page", doc.Program.Instances.Select(p => p.Page)), doc.Active, [], [])));
            Pick(null, instance: idx);
        });
        foreach (var (item, i) in doc.Program.Instances.Select((p, i) => (p, i)))
            if (item.Function == doc.Active)
                Row(item.DisplayName, "", "\uE7C3", "E6B574", page == i, () => Pick(null, instance: i));
        foreach (var (name, open) in PageUses())
            Row(name, "", "\uE7C3", "E6B574", false, open);
    }

    private IEnumerable<(string Title, Action Open)> PageUses()
    {
        if (original == null || doc.Program.Pages == null) yield break;
        foreach (var entry in entries)
        {
            if (entry.Id == null || !doc.Program.Pages.TryGetValue(entry.Id, out var design)) continue;
            var matches = design.Nodes.Where(n => n.Value.Call == doc.Active).ToArray();
            foreach (var (key, _) in matches)
            {
                string title = matches.Length == 1 ? entry.Title : $"{entry.Title} · {key}";
                yield return (title, () =>
                {
                    OpenWorkspace(entry);
                    if (Scene == null || !NativeSurface.PageEditable) return;
                    var block = Scene.Blocks.Values.FirstOrDefault(b => b.Call?.Id == key && Scene.Sources[b.Id] == entry.Id);
                    if (block == null) return;
                    InspectPage(block.Id);
                    NativeSurface.Reveal(block.Id);
                });
            }
        }
    }

    private void Explain(string text)
    {
        var line = Label(text, Gray, 12.5);
        line.TextWrapping = TextWrapping.Wrap;
        line.Margin = new(0, 7, 0, 6);
        Inspector.Children.Add(line);
    }

    private void TitleLine(string text, string category)
    {
        var type = Label(category.ToUpperInvariant(), Mint, 11);
        type.Margin = new(0, 16, 0, 3);
        type.FontWeight = FontWeights.SemiBold;
        Inspector.Children.Add(type);
        var line = Label(text, "F1F4F9", 20);
        line.FontWeight = FontWeights.SemiBold;
        line.ToolTip = text;
        Inspector.Children.Add(line);
    }

    private TextBox Field(string caption, string value)
    {
        var label = Label(caption, "B6C2D3", 12);
        label.Margin = new(0, 12, 0, 5);
        Inspector.Children.Add(label);
        var box = new TextBox { Text = value, MinHeight = 31, VerticalContentAlignment = VerticalAlignment.Center };
        box.TextChanged += (_, _) => { pending = true; UpdateTitle(); };
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; Safe(Flush); }
        };
        Inspector.Children.Add(box);
        return box;
    }

    private void Choices(TextBox box, IEnumerable<string> values)
    {
        var options = new WrapPanel { Margin = new(0, 4, 0, 0) };
        foreach (var value in values)
        {
            var b = Btn(options, value == "" ? "Clear" : value, () => box.Text = value, "AFC8E7", "25303E");
            b.Margin = new(0, 0, 4, 3);
            b.Padding = new(6, 2, 6, 3);
            b.FontSize = 11.5;
        }
        Inspector.Children.Add(options);
    }

    private void Form(Action change, string? remove = null, Action? delete = null, Action<Action>? commit = null)
    {
        apply = () => (commit ?? doc.Change)(change);
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 18, 0, 0) };
        Btn(bar, "Apply", Flush, Mint, "234038", "\uE73E");
        Btn(bar, "Cancel", () => { pending = false; Render(); });
        Inspector.Children.Add(bar);
        if (remove != null)
        {
            var b = Btn(Inspector, remove, delete ?? DeleteSelection, Red, icon: "\uE74D");
            b.Margin = new(0, 16, 0, 0);
            b.HorizontalAlignment = HorizontalAlignment.Left;
        }
    }

    private Action<Dictionary<string, JsonElement>> Arguments(Dictionary<string, Parameter> schema,
        Dictionary<string, JsonElement> args, bool references, bool shading = false,
        Dictionary<string, string>? inherited = null)
    {
        var expose = new Dictionary<string, Parameter>();
        var entries = new List<(string Key, SignalKind Type, TextBox Box)>();
        if (schema.Count > 0) Heading(Inspector, references ? "Arguments" : "Overrides");
        foreach (var (key, p) in schema)
        {
            var descriptor = shading || p.Inherit == true ? ShadingSettings.Fields.GetValueOrDefault(key) : null;
            var caption = descriptor == null ? key : descriptor.Caption + (descriptor.Caption == key ? "" : " · " + key);
            var box = Field(caption + (p.Type == SignalKind.Duration ? "  ·  seconds" : descriptor == null ? "  ·  " + p.Type : ""),
                Display(args.GetValueOrDefault(key)));
            if (references && descriptor != null)
            {
                var links = doc.Graph.Parameters.Where(k => k.Value.Type == p.Type).Select(k => "$" + k.Key).ToList();
                var row = new WrapPanel { Margin = new(0, 3, 0, 2) };
                if (links.Count > 0)
                {
                    var pick = new ComboBox { ItemsSource = links, Width = 128, ToolTip = "Bind a function parameter" };
                    pick.SelectionChanged += (_, _) => { if (pick.SelectedItem is string link) box.Text = link; };
                    row.Children.Add(pick);
                }
                Btn(row, "Expose", () =>
                {
                    var name = BlueprintDocument.Unique(key, doc.Graph.Parameters.Keys.Concat(expose.Keys));
                    expose[name] = p;
                    box.Text = "$" + name;
                }, Mint, tip: "Make this setting a parameter of the current function on Apply").Padding = new(6, 3, 6, 3);
                Inspector.Children.Add(row);
            }
            else if (references) Choices(box, doc.Graph.Parameters.Where(k => k.Value.Type == p.Type).Select(k => "$" + k.Key));
            if (p.Type == SignalKind.Boolean) Choices(box, ["true", "false", ""]);
            if (p.Default.ValueKind != JsonValueKind.Undefined) Explain("Default   " + Display(p.Default));
            else if (p.Inherit == true && !references) Explain("Config   " + (inherited?.GetValueOrDefault(key) ?? "inherited"));
            else if (p.Required && !references) Explain("Required");
            entries.Add((key, p.Type, box));
        }
        return target =>
        {
            foreach (var (name, setting) in expose)
                if (entries.Any(e => e.Box.Text.Trim() == "$" + name)) doc.Graph.Parameters.TryAdd(name, setting);
            foreach (var (key, type, box) in entries)
            {
                var value = BlueprintDocument.Value(box.Text, type, references ? doc.Graph : null);
                if (value.ValueKind == JsonValueKind.Undefined) target.Remove(key);
                else target[key] = value;
            }
        };
    }

    private void Details()
    {
        Inspector.Children.Clear();
        InspectorScroll.ScrollToTop();
        apply = null;
        if (Surface.SelectedTarget is string pin)
        {
            var link = doc.Graph.Wires.First(w => w.To == pin);
            TitleLine("Connection", "Signal");
            Explain(link.From + "\n  ↓\n" + pin);
            ConnectorButton(Surface, link);
            Btn(Inspector, "Disconnect", DeleteSelection, Red, icon: "\uE71B");
        }
        else if (page >= 0) PageDetails(doc.Program.Instances[page]);
        else if (member is Member kind && selected != null) MemberDetails(kind, selected);
        else if (selected is "in" or "out")
        {
            var input = selected == "in";
            TitleLine(input ? "Inputs" : "Outputs", "Interface");
            Explain("Select a port to edit its name, type or tooltip.");
            Btn(Inspector, input ? "+ Add input" : "+ Add output", () => AddMember(input ? Member.Input : Member.Output), Mint, "234038");
            foreach (var key in (input ? doc.Graph.Inputs : doc.Graph.Outputs).Keys)
                Btn(Inspector, key, () => Pick(key, input ? Member.Input : Member.Output), Mint);
        }
        else if (selected != null && doc.Graph.Nodes.TryGetValue(selected, out var node)) NodeDetails(selected, node);
        else
        {
            TitleLine(doc.Active, "Function");
            var name = Field("Name", doc.Active);
            var category = Field("Category  ·  optional", doc.Graph.Category ?? "");
            var categories = FunctionGroups().Select(g => g.Key).Where(k => k.Length > 0).ToArray();
            if (categories.Length > 0) Choices(category, categories.Append(""));
            Form(() =>
            {
                doc.RenameFunction(name.Text.Trim());
                doc.Program.Functions[doc.Active] = doc.Graph with { Category = category.Text.Trim() is { Length: > 0 } c ? c : null };
            }, doc.Program.Functions.Count > 1 ? "Remove function" : null,
                () => { Edit(doc.RemoveFunction, true); Surface.Fit(); });
            Heading(Inspector, "Interface");
            static string Count(int n, string noun) => n + " " + noun + (n == 1 ? "" : "s");
            Explain(string.Join("   ·   ", Count(doc.Graph.Inputs.Count, "input"),
                Count(doc.Graph.Outputs.Count, "output"), Count(doc.Graph.Parameters.Count, "parameter")));
            Heading(Inspector, "Instances");
            int count = 0;
            foreach (var (item, i) in doc.Program.Instances.Select((p, i) => (p, i)))
            {
                if (item.Function != doc.Active) continue;
                count++;
                var b = Btn(Inspector, "Page " + item.DisplayName, () => Pick(null, instance: i), "E4EBF6", "232A36", "\uE7C3");
                b.HorizontalContentAlignment = HorizontalAlignment.Left;
                b.Margin = new(0, 6, 0, 0);
                foreach (var (key, value) in item.Args)
                    Explain("  " + key + "     " + Display(value) +
                        (doc.Graph.Parameters.GetValueOrDefault(key)?.Type == SignalKind.Duration ? " s" : ""));
            }
            foreach (var (title, open) in PageUses())
            {
                count++;
                var button = Btn(Inspector, "Page " + title, open, "E4EBF6", "232A36", "\uE7C3");
                button.HorizontalContentAlignment = HorizontalAlignment.Left;
                button.Margin = new(0, 6, 0, 0);
            }
            if (count == 0) Explain("Add a page instance in the sidebar or call this function from another graph.");
            Heading(Inspector, "Canvas");
            Explain("Drag between pins to connect. Right-click a destination pin to disconnect. Select a block to edit its settings.");
        }
    }

    private void MemberDetails(Member kind, string old)
    {
        TitleLine(old, kind.ToString());
        var name = Field("Name", old);
        TextBox? type = null, value = null, tooltip = null;
        if (kind == Member.Parameter)
        {
            var p = doc.Graph.Parameters[old];
            type = Field("Type", p.Type.ToString());
            Choices(type, ["Duration", "Boolean", "Number"]);
            value = Field("Default value", Display(p.Default));
            Explain(p.Inherit == true ? "Leave blank to inherit the controller setting." :
                "Leave blank for a required argument. Durations use seconds.");
        }
        else
        {
            var current = (kind == Member.Input ? doc.Graph.Inputs : doc.Graph.Outputs)[old];
            type = Field("Signal type", current.ToString());
            Choices(type, ["Boolean", "Number", "Execution"]);
            Explain("Use Execution inside functions. Connect Event or Pulse at hardware boundaries.");
            var path = (kind == Member.Input ? "in." : "out.") + old;
            tooltip = Field("Tooltip · optional", doc.Graph.PortTooltips?.GetValueOrDefault(path) ?? "");
            tooltip.TextWrapping = TextWrapping.Wrap;
            tooltip.MinHeight = 60;
            tooltip.MaxHeight = 150;
            tooltip.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            Explain("Shown on every call. Leave blank for automatic help.");
        }
        Form(() =>
        {
            Parameter? parameter = null;
            if (type != null)
            {
                var signal = type.Text.Trim() switch
                {
                    "Duration" when kind == Member.Parameter => SignalKind.Duration,
                    "Boolean" => SignalKind.Boolean, "Number" => SignalKind.Number,
                    "Execution" when kind != Member.Parameter => SignalKind.Execution,
                    _ => throw new InvalidDataException("Choose a listed type.")
                };
                var fallback = value == null ? default : BlueprintDocument.Value(value.Text, signal);
                parameter = new(signal, fallback)
                {
                    Inherit = kind == Member.Parameter && fallback.ValueKind == JsonValueKind.Undefined
                        ? doc.Graph.Parameters[old].Inherit : null
                };
            }
            var key = name.Text.Trim();
            doc.SetMember(kind, old, key, parameter, tooltip?.Text, original?.Index);
            selected = key;
        }, "Remove " + kind.ToString().ToLowerInvariant(), commit: change => ChangeMember(kind, old, change));
    }

    private void NodeDetails(string old, Node node)
    {
        TitleLine(node.Native != null ? BlockNames.Title(node.Native, old, node.Label) : old,
            node.Native != null ? BlockNames.Display(node.Native) : "Call  /  " + node.Call);
        var name = Field("Node ID", old);
        TextBox? label = null, match = null, variable = null, scope = null;
        bool imported = false;
        Dictionary<string, Parameter> schema = [];
        if (node.Native != null && Primitive.Names.Contains(node.Native))
        {
            var spec = Primitive.Get(node.Native);
            imported = spec.Imported;
            schema = new(spec.Parameters);
            if (node.Native == "AutoJalousie")
                Explain("One blind. OutputUp and OutputDown drive the motor. Blank settings keep this blind’s Config values.");
            if (node.Native == "CentralShade")
                Explain("Controls an assigned group. OutOpen and OutClose count blinds. Use Automatic Shading for motor outputs.");
            if (spec.Keys.Contains("Remanence")) schema["Remanence"] = new(SignalKind.Boolean);
            if (Primitive.IsVariable(node.Native))
            {
                variable = Field("Variable name", node.Variable ?? old);
                scope = Field("Scope", (node.Scope ?? Scope.Local).ToString());
                Choices(scope, ["Local", "Instance", "Global"]);
                Explain("Use one writer per name and scope. Enable Remanence on the writer to retain its value.");
            }
            if (node.Native == "Branch") Explain("Keep Condition stable during the execution pulse.");
            if (node.Native == "Sequence") Explain("First fires immediately. Delay and Time control the second pulse.");
            if (Primitive.Arithmetic(node.Native)) Explain("A wire on Input2 overrides its constant value.");
            if (!Primitive.IsStudio(node.Native))
            {
                label = Field("Native label", node.Label ?? "");
                string mode = node.Adopt switch
                {
                    null => spec.Imported ? "Existing" : "New",
                    { Repeat: true } => "Repeat",
                    { Wired: true } => "Wired",
                    { Id: not null } or { Title: not null } => "Custom",
                    { Remanent: true } => "Remanent", { Remanent: false } => "Transient", _ => "Existing"
                };
                match = Field("Native block matching", mode);
                var modes = new List<string> { "Existing", "Wired", "Repeat" };
                if (!spec.Imported) modes.Add("New");
                if (schema.ContainsKey("Remanence")) modes.AddRange(["Transient", "Remanent"]);
                Choices(match, modes);
                if (node.Adopt?.Repeat == true) Explain("Find matches creates one instance per matching block on each page.");
            }
        }
        else if (node.Call != null && doc.Program.Functions.TryGetValue(node.Call, out var fn))
        {
            schema = fn.Parameters;
            Btn(Inspector, "Open " + node.Call, () => Switch(node.Call), Mint);
        }
        var args = Arguments(schema, node.Args, true, node.Native == "AutoJalousie");
        Form(() =>
        {
            var next = node;
            if (variable != null)
            {
                if (string.IsNullOrWhiteSpace(variable.Text) || !Enum.TryParse<Scope>(scope!.Text, out var storage) ||
                    !Enum.IsDefined(storage)) throw new InvalidDataException("Choose a variable name and scope.");
                next = node with { Variable = variable.Text.Trim(), Scope = storage };
            }
            if (match != null)
            {
                var selector = match.Text.Trim() switch
                {
                    "New" when !imported => null,
                    "Existing" => imported ? null : new Selection(),
                    "Wired" => new Selection(Wired: true),
                    "Repeat" => new Selection(Wired: true, Repeat: true),
                    "Remanent" when schema.ContainsKey("Remanence") => new Selection(true),
                    "Transient" when schema.ContainsKey("Remanence") => new Selection(false),
                    "Custom" when node.Adopt != null => node.Adopt,
                    _ => throw new InvalidDataException("Select one of the block matching options.")
                };
                next = node with { Label = label!.Text.Trim() is { Length: > 0 } text ? text : null, Adopt = selector };
            }
            args(next.Args);
            string key = name.Text.Trim();
            doc.SetNode(old, key, next);
            selected = key;
        }, "Remove block");
    }

    private void PageDetails(PageCall call)
    {
        TitleLine("Page " + call.DisplayName, doc.Active);
        var title = Field("Native page title", call.Page);
        title.IsReadOnly = call.Anchor != null;
        if (original != null) HardwareFields(call);
        else Btn(Inspector, "Load project to pick I/O", () => LoadProject(), Mint, "24333C").Margin = new(0, 10, 0, 0);
        var args = Arguments(doc.Graph.Parameters, call.Args, false);
        var bindings = new List<Action>();
        void Ports(bool input, Dictionary<string, Binding> map)
        {
            Heading(Inspector, input ? "Inputs" : "Outputs");
            foreach (var key in (input ? doc.Graph.Inputs : doc.Graph.Outputs).Keys)
            {
                var binding = map.GetValueOrDefault(key);
                if (binding?.DeviceId != null)
                {
                    Explain($"{key}  ·  {binding.Type}  ·  {binding.Pin}\nLoad the project to change this binding.");
                    continue;
                }
                var type = Field(key + "  ·  device type", binding?.Type ?? "");
                var pin = Field("Pin", binding?.Pin ?? (input ? "Q" : "AI"));
                Choices(pin, input ? ["Q", "AQ"] : ["I", "AI"]);
                var id = Field("Reference ID  ·  optional", binding?.Id ?? "");
                bindings.Add(() => map[key] = new(type.Text.Trim(), pin.Text.Trim(),
                    id.Text.Trim() is { Length: > 0 } text ? text : null));
            }
        }
        if (original == null)
        {
            Ports(true, call.Inputs);
            Ports(false, call.Outputs);
        }
        Form(() =>
        {
            args(call.Args);
            foreach (var change in bindings) change();
            doc.SetPage(page, call with { Page = title.Text.Trim() });
        }, "Remove instance");
    }
}
