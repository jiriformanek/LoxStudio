using System.Text.Json;
using System.Xml.Linq;
using LoxoneStudio.Core;

namespace LoxoneStudio.Loxone;

/// <summary>Recover existing page bindings only when native emission proves the wiring stays identical.</summary>
public static class WiringMatcher
{
    public static PageCall Match(NativeProject source, SubgraphProgram program, PageCall call)
    {
        if (source.Index.FormatVersion != "285" || source.Index.Problems.Count != 0)
            throw new InvalidDataException("A valid native project in format 285 is required.");
        if (call.Inputs.Count != 0 || call.Outputs.Count != 0)
            throw new InvalidDataException("Only empty bindings can be matched.");
        var pages = source.Index.Pages.Where(p => p.Title == call.Page).ToArray();
        if (pages.Length != 1) throw new InvalidDataException("Expected a single Config page.");
        string pageId = pages[0].Id;
        if (!program.Functions.TryGetValue(call.Function, out var definition))
            throw new InvalidDataException($"Unknown function '{call.Function}'.");
        if (definition.Inputs.Count == 0 && definition.Outputs.Count == 0)
            throw new InvalidDataException("This function has no ports to match.");

        // Parameters affect settings only. Stand-ins let an unfinished row be
        // matched before the user assigns its required parameter values.
        var probe = call with
        {
            Inputs = definition.Inputs.Keys.ToDictionary(k => k, _ => new Binding("Probe", "AQ")),
            Outputs = definition.Outputs.Keys.ToDictionary(k => k, _ => new Binding("Probe", "AI")),
            Args = new(call.Args)
        };
        foreach (var (key, p) in definition.Parameters)
            if (p.Default.ValueKind == JsonValueKind.Undefined && !probe.Args.ContainsKey(key))
                probe.Args.Add(key, p.Type == SignalKind.Boolean ?
                    JsonSerializer.SerializeToElement(false) : JsonSerializer.SerializeToElement(1));
        var graph = SubgraphCompiler.Preview(program with { Instances = [probe] }).Single();
        var types = graph.Blocks.ToDictionary(b => b.Path, b => b.NativeType);
        var objects = source.Index.Objects;
        var catalog = source.Hardware;

        // A signature narrows the search. It is never sufficient evidence by itself.
        static (string, string) Signature(string type, string key) =>
            (type, (type is "And" or "Or") && (key is "I1" or "I2") ? "I" : key);

        (string, string) Port(string path, bool input)
        {
            string marker = input ? ".in." : ".out.";
            int split = path.LastIndexOf(marker, StringComparison.Ordinal);
            if (split < 0 || !types.TryGetValue(path[..split], out var type))
                throw new InvalidDataException("Direct pass-through ports require manual binding.");
            return Signature(type, path[(split + marker.Length)..].Split('[')[0]);
        }

        Dictionary<string, Binding> Resolve(bool input)
        {
            var options = catalog.Choices(call.Page, input, null)
                .Where(o => o.Local && o.Unavailable == null && o.Binding.Id != null).ToArray();
            var bound = new Dictionary<string, Binding>();
            foreach (var key in (input ? definition.Inputs : definition.Outputs).Keys)
            {
                var wanted = graph.Wires.Where(w => input ? w.From == "root.in." + key : w.To == "root.out." + key)
                    .Select(w => Port(input ? w.To : w.From, input)).Order().ToArray();
                var candidates = new List<Binding>();
                foreach (var option in options)
                {
                    var binding = option.Binding;
                    var connector = catalog.Port(binding.Id!, binding.Pin);
                    if (connector == null || wanted.Length == 0) continue;
                    var actual = (input ? catalog.Consumers(connector.Id) : catalog.Drivers(connector.Id))
                        .Select(c => input ? c.Target : c.Source)
                        .Select(c => Signature(objects[c.ObjectId].Type, c.Key)).Order();
                    if (actual.SequenceEqual(wanted)) candidates.Add(binding);
                }
                if (candidates.Count != 1)
                    throw new InvalidDataException($"No unique wiring match for {key}.");
                bound.Add(key, candidates[0]);
            }
            return bound;
        }

        var resolved = call with { Inputs = Resolve(true), Outputs = Resolve(false) };
        var edits = new HardwareEdits(source);
        var emit = edits.Prepare(pageId, graph with { Instance = resolved });
        var copy = source.CopyPage(pageId);
        static IEnumerable<(string?, string?)> Drivers(XElement page) => page.Descendants("Co")
            .SelectMany(c => c.Elements("In").Select(i => ((string?)c.Attribute("U"), (string?)i.Attribute("Input"))));
        var previous = Drivers(copy).ToArray();
        int count = copy.Elements("C").Count();
        emit(copy);
        if (edits.Connectors.Count != 0 || copy.Elements("C").Count() != count ||
            !previous.SequenceEqual(Drivers(copy)))
            throw new InvalidDataException("The graph would change native wiring. Bind this page manually.");
        return resolved;
    }
}
