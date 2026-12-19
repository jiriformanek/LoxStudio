using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using LoxoneStudio.Loxone;
using static LoxoneStudio.Editor.Palette;
using static LoxoneStudio.Editor.StudioDialog;

namespace LoxoneStudio.Editor;

public partial class MainWindow
{
    private static List<RoomItem> RoomInventory(StudioPage room, ProjectIndex index) =>
        room.Items?.ToList() ?? index.Objects.Values
            .Where(o => o.ParentId != null && room.Sections.ContainsKey(o.ParentId) && RoomSections.Controller(o.Type) != null)
            .OrderBy(o => o.Title).ThenBy(o => o.Id)
            .Select(o => new RoomItem(o.Type == "AutoJalousie" ? "Windows" : RoomSections.Controller(o.Type)!,
                string.IsNullOrWhiteSpace(o.Title) ? BlockNames.Display(o.Type) : o.Title, o.Id)).ToList();

    private static LightGroup[]? PruneLights(LightGroup[]? groups, List<RoomItem> items)
    {
        if (groups == null) return null;
        var ids = items.Where(i => i.Kind == "Lights").Select(i => i.Id).ToHashSet();
        var result = groups.Select(g => g with { LightIds = g.LightIds.Where(ids.Contains).ToArray() })
            .Where(g => g.LightIds.Length > 0).ToArray();
        return result.Length == 0 ? null : result;
    }

    internal StudioDialog RoomLayoutDialog(StudioPage room)
    {
        var preview = projection != null && projected == (original, doc, doc.Revision)
            ? projection : PageCompiler.Build(original!, doc.Program);
        var dialog = new StudioDialog(this, "Room layout    /    " + room.Name,
            "Drag a corner to resize the room. Choose a tool and click the plan to place a symbol. Right-click to cancel the tool.", 1460, 900);
        dialog.MinWidth = Math.Min(980, SystemParameters.WorkArea.Width);
        var plan = new RoomDesigner(dialog, room, RoomInventory(room, preview.Build.Project.Index), preview, doc.Program);
        dialog.Tag = plan;
        if (monitoring)
        {
            Monitor.AttachRoom(plan.Canvas, room, preview.Build.Project, doc.Program);
            dialog.Closed += (_, _) => Monitor.DetachRoom(plan.Canvas);
        }
        void Apply(bool reveal)
        {
            var updated = plan.Result();
            ChangePages(() => doc.SetStudioPages(Rooms.Select(r => r.Id == room.Id ? updated : r).ToArray()));
            dialog.Close();
            var target = plan.RevealId;
            if (reveal)
            {
                OpenRoom(updated, target == null ? null : preview.Build.Project.Index.Objects.GetValueOrDefault(target)?.ParentId);
                if (target != null && NativeSurface.PageEditable && Scene!.Owners.TryGetValue(target, out var owner))
                {
                    InspectPage(owner);
                    NativeSurface.Reveal(owner);
                }
            }
            else if (nativePage != null && NativeSurface.PageEditable) ShowBlueprint(nativePage, NativeSurface.Selected, false);
            else RefreshExplorer();
            UpdateTitle();
        }
        dialog.ActionButton(dialog.Actions, "Apply and open Blueprint", () => Apply(true));
        dialog.ActionButton(dialog.Actions, "Apply", () => Apply(false), true);
        return dialog;
    }
}

internal sealed class RoomDesigner
{
    internal readonly RoomSketch Canvas;
    private readonly StudioDialog view;
    private readonly StudioPage room;
    private readonly SubgraphProgram program;
    private readonly NativeProject project;
    private readonly PlanBindings io;
    private readonly Dictionary<string, bool> analog;
    private readonly List<RoomItem> items;
    private readonly StackPanel inventory = new(), details = new();
    private readonly WrapPanel tools = new();
    private readonly TextBox bearingField;
    private TextBlock? windowTitle;
    private CheckBox? followWallCheck;
    private readonly ScrollViewer inspector;
    private readonly Dictionary<(string Item, string Key), string> values = [];
    private readonly List<Group> groups = [];
    private Group? editing;

    private sealed class Group(string kind, string id, string name, IEnumerable<string> members)
    {
        internal readonly string Kind = kind, Id = id;
        internal string Name = name;
        internal readonly HashSet<string> Members = members.ToHashSet();
    }

    private const string Mint = RoomSketch.Accent, Gray = "A4B5CB";
    internal string? RevealId => Canvas.Current is { } item ? item.Block ?? item.Reference ?? item.DownReference
        ?? item.OtherContacts?.Values.FirstOrDefault() : null;

