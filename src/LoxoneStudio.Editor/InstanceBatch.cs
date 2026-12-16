using System.IO;
using System.Text.Json;
using LoxoneStudio.Loxone;

namespace LoxoneStudio.Editor;

// Keep edits isolated until Apply. In particular a canceled hardware selection
// must never leak new device IDs into the document or its undo history.
internal sealed class InstanceBatch
{
    internal sealed class Row(PageCall call)
    {
        public PageCall Call { get; } = call;
        public bool Selected { get; set; }
        public bool Unbound => Call.Inputs.Count == 0 && Call.Outputs.Count == 0;
        public string? MatchIssue { get; set; }
        public Dictionary<string, string> Values { get; } =
            call.Args.ToDictionary(pair => pair.Key, pair => pair.Value.GetRawText());
    }

    internal sealed record Destination(string Title, int Inputs, int Outputs, int Controllers);
    public NativeProject? Source { get; }
    public string Function { get; }
    public bool Repeating { get; }
    public Subgraph Graph => draft.Functions[Function];
    public List<Row> Rows { get; }
    private SubgraphProgram draft;
    private readonly Dictionary<string, Destination> pages = [];
    public IEnumerable<Destination> AvailablePages =>
        pages.Values.Where(p => !draft.Instances.Any(c => c.Page == p.Title));

    public InstanceBatch(BlueprintDocument document, NativeProject? source)
    {
        Source = source;
        Function = document.Active;
        Repeating = document.Program.Repeats(Function);
        draft = SubgraphProgram.Parse(document.Program.ToJson());
        Rows = draft.Instances.Where(c => c.Function == Function).Select(c => new Row(c)).ToList();
        if (source == null) return;
        var objects = source.Index.Objects.Values.ToLookup(o => o.ParentId);
        foreach (var group in source.Index.Pages.GroupBy(p => p.Title))
        {
            if (string.IsNullOrWhiteSpace(group.Key) || group.Count() != 1) continue;
            var types = objects[group.Single().Id].ToLookup(o => o.Type);
            pages.Add(group.Key, new(group.Key, types["InputRef"].Count(), types["OutputRef"].Count(),
                types["LightController2"].Count()));
        }
    }

    public bool CanBind(Row row) => pages.ContainsKey(row.Call.Page);

    public PageDiscovery Discovery() => new(Source ?? throw new InvalidDataException("Load a Config project first."),
        SubgraphProgram.Parse(draft.ToJson()), Function);

    public void Add(IEnumerable<string> names) => Append(names.Select(t => new PageCall(t, Function, [], [])).ToArray());

    public void ImportPages(IEnumerable<PageMatch> selection)
    {
        if (Source == null) throw new InvalidDataException("Load a Config project first.");
        var added = new List<PageCall>();
        var taken = new HashSet<string>();
        foreach (var item in selection)
        {
            if (item.Call is not { } call || call.Function != Function || !item.Ready)
                throw new InvalidDataException($"Page {item.Title} is not available for import.");
            PageDiscovery.CheckOutputs(Source, draft, call);
            foreach (var output in call.Outputs.Values)
                if (!taken.Add(output.DeviceId!))
                    throw new InvalidDataException($"Page {item.Title} shares an output with another selected page.");
            added.Add(call with { Inputs = new(call.Inputs), Outputs = new(call.Outputs), Args = new(call.Args) });
        }
        Append(added.ToArray());
    }

    private void Append(PageCall[] added)
    {
        if (added.Length == 0) throw new InvalidDataException("Choose at least one page.");
        PageCall.ValidatePages(draft.Instances.Concat(added));
        foreach (var call in added)
        {
            var title = call.Page;
            if (Repeating && call.Anchor == null)
                throw new InvalidDataException("Use Find matches to select a native block for each instance.");
            if (Source != null && !pages.ContainsKey(title))
                throw new InvalidDataException($"Page '{title}' must exist exactly once in Config.");
        }
        draft = draft with { Instances = [.. draft.Instances, .. added] };
        foreach (var row in Rows) row.Selected = false;
        Rows.AddRange(added.Select(c => new Row(c) { Selected = true }));
    }

    public void RemoveSelected()
    {
        var removed = Rows.Where(r => r.Selected).Select(r => r.Call).ToHashSet(ReferenceEqualityComparer.Instance);
        draft = draft with { Instances = draft.Instances.Where(c => !removed.Contains(c)).ToArray() };
        Rows.RemoveAll(r => r.Selected);
    }

