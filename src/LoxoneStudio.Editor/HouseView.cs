using System.IO;
using System.Windows;
using System.Windows.Controls;
using LoxoneStudio.Loxone;
using static LoxoneStudio.Editor.Palette;
using static LoxoneStudio.Editor.StudioDialog;

namespace LoxoneStudio.Editor;

public partial class MainWindow
{
    private Expander HardwarePanel(PlanBindings io, Action<string> reveal)
    {
        var panel = new StackPanel { Margin = new(0, 7, 9, 0) };
        var search = new TextBox { ToolTip = "Filter by device, signal, function, type or ID" };
        var controls = new DockPanel();
        controls.Children.Add(Text("Filter", Gray, 13));
        controls.Children.Add(search);
        panel.Children.Add(controls);
        var rows = new StackPanel();
        panel.Children.Add(new ScrollViewer { Content = rows, MaxHeight = 235, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        void Filter()
        {
            rows.Children.Clear();
            foreach (var binding in io.Rows)
            {
                string channel = binding.Type + "  ·  " + HardwareSelection.ShortId(binding.DeviceId);
                var hint = $"{binding.Caption}\n{binding.Device}  ·  {channel}\nConfig {binding.Page}\n{binding.DeviceId}";
                if (!hint.Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                var row = Btn(rows, "", () => reveal(binding.Reference), bg: "202B38", tip: hint + "\nOpen in Blueprint");
                row.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                row.Padding = new(7, 4, 7, 4);
                row.Margin = new(0, 4, 3, 0);
                row.Tag = binding;
                var content = new DockPanel();
                var direction = Text(binding.Input ? "IN" : "OUT", binding.Virtual ? "CEB3FF" : binding.Input ? Mint : "91C9FF", 12);
                direction.Width = 29;
                content.Children.Add(direction);
                var labels = new StackPanel();
                labels.Children.Add(new TextBlock { Text = binding.Caption, Foreground = Ink("E1EBF7"),
                    TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 13 });
                labels.Children.Add(new TextBlock { Text = channel + (binding.Device == binding.Name ? "" : "  ·  " + binding.Device),
                    TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Ink(Gray), FontSize = 12 });
                content.Children.Add(labels);
                row.Content = content;
            }
            if (rows.Children.Count == 0) rows.Children.Add(Text("No matching references.", Gray));
        }
        search.TextChanged += (_, _) => Filter();
        Filter();
        int unused = io.Rows.Length - io.Inputs - io.Outputs;
        return new Expander { Header = "Hardware   ·   " + io.Summary + (unused > 0 ? $"   ·   {unused} unused" : ""),
            Content = panel, IsExpanded = io.Rows.Length > 0, Foreground = Ink(Mint), Margin = new(0, 10, 0, 0) };
    }

    // House items describe a room. Links use Config identities so a controller
    // stays reachable after a Blueprint wraps it in a function.
    internal StudioDialog HouseDialog()
    {
        var view = new StudioDialog(this, "House",
            "Select a room or garden zone to inspect wiring. Double-click to open its Blueprint. The layout is schematic.", 1730, 940);
        var rooms = Rooms;
        if (rooms.Length == 0) throw new InvalidDataException("Map a Config page to a room first.");
        var current = CurrentRoom ?? rooms.FirstOrDefault(r => HousePlan.Level(r) != "Other pages") ?? rooms.First();
        var preview = projection != null && projected == (original, doc, doc.Revision)
            ? projection : PageCompiler.Build(original!, doc.Program);
        var index = preview.Build.Project.Index;
        var signals = PlanBindings.From(preview);
        bool showHardware = true;
        var garden = rooms.ToDictionary(r => r.Id, r => r.ShowInGarden ?? GardenPlan.Suggested(r));
        bool overview = HousePlan.Level(current) != "Other pages" || garden[current.Id];
        var draft = new Dictionary<string, List<RoomItem>>();
        var shading = rooms.ToDictionary(r => r.Id, r => (r.ShadingGroups ?? []).ToList());
        var changed = new HashSet<string>();
        var assets = doc.Program.Accessories?.ToList() ?? [];
        var related = rooms.ToDictionary(r => r.Id, r => (r.LinkedRooms ?? []).ToHashSet());
        bool linksChanged = false;
        var body = new Grid();
        body.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new() { Width = new(.46, GridUnitType.Star), MinWidth = 380, MaxWidth = 540 });
        view.MinWidth = Math.Min(1020, SystemParameters.WorkArea.Width);
        view.Body.Child = body;
        var sidebar = new DockPanel { Margin = new(0, 0, 22, 0) };
        body.Children.Add(sidebar);
        var tabs = new WrapPanel { Margin = new(0, 0, 0, 12) };
        DockPanel.SetDock(tabs, Dock.Top);
        sidebar.Children.Add(tabs);
        var legend = new WrapPanel { Margin = new(0, 12, 0, 0) };
        DockPanel.SetDock(legend, Dock.Bottom);
        sidebar.Children.Add(legend);
        foreach (var section in RoomSections.Categories(doc.Program).Values)
        {
            legend.Children.Add(new Image { Source = SectionIcons.Icon(section), Width = 17, Height = 17, Margin = new(6, 0, 5, 0) });
            legend.Children.Add(Text(section, Gray, 13));
        }
        var display = new Border { Background = Ink("111820"), CornerRadius = new(8), Padding = new(10) };
        sidebar.Children.Add(display);
        var details = new StackPanel();
        var scroll = Scroll(details);
        Grid.SetColumn(scroll, 1);
        body.Children.Add(scroll);
        string[] kinds = ["Windows", "Shades", "Lights", "Buttons", "Heat", RoomAsset.Temperature, RoomAsset.Motion, "Audio", "Others"];
        List<RoomItem> Items(StudioPage room)
        {
            if (draft.TryGetValue(room.Id, out var saved)) return saved;
            return draft[room.Id] = RoomInventory(room, index);
        }
        void Commit()
        {
            if (changed.Count == 0 && !linksChanged) return;
            foreach (var room in rooms.Where(r => changed.Contains(r.Id)))
            {
                var items = Items(room);
                if (items.Any(i => string.IsNullOrWhiteSpace(i.Name)))
                    throw new InvalidDataException($"Give every item in {room.Name} a name.");
                var roomGroups = shading[room.Id];
                if (roomGroups.Any(g => string.IsNullOrWhiteSpace(g.Name) || g.WindowIds.Length == 0) ||
                    roomGroups.Select(g => g.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != roomGroups.Count)
                    throw new InvalidDataException($"Give each shading group in {room.Name} a unique name and at least one window.");
                if (items.Where(i => i.Block != null).GroupBy(i => i.Block).Any(g => g.Count() > 1))
                    throw new InvalidDataException($"A controller in {room.Name} is linked twice.");
            }
            ChangePages(() =>
            {
                doc.SetStudioPages(rooms.Select(r => r with
                {
                    Items = changed.Contains(r.Id) ? Items(r).ToArray() : r.Items,
                    LightGroups = changed.Contains(r.Id) ? PruneLights(r.LightGroups, Items(r)) : r.LightGroups,
                    ShadingGroups = shading[r.Id].Count == 0 ? null : shading[r.Id].ToArray(),
                    ShowInGarden = garden[r.Id] == GardenPlan.Suggested(r) ? null : garden[r.Id],
                    LinkedRooms = related[r.Id].Count == 0 ? null : related[r.Id].ToArray()
                }).ToArray(), assets.ToArray());
            });
            if (nativePage != null && NativeSurface.PageEditable) ShowBlueprint(nativePage, NativeSurface.Selected, false);
            else RefreshExplorer();
            UpdateTitle();
        }
        void Open(string? block = null, bool windows = false)
        {
            Commit();
            view.Close();
            var source = block == null ? null : index.Objects.GetValueOrDefault(block)?.ParentId;
            OpenRoom(Rooms.Single(r => r.Id == current.Id), source);
            if (!NativeSurface.PageEditable) return;
            if (block != null && Scene!.Owners.TryGetValue(block, out var owner))
            {
                InspectPage(owner);
                NativeSurface.Reveal(owner);
            }
            if (windows) EditWindowTables();
        }
        var groups = rooms.GroupBy(HousePlan.Level).OrderBy(g => g.Key == "Other pages").ThenBy(g => g.Key).ToArray();
        bool unmapped = entries.Any(e => e.Id != null && !rooms.Any(r => r.Sections.ContainsKey(e.Id)));
        void Choose(StudioPage room, bool all = false)
        {
            overview = all;
            current = room;
            Navigation();
            ShowRoom();
            scroll.ScrollToTop();
        }
        var openPage = view.ActionButton(view.Actions, "Open Blueprint", () => Open());
        void Navigation(int? accessory = null)
        {
            if (accessory != null) overview = false;
            tabs.Children.Clear();
            openPage.Visibility = accessory == null ? Visibility.Visible : Visibility.Collapsed;
            string level = overview ? "Overview" : accessory == null ? HousePlan.Level(current) : "Accessories";
            view.ActionButton(tabs, "Overview", () => Choose(HousePlan.Level(current) != "Other pages" || garden[current.Id] ?
                current : rooms.FirstOrDefault(r => HousePlan.Level(r) != "Other pages" || garden[r.Id]) ?? current, true), overview);
            foreach (var group in groups)
                view.ActionButton(tabs, group.Key + "  ·  " + group.Count(), () => Choose(group.First()), level == group.Key);
            view.ActionButton(tabs, "Accessories  ·  " + assets.Count, () => Navigation(0), accessory != null);
            view.ActionButton(tabs, "Global I/O", () => { Commit(); view.Close(); HouseIoDialog().ShowDialog(); });
            view.ActionButton(tabs, "Published signals", () => { Commit(); view.Close(); PublishedDialog().ShowDialog(); });
            if (accessory is int active)
            {
                legend.Visibility = Visibility.Collapsed;
                var cards = new StackPanel();
                display.Child = Scroll(cards);
                details.Children.Clear();
                scroll.ScrollToTop();
                cards.Children.Add(Text("Accessories", "ECF3FF", 20));
                cards.Children.Add(Text("Keep related pages together, even when they serve several rooms or move between them.", Gray));
                view.ActionButton(cards, "+ Add accessory", () =>
                {
                    assets.Add(new(BlueprintDocument.Unique("Accessory", assets.Select(a => a.Name)), []));
                    linksChanged = true;
                    Navigation(assets.Count - 1);
                });
                var buttons = new List<Button>();
                foreach (var (asset, n) in assets.Select((a, n) => (a, n)))
                {
                    var b = view.ActionButton(cards, asset.Name, () => Navigation(n), n == active);
                    b.HorizontalContentAlignment = HorizontalAlignment.Left;
                    buttons.Add(b);
                }
                if (assets.Count == 0)
                {
                    details.Children.Add(Text("For example, add a car and link its charging and control pages. You can also link it to the garage.", Gray));
                    return;
                }
                Heading(details, "Accessory name");
                var title = new TextBox { Text = assets[active].Name };
                details.Children.Add(title);
                title.TextChanged += (_, _) =>
                {
                    buttons[active].Content = title.Text.Trim();
                    assets[active] = assets[active] with { Name = title.Text.Trim() };
                    linksChanged = true;
                };
                view.ActionButton(details, "Remove accessory", () =>
                {
                    assets.RemoveAt(active);
                    linksChanged = true;
                    Navigation(0);
                }).ToolTip = "Only remove this grouping. The linked pages stay in the project.";
                var links = assets[active].Pages.ToHashSet();
                foreach (var group in groups.OrderByDescending(g => g.Key == "Other pages"))
                {
                    Heading(details, group.Key);
                    foreach (var room in group.OrderByDescending(r => links.Contains(r.Id)))
                        Link(room, links, () => assets[active] = assets[active] with { Pages = links.ToArray() });
                }
                return;
            }
            legend.Visibility = level == "Other pages" ? Visibility.Collapsed : Visibility.Visible;
            Func<StudioPage, PlanBindings>? overlay = showHardware ? signals : null;
            if (level != "Other pages")
                view.ActionButton(tabs, "Hardware", () => { showHardware = !showHardware; Navigation(); ShowRoom(); }, showHardware);
            if (overview)
            {
                var board = new Grid();
                board.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) });
                board.RowDefinitions.Add(new() { Height = GridLength.Auto });
                var strip = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1 };
                var sheets = groups.Where(g => g.Key != "Other pages")
                    .SelectMany(g => g.OrderBy(r => r.Id).Chunk(8).Select((rooms, i) =>
                        (Title: g.Key + (g.Count() > 8 ? " / " + (i + 1) : ""), Rooms: rooms))).ToArray();
                foreach (var sheet in sheets)
                {
                    var panel = new DockPanel { Margin = new(4, 0, 4, 0) };
                    var caption = view.ActionButton(panel, sheet.Title + "   ·   " + sheet.Rooms.Length + " rooms     ↗",
                        () => Choose(sheet.Rooms.FirstOrDefault(r => r.Id == current.Id) ?? sheet.Rooms.First()));
                    caption.HorizontalContentAlignment = HorizontalAlignment.Left;
                    DockPanel.SetDock(caption, Dock.Top);
                    panel.Children.Add(HousePlan.Draw(sheet.Rooms, current.Id, Items, r => Choose(r, true),
                        () => Open(), overlay, true));
                    strip.Children.Add(panel);
                }
                strip.MinWidth = sheets.Length * 395;
                var floors = new ScrollViewer { Content = strip, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
                floors.SizeChanged += (_, _) => strip.Width = floors.ActualWidth;
                double offset = display.Child is Grid old && old.Children[0] is ScrollViewer prior ? prior.HorizontalOffset : 0;
                floors.ScrollToHorizontalOffset(offset);
                board.Children.Add(floors);
                var zones = rooms.Where(r => garden[r.Id]).ToArray();
                var outdoors = new DockPanel { Margin = new(4, 6, 4, 3) };
                var title = Text("Garden   ·   " + zones.Length + " zones", "9BE1B9", 16);
                DockPanel.SetDock(title, Dock.Top);
                outdoors.Children.Add(title);
                outdoors.Children.Add(Scroll(GardenPlan.Draw(zones, current.Id, r => Choose(r, true), () => Open(), overlay)));
                outdoors.MaxHeight = 250;
                Grid.SetRow(outdoors, 1);
                board.Children.Add(outdoors);
                display.Child = board;
                return;
            }
            var onLevel = groups.Single(g => g.Key == level).OrderBy(r => r.Id).ToArray();
            if (level != "Other pages")
            {
                var sheet = onLevel.Chunk(8).Single(chunk => chunk.Any(r => r.Id == current.Id));
                if (onLevel.Length > 8)
                    foreach (var (group, n) in onLevel.Chunk(8).Select((chunk, n) => (chunk, n)))
                        view.ActionButton(tabs, "Plan " + (n + 1), () => Choose(group[0]), group[0].Id == sheet[0].Id);
                display.Child = HousePlan.Draw(sheet, current.Id, Items, r => Choose(r), () => Open(), overlay);
                return;
            }
            var list = new StackPanel();
            var search = new TextBox { ToolTip = "Search other pages", Margin = new(4, 5, 8, 12) };
            void Filter()
            {
                list.Children.Clear();
                bool Match(string name) => name.Contains(search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase);
                foreach (var room in onLevel.Where(r => Match(r.Name)).OrderBy(r => r.Name))
                {
                    var b = view.ActionButton(list, room.Name, () =>
                    {
                        current = room;
                        ShowRoom();
                        scroll.ScrollToTop();
                        Filter();
                    }, room.Id == current.Id);
                    b.HorizontalContentAlignment = HorizontalAlignment.Left;
                }
            }
            search.TextChanged += (_, _) => Filter();
            var other = new DockPanel();
            DockPanel.SetDock(search, Dock.Top);
            other.Children.Add(search);
            other.Children.Add(Scroll(list));
            display.Child = other;
            Filter();
        }
        void Link(StudioPage target, HashSet<string> ids, Action? update = null)
        {
            var line = new DockPanel();
            var open = view.ActionButton(line, "→", () => Choose(target));
            DockPanel.SetDock(open, Dock.Right);
            var check = new CheckBox { Content = target.Name, IsChecked = ids.Contains(target.Id),
                VerticalAlignment = VerticalAlignment.Center, Foreground = Ink("D1DDEE") };
            check.Click += (_, _) =>
            {
                if (check.IsChecked == true) ids.Add(target.Id);
                else ids.Remove(target.Id);
                linksChanged = true;
                update?.Invoke();
            };
            line.Children.Add(check);
            details.Children.Add(line);
        }
        void ShadingGroups(StudioPage room, RoomItem[] windows)
        {
            var collection = shading[room.Id];
            var head = new DockPanel { Margin = new(0, 9, 0, 5) };
            details.Children.Add(head);
            var add = view.ActionButton(head, "+ Group", () =>
            {
                collection.Add(new(Guid.NewGuid().ToString("N"),
                    BlueprintDocument.Unique("Group", collection.Select(g => g.Name)), windows.Select(w => w.Id).ToArray()));
                changed.Add(room.Id);
                ShowRoom();
                var name = details.Children.OfType<TextBox>().Last();
                name.Focus();
                name.SelectAll();
            });
            add.IsEnabled = windows.Length > 0;
            DockPanel.SetDock(add, Dock.Right);
            head.Children.Add(Text("Shading groups   ·   " + collection.Count, Mint, 14));
            if (collection.Count > 0)
                details.Children.Add(Text("A window can belong to several groups. Choose a group on the room’s shading call.", Gray, 12));
            for (var n = 0; n < collection.Count; n++)
            {
                int i = n;
                var group = collection[i];
                var name = new TextBox { Text = group.Name, Margin = new(0, 8, 6, 3), Tag = group.Id };
                details.Children.Add(name);
                name.TextChanged += (_, _) =>
                {
                    collection[i] = collection[i] with { Name = name.Text.Trim() };
                    changed.Add(room.Id);
                };
                var row = new WrapPanel { Margin = new(0, 3, 0, 6), Tag = group.Id };
                details.Children.Add(row);
                var members = group.WindowIds.ToHashSet();
                foreach (var window in windows)
                {
                    var box = new CheckBox { Content = window.Name, Tag = window.Id, IsChecked = members.Contains(window.Id),
                        Foreground = Ink("D3E5F3"), Margin = new(5, 6, 12, 4) };
                    box.Click += (_, _) =>
                    {
                        if (box.IsChecked == true) members.Add(window.Id);
                        else members.Remove(window.Id);
                        collection[i] = collection[i] with { WindowIds = members.ToArray() };
                        changed.Add(room.Id);
                    };
                    row.Children.Add(box);
                }
                view.ActionButton(row, "Remove group", () =>
                {
                    collection.RemoveAt(i);
                    changed.Add(room.Id);
                    ShowRoom();
                }).Foreground = Ink("FF9A99");
            }
        }

        void ShowRoom()
        {
            details.Children.Clear();
            var items = Items(current);
            details.Children.Add(Text(current.Name, "ECF3FF", 22));
            details.Children.Add(Text(string.Join("    /    ", current.Sections.Keys.Select(id => index.Objects.GetValueOrDefault(id)?.Title)), Gray));
            if (HousePlan.Level(current) == "Other pages")
            {
                var outdoors = new CheckBox { Content = "Show in garden", IsChecked = garden[current.Id],
                    Foreground = Ink("9BE1B9"), Margin = new(0, 9, 0, 6) };
                outdoors.Click += (_, _) =>
                {
                    garden[current.Id] = outdoors.IsChecked == true;
                    linksChanged = true;
                    if (overview) Navigation();
                };
                details.Children.Add(outdoors);
            }
            if (showHardware) details.Children.Add(HardwarePanel(signals(current), id => Open(id)));
            var linked = new WrapPanel();
            details.Children.Add(linked);
            foreach (var page in rooms.Where(p => related[p.Id].Contains(current.Id)))
                view.ActionButton(linked, page.Name + " →", () => Choose(page));
            foreach (var (asset, n) in assets.Select((a, n) => (a, n)).Where(p => p.a.Pages.Contains(current.Id)))
                view.ActionButton(linked, asset.Name + " →", () => Navigation(n));
            var tools = new WrapPanel { Margin = new(0, 12, 0, 10) };
            details.Children.Add(tools);
            foreach (var kind in kinds)
                view.ActionButton(tools, "+ " + kind, () =>
                {
                    items.Add(new(kind, BlueprintDocument.Unique(kind, items.Select(i => i.Name))));
                    changed.Add(current.Id);
                    Navigation();
                    ShowRoom();
                    details.Children.OfType<DockPanel>().Last(r => Equals(r.Tag, kind)).BringIntoView();
                });
            if (items.Count == 0)
                details.Children.Add(Text("Add the first item above. You can connect it later.", Gray));
            foreach (var kind in kinds)
            {
                var ids = Enumerable.Range(0, items.Count).Where(i => items[i].Kind == kind).ToArray();
                if (ids.Length == 0) continue;
                Heading(details, kind + "   ·   " + ids.Length);
                foreach (var i in ids)
                {
                    var item = items[i];
                    var row = new DockPanel { Margin = new(0, 3, 10, 4), Tag = kind };
                    details.Children.Add(row);
                    var title = new TextBox { Text = item.Name, Width = 140, Margin = new(0, 0, 8, 0) };
                    title.TextChanged += (_, _) =>
                    {
                        items[i] = items[i] with { Name = title.Text.Trim() };
                        if (kind == "Windows")
                            foreach (var box in details.Children.OfType<WrapPanel>().SelectMany(p => p.Children.OfType<CheckBox>())
                                         .Where(b => Equals(b.Tag, item.Id))) box.Content = title.Text.Trim();
                        changed.Add(current.Id);
                    };
                    row.Children.Add(title);
                    var actions = new StackPanel { Orientation = Orientation.Horizontal };
                    DockPanel.SetDock(actions, Dock.Right);
                    row.Children.Add(actions);
                    view.ActionButton(actions, "→", () => Open(items[i].Block ?? items[i].Reference)).ToolTip = "Reveal in Blueprint";
                    var remove = view.ActionButton(actions, "×", () =>
                    {
                        items.RemoveAt(i);
                        var collection = shading[current.Id];
                        for (var n = 0; n < collection.Count; n++)
                            if (collection[n].WindowIds.Contains(item.Id))
                                collection[n] = collection[n] with { WindowIds = collection[n].WindowIds.Where(id => id != item.Id).ToArray() };
                        changed.Add(current.Id);
                        Navigation();
                        ShowRoom();
                    });
                    remove.ToolTip = "Remove from inventory only. All controllers and logic are preserved.";
                    var obj = (item.Block ?? item.Reference) is string id ? index.Objects.GetValueOrDefault(id) : null;
                    var info = Text(obj == null ? "Planned" : BlockNames.Display(obj.Type) + "   /   " + index.Objects[obj.ParentId!].Title, Gray);
                    info.Margin = new(6, 0, 5, 0);
                    row.Children.Add(info);
                }
                if (kind == "Windows") ShadingGroups(current, items.Where(i => i.Kind == "Windows").ToArray());
            }
            if (items.All(i => i.Kind != "Windows") && shading[current.Id].Count > 0) ShadingGroups(current, []);
            if (items.Any(i => i.Kind == "Windows"))
            {
                Heading(details, "Room logic");
                details.Children.Add(Text("Choose the windows and assign controllers in the room Blueprint.", Gray));
                var links = new WrapPanel();
                details.Children.Add(links);
                foreach (var page in current.Sections.Keys)
                foreach (var call in preview.Calls[page].Where(c => c.Instance == null &&
                    c.Graph.Blocks.Any(b => b.NativeType is "AutoJalousie" or "CentralShade")))
                    view.ActionButton(links, call.Name + "  ·  Bindings →", () =>
                    {
                        changed.Add(current.Id);
                        Open(call.Blocks.Values.First());
                    });
                view.ActionButton(links, "Window tables…", () =>
                {
                    changed.Add(current.Id);
                    Open(windows: true);
                });
            }
            if (HousePlan.Level(current) == "Other pages")
            {
                Heading(details, "Link to rooms");
                details.Children.Add(Text("Show a shortcut in each selected room. Wiring stays on this page.", Gray));
                foreach (var room in rooms.Where(r => HousePlan.Level(r) != "Other pages"))
                    Link(room, related[current.Id]);
            }
            view.Status.Text = "Apply keeps edits in the workspace. Use Save to write the file.";
        }
        Navigation();
        ShowRoom();
        if (unmapped) view.ActionButton(view.Actions, "All Config pages…", () =>
        {
            Commit();
            view.Close();
            BrowsePages(true);
            configList = true;
            PageSearch.Clear();
            MappedOnly.IsChecked = false;
            ListPages();
        });
        view.ActionButton(view.Actions, "Room layout", () =>
        {
            Commit();
            view.Close();
            RoomLayoutDialog(Rooms.Single(r => r.Id == current.Id)).ShowDialog();
        });
        view.ActionButton(view.Actions, "Add or map rooms…", () => { Commit(); view.Close(); MappingDialog().ShowDialog(); });
        view.ActionButton(view.Actions, "Apply", () => { Commit(); view.Close(); }, true);
        return view;
    }
}
