using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LoxoneStudio.Loxone;
using static LoxoneStudio.Editor.Palette;

namespace LoxoneStudio.Editor;

internal sealed record ExplorerPage(string Name, string? Id, int[] Calls, bool Unique)
{
    internal string Title => string.IsNullOrWhiteSpace(Name) ? "(Untitled)" : Name;
    internal static ExplorerPage[] Index(NativeProject? source, SubgraphProgram program)
    {
        var native = source?.Index.Pages ?? [];
        var counts = native.ToLookup(p => p.Title);
        var calls = program.Instances.Select((call, i) => (call, i)).ToLookup(x => x.call.Page, x => x.i);
        return native.Select(p =>
        {
            bool unique = counts[p.Title].Count() == 1 && !string.IsNullOrWhiteSpace(p.Title);
            return new ExplorerPage(p.Title, p.Id, unique ? calls[p.Title].ToArray() : [], unique);
        }).Concat(calls.Where(g => !counts.Contains(g.Key)).Select(g =>
            new ExplorerPage(g.Key, null, g.ToArray(), true))).ToArray();
    }
}

public partial class MainWindow
{
    private sealed record StudioHome(string Blueprint, string Project, string? Page = null);
    private bool browsing;
    private ExplorerPage? nativePage;
    private int focusedCall = -1;
    private ExplorerPage[] entries = [];
    private BlueprintDocument? indexedDocument;
    private NativeProject? indexedNative;
    private long indexedRevision = -1;
    internal IReadOnlyList<ExplorerPage> Pages => entries;
    internal int CurrentCall => focusedCall;

