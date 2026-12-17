using System.Globalization;
using System.IO;
using System.Text.Json;
using LoxoneStudio.Core;
using LoxoneStudio.Loxone;

namespace LoxoneStudio.Editor;

internal enum Member { Input, Output, Parameter }

internal sealed class BlueprintDocument
{
    private sealed record Snapshot(byte[] Bytes, string Active);
    private readonly List<Snapshot> undo = [], redo = [];
    private byte[] saved;
    public SubgraphProgram Program { get; private set; }
    public string Active { get; set; }
    public Subgraph Graph => Program.Functions[Active];
    public bool Dirty { get; private set; }
    public long Revision { get; private set; }
    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;

    public BlueprintDocument(SubgraphProgram program)
    {
        Program = program;
        Active = program.Functions.Keys.FirstOrDefault() ?? throw new InvalidDataException("No functions in this file.");
        saved = program.ToJson();
    }

    public static BlueprintDocument Blank() => new(new(new() { ["Function"] = Empty() }, []));
    private static Subgraph Empty() => new([], [], [], []);
    private Snapshot Capture() => new(Program.ToJson(), Active);
    private void Restore(Snapshot state)
    {
        Program = SubgraphProgram.Parse(state.Bytes);
        Active = state.Active;
        Dirty = !saved.AsSpan().SequenceEqual(state.Bytes);
    }

    public void MarkUnsaved()
    {
        saved = [];
        Dirty = true;
    }

    public void Save(string file)
    {
        var data = Program.ToJson();
        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, data);
            File.Move(temp, file, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        saved = data;
        Dirty = false;
    }

    public void Change(Action edit)
    {
        var before = Capture();
        try
        {
            edit();
            var bytes = Program.ToJson();
            if (before.Bytes.AsSpan().SequenceEqual(bytes)) return;
            Revision++;
            undo.Add(before);
            if (undo.Count > 80) undo.RemoveAt(0);
            redo.Clear();
            Dirty = !saved.AsSpan().SequenceEqual(bytes);
        }
        catch { Restore(before); throw; }
    }

    public void History(bool forward)
    {
        var from = forward ? redo : undo;
        if (from.Count == 0) return;
        (forward ? undo : redo).Add(Capture());
        Revision++;
        Restore(from[^1]);
        from.RemoveAt(from.Count - 1);
    }

