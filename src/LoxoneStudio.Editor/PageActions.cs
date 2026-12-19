using System.IO;
using System.Windows;
using LoxoneStudio.Core;
using LoxoneStudio.Loxone;

namespace LoxoneStudio.Editor;

public partial class MainWindow
{
    private PageScene ComposeScene(ExplorerPage entry)
    {
        PageScene Create(string id, string? caption = null) =>
            new(projection!.Build.Project, id, projection.Calls[id], original, caption, doc.Program.Pages?.GetValueOrDefault(id), doc.Program);
        if (CurrentRoom is not { } room) return Create(entry.Id!);
        bool byPurpose = room.UsesRoomSections;
        if (!byPurpose && room.Sections.Count == 1) return Create(entry.Id!);
        PageScene? scene = null;
        foreach (var (source, label) in room.Sections)
        {
            if (!projection!.Calls.ContainsKey(source)) throw new InvalidDataException($"Missing section {label}. Check Page mapping.");
            var part = Create(source, label);
            if (scene == null) scene = part;
            else scene.Include(part);
        }
        scene!.LinkSections();
        if (byPurpose) RoomSections.Sort(scene, room, doc.Program);
        return scene;
    }

    private string? activeSection;
    private string SectionId => activeSection ?? PageId;

    private string[] SectionSources(string section) => Scene!.Room == null ? [section] :
        Scene.Blocks.Keys.Where(id => Scene.Section(id) == section).GroupBy(id => Scene.Sources[id])
            .OrderByDescending(group => group.Count()).Select(group => group.Key).ToArray();

    private void SectionButtons()
    {
        Sections.Children.Clear();
        bool framed = Scene!.Captions.Count > 0;
        SectionBar.Visibility = framed ? Visibility.Visible : Visibility.Collapsed;
        NativeSurface.Margin = new(0, framed ? 42 : 0, 0, 0);
        PageLayout.Visibility = Visibility.Visible;
        NativeTitle.Text = CurrentRoom?.Name ?? nativePage!.Title;
        if (framed)
        {
            SectionIcons.Decorate(Btn(Sections, "", NativeSurface.Fit, "CAD9ED", "283443"), "All sections");
            foreach (var (section, label) in Scene.Captions)
            {
                var origins = SectionSources(section).Select(id => entries.Single(e => e.Id == id).Title);
                var button = Btn(Sections, label, () => FocusSection(section), section == SectionId ? SectionIcons.Color(label) : "B8C8E5",
                    section == SectionId ? "2E3A49" : "212A36", tip: "Config  ·  " + string.Join(", ", origins));
                SectionIcons.Decorate(button, label);
                button.Margin = new(6, 0, 0, 0);
            }
            if (Scene.Room != null)
                Btn(Sections, "Manage sections…", () => CategoryDialog(false), "B8C8E5", "212A36");
        }
        BackToBP.ToolTip = "Original Config wiring  ·  " + nativePage!.Title;
        AddPageBlock.ToolTip = framed ? $"Add to {Scene.Captions[SectionId]}  ·  Config {nativePage.Title}" : "Add a block or function call";
    }

    private void ActivateBlock(string id) => ActivateSource(Scene!.Sources[id], Scene.Section(id));

    private void ActivateSource(string source, string section)
    {
        if (PageId == source && SectionId == section) return;
        nativePage = entries.Single(e => e.Id == source);
        activeSection = section;
        SectionButtons();
    }

    internal void FocusSection(string section)
    {
        Flush();
        if (Scene?.Captions.ContainsKey(section) != true) return;
        ActivateSource(SectionSources(section).First(), section);
        NativeSurface.FitSection(section);
        InspectPage(null);
    }

    private void AddAt(Point? at)
    {
        Flush();
        if (!NativeSurface.PageEditable || Scene == null) return;
        var pos = at is Point point ? NativeSurface.At(point) : NativeSurface.Center;
        if (NativeSurface.Frames.Count > 0)
        {
            if (at != null && NativeSurface.Frames.FirstOrDefault(p => p.Value.Contains(new Point(pos.X, pos.Y))).Key is { } section
                && section != SectionId)
                ActivateSource(SectionSources(section).First(), section);
            var frame = NativeSurface.Frames[SectionId];
            if (!frame.Contains(new Point(pos.X, pos.Y))) pos = new(frame.Left + 50, frame.Bottom - 130);
        }
        var origin = at ?? new Point(NativeSurface.ActualWidth - 248, 8);
        ShowLibrary(origin, NativeSurface.InSection(SectionId, pos), true);
    }

