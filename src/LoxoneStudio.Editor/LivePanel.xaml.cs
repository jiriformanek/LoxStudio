using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LoxoneStudio.Loxone;

namespace LoxoneStudio.Editor;

public partial class LivePanel : UserControl
{
    private sealed class Row(LiveState state) : INotifyPropertyChanged
    {
        public Guid Id => state.Id;
        public string Name => state.Name;
        public string Value { get; private set; } = "—";
        public string Tip => $"{Name}\n{state.Uuid}\n{Value}";
        public event PropertyChangedEventHandler? PropertyChanged;
        public void Set(LiveValue value)
        {
            Value = value.Display;
            PropertyChanged?.Invoke(this, new(nameof(Value)));
            PropertyChanged?.Invoke(this, new(nameof(Tip)));
        }
    }

    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly Dictionary<string, (long Revision, LiveBindings Links)> pages = [];
    private (BlueprintDocument?, NativeProject?) project;
    private long revision;

    internal void UseRevision(BlueprintDocument document, NativeProject? original, long current)
    {
        if (project != (document, original)) pages.Clear();
        project = (document, original);
        revision = current;
    }
    private readonly Dictionary<Guid, LiveValue> readings = [];
    private readonly ObservableCollection<Row> watched = [];
    private readonly ConcurrentDictionary<Guid, LiveValue> incoming = new();
    private Dictionary<Guid, Row> rows = [];
    private HashSet<Guid> published = [];
    private ILookup<Guid?, LiveState> controls = Array.Empty<LiveState>().ToLookup(s => s.Control);
    private readonly Dictionary<string, LiveState[]> blocks = [];
    private readonly Dictionary<string, RoomLiveBinding> assets = [];
    private readonly HashSet<RoomSketch> roomViews = [];
    private readonly Dictionary<RoomSketch, (NativeProject Project, HashSet<Guid> Ids)> roomIo = [];
    private NativeProject? viewProject;
    private LiveIoQuery[] ioQueries = [];
    internal LiveIoQuery[] IoQueries() => System.Threading.Volatile.Read(ref ioQueries);
    private HashSet<Guid> rawIds = [];
    internal LiveState[] Catalog { get; private set; } = [];
    private LiveBindings? bindings;
    private BlueprintCanvas? canvas;
    private BlueprintCanvas Surface => canvas!;

    public LivePanel()
    {
        InitializeComponent();
        Watch.ItemsSource = watched;
        Watch.SelectionChanged += (_, _) => Buttons();
        timer.Tick += (_, _) => Drain();
    }

    internal void ShowCatalog(LiveState[] states)
    {
        Catalog = states;
        rows = states.ToDictionary(s => s.Id, s => new Row(s));
        published = rows.Keys.ToHashSet();
        controls = states.Where(s => s.Control != null).ToLookup(s => s.Control);
        RefreshList();
        Status.Text = "Connected · Waiting for readings";
        timer.Start();
    }

    internal void Enqueue(Dictionary<Guid, LiveValue> values)
    {
        foreach (var (id, value) in values) incoming[id] = value;
    }

    private void Detach()
    {
        if (canvas == null) return;
        canvas.MonitorPin = null;
        canvas.MonitoredPin = null;
        canvas.BlockReadings.Clear();
        blocks.Clear();
        assets.Clear();
        canvas.Readings = new Dictionary<string, LiveValue>();
        canvas.InvalidateVisual();
        canvas = null;
        bindings = null;
        viewProject = null;
    }

    internal void ClearSession()
    {
        timer.Stop();
        Detach();
        readings.Clear();
        incoming.Clear();
        watched.Clear();
        rows.Clear();
        controls = Array.Empty<LiveState>().ToLookup(s => s.Control);
        Catalog = [];
        foreach (var room in roomViews.ToArray()) DetachRoom(room);
        published.Clear();
        rawIds.Clear();
        System.Threading.Volatile.Write(ref ioQueries, []);
        pages.Clear();
        project = default;
        Search.Clear();
        RefreshList();
    }

