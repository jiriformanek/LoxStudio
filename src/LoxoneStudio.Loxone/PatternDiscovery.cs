namespace LoxoneStudio.Loxone;

public sealed record PatternMatch(string Location, string Center, string[] Nodes, string Settings);
public sealed record PatternGroup(string Type, string Wiring, int Variants, PatternMatch[] Matches);

// Compare immediate neighbours independently of page and block IDs. Never
// silently merge candidates. Equal pin shapes can have different behaviour.
public static class PatternDiscovery
{
    private sealed record Edge(string Source, string Output, string Target, string Input);
    private sealed record Item(string Type, string Location, string Settings, bool Candidate = true);

    public static PatternGroup[] Scan(Subgraph graph, string function)
    {
        var items = graph.Nodes.ToDictionary(p => p.Key, p => new Item(p.Value.Native ?? "Call " + p.Value.Call,
            function, string.Join(", ", p.Value.Args.OrderBy(a => a.Key).Select(a => $"{a.Key}={a.Value}"))));
        items["in"] = new("Input", function, "", false);
        items["out"] = new("Output", function, "", false);
        return Group(items, graph.Wires.Select(w => new Edge(w.From.Split('.')[0], w.From.Split('.')[^1],
            w.To.Split('.')[0], w.To.Split('.')[^1])));
    }

    public static PatternGroup[] Scan(NativeProject project)
    {
        var index = project.Index;
        var settings = project.BlockSettings();
        var items = index.Objects.Values.Where(o => o.PageId != null && o.ParentId == o.PageId)
            .ToDictionary(o => o.Id, o => new Item(o.Type, index.Objects[o.PageId!].Title,
                settings.GetValueOrDefault(o.Id, ""), o.Type is not ("InputRef" or "OutputRef")));
        return Group(items, index.Connections.Select(c =>
            new Edge(c.Source.ObjectId, c.Source.Key, c.Target.ObjectId, c.Target.Key)));
    }

    private static PatternGroup[] Group(Dictionary<string, Item> items, IEnumerable<Edge> edges)
    {
        var adjacent = new Dictionary<string, List<(string Description, string Id)>>();
        void Visit(string center, string other, string pin, string remote, string arrow)
        {
            if (!items.TryGetValue(center, out var item) || !item.Candidate || !items.TryGetValue(other, out var peer)) return;
            if (!adjacent.TryGetValue(center, out var links)) adjacent.Add(center, links = []);
            // Function boundary names vary by room. Keep the port type and direction.
            links.Add(($"{pin} {arrow} {peer.Type}" + (other is "in" or "out" ? "" : "." + remote), other));
        }
        foreach (var e in edges)
        {
            Visit(e.Source, e.Target, e.Output, e.Input, "→");
            Visit(e.Target, e.Source, e.Input, e.Output, "←");
        }
        var groups = adjacent.Select(pair =>
        {
            var item = items[pair.Key];
            var shape = string.Join("   ·   ", pair.Value.Select(p => p.Description).Order(StringComparer.Ordinal));
            var nodes = pair.Value.Select(p => p.Id).Where(id => items[id].Candidate).Prepend(pair.Key).Distinct().ToArray();
            return (item.Type, shape, match: new PatternMatch(item.Location, pair.Key, nodes, item.Settings));
        }).GroupBy(x => x.Type).Where(g => g.Count() > 1);
        return groups.SelectMany(group =>
        {
            var shapes = group.GroupBy(x => x.shape).ToArray();
            return shapes.Select(g => new PatternGroup(group.Key, g.Key, shapes.Length,
                g.Select(x => x.match).OrderBy(x => x.Location).ThenBy(x => x.Center).ToArray()));
        }).OrderByDescending(g => g.Matches.Length).ThenBy(g => g.Type).ThenBy(g => g.Wiring).ToArray();
    }
}

public sealed partial class NativeProject
{
    internal Dictionary<string, string> BlockSettings() => root.Descendants("C")
        .Where(c => (string?)c.Parent?.Attribute("Type") == "Page")
        .ToDictionary(c => (string)c.Attribute("U")!, c => string.Join(", ",
            c.Elements("Co").Where(pin => pin.Attribute("Def") != null || (string?)pin.Attribute("K") == "Remanence")
            .Select(pin => (string?)pin.Attribute("K") == "Remanence" ?
                "Remanence=" + ((string?)pin.Attribute("Inv") == "true" ? "true" : "false") :
                decimal.TryParse((string?)pin.Attribute("Def"), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out _) ?
                    $"{pin.Attribute("K")?.Value}={pin.Attribute("Def")?.Value}" : null)
            .OfType<string>()));
}