    public void SetSelected(string key, string text)
    {
        if (!Rows.Any(r => r.Selected)) throw new InvalidDataException("Select at least one page.");
        var value = BlueprintDocument.Value(text, Graph.Parameters[key].Type);
        foreach (var row in Rows.Where(r => r.Selected))
        {
            row.MatchIssue = null;
            row.Values[key] = value.ValueKind == JsonValueKind.Undefined ? "" : value.GetRawText();
        }
    }

    public IReadOnlyList<PickRow> Options(Row row, string key, bool input) =>
        HardwareSelection.Channels(Source!, draft, row.Call, key, input);

    public void Bind(Row row, string key, bool input, HardwareChoice choice)
    {
        HardwareSelection.Apply(Source!.Hardware, row.Call, key, input, choice);
        row.MatchIssue = null;
    }

    public (int Matched, int Skipped, string? Reason) MatchSelected(bool importSettings = false)
    {
        if (Source == null) throw new InvalidDataException("Load a Config project first.");
        int matched = 0, skipped = 0;
        string? reason = null;
        foreach (var row in Rows.Where(r => r.Selected))
        {
            if (!row.Unbound && !importSettings) { skipped++; continue; }
            try
            {
                var match = importSettings
                    ? WiringMatcher.Import(Source, draft, row.Call with { Args = ReadValues(row) })
                    : WiringMatcher.Match(Source, draft, row.Call);
                if (row.Unbound)
                {
                    PageDiscovery.CheckOutputs(Source, draft, match);
                    foreach (var pair in match.Inputs) row.Call.Inputs.Add(pair.Key, pair.Value);
                    foreach (var pair in match.Outputs) row.Call.Outputs.Add(pair.Key, pair.Value);
                }
                if (importSettings)
                    foreach (var (key, value) in match.Args)
                        if (string.IsNullOrWhiteSpace(row.Values.GetValueOrDefault(key)))
                            row.Values[key] = value.GetRawText();
                row.MatchIssue = null;
                matched++;
            }
            catch (InvalidDataException ex)
            {
                row.MatchIssue = ex.Message;
                reason ??= $"Page {row.Call.DisplayName} — {ex.Message}";
                skipped++;
            }
        }
        return (matched, skipped, reason);
    }

    public HardwareChoice? Current(Row row, string key, bool input)
    {
        var map = input ? row.Call.Inputs : row.Call.Outputs;
        if (!CanBind(row) || !map.TryGetValue(key, out var current)) return null;
        return Source!.Hardware.Choices(row.Call.Page, input, current).FirstOrDefault(c => c.Selected);
    }

    public string? ParameterIssue(Row row, string key)
    {
        var parameter = Graph.Parameters[key];
        try
        {
            var value = BlueprintDocument.Value(row.Values.GetValueOrDefault(key, ""), parameter.Type);
            if (value.ValueKind == JsonValueKind.Undefined && parameter.Default.ValueKind == JsonValueKind.Undefined)
                return "Required";
        }
        catch (InvalidDataException ex) { return ex.Message; }
        return null;
    }

    private Dictionary<string, JsonElement> ReadValues(Row row)
    {
        var args = new Dictionary<string, JsonElement>(row.Call.Args);
        foreach (var (key, parameter) in Graph.Parameters)
        {
            JsonElement value;
            try { value = BlueprintDocument.Value(row.Values.GetValueOrDefault(key, ""), parameter.Type); }
            catch (InvalidDataException ex) { throw new InvalidDataException($"{key} — {ex.Message}", ex); }
            if (value.ValueKind == JsonValueKind.Undefined) args.Remove(key);
            else args[key] = value;
        }
        return args;
    }

    // Missing bindings and required values can be saved as drafts. Malformed
    // values cannot be represented in typed JSON and must be fixed first.
    public SubgraphProgram Prepare()
    {
        foreach (var row in Rows)
        {
            Dictionary<string, JsonElement> args;
            try { args = ReadValues(row); }
            catch (InvalidDataException ex) { throw new InvalidDataException($"Page {row.Call.DisplayName} / {ex.Message}", ex); }
            row.Call.Args.Clear();
            foreach (var pair in args) row.Call.Args.Add(pair.Key, pair.Value);
        }
        return draft;
    }
}