    internal void ShowPage(BlueprintCanvas target, string key, Func<ISet<Guid>, LiveBindings?> resolve,
        SubgraphProgram? program = null, LiveFunctionInstance? instance = null)
    {
        Detach();
        canvas = target;
        viewProject = target.DisplayedScene?.Project ?? instance?.Project;
        canvas.MonitorPin = SelectPin;
        // A control's action UUID identifies the block, never a particular
        // output. Keep its labelled states separate from connector readings.
        if (target.DisplayedScene is { } scene)
        {
            var resolver = new LiveSignalResolver(scene.Project, Catalog);
            foreach (var block in scene.Blocks.Values)
            {
                if (block.Asset is { } asset && program != null)
                {
                    if (RoomLiveBinding.Asset(program, asset, resolver) is { } live) assets[block.Id] = live;
                    continue;
                }
                if (block.Call is { } call)
                {
                    var states = call.Blocks.Values.SelectMany(resolver.Controls).ToArray();
                    if (states.Length > 0) blocks.Add(block.Id, states);
                    continue;
                }
                if (!scene.Project.Index.Objects.TryGetValue(block.Id, out var obj)) continue;
                string id = obj.Type is "InputRef" or "OutputRef" or "OutputRefLM" ? obj.ReferenceId ?? obj.Id : obj.Id;
                if (LiveStates.TryId(id, out var owner) && controls.Contains(owner))
                    blocks.Add(block.Id, controls[owner].ToArray());
            }
        }
        else if (instance != null && program != null)
        {
            var resolver = new LiveSignalResolver(instance.Project, Catalog);
            foreach (var (node, definition) in program.Functions[instance.Name].Nodes)
                if (definition.Native != null && instance.Call.Graph.NativePaths.GetValueOrDefault(instance.Path + "." + node) is { } path &&
                    instance.Call.Blocks.GetValueOrDefault(path) is { } native && resolver.Controls(native) is { Length: > 0 } states)
                    blocks[node] = states;
        }
        // A rewire changes signal propagation. Rebuild stale bindings and retain
        // explicit links only for pins that still exist in the same graph.
        if (pages.TryGetValue(key, out var saved) && saved.Revision == revision) bindings = saved.Links;
        else
        {
            try { bindings = resolve(published); }
            catch (InvalidDataException) { bindings = null; }
            if (bindings != null)
            {
                if (saved.Links != null) bindings.RestoreLinks(saved.Links, target.HasPin);
                pages[key] = (revision, bindings);
            }
        }
        RefreshIo();
        Draw();
        Buttons();
    }

    internal static LiveBindings OnPage(PageScene scene, ISet<Guid> published, SubgraphProgram? program = null,
        IEnumerable<LiveState>? catalog = null)
    {
        var match = new Dictionary<string, Guid>();
        var inverted = new HashSet<string>();
        var resolver = new LiveSignalResolver(scene.Project, catalog ?? published.Select(id => new LiveState(id, "")));
        var roomAssets = program == null ? [] : scene.Blocks.Values.Where(b => b.Asset != null)
            .Select(b => (b.Id, Binding: RoomLiveBinding.Asset(program, b.Asset!, resolver)))
            .Where(p => p.Binding != null).ToDictionary(p => p.Id, p => p.Binding!);
        void Set(string path, LiveSignal? signal)
        {
            if (signal is not { } found) return;
            match[path] = found.Id;
            if (found.Invert) inverted.Add(path);
        }
        foreach (var port in scene.Ports.Values)
        {
            if (roomAssets.TryGetValue(port.Block, out var asset) && port.Members == null)
            {
                var name = port.Address.Split('.').Last();
                string key = scene.Blocks[port.Block].Asset!.Kind == "Buttons" ? "contact" + name :
                    name is "up" or "down" or "open" ? name : "value";
                if (asset.Signals.TryGetValue(key, out var signal)) { Set(port.Path, signal); continue; }
            }
            var resolved = port.Pins.Select(id => resolver.Connector(id, !port.Output)).Distinct().ToArray();
            if (resolved.Length == 1) Set(port.Path, resolved[0]);
        }
        var linksOnPage = (scene.IndividualWires ?? scene.Wires).Select(w => (w.From, w.To)).ToList();
        foreach (var block in scene.Blocks.Values)
            if (block.Call is { } call)
                foreach (var (output, input) in call.Forwarded)
                {
                    var from = block.Ports.FirstOrDefault(p => p.Address == call.Id + ".in." + input);
                    var to = block.Ports.FirstOrDefault(p => p.Address == call.Id + ".out." + output);
                    if (from != null && to != null) linksOnPage.Add((from.Path, to.Path));
                }
        return new(linksOnPage, match, inverted, scene.Ports.Values.Where(p => p.Members != null)
            .ToDictionary(p => p.Path, p => p.Members!.Select(m => m.Path).ToArray()));
    }

    internal void AttachRoom(RoomSketch canvas, StudioPage room, NativeProject project, SubgraphProgram program)
    {
        var resolver = new LiveSignalResolver(project, Catalog);
        var cache = new Dictionary<string, (RoomItem Item, RoomLiveBinding Binding)>();
        roomIo[canvas] = (project, []);
        canvas.LiveReading = item =>
        {
            if (!cache.TryGetValue(item.Id, out var entry) || entry.Item != item)
            {
                cache[item.Id] = entry = (item, RoomLiveBinding.Item(program, room, item, resolver));
                var ids = roomIo[canvas].Ids;
                ids.Clear();
                ids.UnionWith(cache.Values.SelectMany(e => e.Binding.StateIds));
                RefreshIo();
            }
            return entry.Binding.Read(readings);
        };
        roomViews.Add(canvas);
        canvas.InvalidateVisual();
    }

    internal void DetachRoom(RoomSketch canvas)
    {
        roomViews.Remove(canvas);
        roomIo.Remove(canvas);
        RefreshIo();
        canvas.LiveReading = null;
        canvas.InvalidateVisual();
    }

