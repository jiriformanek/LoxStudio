using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using LoxoneStudio.Loxone;
using static LoxoneStudio.Editor.Palette;
using static LoxoneStudio.Editor.StudioDialog;

namespace LoxoneStudio.Editor;

public partial class MainWindow
{
    private Dictionary<string, Parameter> WindowCallParameters(PageFunction call, Subgraph function,
        Dictionary<string, JsonElement> storedArgs)
    {
        var source = Design.WindowRooms?.GetValueOrDefault(call.Id);
        var table = Design.WindowTables?.GetValueOrDefault(call.Id);
        if (call.Instance != null || source == null && table == null) return function.Parameters;

        // An inherited value that merely forwards to a window-driven blind has
        // no call-specific setting until the user explicitly supplies a fallback.
        // Preserve existing fallbacks and parameters consumed by other logic.
        bool IsWindowFallback(string name, Parameter parameter)
        {
            if (parameter.Inherit != true || parameter.Default.ValueKind != JsonValueKind.Undefined || storedArgs.ContainsKey(name) ||
                function.PortMinimums?.Values.Any(p => p.Parameter == name) == true ||
                function.Nodes.Values.Any(n => n.When?.Parameter == name ||
                    n.Expansion?.SourceCount == name || n.Expansion?.TargetCount == name)) return false;
            var uses = function.Nodes.Values.SelectMany(n => n.Args.Where(a => a.Value.ValueKind == JsonValueKind.String &&
                a.Value.GetString() == "$" + name).Select(a => (Node: n, Setting: a.Key))).ToArray();
            return uses.Length > 0 && uses.All(u => u.Node.Native == "AutoJalousie" && u.Node.WindowInput != false &&
                ShadingSettings.Fields.ContainsKey(u.Setting));
        }

        var parameters = function.Parameters.Where(p => !IsWindowFallback(p.Key, p.Value)).ToDictionary();
        if (parameters.Count == function.Parameters.Count) return parameters;
        Heading(Inspector, "Shade settings");
        Explain("Travel times, slats, direction and automatic shading come from the assigned windows. Blank window settings inherit Config values.");
        if (Rooms.FirstOrDefault(r => r.Id == source) is { } room)
        {
            var item = Design.WindowItems?.GetValueOrDefault(call.Id);
            Btn(Inspector, "Edit window settings…", () =>
            {
                Flush();
                var dialog = RoomLayoutDialog(Rooms.Single(r => r.Id == room.Id));
                if (item != null) ((RoomDesigner)dialog.Tag).Canvas.Select(item);
                dialog.ShowDialog();
            }, Mint);
        }
        else if (table != null)
            Explain("Edit individual shade properties under Window tables.");
        return parameters;
    }