    private static void CheckName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(['.', '[', ']']) >= 0 ||
            name.Any(char.IsControl) || name.StartsWith('$'))
            throw new InvalidDataException("Enter a name without dots, brackets or a leading $.");
    }

    public static string Unique(string name, IEnumerable<string> names)
    {
        var used = names.ToHashSet();
        if (!used.Contains(name)) return name;
        int n = 2;
        while (used.Contains(name + n)) n++;
        return name + n;
    }

    public void Extract(IEnumerable<string> selected, string name) =>
        Program = FunctionExtraction.Extract(Program, Active, selected, name);

    public void NewFunction()
    {
        Active = Unique("Function", Program.Functions.Keys);
        Program.Functions.Add(Active, Empty());
    }

    public void RenameFunction(string name)
    {
        CheckName(name);
        if (name == Active) return;
        if (Program.Functions.ContainsKey(name)) throw new InvalidDataException("Function already exists.");
        foreach (var graph in Program.Functions.Values)
            foreach (var (key, node) in graph.Nodes.Where(p => p.Value.Call == Active).ToArray())
                graph.Nodes[key] = node with { Call = name };
        foreach (var design in Program.Pages?.Values.AsEnumerable() ?? [])
            foreach (var (key, node) in design.Nodes.Where(n => n.Value.Call == Active).ToArray())
                design.Nodes[key] = node with { Call = name };
        Program = Program with
        {
            Functions = Program.Functions.ToDictionary(p => p.Key == Active ? name : p.Key, p => p.Value),
            Instances = Program.Instances.Select(p => p.Function == Active ? p with { Function = name } : p).ToArray(),
            Scenarios = Program.Scenarios?.ToDictionary(p => p.Key, p =>
                p.Value.Function == Active ? p.Value with { Function = name } : p.Value)
        };
        Active = name;
    }

    public void RemoveFunction()
    {
        if (Program.Functions.Count == 1 || Program.Functions.Values.Any(g => g.Nodes.Values.Any(n => n.Call == Active))
            || Program.Instances.Any(p => p.Function == Active) ||
            Program.Pages?.Values.Any(d => d.Nodes.Values.Any(n => n.Call == Active)) == true)
            throw new InvalidDataException("Keep at least one function. Remove its calls and page instances first.");
        Program.Functions.Remove(Active);
        Active = Program.Functions.Keys.First();
    }

    public void SetPage(int index, PageCall? page)
    {
        var pages = Program.Instances.ToList();
        if (index >= 0) pages.RemoveAt(index);
        if (page != null)
        {
            pages.Insert(index < 0 ? pages.Count : index, page);
            PageCall.ValidatePages(pages);
        }
        Program = Program with { Instances = pages };
    }

    public void SetStudioPages(StudioPage[] pages) => Program = Program with { StudioPages = pages };

    internal void ToggleConnector(Wire key, bool onPage, WireConnector? replacement = null)
    {
        var current = (onPage ? Program.PageConnectors : Graph.Connectors) ?? [];
        var next = current.Where(c => c.From != key.From || c.To != key.To).ToList();
        if (replacement != null)
        {
            if (next.Count == current.Length) return;
            next = current.Select(c => c.From == key.From && c.To == key.To ? replacement : c).ToList();
        }
        else if (next.Count == current.Length)
        {
            var used = next.Select(c => c.Number).ToHashSet();
            int number = 1;
            while (used.Contains(number)) number++;
            next.Add(new(key.From, key.To, number));
        }
        WireConnector[]? result = next.Count == 0 ? null : next.ToArray();
        if (onPage) Program = Program with { PageConnectors = result };
        else Program.Functions[Active] = Graph with { Connectors = result };
    }

    internal void ForgetPageConnectors(IEnumerable<Wire> removed)
    {
        if (Program.PageConnectors == null) return;
        var keys = removed.ToHashSet();
        var keep = Program.PageConnectors.Where(c => !keys.Contains(new(c.From, c.To))).ToArray();
        Program = Program with { PageConnectors = keep.Length == 0 ? null : keep };
    }

    public PageDesign Design(string id)
    {
        if (Program.Pages == null) Program = Program with { Pages = [] };
        if (!Program.Pages.TryGetValue(id, out var design)) Program.Pages.Add(id, design = new());
        return design;
    }

    public void Replace(SubgraphProgram program)
    {
        Program = SubgraphProgram.Parse(program.ToJson());
        if (!Program.Functions.ContainsKey(Active)) Active = Program.Functions.Keys.First();
    }

    public void ReplaceInstances(SubgraphProgram draft)
    {
        var copy = SubgraphProgram.Parse(draft.ToJson());
        Program = Program with { Instances = copy.Instances };
    }

    public void Move(string id, NodePosition pos)
    {
        var layout = Graph.Layout ?? [];
        layout[id] = pos;
        Program.Functions[Active] = Graph with { Layout = layout };
    }

    public void Wire(string source, string target)
    {
        var from = FunctionExtraction.Kind(Program, Graph, source);
        var to = FunctionExtraction.Kind(Program, Graph, target);
        if (from != to) throw new InvalidDataException($"Cannot connect {from} to {to}. Add a conversion block.");
        var wires = Graph.Wires.Where(w => w.To != target).ToList();
        wires.Add(new(source, target));
        Program.Functions[Active] = Graph with { Wires = wires,
            Connectors = Graph.Connectors?.Where(c => c.To != target || c.From == source).ToArray() };
    }

    public void Disconnect(string target) => Program.Functions[Active] = Graph with
        { Wires = Graph.Wires.Where(w => w.To != target).ToArray(),
          Connectors = Graph.Connectors?.Where(c => c.To != target).ToArray() };

    public void SetNode(string old, string? name, Node? node)
    {
        if (name != null)
        {
            CheckName(name);
            if (name is "in" or "out" || (name != old && Graph.Nodes.ContainsKey(name)))
                throw new InvalidDataException("Choose a unique node name other than in or out.");
            Graph.Nodes[old] = node!;
        }
        if (old == name) return;
        ReKey(Graph.Nodes, old, name);
        if (Graph.Comments is { } groups)
            foreach (var (note, ids) in groups.ToArray())
            {
                var next = ids.Select(n => n == old ? name : n).OfType<string>().ToArray();
                if (next.Length == 0) groups.Remove(note);
                else groups[note] = next;
            }
        if (Graph.Layout != null) ReKey(Graph.Layout, old, name);
        Remap(Active, s => s.StartsWith(old + ".", StringComparison.Ordinal)
            ? name == null ? null : name + s[old.Length..] : s);
    }

    private void Remap(string function, Func<string, string?> map)
    {
        var graph = Program.Functions[function];
        var wires = new List<Wire>();
        foreach (var wire in graph.Wires)
            if (map(wire.From) is string from && map(wire.To) is string to)
                wires.Add(wire with { From = from, To = to });
        var connectors = graph.Connectors?.Select(c => (From: map(c.From), To: map(c.To), Connector: c))
            .Where(c => c.From != null && c.To != null)
            .Select(c => c.Connector with { From = c.From!, To = c.To! }).ToArray();
        Program.Functions[function] = graph with { Wires = wires, Connectors = connectors };
    }

    private static void ReKey<T>(Dictionary<string, T> map, string old, string? name)
    {
        if (name == old || !map.Remove(old, out var item)) return;
        if (name != null) map.Add(name, item);
    }

    public void SetMember(Member kind, string? old, string? name, Parameter? parameter = null,
        string? tooltip = null, ProjectIndex? index = null)
    {
        bool param = kind == Member.Parameter, input = kind == Member.Input;
        var ports = input ? Graph.Inputs : Graph.Outputs;
        if (!param && old != null && PortGroups.Member(Graph, input, old) &&
            (name != old || parameter?.Type != ports[old]))
            throw new InvalidDataException("Edit structured fields with Studio → Function code or Data types.");
        if (name != null)
        {
            CheckName(name);
            if (name != old && (param ? Graph.Parameters.ContainsKey(name) : ports.ContainsKey(name)))
                throw new InvalidDataException("This name already exists.");
            if (param) Graph.Parameters[name] = parameter!;
            else ports[name] = parameter?.Type ?? (old != null ? ports[old] : SignalKind.Boolean);
        }
        string direction = input ? "in." : "out.";
        if (!param && (Graph.PortTooltips != null || !string.IsNullOrWhiteSpace(tooltip)))
        {
            var tips = Graph.PortTooltips ?? [];
            if (old != null) ReKey(tips, direction + old, name == null ? null : direction + name);
            if (name != null && tooltip != null)
            {
                if (string.IsNullOrWhiteSpace(tooltip)) tips.Remove(direction + name);
                else tips[direction + name] = tooltip.Trim();
            }
            Program.Functions[Active] = Graph with { PortTooltips = tips.Count == 0 ? null : tips };
        }
        if (old == null || name == old) return;
        if (param)
        {
            Graph.Parameters.Remove(old);
            foreach (var node in Graph.Nodes.Values)
                foreach (var (key, value) in node.Args.ToArray())
                    if (value.ValueKind == JsonValueKind.String && value.GetString() == "$" + old)
                    {
                        if (name == null) node.Args.Remove(key);
                        else node.Args[key] = JsonSerializer.SerializeToElement("$" + name);
                    }
        }
        else ports.Remove(old);

        // Update both sides of the function boundary, including every page binding.
        void Update(string fn, string prefix) => Remap(fn, s => s != prefix + old ? s :
            name == null ? null : prefix + name);
        if (!param) Update(Active, direction);
        foreach (var (fn, graph) in Program.Functions.ToArray())
            foreach (var (key, node) in graph.Nodes.Where(p => p.Value.Call == Active))
                if (param) ReKey(node.Args, old, name);
                else Update(fn, key + "." + direction);
        void UpdateFeeds(PageDesign design, string id)
        {
            var prefix = id + "." + direction;
            if (input) ReKey(design.Feeds, prefix + old, name == null ? null : prefix + name);
            else foreach (var (target, feed) in design.Feeds.ToArray())
            {
                if (!feed.Sources.Contains(prefix + old)) continue;
                var sources = feed.Sources.Select(s => s != prefix + old ? s : name == null ? null : prefix + name)
                    .OfType<string>().ToArray();
                if (sources.Order().SequenceEqual(feed.Previous.Order())) design.Feeds.Remove(target);
                else design.Feeds[target] = feed with { Sources = sources };
            }
        }
        foreach (var (id, design) in Program.Pages ?? [])
        {
            foreach (var (key, node) in design.Nodes.Where(n => n.Value.Call == Active))
                if (param) ReKey(node.Args, old, name);
                else UpdateFeeds(design, key);
            if (!param && index?.Pages.FirstOrDefault(p => p.Id == id) is { } source)
                foreach (var call in Program.Instances.Where(p => p.Function == Active && p.Page == source.Title))
                    UpdateFeeds(design, "call:" + (call.Anchor?.Id ?? "root"));
        }
        foreach (var page in Program.Instances.Where(p => p.Function == Active))
            if (param) ReKey(page.Args, old, name);
            else ReKey(input ? page.Inputs : page.Outputs, old, name);
    }

    public static JsonElement Value(string text, SignalKind type, Subgraph? scope = null)
    {
        text = text.Trim();
        if (text == "") return default;
        if (scope != null && text.StartsWith('$') && scope.Parameters.TryGetValue(text[1..], out var p) && p.Type == type)
            return JsonSerializer.SerializeToElement(text);
        if (type == SignalKind.Boolean && bool.TryParse(text, out bool flag))
            return JsonSerializer.SerializeToElement(flag);
        if (type is SignalKind.Duration or SignalKind.Number &&
            decimal.TryParse(text.Replace(',', '.'), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture, out decimal seconds) && (type == SignalKind.Number || seconds > 0))
            return JsonSerializer.SerializeToElement(seconds);
        throw new InvalidDataException($"Invalid {type} value '{text}'. Use a matching parameter, a number, positive seconds or true/false.");
    }
}