    private void InitExplorer()
    {
        HouseTab.Click += (_, _) => Safe(() =>
        {
            Flush();
            if (original == null && !LoadProject()) return;
            HouseDialog().ShowDialog();
        });
        StudioMode.Click += (_, _) => { configList = false; ListPages(); };
        ConfigMode.Click += (_, _) => { configList = true; ListPages(); };
        MappingButton.Click += (_, _) => Safe(() => { Flush(); MappingDialog().ShowDialog(); });
        PageLayout.Click += (_, _) => Safe(ArrangePage);
        PinView.Click += (_, _) => Safe(TogglePins);
        SketchRoom.Click += (_, _) => Safe(() =>
        {
            Flush();
            var room = CurrentRoom ?? Rooms.FirstOrDefault(r => r.Sections.ContainsKey(PageId))
                ?? throw new InvalidDataException("Map this Config page to a Studio page first.");
            RoomLayoutDialog(room).ShowDialog();
        });
        NativeSurface.ZoomSection = source => Safe(() => FocusSection(source));
        NativeSurface.PickPageWire = w => Safe(() => SelectEdge(w));
        PagesTab.Click += (_, _) => Safe(() => BrowsePages(true));
        FunctionsTab.Click += (_, _) => Safe(ShowFunctions);
        PageSearch.TextChanged += (_, _) => ListPages();
        ClearPageSearch.Click += (_, _) => PageSearch.Clear();
        MappedOnly.Click += (_, _) => ListPages();
        PageSearch.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            PageList.Children.OfType<Button>().FirstOrDefault()?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            e.Handled = true;
        };
        NativeFit.Click += (_, _) => NativeSurface.Fit();
        NativeSurface.SizeChanged += (_, _) => NativeSurface.Fit();
        Surface.SizeChanged += (_, _) => Surface.Fit();
        NativeSurface.PreviewMouseDown += (_, e) =>
        {
            if (!pending) return;
            Safe(Flush);
            e.Handled = pending;
        };
        NativeSurface.InspectNative = id => Safe(() => { Flush(); Inspect(id); });
        NativeSurface.Hint = message => Say(message);
        NativeSurface.OpenCall = id => Safe(() => OpenFunction(id));
        NativeSurface.MovePage = (id, pos) => Safe(() => MoveOnPage(id, pos));
        NativeSurface.MovePageGroup = ids => Safe(() => MovePageGroup(ids));
        NativeSurface.InspectPageGroup = ids => Safe(() => InspectPageGroup(ids));
        NativeSurface.WirePage = (from, to) => Safe(() => WireOnPage(from, to));
        NativeSurface.Library = at => Safe(() => AddAt(at));
        NativeSurface.PublishPort = path => Safe(() => PublishOutput(path));
        AddPageBlock.Click += (_, _) => Safe(() => AddAt(null));
        PageInstance.Click += (_, _) => Safe(() => ShowCall(focusedCall));
        ShowOriginal.Click += (_, _) => Safe(() =>
        {
            if (returnPage != null) ReturnToPage(returnPage);
            else ReturnToPage(entries.First(e => e.Calls.Contains(focusedCall)));
        });
        BackToBP.Click += (_, _) => Safe(() =>
        {
            Flush();
            if (nativePage == null) return;
            if (NativeSurface.PageEditable) ShowNative(nativePage);
            else ReturnToPage(nativePage);
        });
    }

    internal void OpenHome(string path)
    {
        var home = JsonSerializer.Deserialize<StudioHome>(File.ReadAllText(path)) ??
            throw new InvalidDataException("Invalid Studio workspace.");
        string Resolve(string relative) => Path.GetFullPath(relative, Path.GetDirectoryName(Path.GetFullPath(path))!);
        string blueprint = Resolve(home.Blueprint), project = Resolve(home.Project);
        var next = new BlueprintDocument(SubgraphProgram.Load(blueprint));
        var native = NativeProject.Load(project);
        if (native.Index.FormatVersion != "285" || native.Index.Problems.Count != 0)
            throw new InvalidDataException("The selected Config project has unsupported or broken references.");
        ResetEditorTabs();
        doc = next;
        file = blueprint;
        Reset();
        SetSource(native, project, false);
        var entry = entries.FirstOrDefault(e => e.Name == home.Page) ?? entries.FirstOrDefault(e => e.Calls.Length > 0)
            ?? entries.FirstOrDefault();
        if (entry != null) { ResetEditorTabs(); OpenWorkspace(entry, home.Page); }
    }

    private void ShowFunctions()
    {
        Flush();
        CaptureEditorTab();
        returnPage = null;
        browsing = false;
        focusedCall = -1;
        LeaveMap();
        Render(true);
        Say(Help);
    }

    private void BrowsePages(bool focus = false)
    {
        Flush();
        browsing = true;
        if (page >= 0) focusedCall = page;
        RefreshExplorer();
        if (focus)
        {
            PageSearch.Focus();
            PageSearch.SelectAll();
        }
    }

    private void RefreshExplorer()
    {
        bool changed = indexedDocument != doc || indexedRevision != doc.Revision || indexedNative != original;
        if (changed)
        {
            if (indexedDocument != doc || indexedNative != original)
            {
                focusedCall = -1;
                roomKey = null;
                configList = false;
                PageSearch.Clear();
                MappedOnly.IsChecked = false;
                PageScroll.ScrollToTop();
            }
            indexedDocument = doc;
            indexedRevision = doc.Revision;
            indexedNative = original;
            entries = ExplorerPage.Index(original, doc.Program);
        }
        if (page >= 0 && page < doc.Program.Instances.Count) focusedCall = page;
        if (focusedCall >= doc.Program.Instances.Count || focusedCall >= 0 &&
            doc.Program.Instances[focusedCall].Function != doc.Active && nativePage == null) focusedCall = -1;
        FilterScroll.Visibility = PageScroll.Visibility = browsing ? Visibility.Visible : Visibility.Collapsed;
        FunctionScroll.Visibility = browsing ? Visibility.Collapsed : Visibility.Visible;
        FunctionPane.Visibility = FunctionScroll.Visibility;
        RefreshDocks();
        PagesTab.Background = Ink(browsing ? "26433F" : "242D3A");
        FunctionsTab.Background = Ink(browsing ? "242D3A" : "26433F");
        PagesTab.Foreground = Ink(browsing ? Mint : "C4CEE0");
        FunctionsTab.Foreground = Ink(browsing ? "C4CEE0" : Mint);
        PagesTab.Content = $"Pages  {(original != null && !configList ? Rooms.Length : entries.Length)}";
        PageInstance.Visibility = Visibility.Visible;
        if (browsing && nativePage == null && returnPage != null)
        {
            PageActions.Visibility = ShowOriginal.Visibility = Visibility.Visible;
            PageInstance.Visibility = Visibility.Collapsed;
            Trail.Text = $"Page {returnPage.Title}   /   Shared function   /   {doc.Active}";
        }
        else if (browsing && nativePage == null && focusedCall >= 0)
        {
            PageActions.Visibility = Visibility.Visible;
            var instance = doc.Program.Instances[focusedCall];
            PageInstance.Content = instance.Page + "  ·  " + instance.Function + (monitoring ? "   /   Live" : "   /   Details");
            PageInstance.MaxWidth = 350;
            PageInstance.ToolTip = monitoring ? instance.DisplayName :
                instance.DisplayName + "   ·   Edit just this instance's bindings and overrides";
            ShowOriginal.Visibility = entries.Any(e => e.Id != null && e.Calls.Contains(focusedCall))
                ? Visibility.Visible : Visibility.Collapsed;
            Trail.Text = $"Page {instance.Page}   /   Shared function   /   {instance.Function}";
        }
        else PageActions.Visibility = Visibility.Collapsed;
        Surface.Margin = new Thickness(0, PageActions.Visibility == Visibility.Visible ? 52 : 0, 0, 0);
        if (browsing) ListPages();
        if (monitoring) RefreshLive();
        UpdateEditorTabs();
    }

    private void ListPages()
    {
        PageList.Children.Clear();
        if (!browsing || indexedDocument != doc) return;
        var calls = doc.Program.Instances;
        string search = PageSearch.Text.Trim();
        PageModes.Visibility = MappingButton.Visibility = original != null ? Visibility.Visible : Visibility.Collapsed;
        StudioMode.Background = Ink(configList ? "242D3A" : "25443F");
        ConfigMode.Background = Ink(configList ? "25443F" : "242D3A");
        if (original != null && !configList)
        {
            PagesTab.Content = $"Pages  {Rooms.Length}";
            ListRooms(search);
            return;
        }
        PagesTab.Content = $"Pages  {entries.Length}";
        bool Match(string s) => s.Contains(search, StringComparison.CurrentCultureIgnoreCase);
        IEnumerable<string> Extra(ExplorerPage e) => e.Id != null && doc.Program.Pages?.GetValueOrDefault(e.Id) is { } design
            ? design.Nodes.Values.Select(n => n.Call).OfType<string>() : [];
        int Count(ExplorerPage e) => e.Calls.Length + Extra(e).Count();
        var visible = entries.Where(e => (MappedOnly.IsChecked != true || Count(e) > 0) &&
            (Match(e.Title) || Extra(e).Any(Match) || e.Calls.Any(i => i < calls.Count && (Match(calls[i].Function) || Match(calls[i].DisplayName))))).ToArray();
        PageSummary.Text = $"{visible.Length} of {entries.Length} pages   ·   {entries.Sum(Count)} calls";
        if (original == null)
            Btn(PageList, "Load Config pages…", () => LoadProject(), Mint, "263D3B");
        if (visible.Length == 0) PageList.Children.Add(Label("No matching pages", Gray));
        foreach (var entry in visible)
        {
            bool current = nativePage != null ? entry.Id == nativePage.Id : entry.Calls.Contains(focusedCall);
            var b = Btn(PageList, "", () => OpenPage(entry), bg: current ? "25443F" : "00111111", tip: entry.Title);
            b.Tag = entry;
            b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            b.Padding = new(8, 7, 7, 7);
            var line = new DockPanel();
            var badge = Label(Count(entry) == 0 ? "" : Count(entry) == 1 ? "1 call" : $"{Count(entry)} calls",
                Mint, 12);
            badge.Margin = new(6, 0, 0, 0);
            DockPanel.SetDock(badge, Dock.Right);
            line.Children.Add(badge);
            line.Children.Add(Label(entry.Title, current ? Mint : "E2E9F5", 14));
            b.Content = line;
            if (current && nativePage == null)
                foreach (var i in entry.Calls)
                {
                    var call = calls[i];
                    var sub = Btn(PageList, "", () => ShowCall(i), bg: i == focusedCall && nativePage == null ? "22323B" : "00111111",
                        tip: call.DisplayName + "   ·   Edit Blueprint");
                    sub.Padding = new(16, 5, 5, 5);
                    sub.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                    sub.Content = Label("↳  " + call.Function + (call.Anchor == null ? "" : "  ·  " + call.Anchor.Name), "A9CCF6", 12);
                }
        }
        if (original == null && entries.Length == 0)
            PageList.Children.Add(Label("Or add an instance in Functions.", Gray, 12));
    }

    internal void OpenPage(ExplorerPage entry)
    {
        Flush();
        CaptureEditorTab();
        roomKey = null;
        configList = true;
        if (entry.Id != null && original != null)
        {
            try { ShowBlueprint(entry); }
            catch (InvalidDataException ex) { PreviewFailed(entry, ex); }
        }
        else if (entry.Calls.Length > 0) ShowCall(entry.Calls[0]);
    }

    internal void ShowCall(int index)
    {
        Flush();
        CaptureEditorTab();
        var call = doc.Program.Instances[index];
        selectedLiveInstances.Remove(call.Function);
        LeaveMap();
        browsing = true;
        focusedCall = page = index;
        doc.Active = call.Function;
        selected = null;
        member = null;
        Surface.Selection.Clear();
        Surface.SelectedTarget = null;
        Render(true);
        int uses = doc.Program.Instances.Count(c => c.Function == doc.Active);
        Say($"Page {call.DisplayName}   ·   Edit this instance in Details. The graph is shared by {uses} instances.", Mint);
    }

    private void LeaveMap()
    {
        PreviewFailure.Visibility = Visibility.Collapsed;
        SectionBar.Visibility = Visibility.Collapsed;
        nativePage = returnPage = null;
        Scene = null;
        NativeSurface.Visibility = NativeBar.Visibility = EmptyPage.Visibility = Visibility.Collapsed;
        Surface.Visibility = GraphBar.Visibility = ViewTools.Visibility = Visibility.Visible;
    }

    private void PreviewFailed(ExplorerPage entry, InvalidDataException error)
    {
        // Keep the original behind an explicit action. Never present it as a reverted edit.
        ShowNative(entry);
        NativeSurface.Visibility = EmptyPage.Visibility = NativeFit.Visibility = Visibility.Collapsed;
        PreviewFailure.Visibility = Visibility.Visible;
        NativeTitle.Text = CurrentRoom?.Name ?? entry.Title;
        Counts.Text = "Preview unavailable";
        BackToBP.Content = "Retry preview";
        PreviewReason.Text = error.Message;
        RecoveryActions.Children.Clear();
        Btn(RecoveryActions, "Retry preview", () => ReturnToPage(entry), Mint, "234038");
        Btn(RecoveryActions, "View original Config", () => ShowNative(entry));
        Inspector.Children.Clear();
        Heading(Inspector, "Edit shared functions");
        foreach (var name in doc.Program.Functions.Keys.OrderByDescending(n => error.Message.Contains(n)))
            Btn(Inspector, name, () => OpenDefinition(name), Mint);
        Say("Preview unavailable. " + error.Message, "F6C98C");
    }

    internal void ShowNative(ExplorerPage entry)
    {
        Flush();
        if (entry.Id == null || original == null) return;
        PreviewFailure.Visibility = Visibility.Collapsed;
        NativeFit.Visibility = Visibility.Visible;
        HideLibrary();
        browsing = true;
        nativePage = entry;
        member = null;
        selected = null;
        page = -1;
        apply = null;
        if (!entry.Calls.Contains(focusedCall)) focusedCall = -1;
        Surface.Visibility = GraphBar.Visibility = ViewTools.Visibility = Visibility.Collapsed;
        NativeSurface.Visibility = NativeBar.Visibility = Visibility.Visible;
        Scene = null;
        PinView.Visibility = AddPageBlock.Visibility = PageLayout.Visibility = SectionBar.Visibility = Visibility.Collapsed;
        NativeSurface.Margin = new Thickness(0);
        NativeSurface.ShowNative(original, entry.Id);
        NativeTitle.Text = $"{entry.Title}    /    Config wiring    ·    Read-only";
        BackToBP.Content = "← Back to page";
        EmptyPage.Visibility = NativeSurface.BlockCount == 0 ? Visibility.Visible : Visibility.Collapsed;
        Counts.Text = $"{NativeSurface.BlockCount} native blocks    ·    {NativeSurface.InternalLinks} local wires";
        RefreshExplorer();
        Inspect(null);
        Say("Original Config wiring   ·   Click a block to inspect links. Scroll to zoom, drag the background to pan.");
    }

    private void Inspect(string? id)
    {
        if (original == null || nativePage?.Id == null) return;
        if (Scene != null) { InspectPage(id); return; }
        var index = original.Index;
        NativeSurface.Selected = id;
        NativeSurface.InvalidateVisual();
        Inspector.Children.Clear();
        InspectorScroll.ScrollToTop();
        if (id == null)
        {
            TitleLine(nativePage.Title, "Config page");
            Explain("This is the read-only original. Use Back to page to edit the Blueprint.");
            Heading(Inspector, "Native blocks");
            var filter = new TextBox { ToolTip = "Filter blocks by title or type" };
            Inspector.Children.Add(filter);
            var list = new StackPanel();
            Inspector.Children.Add(list);
            void Filter()
            {
                list.Children.Clear();
                foreach (var item in index.Objects.Values.Where(o => o.ParentId == nativePage?.Id).OrderBy(o => o.Type).ThenBy(o => o.Title))
                {
                    string label = BlueprintCanvas.BlockTitle(index, item) + "   ·   " + BlockNames.Display(item.Type);
                    if (!(label + " " + BlockNames.Search(item.Type)).Contains(filter.Text.Trim(), StringComparison.CurrentCultureIgnoreCase)) continue;
                    var b = Btn(list, "", () => { Inspect(item.Id); NativeSurface.Reveal(item.Id); }, tip: label);
                    b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                    b.Content = Label(label, "BFD4F1", 12);
                }
            }
            filter.TextChanged += (_, _) => Filter();
            Filter();
            return;
        }
        var obj = index.Objects[id];
        Btn(Inspector, "←  Page blocks", () => Inspect(null), Mint);
        TitleLine(BlueprintCanvas.BlockTitle(index, obj), BlockNames.Display(obj.Type));
        if (obj.ReferenceId is string device && index.Objects.TryGetValue(device, out var hardware))
            Explain($"Device   ·   {hardware.Type}\n{hardware.Title}");
        Heading(Inspector, "Connections");
        foreach (var wire in index.Connections.Where(c => c.Source.ObjectId == id || c.Target.ObjectId == id))
        {
            bool output = wire.Source.ObjectId == id;
            var peer = output ? wire.Target : wire.Source;
            var other = index.Objects[peer.ObjectId];
            var dest = entries.FirstOrDefault(p => p.Id != null && p.Id == other.ParentId);
            string caption = $"{(output ? wire.Source.Key : wire.Target.Key)}  {(output ? "→" : "←")}  " +
                $"{BlueprintCanvas.BlockTitle(index, other)}.{peer.Key}";
            if (dest == null) { Explain(caption); continue; }
            if (dest.Id != nativePage.Id) caption += "   /   " + dest.Title;
            var link = Btn(Inspector, "", () =>
            {
                if (dest.Id != nativePage?.Id) ShowNative(dest);
                Inspect(other.Id);
                NativeSurface.Reveal(other.Id);
            }, tip: caption);
            link.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            link.Content = Label(caption, "B2D3F9", 12);
        }
    }
}