    private Action<PageDesign> WindowTableChoice(string id)
    {
        var saved = Design.WindowTables?.GetValueOrDefault(id);
        var source = Design.WindowRooms?.GetValueOrDefault(id);
        var groupId = Design.WindowGroups?.GetValueOrDefault(id);
        var itemId = Design.WindowItems?.GetValueOrDefault(id);
        var singles = new Dictionary<string, (string Room, string Item)>();
        var groups = new Dictionary<string, (string Room, string Group)>();
        var tables = new Dictionary<string, string> { [""] = "One controller" };
        var data = new Dictionary<string, WindowRow[]>();
        foreach (var room in Rooms.Where(r => r.Sections.ContainsKey(PageId)))
        {
            var rows = WindowExpansion.FromRoom(room);
            if (rows.Length == 0) continue;
            tables["room:" + room.Id] = "House · " + room.Name + "  ·  " + rows.Length;
            data["room:" + room.Id] = rows;
            foreach (var window in rows)
            {
                var key = "window:" + room.Id + "/" + window.Id;
                singles.Add(key, (room.Id, window.Id));
                data[key] = [window];
                tables[key] = $"Window · {window.Name}  /  {room.Name}";
            }
            foreach (var group in room.ShadingGroups ?? [])
            {
                var key = "group:" + room.Id + "/" + group.Id;
                groups.Add(key, (room.Id, group.Id));
                data[key] = WindowExpansion.FromRoom(room, group.Id);
                tables[key] = $"Group · {group.Name}  /  {room.Name}  ·  {data[key].Length}";
            }
        }
        foreach (var (name, rows) in doc.Program.WindowTables ?? [])
        {
            tables["table:" + name] = name + "  ·  " + rows.Length;
            data["table:" + name] = rows;
        }
        Heading(Inspector, "For each window");
        string initial = itemId != null ? "window:" + source + "/" + itemId :
            groupId != null ? "group:" + source + "/" + groupId :
            source != null ? "room:" + source : saved != null ? "table:" + saved : "";
        var table = new ComboBox { ItemsSource = tables, DisplayMemberPath = "Value", SelectedValuePath = "Key", SelectedValue = initial };
        table.SetResourceReference(StyleProperty, "HousePicker");
        Inspector.Children.Add(table);
        var panel = new StackPanel();
        Inspector.Children.Add(panel);
        var picks = new Dictionary<string, ComboBox>();
        void Bindings()
        {
            panel.Children.Clear();
            picks.Clear();
            if (table.SelectedValue is not string choice || !data.TryGetValue(choice, out var rows)) return;
            var options = new Dictionary<string, string> { [""] = "Skip this window" };
            var roomId = singles.TryGetValue(choice, out var single) ? single.Room :
                groups.TryGetValue(choice, out var selected) ? selected.Room :
                choice.StartsWith("room:") ? choice[5..] : null;
            var room = Rooms.FirstOrDefault(r => r.Id == roomId);
            foreach (var obj in original!.Index.Objects.Values.Where(o => o.Type == "AutoJalousie" && o.ParentId != null &&
                         (o.ParentId == PageId || room?.Sections.ContainsKey(o.ParentId) == true) &&
                         doc.Program.Pages?.GetValueOrDefault(o.ParentId)?.Removed.ContainsKey(o.Id) != true)
                         .OrderBy(o => o.ParentId != PageId).ThenBy(o => o.Title))
                options[obj.Id] = obj.Title + "  ·  " + original.Index.Objects[obj.ParentId!].Title +
                    (obj.ParentId == PageId ? "" : "  (central only)");
            Heading(panel, "Room hardware bindings");
            if (groups.ContainsKey(choice))
                panel.Children.Add(Text("For overlapping groups, use a separate Central Shading controller for each group.", Mint, 12));
            panel.Children.Add(Text("Window values override the call's defaults. Edit them in Room layout.", Gray, 12));
            foreach (var row in rows)
            {
                panel.Children.Add(Text(row.Name, Mint, 13));
                if (row.Settings.Count > 0)
                    panel.Children.Add(Text(string.Join("   ·   ", row.Settings.Select(p =>
                        ShadingSettings.Fields.TryGetValue(p.Key, out var spec)
                            ? spec.Caption + " " + spec.Format(p.Value.ToString(CultureInfo.InvariantCulture))
                            : p.Key + " " + p.Value)), Gray, 12));
                var assigned = source == roomId || choice == initial
                    ? Design.WindowBindings?.GetValueOrDefault(id)?.GetValueOrDefault(row.Id) : null;
                if (assigned == null && choice != initial && room?.Items?.FirstOrDefault(w => w.Id == row.Id)?.Block is string linked &&
                    options.ContainsKey(linked)) assigned = linked;
                var pick = new ComboBox { ItemsSource = options, DisplayMemberPath = "Value", SelectedValuePath = "Key",
                    SelectedValue = assigned ?? "" };
                pick.SetResourceReference(StyleProperty, "HousePicker");
                pick.SelectionChanged += (_, _) => { pending = true; UpdateTitle(); };
                picks[row.Id] = pick;
                panel.Children.Add(pick);
            }
        }
        Bindings();
        table.SelectionChanged += (_, _) => { Bindings(); pending = true; UpdateTitle(); };
        Btn(Inspector, "Window tables…", () =>
        {
            Flush();
            EditWindowTables(table.SelectedValue is string choice && choice.StartsWith("table:") ? choice[6..] : null);
        }, Mint);
        return d =>
        {
            RoomAsset.ClearWindow(d, id);
            if (table.SelectedValue is not string { Length: > 0 } name) return;
            if (singles.TryGetValue(name, out var single))
            {
                (d.WindowRooms ??= [])[id] = single.Room;
                (d.WindowItems ??= [])[id] = single.Item;
            }
            else if (groups.TryGetValue(name, out var group))
            {
                (d.WindowRooms ??= [])[id] = group.Room;
                (d.WindowGroups ??= [])[id] = group.Group;
            }
            else if (name.StartsWith("room:")) (d.WindowRooms ??= [])[id] = name[5..];
            else (d.WindowTables ??= [])[id] = name[6..];
            (d.WindowBindings ??= [])[id] = picks.Where(p => p.Value.SelectedValue is string { Length: > 0 })
                .ToDictionary(p => p.Key, p => (string)p.Value.SelectedValue);
        };
    }

    private void EditWindowTables(string? selectedTable = null)
    {
        if (original == null && !LoadProject()) return;
        if (WindowTableDialog(selectedTable).ShowDialog() != true) return;
        if (nativePage != null) ShowBlueprint(nativePage, NativeSurface.Selected, false);
        else Render();
    }

