using System.IO;
using System.Windows;
using LoxoneStudio.Loxone;

namespace LoxoneStudio.Editor;

internal sealed record LiveFunctionInstance(string Key, string Label, string Page, string Name, string Path,
    PageFunction Call, NativeProject Project)
{
    internal LiveBindings Bindings(SubgraphProgram program, FunctionPins? pins, IEnumerable<LiveState> catalog)
    {
        var resolver = new LiveSignalResolver(Project, catalog);
        var states = new Dictionary<string, Guid>();
        var inverted = new HashSet<string>();
        var graph = program.Functions[Name];
        string prefix = Path + ".";
        LiveSignal? Unique(IEnumerable<LiveSignal?> values)
        {
            var matches = values.OfType<LiveSignal>().Distinct().Take(2).ToArray();
            return matches.Length == 1 ? matches[0] : null;
        }
        LiveSignal? Source(string path)
        {
            if (path.StartsWith("root.in.", StringComparison.Ordinal))
            {
                string input = path[8..];
                if (Call.Graph.PublishedDrivers.TryGetValue(input, out var publication) && resolver.Connector(publication) is { } signal)
                    return signal;
                var targets = Call.Inputs.GetValueOrDefault(input) ?? [];
                if (Unique(targets.Select(id => resolver.Connector(id, true))) is { } direct) return direct;
                return Unique(Call.Forwarded.Where(p => p.Value == input).SelectMany(p => Call.ForwardedDrivers.GetValueOrDefault(p.Key) ?? [])
                    .Select(id => resolver.Connector(id)));
            }
            int split = path.LastIndexOf(".out.", StringComparison.Ordinal);
            if (split < 0 || !Call.Blocks.TryGetValue(path[..split], out var native)) return null;
            string key = path[(split + 5)..].Split('[')[0];
            return resolver.Connector(Project.Hardware.Port(native, key)?.Id);
        }
        bool Local(string path) => path.StartsWith("in.", StringComparison.Ordinal) || path.StartsWith("out.", StringComparison.Ordinal) ||
            graph.Nodes.ContainsKey(path.Split('.')[0]) && path.Contains('.') &&
            (path[(path.IndexOf('.') + 1)..].StartsWith("in.", StringComparison.Ordinal) || path[(path.IndexOf('.') + 1)..].StartsWith("out.", StringComparison.Ordinal));
        foreach (var (authored, source) in Call.Graph.SignalSources)
        {
            if (!authored.StartsWith(prefix, StringComparison.Ordinal)) continue;
            string path = authored[prefix.Length..];
            if (!Local(path) || Source(source) is not { } signal) continue;
            states.Add(path, signal.Id);
            if (signal.Invert) inverted.Add(path);
        }
        var wires = graph.Wires.Where(w => Call.Graph.SignalSources.ContainsKey(prefix + w.To) &&
            Call.Graph.SignalSources.ContainsKey(prefix + w.From)).Select(w => (w.From, w.To));
        return new(wires, states, inverted, pins?.Groups.ToDictionary(p => p.Key, p => p.Value.Members));
    }
}

public partial class MainWindow
{
    private readonly Dictionary<string, string> selectedLiveInstances = [];
    private string? preferredLivePage, preferredLiveCall;
    private bool fillingLiveInstances;

    private void RefreshFunctionLive()
    {
        var choices = new List<LiveFunctionInstance>();
        if (original != null)
        {
            try
            {
                if (projection == null || projected != (original, doc, doc.Revision))
                {
                    projection = PageCompiler.Build(original, doc.Program);
                    projected = (original, doc, doc.Revision);
                }
                var rooms = Rooms;
                foreach (var (page, calls) in projection.Calls)
                foreach (var call in calls)
                foreach (var (path, name) in call.Graph.FunctionPaths.Where(p => p.Value == doc.Active))
                {
                    var config = projection.Build.Project.Index.Objects[page].Title;
                    string? room = rooms.FirstOrDefault(r => r.Sections.ContainsKey(page))?.Name;
                    string label = room == null || room == config ? config : room + " / " + config;
                    label += " · " + (call.Graph.Instance.Anchor?.Name ?? call.RoomTarget ?? call.Name);
                    if (path != "root") label += " / " + path[5..];
                    choices.Add(new(page + "/" + call.Id + "/" + path, label, page, name, path, call, projection.Build.Project));
                }
            }
            catch (InvalidDataException) { /* Unfinished edits can temporarily prevent instance matching. */ }
        }
        var sorted = choices.GroupBy(c => c.Label).SelectMany(g => g.Count() == 1 ? g :
            g.Select((c, i) => c with { Label = c.Label + " · call " + (i + 1) }))
            .OrderBy(c => c.Label, StringComparer.CurrentCultureIgnoreCase).ToArray();
        var selected = sorted.FirstOrDefault(c => c.Key == selectedLiveInstances.GetValueOrDefault(doc.Active)) ??
            sorted.FirstOrDefault(c => browsing && c.Call.Instance == focusedCall) ??
            sorted.FirstOrDefault(c => c.Page == preferredLivePage && c.Call.Id == preferredLiveCall) ??
            sorted.FirstOrDefault(c => c.Call.Instance == focusedCall) ?? sorted.FirstOrDefault();
        fillingLiveInstances = true;
        FunctionLiveInstance.ItemsSource = sorted;
        FunctionLiveInstance.SelectedItem = selected;
        FunctionLiveInstance.Visibility = Visibility.Visible;
        FunctionLiveInstance.IsEnabled = sorted.Length > 0;
        FunctionLiveLabel.Text = sorted.Length > 0 ? "Live instance" : "No compiled calls";
        FunctionLiveInstance.ToolTip = sorted.Length == 0 ? "No compiled calls of this function. Manual live links are still available." :
            "Choose the room and call whose live readings you want to inspect.";
        fillingLiveInstances = false;
        ShowFunctionLive(selected);
    }

    private void ShowFunctionLive(LiveFunctionInstance? selected)
    {
        if (selected != null) selectedLiveInstances[doc.Active] = selected.Key;
        string fallback = "function/" + doc.Active + (browsing ? "/" + focusedCall : "");
        Monitor.ShowPage(Surface, selected == null ? fallback : "function/" + selected.Key, _ =>
            selected?.Bindings(doc.Program, Surface.functionPins, Monitor.Catalog) ??
            new LiveBindings(doc.Graph.Wires.Select(w => (w.From, w.To)), [], groupedPins:
                Surface.functionPins?.Groups.ToDictionary(p => p.Key, p => p.Value.Members)), doc.Program, selected);
    }
}
