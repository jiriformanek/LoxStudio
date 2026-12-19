using System.IO;
using System.Windows;
using System.Windows.Controls;
using LoxoneStudio.Loxone;
using static LoxoneStudio.Editor.Palette;
using static LoxoneStudio.Editor.StudioDialog;

namespace LoxoneStudio.Editor;

public partial class MainWindow
{
    internal StudioDialog HouseIoDialog()
    {
        var dialog = new StudioDialog(this, "Global I/O",
            "Name a house signal here, then right-click a Blueprint to use it. Inputs can be shared. Each output has one owning page.", 940, 720);
        var index = original!.Index;
        var entries = new Dictionary<string, string>(doc.Program.HouseIo ?? []);
        var choices = index.Objects.Values.Where(HouseReference.Supported)
            .GroupBy(n => n.ReferenceId!).ToDictionary(g => g.Key, g => g.OrderBy(n => n.Id).ToArray());
        var body = new DockPanel();
        dialog.Body.Child = body;
        var search = new TextBox { Margin = new(0, 0, 0, 10), ToolTip = "Filter by device, page, type, global name or ID" };
        var caption = Text("Search devices and Config pages", Gray, 12);
        DockPanel.SetDock(caption, Dock.Top);
        body.Children.Add(caption);
        DockPanel.SetDock(search, Dock.Top);
        body.Children.Add(search);
        var rows = new StackPanel();
        var scroll = Scroll(rows);
        body.Children.Add(scroll);
        const int batch = 60;
        int limit = batch;
        void List()
        {
            rows.Children.Clear();
            int available = 0;
            foreach (bool selected in new[] { true, false })
            {
                rows.Children.Add(Text(selected ? $"Global signals   ·   {entries.Count}" : "Available inputs and outputs", selected ? Mint : Gray));
                foreach (string key in choices.Keys.Union(entries.Keys).Where(k => entries.ContainsKey(k) == selected)
                    .OrderBy(k => entries.GetValueOrDefault(k) ?? index.Objects.GetValueOrDefault(k)?.Title))
                {
                    var slots = choices.GetValueOrDefault(key) ?? [];
                    var first = slots.FirstOrDefault();
                    string name = first == null ? "Missing reference" : BlueprintCanvas.BlockTitle(index, first);
                    string pages = string.Join(", ", slots.Select(s => index.Objects[s.ParentId!].Title).Distinct().Order());
                    string info = (first?.Type == "InputRef" ? "IN" : "OUT") + "   ·   " +
                        index.Objects.GetValueOrDefault(key)?.Type + "   ·   " + HardwareSelection.ShortId(key) + "   ·   " + pages;
                    if (!(name + " " + info + " " + entries.GetValueOrDefault(key) + " " + key)
                        .Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                    if (!selected && ++available > limit) continue;
                    var row = new DockPanel { Background = Ink("202B38"), Margin = new(0, 2, 6, 2), ToolTip = info };
                    rows.Children.Add(row);
                    var button = dialog.ActionButton(row, selected ? "Remove" : "+ Global", () =>
                    {
                        if (selected) entries.Remove(key);
                        else entries[key] = BlueprintDocument.Unique(name, entries.Values);
                        List();
                        if (!selected) scroll.ScrollToTop();
                    });
                    button.Width = 96;
                    button.Margin = new(6);
                    DockPanel.SetDock(button, Dock.Right);
                    if (selected)
                    {
                        var field = new TextBox { Text = entries[key], Tag = key, Width = 218, Margin = new(4), ToolTip = "Name in all room Blueprints" };
                        field.TextChanged += (_, _) => entries[key] = field.Text;
                        DockPanel.SetDock(field, Dock.Right);
                        row.Children.Add(field);
                    }
                    var labels = new StackPanel { Margin = new(10, 4, 0, 4) };
                    labels.Children.Add(Label(name, "E1EBF7", 14));
                    labels.Children.Add(Label(info, Gray, 12));
                    row.Children.Add(labels);
                }
            }
            if (available > limit)
                dialog.ActionButton(rows, $"Show more   ·   {available - limit} remaining", () => { limit += batch; List(); });
            else if (available == 0) rows.Children.Add(Text("No other matching devices", Gray, 12));
        }
        search.TextChanged += (_, _) => { limit = batch; List(); scroll.ScrollToTop(); };
        List();
        dialog.Status.Text = "Removing a name keeps all existing local symbols and wiring.";
        dialog.ActionButton(dialog.Actions, "Apply", () =>
        {
            ChangePages(() => doc.SetHouseIo(entries));
            if (nativePage != null && NativeSurface.PageEditable) ShowBlueprint(nativePage, null, false);
            else RefreshExplorer();
            dialog.Close();
        }, true);
        return dialog;
    }

    private void HouseIoMenu(NodePosition position)
    {
        var globals = doc.Program.HouseIo;
        if (globals?.Count > 0)
        {
            Heading(LibraryList, "Global I/O");
            var slots = original!.Index.Objects.Values.Where(HouseReference.Supported).ToLookup(o => o.ReferenceId!);
            foreach (var (id, name) in globals.OrderBy(g => g.Value))
            {
                var slot = slots[id].OrderBy(s => s.Id).FirstOrDefault();
                var button = Btn(LibraryList, (slot?.Type == "InputRef" ? "IN   " : "OUT   ") + name, () =>
                {
                    HideLibrary();
                    if (!NativeSurface.PageEditable) return;
                    if (NodeSource.SelectedItem is ExplorerPage { Id: { } source }) ActivateSource(source, SectionId);
                    PlaceHouseIo(id, position);
                }, slot?.Type == "InputRef" ? Mint : "FFB663", tip: slot == null ? "Missing reference" :
                    slot.Title + " · " + HardwareSelection.ShortId(id) +
                    (slot.Type == "OutputRef" ? "\nOnly an unused output can move to another page." : ""));
                button.Tag = "global house " + name + " " + slot?.Title;
                button.HorizontalContentAlignment = HorizontalAlignment.Left;
            }
        }
        Btn(LibraryList, "Manage global I/O…", () => { HideLibrary(); HouseIoDialog().ShowDialog(); }, Gray).Tag = "global house manage";
    }

    internal void PlaceHouseIo(string device, NodePosition position)
    {
        Flush();
        var scene = Scene!;
        var slots = scene.Project.Index.Objects.Values.Where(s => HouseReference.Supported(s) && s.ReferenceId == device)
            .OrderBy(s => s.Id).ToArray();
        if (doc.Program.HouseIo?.ContainsKey(device) != true || slots.Length == 0)
            throw new InvalidDataException("Check this reference under House → Global I/O.");
        var local = slots.Where(s => s.ParentId == PageId).OrderByDescending(s => scene.Blocks.ContainsKey(s.Id)).FirstOrDefault();
        var template = original!.Index.Objects.Values.Where(s => HouseReference.Supported(s) && s.ReferenceId == device)
            .OrderBy(s => s.Id).First();
        string id = local?.Id ?? HouseReference.LocalId(PageId, template);
        if (!scene.Blocks.ContainsKey(id) || local == null)
        {
            if (local == null && template.Type == "OutputRef" && scene.Project.Index.Connections.Any(c => c.Target.ObjectId == template.Id))
                throw new InvalidDataException($"Output already driven on {scene.Project.Index.Objects[slots[0].ParentId!].Title}. Keep a single writer.");
            ChangePage(d =>
            {
                if (local == null) (d.HousePlacements ??= []).Add(device, template.Id);
                d.HiddenReferences?.Remove(id);
                (d.ShownReferences ??= []).Add(id);
                PlacePosition(d, id, id, position);
            });
            ShowBlueprint(nativePage!, id, false);
        }
        else InspectPage(id);
        NativeSurface.Reveal(id);
    }

    private void InspectHouseIo(NativeObject slot)
    {
        if (!HouseReference.Supported(slot)) return;
        var device = slot.ReferenceId!;
        var globals = new Dictionary<string, string>(doc.Program.HouseIo ?? []);
        bool shared = globals.TryGetValue(device, out var name);
        if (shared) Explain("Global I/O   ·   " + name);
        Btn(Inspector, shared ? "Manage global I/O…" : "Make global…", () =>
        {
            Flush();
            if (!shared)
            {
                globals.Add(device, BlueprintDocument.Unique(BlueprintCanvas.BlockTitle(Scene!.Project.Index, slot), globals.Values));
                ChangePages(() => doc.SetHouseIo(globals));
                ShowBlueprint(nativePage!, slot.Id, false);
            }
            else HouseIoDialog().ShowDialog();
        }, Mint);
        if (Design.HousePlacements?.ContainsKey(device) != true) return;
        Btn(Inspector, "Release from this page", () =>
        {
            Flush();
            if (!Scene!.UnusedIo(slot.Id)) throw new InvalidDataException("Disconnect this reference before releasing it.");
            ChangePage(d =>
            {
                d.HousePlacements!.Remove(device);
                d.ShownReferences?.Remove(slot.Id);
                d.HiddenReferences?.Remove(slot.Id);
                d.Layout.Remove(slot.Id);
                d.Titles.Remove(slot.Id);
                foreach (var p in Scene.Blocks[slot.Id].Ports) d.Feeds.Remove(p.Address);
            });
            ShowBlueprint(nativePage!, null, false);
        }, Gray);
    }
}