    internal StudioDialog WindowTableDialog(string? selectedTable = null)
    {
        var dialog = new StudioDialog(this, "Window tables",
            "Define windows and per-window settings. Blank cells inherit the function or Config value. Bind each row to hardware in the room Blueprint.", 1200, 560);
        var menu = new WrapPanel { Margin = new(0, 12, 0, 0) };
        dialog.Header.Children.Add(menu);
        var tables = doc.Program.WindowTables ?? [];
        var assets = new ComboBox { Width = 235, ItemsSource = new[] { "+ New window table" }.Concat(tables.Keys).ToArray(),
            SelectedIndex = Math.Max(0, tables.Keys.ToList().IndexOf(selectedTable ?? "") + 1) };
        var name = new TextBox { Width = 235, ToolTip = "Asset name" };
        assets.SetResourceReference(StyleProperty, "HousePicker");
        menu.Children.Add(assets);
        menu.Children.Add(Text("    Name"));
        menu.Children.Add(name);
        var grid = new StackPanel();
        var scroll = Scroll(grid);
        scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        dialog.Body.Child = scroll;
        var entries = new List<Func<WindowRow?>>();
        string? Asset() => assets.SelectedIndex > 0 ? (string)assets.SelectedItem : null;
        void Rows()
        {
            grid.Children.Clear();
            entries.Clear();
            var header = new StackPanel { Orientation = Orientation.Horizontal };
            grid.Children.Add(header);
            void Column(string title, double width)
            {
                var cell = Text(title, "99BED9", 13);
                cell.Width = width - 10;
                header.Children.Add(cell);
            }
            Column("Include", 76);
            Column("Window name", 165);
            foreach (var (key, field) in ShadingSettings.Fields)
                Column(field.Caption + "\n" + key + (field.Unit == "" ? "" : " · " + field.Unit), field.Options == null ? 132 : 226);
            var existing = Asset();
            var initial = existing != null ? tables[existing] : CurrentRoom != null ? WindowExpansion.FromRoom(CurrentRoom) : [];
            foreach (var row in initial) AddRow(row);
            if (initial.Length == 0) AddRow(null);
            dialog.Status.Text = "Uncheck rows to remove them. Scroll right for all 23 settings.";
        }
        void AddRow(WindowRow? row)
        {
            string key = row?.Id ?? Guid.NewGuid().ToString("N");
            var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 4, 0, 0) };
            grid.Children.Add(line);
            var check = new CheckBox { IsChecked = true, Width = 76, VerticalAlignment = VerticalAlignment.Center };
            line.Children.Add(check);
            TextBox Cell(string value, double width, string tip)
            {
                var box = new TextBox { Text = value, Width = width - 6, Margin = new(0, 0, 6, 0), ToolTip = tip };
                box.TextChanged += (_, _) => check.IsChecked = true;
                line.Children.Add(box);
                return box;
            }
            var title = Cell(row?.Name ?? "Window " + (entries.Count + 1), 165, "Unique name for the output pins");
            var fields = new Dictionary<string, string>();
            foreach (var (fieldKey, field) in ShadingSettings.Fields)
            {
                fields[fieldKey] = row != null && row.Settings.TryGetValue(fieldKey, out var value)
                    ? value.ToString(CultureInfo.InvariantCulture) : "";
                var input = PropertyInput.Create(fieldKey, field, fields[fieldKey], text =>
                {
                    fields[fieldKey] = text;
                    check.IsChecked = true;
                });
                input.Width = field.Options == null ? 126 : 220;
                input.Margin = new(0, 0, 6, 0);
                line.Children.Add(input);
            }
            entries.Add(() =>
            {
                if (check.IsChecked != true) return null;
                var values = new Dictionary<string, decimal>();
                foreach (var (key, text) in fields.Where(p => !string.IsNullOrWhiteSpace(p.Value)))
                {
                    if (!decimal.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var n))
                        throw new InvalidDataException($"Enter a number for {title.Text} · {key}.");
                    values[key] = n;
                }
                return new(title.Text.Trim(), key, values);
            });
        }
        void LoadRows()
        {
            var asset = Asset();
            name.IsReadOnly = asset != null;
            name.Text = asset ?? BlueprintDocument.Unique("Windows " + (CurrentRoom?.Name ?? nativePage?.Title ?? "1"), tables.Keys);
            Rows();
        }
        LoadRows();
        assets.SelectionChanged += (_, _) => LoadRows();
        dialog.ActionButton(menu, "+ Window", () => { AddRow(null); scroll.ScrollToEnd(); });
        void Save(bool remove)
        {
            if (remove && Asset() == null) throw new InvalidDataException("Choose a saved table first.");
            var key = name.Text.Trim();
            if (Asset() == null && tables.ContainsKey(key)) throw new InvalidDataException("Choose a different table name.");
            var rows = remove ? null : entries.Select(read => read()).OfType<WindowRow>().ToArray();
            ChangePages(() => doc.SetWindowTable(key, rows));
            dialog.DialogResult = true;
        }
        dialog.ActionButton(dialog.Actions, "Remove table", () => Save(true));
        dialog.ActionButton(dialog.Actions, "Save table", () => Save(false), true);
        return dialog;
    }
}