    internal RoomDesigner(StudioDialog dialog, StudioPage source, List<RoomItem> draft, PageProjection preview, SubgraphProgram active)
    {
        view = dialog;
        room = source;
        program = active;
        project = preview.Build.Project;
        io = PlanBindings.From(preview, includeInputMemories: true)(room);
        analog = project.Hardware.Channels.Where(c => c.Input).ToDictionary(c => c.Id, c => c.Analog);
        items = draft;
        Canvas = new(items, room.Outline, room.PlanBearing ?? 0);
        Canvas.BindingIssue = BindingIssue;
        Canvas.HasShade = item => item.Reference != null || item.DownReference != null ||
            WindowExpansion.Targets(program, WithGroups(), item).Length > 0;
        foreach (var group in room.ShadingGroups ?? []) groups.Add(new("Windows", group.Id, group.Name, group.WindowIds));
        foreach (var group in room.LightGroups ?? []) groups.Add(new("Lights", group.Id, group.Name, group.LightIds));
        foreach (var item in items)
        foreach (var (key, value) in item.ShadeSettings ?? [])
            values[(item.Id, key)] = value.ToString(CultureInfo.InvariantCulture);
        var body = new Grid();
        view.Body.Child = body;
        body.ColumnDefinitions.Add(new() { Width = new(208) });
        body.ColumnDefinitions.Add(new());
        body.ColumnDefinitions.Add(new() { Width = new(326) });
        var board = new DockPanel();
        DockPanel.SetDock(tools, Dock.Top);
        tools.Margin = new(0, 0, 0, 9);
        board.Children.Add(tools);
        const string bearingTip = "Compass bearing of the top of the drawing, clockwise from geographical north. This also sets the bearing of windows that follow their wall.";
        var compass = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 0, 0, 8) };
        DockPanel.SetDock(compass, Dock.Top);
        board.Children.Add(compass);
        compass.Children.Add(Text("Plan up bearing", "C5D5E4", 13));
        bearingField = new TextBox
        {
            Text = Canvas.PlanBearing.ToString(CultureInfo.InvariantCulture), Width = 85,
            Margin = new(3, 0, 4, 0), Tag = "room-bearing", ToolTip = bearingTip
        };
        compass.Children.Add(bearingField);
        compass.Children.Add(Text("°", Gray, 13));
        var help = Text("0° north   ·   90° east", Gray, 12);
        help.ToolTip = bearingTip;
        compass.Children.Add(help);
        bearingField.TextChanged += (_, _) =>
        {
            bool valid = TryBearing(out decimal angle);
            bearingField.BorderBrush = Ink(valid ? "384350" : "FF929C");
            if (valid)
            {
                Canvas.PlanBearing = angle % 360;
                Canvas.InvalidateVisual();
                if (Canvas.Current is { Kind: "Windows", Symbol: { } position })
                {
                    string direction = $"{WindowExpansion.Direction(position, Canvas.PlanBearing):0.##}°";
                    if (windowTitle != null) windowTitle.Text = "Window    /    " + direction;
                    if (followWallCheck != null) followWallCheck.Content = "Follow wall   ·   " + direction;
                }
            }
        };
        board.Children.Add(new Viewbox { Child = Canvas });
        inspector = Scroll(details);
        void Panel(int column, UIElement content)
        {
            var frame = new Border { Background = Ink(column == 1 ? "101820" : "1C2530"),
                CornerRadius = new(7), Padding = new(column == 1 ? 6 : 12),
                Margin = column == 1 ? new(10, 0, 10, 0) : new(0), Child = content };
            Grid.SetColumn(frame, column);
            body.Children.Add(frame);
        }
        Panel(0, Scroll(inventory));
        Panel(1, board);
        Panel(2, inspector);
        Canvas.Changed = () => { editing = null; Refresh(); };
        Refresh();
    }

    private bool TryBearing(out decimal angle) =>
        decimal.TryParse(bearingField.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out angle)
        && angle is >= 0 and <= 360;

    private static void Section(Panel panel, string caption, string color = Gray)
    {
        var title = Text(caption.ToUpperInvariant(), color, 12);
        title.Margin = new(0, 13, 0, 6);
        panel.Children.Add(title);
    }

    private void Pick(string name, Action action, bool active, string color, string hint)
    {
        var b = view.ActionButton(inventory, name, action);
        b.HorizontalContentAlignment = HorizontalAlignment.Left;
        b.Foreground = Ink(active ? Mint : color);
        b.Background = Ink(active ? "254642" : "263240");
        b.ToolTip = hint;
        b.Margin = new(0, 2, 6, 2);
        b.Content = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis };
    }

    private void ListItems()
    {
        inventory.Children.Clear();
        inventory.Children.Add(Text("Room items", "E6EFF9", 18));
        foreach (var (kind, caption) in RoomSketch.Symbols)
        {
            var rows = items.Where(i => i.Kind == kind).ToArray();
            Section(inventory, caption + "s   " + rows.Length, RoomSketch.ColorFor(kind));
            foreach (var item in rows)
                Pick((item.Symbol == null ? "○   " : "●   ") + item.Name,
                    () => Canvas.Select(item.Id, item.Symbol == null ? kind : null, item), Canvas.Selected == item.Id,
                    "DBE6F3", item.Symbol == null ? "Select and click the plan to place " + item.Name : item.Name);
            if (rows.Length == 0) inventory.Children.Add(Text("None placed", Gray, 12));
        }
        foreach (var kind in new[] { "Windows", "Lights" })
        {
            Section(inventory, kind == "Windows" ? "Shading groups" : "Light groups");
            foreach (var group in groups.Where(g => g.Kind == kind))
                Pick($"{group.Name}    ·    {group.Members.Count}", () => EditGroup(group), editing == group,
                    RoomSketch.ColorFor(kind), "Highlight members and edit " + group.Name);
            Pick("+  New group", () => CreateGroup(kind, null), false, Mint, "Select members in the inspector");
        }
    }

    private bool Compatible(PlanBinding slot, string? kind) => kind switch
    {
        RoomAsset.Temperature => slot.Input && analog.GetValueOrDefault(slot.DeviceId),
        RoomAsset.Motion => slot.Input && analog.TryGetValue(slot.DeviceId, out bool numeric) && !numeric,
        _ => true
    };

    internal string? BindingIssue(RoomItem item)
    {
        bool Input(string? reference, string kind)
        {
            if (PublishedSignal.Pin(reference) is string pin)
                return program.PublishedSignals?.GetValueOrDefault(pin) is { AvailableInBlueprint: true } signal &&
                    signal.Type == (kind == RoomAsset.Temperature ? LoxoneStudio.Core.SignalKind.Number : LoxoneStudio.Core.SignalKind.Boolean);
            return io.Rows.Any(r => r.Reference == reference && r.Input && Compatible(r, kind));
        }
        bool Output(string? reference, string kind) => io.Rows.Any(r => r.Reference == reference && !r.Input &&
            (kind == "Audio") == (r.Type is "AudioOut" or "AudioGroup"));
        var missing = new List<string>();
        if (RoomAsset.IsInputKind(item.Kind))
        {
            var contacts = RoomAsset.Contacts(item);
            for (int n = 0; n < contacts.Length; n++)
                if (!Input(RoomAsset.Contact(item, n + 1), item.Kind)) missing.Add(contacts[n]);
        }
        else if (item.Kind == "Windows")
        {
            var targets = WindowExpansion.Targets(program, WithGroups(), item);
            string? Motor(bool down)
            {
                if ((down ? item.DownReference : item.Reference) is string mapped) return mapped;
                if (targets.Length != 1) return null;
                var candidates = project.Index.Connections.Where(c => c.Source.ObjectId == targets[0] &&
                    c.Source.Key == (down ? "OutputDown" : "OutputUp") && io.Rows.Any(r => !r.Input && r.Reference == c.Target.ObjectId))
                    .Select(c => c.Target.ObjectId).Distinct().Take(2).ToArray();
                return candidates.Length == 1 ? candidates[0] : null;
            }
            string? up = Motor(false), down = Motor(true);
            if (targets.Length > 0 || up != null || down != null)
            {
                if (!Output(up, item.Kind)) missing.Add("Motor up");
                if (!Output(down, item.Kind)) missing.Add("Motor down");
                if (up != null && up == down) missing.Add("Separate motor outputs");
            }
            bool open = Input(item.OpenReference, RoomAsset.Motion);
            if (item.OpenReference != null && !open || targets.Length == 0 && up == null && down == null && !open)
                missing.Add("Open contact or shade motor");
        }
        else if (!Output(LightTarget.Reference(item, project.Index), item.Kind))
            missing.Add(item.Kind == "Audio" ? "Speaker output" : "Output");
        return missing.Count == 0 ? null : "Missing binding: " + string.Join(", ", missing);
    }

    private string InputKind(PlanBinding slot)
    {
        if (Canvas.Tool is "Buttons" or RoomAsset.Motion or RoomAsset.Temperature) return Canvas.Tool;
        var title = slot.Name + " " + slot.Device;
        if (Compatible(slot, RoomAsset.Temperature) && Regex.IsMatch(title, @"\b(temp\b|teplot|temperature)", RegexOptions.IgnoreCase))
            return RoomAsset.Temperature;
        if (Compatible(slot, RoomAsset.Motion) && Regex.IsMatch(title, @"\b(pohyb|motion|movement|pir\b)", RegexOptions.IgnoreCase))
            return RoomAsset.Motion;
        return "Buttons";
    }

    private void Refresh()
    {
        windowTitle = null;
        followWallCheck = null;
        tools.Children.Clear();
        void Tool(string? tool, string title, string tip)
        {
            var b = view.ActionButton(tools, title, () => Canvas.Select(null, tool), Canvas.Tool == tool);
            b.Padding = new(7, 7, 7, 7);
            b.ToolTip = tip;
            if (tool != null && Canvas.Tool != tool) b.Foreground = Ink(RoomSketch.ColorFor(tool));
        }
        Tool(null, "Select", "Select an item or drag it to a new position.");
        Tool("Room", "Draw room", "Drag a new room outline. The existing symbols keep their relative positions.");
        foreach (var (kind, caption) in RoomSketch.Symbols)
            Tool(kind, "+ " + caption, $"Place a new {caption.ToLowerInvariant()}. To place an existing one, choose its name on the left.");
        ListItems();
        details.Children.Clear();
        inspector.ScrollToTop();
        view.Status.Text = Canvas.Tool switch
        {
            "Room" => "Drag a rectangle across the grid. A red outline is too small.",
            "Windows" => "Click near a wall. The window snaps to the closest wall.",
            RoomAsset.Temperature or RoomAsset.Motion => "Click inside the room, or choose a compatible input first to link the sensor.",
            not null => "Click inside the room to place the symbol.",
            _ => "Apply keeps edits in the workspace. Save writes them to disk."
        };
        if (editing != null) { GroupDetails(editing); return; }
        if (Canvas.Current is { } selected) { ItemDetails(selected); return; }
        details.Children.Add(Text("Room overview", "EFF5FF", 19));
        details.Children.Add(Text("Set the plan bearing above the drawing to align its north arrow. Windows can use their wall's compass bearing.", Gray, 13));
        Section(details, "Add from hardware    ·    " + io.Summary, Mint);
        details.Children.Add(Text("Pick an input or output, then click the plan. Choose a tool first to specify the symbol.", Gray, 13));
        var search = new TextBox { ToolTip = "Filter by device, signal or pin", Margin = new(0, 6, 0, 4) };
        details.Children.Add(search);
        var entries = new StackPanel();
        details.Children.Add(entries);
        void Filter()
        {
            entries.Children.Clear();
            foreach (var slot in io.Rows)
            {
                if (!Compatible(slot, Canvas.Tool)) continue;
                if (!(slot.Caption + " " + slot.Type + " " + slot.DeviceId).Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                var kind = slot.Input ? InputKind(slot) : Canvas.Tool is "Lights" or "Heat" or "Audio" ? Canvas.Tool :
                    slot.Type is "AudioOut" or "AudioGroup" ? "Audio" :
                    project.Index.Connections.Any(c => c.Target.ObjectId == slot.Reference &&
                        RoomSections.Controller(project.Index.Objects[c.Source.ObjectId].Type) == "Heat") ? "Heat" : "Lights";
                var row = view.ActionButton(entries, "", () =>
                {
                    var existing = items.FirstOrDefault(i => i.Reference == slot.Reference || i.DownReference == slot.Reference ||
                        i.OtherContacts?.ContainsValue(slot.Reference) == true);
                    if (existing != null) Canvas.Select(existing.Id, existing.Symbol == null ? existing.Kind : null, existing);
                    else Canvas.Select(null, kind, new(kind, BlueprintDocument.Unique(slot.Name, items.Select(i => i.Name))) { Reference = slot.Reference });
                });
                var caption = new StackPanel();
                caption.Children.Add(new TextBlock { Text = (slot.Input ? "IN    " : "OUT    ") + slot.Name,
                    Foreground = Ink(RoomSketch.ColorFor(kind)), TextTrimming = TextTrimming.CharacterEllipsis });
                caption.Children.Add(new TextBlock { Text = slot.Route, FontSize = 12, Foreground = Ink(Gray),
                    TextTrimming = TextTrimming.CharacterEllipsis });
                row.Content = caption;
                row.Tag = slot;
                row.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                row.ToolTip = RoomSketch.Symbols[kind] + "   ·   " + slot.Caption + "\n" + slot.Type + "   ·   " + slot.Page + "\n" + slot.DeviceId;
                row.Margin = new(0, 2, 6, 2);
            }
            if (entries.Children.Count == 0) entries.Children.Add(Text("No matching I/O in this room.", Gray, 13));
        }
        search.TextChanged += (_, _) => Filter();
        Filter();
    }

    private void CreateGroup(string kind, string? first)
    {
        var name = BlueprintDocument.Unique(kind == "Windows" ? "Shading group" : "Light group", groups.Select(g => g.Name));
        var group = new Group(kind, Guid.NewGuid().ToString("N"), name, first == null ? [] : [first]);
        groups.Add(group);
        EditGroup(group);
        var field = details.Children.OfType<TextBox>().First();
        field.Focus();
        field.SelectAll();
    }

    private void EditGroup(Group group)
    {
        Canvas.Select(null);
        editing = group;
        Canvas.Highlight = group.Members;
        Canvas.ToggleMember = item =>
        {
            if (item.Kind != group.Kind) return;
            if (!group.Members.Add(item.Id)) group.Members.Remove(item.Id);
            Refresh();
            Canvas.InvalidateVisual();
        };
        Refresh();
    }

    private CheckBox Check(string caption, bool value, Action<bool> update, string? tip = null)
    {
        var check = new CheckBox { Content = caption, IsChecked = value, Foreground = Ink("DCE9F6"), Margin = new(1, 5, 0, 6) };
        check.ToolTip = tip ?? "Include or exclude this item. Membership in other groups stays unchanged.";
        check.Click += (_, _) => { update(check.IsChecked == true); ListItems(); Canvas.InvalidateVisual(); };
        details.Children.Add(check);
        return check;
    }

    private void GroupDetails(Group group)
    {
        view.Status.Text = "Click symbols on the plan or check names here to change membership. Choose Done to move items again.";
        details.Children.Add(Text(group.Kind == "Lights" ? "Light group" : "Shading group", RoomSketch.ColorFor(group.Kind), 19));
        var name = new TextBox { Text = group.Name, ToolTip = "Name shown on the plan and in Blueprint selectors. Renaming keeps existing references." };
        details.Children.Add(name);
        name.TextChanged += (_, _) => { group.Name = name.Text.Trim(); ListItems(); };
        details.Children.Add(Text(group.Kind == "Lights" ? "Choose this group under Light or group on a lighting block in the Blueprint." :
            "Choose this group under For each window on a shading call in the room Blueprint.", Gray, 13));
        Section(details, "Members");
        foreach (var item in items.Where(i => i.Kind == group.Kind))
            Check(item.Name, group.Members.Contains(item.Id), on =>
            {
                if (on) group.Members.Add(item.Id); else group.Members.Remove(item.Id);
            });
        if (items.All(i => i.Kind != group.Kind)) details.Children.Add(Text("Place an item on the plan first.", Gray));
        var actions = new WrapPanel { Margin = new(0, 12, 0, 0) };
        details.Children.Add(actions);
        view.ActionButton(actions, "Done", () => Canvas.Select(null), true);
        view.ActionButton(actions, "Remove group", () => { groups.Remove(group); Canvas.Select(null); }).Foreground = Ink("FFA3A4");
    }

    private void ItemDetails(RoomItem selected)
    {
        int n = items.IndexOf(selected);
        string title = RoomSketch.Symbols[selected.Kind];
        if (selected.Kind == "Windows" && selected.Symbol != null)
            title += $"    /    {WindowExpansion.Direction(selected.Symbol, Canvas.PlanBearing):0.##}°";
        var titleText = Text(title, RoomSketch.ColorFor(selected.Kind), 19);
        if (selected.Kind == "Windows") windowTitle = titleText;
        details.Children.Add(titleText);
        var name = new TextBox { Text = selected.Name, Tag = "Name",
            ToolTip = "Display name in Studio. Renaming the symbol keeps its links and the original Config name." };
        details.Children.Add(name);
        name.TextChanged += (_, _) =>
        {
            items[n] = items[n] with { Name = name.Text.Trim() };
            Canvas.InvalidateVisual();
            ListItems();
        };
        var actions = new WrapPanel { Margin = new(0, 6, 0, 4) };
        details.Children.Add(actions);
        if (selected.Symbol != null)
            view.ActionButton(actions, "Unplace", () =>
            {
                if (items[n].FollowWall == true)
                    throw new InvalidDataException("Disable Follow wall before unplacing this window.");
                items[n] = items[n] with { Symbol = null };
                Canvas.Select(null);
            }).ToolTip = "Hide this symbol while keeping the item, links and group assignments.";
        if (selected.Block == null)
            view.ActionButton(actions, "Remove item", () =>
            {
                items.RemoveAt(n);
                foreach (var g in groups) g.Members.Remove(selected.Id);
                Canvas.Select(null);
            }).Foreground = Ink("FFA3A4");

        if (selected.Kind is "Windows" or "Lights")
        {
            Section(details, selected.Kind == "Lights" ? "Light groups" : "Shading groups");
            foreach (var group in groups.Where(g => g.Kind == selected.Kind))
                Check(group.Name, group.Members.Contains(selected.Id), on =>
                {
                    if (on) group.Members.Add(selected.Id); else group.Members.Remove(selected.Id);
                });
            view.ActionButton(details, "+ New group", () => CreateGroup(selected.Kind, selected.Id));
        }
        if (selected.Kind == "Buttons")
        {
            Section(details, "Contacts");
            var choices = new WrapPanel();
            details.Children.Add(choices);
            foreach (int count in new[] { 1, 2, 4 })
            {
                var size = view.ActionButton(choices, count.ToString(), () =>
                {
                    if (items[n].OtherContacts?.Keys.Any(k => k > count) == true)
                        throw new InvalidDataException("Unlink the extra contacts before reducing the button size.");
                    items[n] = items[n] with { ContactCount = count == 1 ? null : count };
                    Refresh();
                    Canvas.InvalidateVisual();
                }, (selected.ContactCount ?? 1) == count);
                size.Width = 66;
                size.ToolTip = "Number of independent switch contacts, each with its own input.";
            }
            if (selected.ContactCount == 2)
            {
                var layout = new WrapPanel { Margin = new(0, 4, 0, 0) };
                details.Children.Add(layout);
                foreach (bool side in new[] { false, true })
                    view.ActionButton(layout, side ? "Left / right" : "Top / bottom", () =>
                    {
                        items[n] = items[n] with { SideBySide = side ? true : null };
                        Refresh();
                        Canvas.InvalidateVisual();
                    }, side == (selected.SideBySide == true)).ToolTip =
                        "Rotate the dividing line. Contact 1 stays first and both input assignments are preserved.";
            }
        }
        Section(details, "Schematic I/O links", Mint);
        details.Children.Add(Text("Edit wiring in the room Blueprint.", Gray, 12));
        void Link(string label, bool down = false, int contact = 1, bool open = false)
        {
            var choices = new Dictionary<string, string> { [""] = "Unlinked" };
            string? automatic = null;
            bool input = open || RoomAsset.IsInputKind(selected.Kind);
            if (!input)
            {
                string? controller = selected.Kind == "Windows"
                    ? WindowExpansion.Targets(program, WithGroups(), selected).FirstOrDefault() : selected.Block;
                var outputs = project.Index.Connections.Where(c => c.Source.ObjectId == controller &&
                    (selected.Kind != "Windows" || c.Source.Key == (down ? "OutputDown" : "OutputUp")))
                    .Select(c => c.Target.ObjectId).ToHashSet();
                var matches = io.Rows.Where(r => !r.Input && outputs.Contains(r.Reference)).ToArray();
                if (matches.Length == 1)
                {
                    automatic = matches[0].Reference;
                    choices[""] = "Blueprint · " + matches[0].Name;
                }
            }
            if (open || selected.Kind is RoomAsset.Motion or RoomAsset.Temperature)
            {
                var kind = selected.Kind == RoomAsset.Temperature ? LoxoneStudio.Core.SignalKind.Number : LoxoneStudio.Core.SignalKind.Boolean;
                var number = room.Id.StartsWith("room/") ? room.Id[5..] : "";
                foreach (var (pin, signal) in (program.PublishedSignals ?? []).Where(p => p.Value.Type == kind && p.Value.AvailableInBlueprint)
                    .OrderByDescending(p => p.Value.Room == room.Name || number.Length > 0 &&
                        p.Value.Room.Split(' ')[0] == number)
                    .ThenBy(p => p.Value.Path))
                    choices[PublishedSignal.Prefix + pin] = "↗ " + signal.Path;
            }
            foreach (var slot in io.Rows.Where(r => r.Input == input && Compatible(r, open ? RoomAsset.Motion : selected.Kind))
                .OrderByDescending(r => selected.Kind == "Audio" && r.Type is "AudioOut" or "AudioGroup"))
                choices[slot.Reference] = $"{slot.Name}   ·   {slot.Page}   ·   {HardwareSelection.ShortId(slot.DeviceId)}";
            string initial = (open ? selected.OpenReference : contact > 1 ? selected.OtherContacts?.GetValueOrDefault(contact) :
                down ? selected.DownReference : selected.Reference) ?? "";
            if (!choices.ContainsKey(initial)) choices[initial] = "Missing reference · choose another";
            var caption = Text(label, "CDDDEE", 13);
            string tip = open ? "Choose a digital contact or published Blueprint signal. This exposes the Open logic pin." : selected.Kind switch
            {
                "Buttons" => "Choose the physical or virtual input for this contact. Assign its action in the Blueprint.",
                RoomAsset.Temperature => "Choose the numeric input measuring temperature. Wire the reading to the thermostat in the Blueprint.",
                RoomAsset.Motion => "Choose a published signal or digital input. Wire Motion to the room logic in the Blueprint.",
                "Windows" => "Identify this motor output on the plan. Edit the motor wiring in the room Blueprint.",
                "Heat" => "Identify the output that controls the heating source. The room Blueprint controls when it runs.",
                "Audio" => "Identify the speaker output. Audio outputs are listed first. Routing stays in the Blueprint.",
                _ => "Select the output associated with this light. A Blueprint light target can drive this reference."
            };
            caption.ToolTip = tip;
            details.Children.Add(caption);
            var pick = new ComboBox { ItemsSource = choices, DisplayMemberPath = "Value", SelectedValuePath = "Key",
                SelectedValue = initial, Tag = label };
            pick.SetResourceReference(FrameworkElement.StyleProperty, "HousePicker");
            details.Children.Add(pick);
            var route = Text("", Gray, 12);
            details.Children.Add(route);
            void ShowRoute(string id)
            {
                if (PublishedSignal.Pin(id) is string pin && program.PublishedSignals?.GetValueOrDefault(pin) is { } signal)
                {
                    route.Text = (signal.AvailableInBlueprint ? "Blueprint" : "Disabled") + "  ·  " + signal.Type + "\n" + signal.Path +
                        (string.IsNullOrEmpty(signal.Description) ? "" : "\n" + signal.Description);
                    route.Visibility = Visibility.Visible;
                    route.ToolTip = pick.ToolTip = tip + "\n" + route.Text;
                    return;
                }
                var slot = io.Rows.FirstOrDefault(r => r.Reference == (id == "" ? automatic : id));
                pick.ToolTip = tip + (slot == null ? "" : "\n" + slot.Caption + "\n" + slot.DeviceId);
                route.ToolTip = pick.ToolTip;
                route.Text = slot == null ? "" : slot.Type + "   ·   " + slot.Route;
                route.Visibility = slot == null ? Visibility.Collapsed : Visibility.Visible;
            }
            ShowRoute(initial);
            pick.SelectionChanged += (_, _) =>
            {
                if (pick.SelectedValue is not string key) return;
                string? id = key == "" ? null : key;
                if (open) items[n] = items[n] with { OpenReference = id };
                else if (contact > 1)
                {
                    var links = new Dictionary<int, string>(items[n].OtherContacts ?? []);
                    if (id == null) links.Remove(contact); else links[contact] = id;
                    items[n] = items[n] with { OtherContacts = links.Count == 0 ? null : links };
                }
                else items[n] = down ? items[n] with { DownReference = id } : items[n] with { Reference = id };
                ShowRoute(key);
                Canvas.InvalidateVisual();
            };
        }
        void Inversion() => Check("Invert signal", selected.InvertContact == true,
            on => items[n] = items[n] with { InvertContact = on ? true : null },
            "Reverse the Boolean value for this item only. The original source stays unchanged.");
        if (RoomAsset.IsInputKind(selected.Kind))
        {
            string[] labels = RoomAsset.Contacts(selected);
            for (int i = 0; i < labels.Length; i++) Link(labels[i], contact: i + 1);
            if (selected.Kind == RoomAsset.Motion) Inversion();
            return;
        }
        Link(selected.Kind switch { "Windows" => "Motor up", "Heat" => "Heating output",
            "Audio" => "Speaker output", _ => "Output" });
        if (selected.Kind == "Windows")
        {
            Link("Motor down", true);
            Link("Open contact", open: true);
            Inversion();
            Section(details, "App presentation");
            var statusChoices = new Dictionary<string, string> { [""] = "Unlinked" };
            foreach (var tile in project.VisibleTiles().Where(t => t.StatusOnly).OrderByDescending(t => t.Room == room.Name)
                         .ThenBy(t => t.Room).ThenBy(t => t.Name))
                statusChoices[tile.Object.Id] = tile.Room + " / " + tile.Name;
            string statusId = selected.AppStatusReference ?? "";
            if (!statusChoices.ContainsKey(statusId))
                statusChoices[statusId] = (project.Index.Objects.GetValueOrDefault(statusId)?.Title ?? "Missing control") + " · hidden in app";
            var status = new ComboBox { ItemsSource = statusChoices, DisplayMemberPath = "Value", SelectedValuePath = "Key",
                SelectedValue = statusId, Tag = "App status", ToolTip = "Associate a native app status with this window for presentation. Edit its display in the native block settings." };
            status.SetResourceReference(FrameworkElement.StyleProperty, "HousePicker");
            details.Children.Add(status);
            status.SelectionChanged += (_, _) =>
            {
                if (status.SelectedValue is string id) items[n] = items[n] with { AppStatusReference = id.Length == 0 ? null : id };
            };
            Settings(selected);
        }
    }

    private StudioPage WithGroups() => room with
    {
        PlanBearing = Canvas.PlanBearing == 0 ? null : Canvas.PlanBearing,
        ShadingGroups = groups.Any(g => g.Kind == "Windows") ? groups.Where(g => g.Kind == "Windows")
            .Select(g => new ShadingGroup(g.Id, g.Name, g.Members.ToArray())).ToArray() : null,
        LightGroups = groups.Any(g => g.Kind == "Lights") ? groups.Where(g => g.Kind == "Lights")
            .Select(g => new LightGroup(g.Id, g.Name, g.Members.ToArray())).ToArray() : null
    };

    private void Settings(RoomItem item)
    {
        Section(details, "Shading overrides", Mint);
        if (item.Symbol is { } position)
        {
            followWallCheck = Check($"Follow wall   ·   {WindowExpansion.Direction(position, Canvas.PlanBearing):0.##}°",
                item.FollowWall == true, follow =>
                {
                    int i = items.FindIndex(w => w.Id == item.Id);
                    items[i] = items[i] with { FollowWall = follow ? true : null };
                    Refresh();
                }, "Use the outward direction of the nearest wall. Moving the window updates its bearing. Uncheck to restore the manual value.");
        }
        var ids = WindowExpansion.Targets(program, WithGroups(), item);
        var blind = ids.Length == 1 ? project.Index.Objects.GetValueOrDefault(ids[0]) : null;
        details.Children.Add(Text(blind == null ? "Planned settings. Map this window to one blind in Blueprint → For each window." :
            $"Overrides {blind.Title} at compile time. Leave blank to inherit. Values below show the current preview.", Gray, 13));
        foreach (var (key, spec) in ShadingSettings.Fields)
        {
            if (key == "Dir" && item.FollowWall == true) continue;
            var pin = blind == null ? null : project.Hardware.Port(blind.Id, key);
            var line = new DockPanel { Margin = new(0, 4, 5, 0) };
            var box = PropertyInput.Create(key, spec, values.GetValueOrDefault((item.Id, key)) ?? "",
                value => values[(item.Id, key)] = value, pin?.DefaultValue);
            var label = Text(spec.Caption, "CAD9EB", 13);
            label.ToolTip = spec.Hint(key);
            if (spec.Options != null)
            {
                DockPanel.SetDock(label, Dock.Top);
                line.Children.Add(label);
            }
            else
            {
                box.Width = 72;
                var unit = Text(spec.Unit, Gray, 12);
                unit.Width = 25;
                unit.Margin = new(5, 0, 0, 0);
                unit.ToolTip = label.ToolTip;
                DockPanel.SetDock(unit, Dock.Right);
                line.Children.Add(unit);
                DockPanel.SetDock(box, Dock.Right);
                if (pin?.DefaultValue is string current)
                    label.Inlines.Add(new System.Windows.Documents.Run("   " + spec.Format(current)) { Foreground = Ink(Mint) });
            }
            line.Children.Add(box);
            if (spec.Options == null) line.Children.Add(label);
            details.Children.Add(line);
        }
    }

    internal StudioPage Result()
    {
        if (!TryBearing(out decimal bearing))
            throw new InvalidDataException("Enter a plan bearing between 0 and 360 degrees.");
        Canvas.PlanBearing = bearing % 360;
        if (groups.Any(g => g.Name.Length == 0 || g.Members.Count == 0) ||
            groups.GroupBy(g => g.Kind).Any(set => set.Select(g => g.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != set.Count()))
            throw new InvalidDataException("Give each group a unique name and at least one member.");
        RoomItem Read(RoomItem item)
        {
            if (string.IsNullOrWhiteSpace(item.Name)) throw new InvalidDataException("Give every room item a name.");
            if (item.Kind != "Windows") return item;
            if (item.Reference != null && item.Reference == item.DownReference)
                throw new InvalidDataException($"Choose different motor outputs for {item.Name}.");
            var settings = new Dictionary<string, decimal>();
            foreach (var ((_, key), text) in values.Where(p => p.Key.Item == item.Id && p.Value.Length > 0))
            {
                if (!decimal.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                    throw new InvalidDataException($"Enter a number for {item.Name} · {key}.");
                ShadingSettings.Validate(key, value);
                settings.Add(key, value);
            }
            return item with { ShadeSettings = settings.Count == 0 ? null : settings };
        }
        var r = Canvas.Room;
        return WithGroups() with { Items = items.Select(Read).ToArray(), Outline = new(r.Left, r.Top, r.Width, r.Height) };
    }
}