    private void Drain()
    {
        if (incoming.IsEmpty) return;
        var batch = new Dictionary<Guid, LiveValue>();
        foreach (var id in incoming.Keys)
            if (incoming.TryRemove(id, out var value)) batch[id] = value;
        ApplyReadings(batch);
    }

    internal void ApplyReadings(Dictionary<Guid, LiveValue> batch)
    {
        foreach (var (id, value) in batch)
        {
            if (!rows.TryGetValue(id, out var row) && !rawIds.Contains(id)) continue;
            readings[id] = value;
            row?.Set(value);
        }
        Draw();
        foreach (var room in roomViews) room.InvalidateVisual();
        Status.Text = $"{readings.Count} states  ·  {DateTime.Now:T}";
    }

    private void RefreshIo()
    {
        var queries = new HashSet<LiveIoQuery>();
        void Add(NativeProject? source, IEnumerable<Guid> ids)
        {
            if (source == null) return;
            var needed = ids.Where(id => !published.Contains(id)).ToHashSet();
            if (needed.Count == 0) return;
            foreach (var channel in source.Hardware.Channels)
                if (LiveStates.TryId(channel.Id, out var id) && needed.Contains(id))
                    queries.Add(new(id, channel.Input));
        }
        Add(viewProject, (bindings?.StateIds ?? []).Concat(assets.Values.SelectMany(a => a.StateIds)));
        foreach (var (source, ids) in roomIo.Values) Add(source, ids);
        var active = queries.Select(q => q.Id).ToHashSet();
        foreach (var id in rawIds.Except(active)) readings.Remove(id);
        rawIds = active;
        System.Threading.Volatile.Write(ref ioQueries, queries.OrderBy(q => q.Id).ToArray());
    }

    private void Draw()
    {
        if (canvas == null) return;
        Surface.Readings = bindings?.Overlay(readings) ?? new();
        foreach (var (block, states) in blocks)
        {
            var labels = states.Where(s => readings.ContainsKey(s.Id)).Take(2)
                .Select(s => $"{s.Key} {readings[s.Id].Display}").ToArray();
            if (labels.Length > 0) Surface.BlockReadings[block] = string.Join("   ·   ", labels);
        }
        foreach (var (block, asset) in assets) Surface.BlockReadings[block] = asset.Read(readings).Summary;
        Surface.InvalidateVisual();
        Notice.Text = bindings == null ? "Choose a project page or a function instance." :
            Surface.Readings.Count == 0 && bindings.Warning != null ? bindings.Warning :
            $"{Surface.BlockReadings.Count} blocks · {Surface.Readings.Count} pins with readings. — means unavailable.";
    }

    private void SelectPin(string path)
    {
        Surface.MonitoredPin = path;
        if (bindings?.State(path) is Guid id && rows.TryGetValue(id, out var row))
        {
            Search.Clear();
            States.SelectedItem = row;
            States.ScrollIntoView(row);
        }
        Surface.InvalidateVisual();
        Buttons();
    }

    private void Buttons()
    {
        var row = States.SelectedItem as Row;
        string? path = canvas?.MonitoredPin;
        Guid? id = path == null ? null : bindings?.State(path);
        string label = id.HasValue && rows.TryGetValue(id.Value, out var linked) ? linked.Name : "No link";
        bool manual = path != null && bindings?.IsManual(path) == true;
        Pin.Text = path == null ? "Choose a state to watch or click a pin on the canvas." :
            $"{path}    ·    {(manual ? "Manual" : id.HasValue ? "Matched" : "Unmapped")}\n{label}";
        Pin.ToolTip = Pin.Text;
        Add.IsEnabled = row != null && !watched.Contains(row);
        Remove.IsEnabled = Watch.SelectedItem is Row;
        Link.IsEnabled = row != null && path != null && bindings != null && id != row.Id;
        Unlink.IsEnabled = manual;
    }

    private void SelectedStateChanged(object sender, SelectionChangedEventArgs e) => Buttons();
    private void Filter(object sender, TextChangedEventArgs e) => RefreshList();

    private void RefreshList()
    {
        string term = Search.Text.Trim();
        var filtered = rows.Values.Where(r => r.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            r.Id.ToString("D").Remove(23, 1).Contains(term, StringComparison.OrdinalIgnoreCase)).ToList();
        States.ItemsSource = filtered;
        Count.Text = $"Published states    ·    {filtered.Count} / {rows.Count}";
    }

    private void WatchClick(object sender, RoutedEventArgs e)
    {
        if (States.SelectedItem is Row row && !watched.Contains(row)) watched.Add(row);
        Buttons();
    }

    private void RemoveClick(object sender, RoutedEventArgs e)
    {
        if (Watch.SelectedItem is Row row) watched.Remove(row);
        Buttons();
    }

    private void LinkClick(object sender, RoutedEventArgs e)
    {
        if (States.SelectedItem is Row row) SetLink(row.Id);
    }

    private void UnlinkClick(object sender, RoutedEventArgs e) => SetLink(null);

    private void SetLink(Guid? id)
    {
        if (Surface.MonitoredPin is string path) bindings?.Link(path, id);
        Draw();
        Buttons();
    }
}
