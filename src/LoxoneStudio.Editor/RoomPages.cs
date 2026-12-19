using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using LoxoneStudio.Loxone;
using static LoxoneStudio.Editor.Palette;

namespace LoxoneStudio.Editor;

public partial class MainWindow
{
    private bool configList;
    internal TextBox? StudioPageName { get; private set; }

    private void RoomNameField(StudioPage room)
    {
        var box = StudioPageName = Field("Studio page name", room.Name);
        box.ToolTip = "Rename this workspace only. Press Enter to apply or Escape to cancel.";
        apply = () =>
        {
            string title = box.Text.Trim();
            if (string.IsNullOrEmpty(title) || title.Any(char.IsControl))
                throw new InvalidDataException("Enter a Studio page name.");
            var pages = Rooms;
            if (pages.Any(p => p.Id != room.Id && string.Equals(p.Name.Trim(), title, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("A Studio page already has this name.");
            if (room.Name == title) return;
            doc.Change(() => doc.SetStudioPages(pages.Select(p => p.Id == room.Id ? p with { Name = title } : p).ToArray()));
            projected = (original, doc, doc.Revision);
            PageSearch.Clear();
        };
        var buttons = new WrapPanel { Margin = new(0, 6, 0, 6) };
        Btn(buttons, "Rename", Flush, Mint, "234038");
        Btn(buttons, "Cancel", () => { pending = false; InspectPage(null); UpdateTitle(); });
        Inspector.Children.Add(buttons);
    }

    private void FocusPageName()
    {
        Flush();
        InspectPage(null);
        StudioPageName?.Focus();
        StudioPageName?.SelectAll();
    }
    private string? roomKey;
    internal StudioPage[] Rooms => doc.Program.StudioPages ?? SuggestedPages(entries);
    private StudioPage? CurrentRoom => roomKey == null ? null : Rooms.FirstOrDefault(r => r.Id == roomKey);

    internal static StudioPage[] SuggestedPages(IEnumerable<ExplorerPage> source)
    {
        var rooms = new Dictionary<string, StudioPage>();
        foreach (var e in source.Where(p => p.Id != null))
        {
            var match = Regex.Match(e.Title, @"^(\d{3})(?:[\s_-]+(.+))?$");
            string number = match.Groups[1].Value;
            string id = match.Success ? "room/" + number : "page/" + e.Id;
            if (!rooms.TryGetValue(id, out var room))
                rooms.Add(id, room = new(id, match.Success ? "Room " + number : e.Title, []));
            string section = match.Success ? match.Groups[2].Value : e.Title;
            room.Sections.Add(e.Id!, section switch
            {
                "" => "Main", "stínění" => "Shading", _ => section
            });
        }
        return rooms.Values.ToArray();
    }

    private void ListRooms(string term)
    {
        var rooms = Rooms;
        bool Match(string value) => value.Contains(term, StringComparison.CurrentCultureIgnoreCase);
        var natives = entries.Where(e => e.Id != null).ToDictionary(e => e.Id!);
        int visible = 0;
        foreach (var room in rooms)
        {
            var pages = room.Sections.Keys.Where(natives.ContainsKey).Select(id => natives[id]).ToArray();
            var names = pages.SelectMany(e => e.Calls.Select(i => doc.Program.Instances[i].Function)
                .Concat(doc.Program.Pages?.GetValueOrDefault(e.Id!)?.Nodes.Values.Select(n => n.Call).OfType<string>() ?? [])).ToArray();
            if (MappedOnly.IsChecked == true && names.Length == 0) continue;
            if (!Match(room.Name) && !pages.Any(e => Match(e.Title)) && !names.Any(Match) && !room.Sections.Values.Any(Match)
                && room.Items?.Any(item => Match(item.Name)) != true) continue;
            visible++;
            bool current = room.Id == roomKey;
            var button = Btn(PageList, "", () => OpenRoom(room), bg: current ? "25443F" : "00111111",
                tip: string.Join("  ·  ", room.Sections.Values));
            button.Tag = room;
            button.Padding = new(8, 7, 7, 7);
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            var row = new DockPanel();
            var visibleSections = current && Scene?.Captions.Count > 0 ? Scene.Captions : null;
            var badge = Label(visibleSections != null ? $"{visibleSections.Count} {(visibleSections.Count == 1 ? "section" : "sections")}" :
                names.Length == 0 ? "" : names.Length == 1 ? "1 call" : $"{names.Length} calls", Mint, 12);
            DockPanel.SetDock(badge, Dock.Right);
            row.Children.Add(badge);
            row.Children.Add(Label(room.Name, current ? Mint : "E2E9F5", 14));
            button.Content = row;
            if (visibleSections != null)
                foreach (var (id, name) in visibleSections)
                {
                    var child = Btn(PageList, "", () =>
                    {
                        if (Scene?.Captions.ContainsKey(id) != true) OpenRoom(room);
                        FocusSection(id);
                    }, tip: natives.GetValueOrDefault(id)?.Title);
                    SectionIcons.Decorate(child, name, 13);
                    child.HorizontalContentAlignment = HorizontalAlignment.Left;
                    child.Padding = new(6, 3, 5, 3);
                }
        }
        PageSummary.Text = $"{visible} Studio pages   ·   {natives.Count} Config pages";
        if (visible == 0) PageList.Children.Add(Label("No matching Studio pages", Gray));
    }

    private void OpenWorkspace(ExplorerPage entry, string? preferred = null)
    {
        var room = Rooms.FirstOrDefault(r => preferred != null && (r.Name == preferred || r.Id == preferred)) ??
            Rooms.FirstOrDefault(r => entry.Id != null && r.Sections.ContainsKey(entry.Id));
        if (room == null) OpenPage(entry);
        else OpenRoom(room, entry.Id);
    }

    internal void OpenRoom(StudioPage room, string? source = null)
    {
        Flush();
        CaptureEditorTab();
        var first = entries.FirstOrDefault(e => e.Id != null && e.Id == source && room.Sections.ContainsKey(e.Id)) ??
            entries.FirstOrDefault(e => e.Id != null && room.Sections.ContainsKey(e.Id)) ??
            throw new InvalidDataException("This Studio page has no available Config pages. Edit Page mapping.");
        configList = false;
        roomKey = room.Id;
        try { ShowBlueprint(first); }
        catch (InvalidDataException ex) { PreviewFailed(first, ex); }
    }

    private void ReturnToPage(ExplorerPage page)
    {
        if (CurrentRoom is { } room && page.Id != null && room.Sections.ContainsKey(page.Id)) OpenRoom(room, page.Id);
        else OpenPage(page);
    }

    internal void SaveMapping(StudioPage[] pages, string selectedId)
    {
        Flush();
        if (pages.Length == 0 || pages.Any(r => string.IsNullOrWhiteSpace(r.Name) || r.Sections.Count == 0 ||
            r.Sections.Values.Any(string.IsNullOrWhiteSpace)) ||
            pages.Select(r => r.Name.Trim()).Distinct(StringComparer.CurrentCultureIgnoreCase).Count() != pages.Length)
            throw new InvalidDataException("Use unique Studio page names and give each page at least one named section.");
        if (pages.Any(r => r.Sections.Keys.Any(id => !entries.Any(e => e.Id == id))))
            throw new InvalidDataException("Remove missing Config pages from the mapping before saving.");
        var selectedRoom = pages.Single(p => p.Id == selectedId);
        doc.Change(() => doc.SetStudioPages(pages));
        OpenRoom(selectedRoom);
    }

    internal StudioDialog MappingDialog()
    {
        var dialog = new StudioDialog(this, "Page mapping",
            "Choose the Config pages to include. Group a room by purpose or keep each Config page in its own section. All views share the same logic.", 940, 740);
        var draft = Rooms.Select(r => r with { Sections = new(r.Sections) }).ToList();
        if (draft.Count == 0) draft.Add(new(Guid.NewGuid().ToString("N"), "Room", []));
        var columns = new Grid();
        columns.ColumnDefinitions.Add(new() { Width = new(224) });
        columns.ColumnDefinitions.Add(new());
        dialog.Body.Child = columns;
        var left = new DockPanel { Margin = new(0, 0, 16, 0) };
        columns.Children.Add(left);
        var list = new StackPanel();
        var right = new DockPanel();
        Grid.SetColumn(right, 1);
        columns.Children.Add(right);
        var active = draft.FirstOrDefault(r => r.Id == roomKey) ?? draft.First();
        var name = new TextBox();
        var group = new CheckBox();
        void Store()
        {
            var i = draft.IndexOf(active);
            if (i < 0) return;
            active = active with { Name = name.Text.Trim(), GroupByPurpose = group.IsChecked };
            draft[i] = active;
        }
        void SelectPage(StudioPage room)
        {
            active = room;
            list.Children.Clear();
            foreach (var candidate in draft)
            {
                var pick = dialog.ActionButton(list, candidate.Name, () =>
                {
                    if (candidate == active) return;
                    Store();
                    SelectPage(candidate);
                }, active == candidate);
                pick.HorizontalContentAlignment = HorizontalAlignment.Left;
            }
            right.Children.Clear();
            var top = new StackPanel();
            DockPanel.SetDock(top, Dock.Top);
            right.Children.Add(top);
            top.Children.Add(StudioDialog.Text("Studio page name", Mint, 12));
            name = new TextBox { Text = room.Name };
            top.Children.Add(name);
            group = new CheckBox { Content = "Group blocks into Lights, Shades, Heat, Audio and Others",
                Foreground = Ink("BED0E9"), IsChecked = room.UsesRoomSections, Margin = new(0, 10, 0, 4) };
            top.Children.Add(group);
            var headings = new Grid { Margin = new(0, 12, 0, 5) };
            top.Children.Add(headings);
            headings.Children.Add(StudioDialog.Text("CONFIG PAGE", Gray, 12));
            var heading = new TextBlock { Text = "SECTION NAME", Margin = new(262, 3, 0, 3), FontSize = 12, Foreground = Ink(Gray) };
            headings.Children.Add(heading);
            void ShowSourceLabels() => heading.Visibility = group.IsChecked == true ? Visibility.Hidden : Visibility.Visible;
            ShowSourceLabels();
            group.Click += (_, _) => ShowSourceLabels();
            var rows = new StackPanel();
            right.Children.Add(StudioDialog.Scroll(rows));
            var sources = entries.Where(e => e.Id != null).ToDictionary(p => p.Id!, p => p.Title);
            foreach (var id in sources.Keys.Union(room.Sections.Keys).OrderByDescending(room.Sections.ContainsKey).ToArray())
            {
                var row = new DockPanel { Margin = new(0, 1, 6, 2) };
                rows.Children.Add(row);
                bool mapped = room.Sections.TryGetValue(id, out string? title);
                var check = new CheckBox { Content = Label(sources.GetValueOrDefault(id) ?? "Missing Config page",
                    mapped ? Mint : "BED0E9"), IsChecked = mapped, Width = 260, VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = "Also shown on " + string.Join(", ", draft.Where(r => r != active && r.Sections.ContainsKey(id)).Select(r => r.Name)) };
                row.Children.Add(check);
                var section = new TextBox { Text = title ?? sources.GetValueOrDefault(id) ?? "", IsEnabled = mapped };
                void ShowLabel() => section.Visibility = group.IsChecked == true ? Visibility.Hidden : Visibility.Visible;
                ShowLabel();
                group.Click += (_, _) => ShowLabel();
                row.Children.Add(section);
                check.Click += (_, _) =>
                {
                    section.IsEnabled = check.IsChecked == true;
                    if (section.IsEnabled) active.Sections[id] = section.Text.Trim();
                    else active.Sections.Remove(id);
                };
                section.TextChanged += (_, _) => { if (section.IsEnabled) active.Sections[id] = section.Text.Trim(); };
            }
        }
        var buttons = new WrapPanel();
        DockPanel.SetDock(buttons, Dock.Bottom);
        left.Children.Add(buttons);
        dialog.ActionButton(buttons, "+ New", () =>
        {
            Store();
            var room = new StudioPage(Guid.NewGuid().ToString("N"), BlueprintDocument.Unique("Room", draft.Select(r => r.Name)), []);
            draft.Add(room);
            SelectPage(room);
            name.Focus();
            name.SelectAll();
        });
        dialog.ActionButton(buttons, "Remove", () =>
        {
            if (draft.Count < 2) throw new InvalidDataException("Keep at least one Studio page.");
            draft.Remove(active);
            SelectPage(draft.First());
        });
        left.Children.Add(StudioDialog.Scroll(list));
        SelectPage(active);
        dialog.ActionButton(dialog.Actions, "Apply mapping", () =>
        {
            Store();
            SaveMapping(draft.ToArray(), active.Id);
            dialog.Close();
        }, true);
        return dialog;
    }
}