    private void SetRoomView(StudioPage next)
    {
        doc.SetStudioPages(Rooms.Select(room => room.Id == next.Id ? next : room).ToArray());
    }

    internal void SetBlockSection(string id, string? name) => SetBlockSections([id], name);

    private void SetBlockSections(string[] ids, string? name)
    {
        Flush();
        if (Scene?.Room == null || CurrentRoom is not { } room) return;
        var assignments = new Dictionary<string, string>(room.BlockSections ?? []);
        var layout = new Dictionary<string, NodePosition>(room.RoomLayout ?? []);
        foreach (var id in ids)
        {
            if (name == null) assignments.Remove(id);
            else assignments[id] = name;
            layout.Remove(id);
        }
        doc.Change(() => SetRoomView(room with { BlockSections = assignments, RoomLayout = layout }));
        projected = (original, doc, doc.Revision);
        ShowBlueprint(nativePage!, ids.Length == 1 ? ids[0] : null, false);
        if (ids.Length > 1)
        {
            NativeSurface.Selection.UnionWith(ids);
            NativeSurface.ShowSelection();
        }
        NativeSurface.Reveal(ids[0]);
    }

    internal void ArrangePage()
    {
        if (!NativeSurface.PageEditable || Scene == null) return;
        Flush();
        string[] sections = Scene.Captions.Count > 0 ? Scene.Captions.Keys.ToArray() : [PageId];
        doc.Change(() =>
        {
            if (Scene.Room != null && CurrentRoom is { } room)
            {
                var positions = sections.SelectMany(section => NativeSurface.SectionPositions(section, true))
                    .ToDictionary(pair => pair.Key, pair => pair.Value);
                SetRoomView(room with { RoomLayout = positions });
                return;
            }
            foreach (string source in sections)
            {
                var layout = NativeSurface.SectionPositions(source, true);
                if (layout.Count == 0) continue;
                var design = doc.Design(source);
                design.Layout.Clear();
                foreach (var (id, pos) in layout) design.Layout.Add(id, pos);
            }
        });
        projected = (original, doc, doc.Revision);
        ShowBlueprint(nativePage!, NativeSurface.Selected);
        Say("Arranged the page. Ctrl+Z restores the previous layout.", Mint);
    }

    internal void SelectEdge(Wire wire)
    {
        Flush();
        if (Scene == null || !Scene.Wires.Contains(wire)) return;
        var a = Scene.Ports[wire.From];
        var b = Scene.Ports[wire.To];
        ActivateBlock(b.Block);
        Inspector.Children.Clear();
        InspectorScroll.ScrollToTop();
        apply = null;
        NativeSurface.Selection.Clear();
        NativeSurface.Selected = null;
        NativeSurface.PageWire = wire;
        NativeSurface.InvalidateVisual();
        Btn(Inspector, "←  Page nodes", () => InspectPage(null), Mint);
        TitleLine("Connection", RoomAsset.IsWindow(b.Address) ? "◇ Window · compile time" : "Signal");
        if (a.Members is { } sources && b.Members is { } targets)
        {
            foreach (var (source, target) in sources.Zip(targets)) Explain(source.Name + " → " + target.Name);
            Btn(Inspector, "Edit individual pins", TogglePins, Mint);
            Explain("Deleting this wire disconnects all signals in this port.");
        }
        foreach (var pin in new[] { a, b })
        {
            Heading(Inspector, pin.Output ? "From" : "To");
            Btn(Inspector, Scene.Blocks[pin.Block].Title, () =>
            {
                InspectPage(pin.Block);
                NativeSurface.Reveal(pin.Block);
            }, "A6D8FF");
            Explain(pin.Name);
        }
        ConnectorButton(NativeSurface, wire);
        if (Scene.Sources[a.Block] == Scene.Sources[b.Block])
        {
            Btn(Inspector, "Delete wire", DeleteEdge, Red, icon: "\uE74D");
            Say("Delete removes this connection   ·   Ctrl+Z restores it");
        }
        else Explain("This wire connects two Config pages. Edit it in Config.");
    }

    internal void DeleteEdge()
    {
        if (NativeSurface.PageWire is { } wire)
            WireOnPage(null, wire.To, wire.From);
    }
}
