namespace LoxoneStudio.Loxone;

public sealed record MigrationGroup(string Function, PageCall[] Calls, int Variants, string Detail);
public sealed record MigrationPlan(SubgraphProgram Library, MigrationGroup[] Groups, string[] Review)
{
    public SubgraphProgram Select(NativeProject source, IEnumerable<PageCall> selection)
    {
        var calls = selection.ToArray();
        if (calls.Length == 0) throw new InvalidDataException("Select at least one group.");
        var used = new HashSet<string>();
        void Visit(string name)
        {
            if (!used.Add(name)) return;
            foreach (var node in Library.Functions[name].Nodes.Values)
                if (node.Call is string child) Visit(child);
        }
        foreach (var call in calls) Visit(call.Function);
        var selected = Library with
        {
            Functions = Library.Functions.Where(p => used.Contains(p.Key)).ToDictionary(),
            Instances = calls,
            Scenarios = null, Optimize = null
        };
        var snapshot = SubgraphProgram.Parse(selected.ToJson());
        var result = SubgraphCompiler.Compile(source, snapshot);
        var changes = source.CompareTo(result.Project);
        if (changes.Count != 0 || !source.ToBytes().AsSpan().SequenceEqual(result.Project.ToBytes()))
            throw new InvalidDataException($"The generated file differs from the original ({changes.Count} indexed changes). Review separately.");
        return snapshot;
    }
}

public static class HouseMigration
{
    // Discover in a new draft. The source and the open document stay untouched.
    public static MigrationPlan Scan(NativeProject source, SubgraphProgram library, CancellationToken token = default)
    {
        var template = SubgraphProgram.Parse(library.ToJson()) with { Instances = [], Scenarios = null, Optimize = null };
        var pages = source.Index.Pages.Where(p => !string.IsNullOrWhiteSpace(p.Title))
            .GroupBy(p => p.Title).Where(g => g.Count() == 1).Select(g => g.Single()).ToArray();
        var children = source.Index.Objects.Values.ToLookup(o => o.ParentId);
        var groups = new List<MigrationGroup>();
        var review = new List<string>();
        var claimed = new HashSet<string>();
        bool Available(PageCall c) => !groups.SelectMany(g => g.Calls).Any(p =>
            p.Page == c.Page && (p.Anchor == null || c.Anchor == null || c.Anchor.Id == p.Anchor.Id));
        void TryGroup(string name, IEnumerable<PageCall> probes, int variants, string detail, int minimum)
        {
            var calls = new List<PageCall>();
            var used = new HashSet<string>();
            foreach (var probe in probes)
            {
                token.ThrowIfCancellationRequested();
                if (!Available(probe)) continue;
                try
                {
                    var call = WiringMatcher.Import(source, template, probe with { KeepTitles = true });
                    var refs = call.Inputs.Values.Concat(call.Outputs.Values).Select(b => b.Id!)
                        .Concat(call.Outputs.Values.Select(b => b.DeviceId!)).ToHashSet();
                    if (refs.Overlaps(claimed) || refs.Overlaps(used))
                        throw new InvalidDataException("A hardware reference is shared with another candidate.");
                    calls.Add(call);
                    used.UnionWith(refs);
                }
                catch (InvalidDataException ex) { review.Add($"{name} · {probe.DisplayName} — {ex.Message}"); }
            }
            if (calls.Count < minimum) return;
            var group = new MigrationGroup(name, calls.ToArray(), variants, detail);
            try
            {
                // Check the whole combination, including conflicts between two
                // differently shaped patterns that would claim the same object.
                var plan = new MigrationPlan(template, [.. groups, group], []);
                plan.Select(source, plan.Groups.SelectMany(g => g.Calls));
                groups.Add(group);
                claimed.UnionWith(used);
            }
            catch (InvalidDataException ex) { review.Add($"{name} — {ex.Message}"); }
        }

        // Try the largest supplied templates first, including existing wrappers.
        var candidates = new List<(string Name, PageGraph Probe)>();
        foreach (var name in template.Functions.Keys)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var probe = WiringMatcher.Probe(template, new("Preview", name, [], []));
                if (probe.Blocks.Count > 0) candidates.Add((name, probe));
            }
            catch (InvalidDataException ex) { review.Add($"{name} — {ex.Message}"); }
        }
        foreach (var (name, probe) in candidates.OrderByDescending(c => c.Probe.Blocks.Count))
        {
            var required = probe.Blocks.GroupBy(b => b.NativeType).ToDictionary(g => g.Key, g => g.Count());
            var probes = WiredRoutes.RepeatedBlock(probe) != null ? WiringMatcher.Repetitions(source, template, name) :
                pages.Where(p => required.All(pair => children[p.Id].Count(o => o.Type == pair.Key) >= pair.Value))
                    .Select(p => new PageCall(p.Title, name, [], []));
            TryGroup(name, probes, 1, "Library function", 1);
        }

        foreach (var g in PatternDiscovery.Scan(source).Where(g => g.Matches.Length >= 2 && Primitive.Names.Contains(g.Type)))
        {
            token.ThrowIfCancellationRequested();
            var matches = g.Matches.Where(m => m.Nodes.All(id => !claimed.Contains(id))).ToArray();
            if (matches.Length < 2) continue;
            var name = g.Type + "Pattern";
            for (int i = 2; template.Functions.ContainsKey(name); i++) name = g.Type + "Pattern" + i;
            Subgraph? draft = null;
            string? reason = null;
            foreach (var m in matches)
            {
                token.ThrowIfCancellationRequested();
                try { draft = PatternDraft.Create(source, m); break; }
                catch (InvalidDataException ex) { reason ??= ex.Message; }
            }
            if (draft == null)
            {
                review.Add($"{g.Type} × {matches.Length} — {reason}");
                continue;
            }
            template.Functions.Add(name, draft);
            var proposed = matches.Select((m, i) => new PageCall(m.Location, name, [], [])
            {
                Anchor = new(m.Center, $"{g.Type} {i + 1:D2}")
            });
            TryGroup(name, proposed, g.Variants, g.Wiring, 2);
            if (!groups.Any(group => group.Function == name)) template.Functions.Remove(name);
        }
        return new(template, groups.ToArray(), review.Distinct().ToArray());
    }
}
