using System.IO;
using LoxoneStudio.Core;
using LoxoneStudio.Loxone;

namespace LoxoneStudio.Editor;

internal enum MatchState { Ready, Mapped, Review, Other }

// ListBox tracks selected items by identity across filtering and checkbox edits.
internal sealed class PageMatch(string title, MatchState state, string summary, string detail, PageCall? call = null)
{
    public string Title { get; } = title;
    public MatchState State { get; } = state;
    public string Summary { get; } = summary;
    public string Detail { get; } = detail;
    public PageCall? Call { get; } = call;
    public bool Ready => State == MatchState.Ready && Call != null;
    public string Status => State == MatchState.Other ? "No match" : State.ToString();
    public string Color => State switch
    {
        MatchState.Ready => "#70E8C8", MatchState.Mapped => "#A7C9FF", MatchState.Review => "#FFBF71", _ => "#98A9BF"
    };
    public bool Selected { get; set; }
}

// The dialog owns a snapshot of the draft. Closing it during a scan cannot
// race with subsequent edits, and no proposed calls enter the draft until import.
internal sealed class PageDiscovery(NativeProject source, SubgraphProgram program, string function)
{
    public string Function => function;

    internal static void CheckOutputs(NativeProject source, SubgraphProgram program, PageCall call)
    {
        foreach (var (key, binding) in call.Outputs)
            if (binding.DeviceId == null || !HardwareSelection.Channels(source, program, call, key, false)
                    .Any(o => o.Enabled && o.Option?.Binding == binding))
                throw new InvalidDataException($"Output {key} is reserved by another instance.");
    }

    public PageMatch[] Scan(CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (source.Index.FormatVersion != "285" || source.Index.Problems.Count != 0)
            throw new InvalidDataException("A valid native project in format 285 is required.");
        var graph = program.Functions[function];
        var template = WiringMatcher.Probe(program, new("Preview", function, [], []));
        var required = template.Blocks.GroupBy(b => b.NativeType)
            .OrderByDescending(g => Primitive.Get(g.Key).Imported)
            .Select(g => (Type: g.Key, Count: g.Count())).ToArray();
        var children = source.Index.Objects.Values.ToLookup(o => o.ParentId);
        var mapped = program.Instances.ToLookup(c => c.Page);
        var results = new List<PageMatch>();
        var repeat = WiredRoutes.RepeatedBlock(template);
        if (repeat != null)
        {
            foreach (var candidate in WiringMatcher.Repetitions(source, program, function))
            {
                token.ThrowIfCancellationRequested();
                var existing = mapped[candidate.Page].FirstOrDefault(c =>
                    c.Anchor == null || c.Anchor.Id == candidate.Anchor!.Id);
                if (existing != null)
                    results.Add(new(candidate.DisplayName, MatchState.Mapped, repeat.NativeType,
                        $"Already mapped to {existing.Function}."));
                else Inspect(candidate, repeat.NativeType);
            }
        }
        else foreach (var group in source.Index.Pages.GroupBy(p => p.Title))
        {
            token.ThrowIfCancellationRequested();
            string title = group.Key;
            if (string.IsNullOrWhiteSpace(title) || group.Count() > 1)
            {
                results.Add(new(string.IsNullOrWhiteSpace(title) ? "(Untitled)" : title, MatchState.Other,
                    $"{group.Count()} pages", "Give each page a unique, nonempty title in Config before importing."));
                continue;
            }

            var types = children[group.Single().Id].ToLookup(o => o.Type);
            int inputs = types["InputRef"].Count(), outputs = types["OutputRef"].Count();
            string summary = $"{inputs} {(inputs == 1 ? "input" : "inputs")}  ·  {outputs} {(outputs == 1 ? "output" : "outputs")}";
            if (mapped[title].FirstOrDefault() is { } existing)
            {
                results.Add(new(title, MatchState.Mapped, summary,
                    $"Already assigned to {existing.Function}. Use Import from Config on the existing row to check its settings."));
                continue;
            }

            // Inventory only rules out impossible matches. A positive match
            // always goes through the compiler's wiring and setting checks.
            var missing = required.Where(r => types[r.Type].Count() < r.Count).ToArray();
            if (missing.Length != 0 || inputs < graph.Inputs.Count || outputs < graph.Outputs.Count)
            {
                var reasons = missing.Select(r => $"{r.Type} needs {r.Count}, found {types[r.Type].Count()}.").ToList();
                if (inputs < graph.Inputs.Count) reasons.Add($"Needs {graph.Inputs.Count} input references.");
                if (outputs < graph.Outputs.Count) reasons.Add($"Needs {graph.Outputs.Count} output references.");
                bool similar = required.Length > 0 && types[required[0].Type].Any();
                results.Add(new(title, similar ? MatchState.Review : MatchState.Other, summary, string.Join(" ", reasons)));
                continue;
            }
            Inspect(new(title, function, [], []), summary);
        }

        void Inspect(PageCall candidate, string summary)
        {
            string title = candidate.DisplayName;
            try
            {
                var call = WiringMatcher.Import(source, program, candidate);
                CheckOutputs(source, program, call);
                var lines = new List<string>();
                void Describe(Dictionary<string, Binding> map, bool input)
                {
                    foreach (var (name, b) in map)
                    {
                        var channel = source.Hardware.Channel(b.DeviceId!, input, b.Type);
                        lines.Add($"{name}   ·   {HardwareSelection.DisplayName(channel)}   ({b.Type}.{b.Pin})");
                    }
                }
                Describe(call.Inputs, true);
                Describe(call.Outputs, false);
                var values = graph.Parameters.Select(p =>
                {
                    bool custom = call.Args.TryGetValue(p.Key, out var value);
                    string unit = p.Value.Type == SignalKind.Duration ? " s" : "";
                    return $"{p.Key}   ·   {(custom ? value : p.Value.Default).GetRawText()}{unit}" +
                        (custom ? "" : "   (default)");
                });
                results.Add(new(title, MatchState.Ready, summary,
                    string.Join("\n", lines) + (graph.Parameters.Count == 0 ? "" : "\n\n" + string.Join("\n", values)), call));
            }
            catch (InvalidDataException ex)
            {
                results.Add(new(title, MatchState.Review, summary, ex.Message));
            }
        }
        // Never pick the first page when several would claim one physical output.
        var shared = results.Where(r => r.Ready).SelectMany(r => r.Call!.Outputs.Values)
            .GroupBy(b => b.DeviceId).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        return results.Select(r => r.Ready && r.Call!.Outputs.Values.Any(b => shared.Contains(b.DeviceId))
                ? new PageMatch(r.Title, MatchState.Review, r.Summary, "Another candidate page uses the same output.")
                : r)
            .OrderBy(r => r.State).ThenBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }
}
