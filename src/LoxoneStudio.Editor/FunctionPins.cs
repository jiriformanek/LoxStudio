using LoxoneStudio.Core;
using LoxoneStudio.Loxone;

namespace LoxoneStudio.Editor;

// Structured pins are also present on nested function calls. Only exact,
// complete connections can be drawn as one line. An individual wire always
// exposes the fields it touches at both ends.
internal sealed class FunctionPins
{
    internal sealed record PinGroup(string Prefix, ReferencePort Port, bool Source)
    {
        internal string Path => Prefix + Port.Key;
        internal string[] Members => Port.Fields.Select(k => Prefix + k).ToArray();
        internal bool MappingArray { get; init; }
    }
    internal readonly Dictionary<string, PinGroup> Groups = [];
    internal readonly HashSet<string> Expanded = [];
    internal readonly Dictionary<string, string> Fields = [];
    internal readonly List<Wire> Wires;
    internal DirectLightingMapping? Direct { get; }
    internal bool DirectCollapsed { get; }

    internal FunctionPins(BlueprintDocument doc)
    {
        var graph = doc.Graph;
        Direct = DirectLightingMapping.Find(doc.Program, graph);
        DirectCollapsed = Direct != null && graph.SplitPins?.Contains(Direct.Port) != true;
        var mapping = MappingExpansion.Find(graph, false);
        bool mapped = mapping != null;
        Wires = [.. graph.Wires, .. doc.WindowReceivers.Where(key => graph.Nodes[key].WindowInput != false)
            .Select(key => new Wire(RoomAsset.Input, key + "." + RoomAsset.Input))];
        PinGroup? Group(string prefix, ReferencePort port, bool source, bool mappingArray = false)
        {
            if (port.Type == "Window") return null;
            var group = new PinGroup(prefix, port, source) { MappingArray = mappingArray };
            if (mappingArray && (Groups.ContainsKey(group.Path) || group.Members.Any(Fields.ContainsKey))) return null;
            Groups.Add(group.Path, group);
            foreach (var key in group.Members) Fields.Add(key, group.Path);
            if (graph.SplitPins?.Contains(group.Path) == true) Expanded.Add(group.Path);
            return group;
        }
        void Interface(string prefix, Subgraph function)
        {
            foreach (var port in ReferencePort.List(function, true)) Group(prefix + "in.", port, prefix == "");
            foreach (var port in ReferencePort.List(function, false)) Group(prefix + "out.", port, prefix != "");
        }
        Interface("", graph);
        foreach (var (key, node) in graph.Nodes)
        {
            if (node.Call != null && doc.Program.Functions.TryGetValue(node.Call, out var nested))
                Interface(key + ".", nested);
            if (node.Native == "AutoJalousie" && ReferencePort.List(graph, false).Any(p => p.Type == "Shade"))
                Group(key + ".out.", new("Shade", "Shade", ["OutputUp", "OutputDown"]), true);
            if (!mapped && ReferencePort.ControllerButton(node.Native) is { } button && ReferencePort.List(graph, true).Any(p => p.Type == "Button"))
                Group(key + ".in.", button, false);
            foreach (var type in ReferencePort.List(graph, false).Select(p => p.Type).Distinct())
            {
                if (type == "Audio" && node.Native == "MusicPlayer")
                    Group(key + ".out.", new(type, type, ["OutAudio"]), true);
                if (type == "Heating" && node.Native == "IRoomcontrol")
                    Group(key + ".out.", new(type, type, ["Q"]), true);
                if (!mapped && type == "Light" && node.Native == "LightController2")
                    for (int n = 1; n <= 20; n++)
                        Group(key + ".out.", new("Light" + n, type, ["AQ" + n]), true);
            }
        }
        // These arrays are presentation groups of the real scalar wires.
            // Discover a matching array only when every slot has a corresponding
            // wire in the same order on the other node.
            static string Prefix(string path, bool source)
            {
                string direction = source ? ".out." : ".in.";
                int split = path.LastIndexOf(direction, StringComparison.Ordinal);
                return split < 0 ? path[..(path.IndexOf('.') + 1)] : path[..(split + direction.Length)];
            }
            var bySource = graph.Wires.ToLookup(w => w.From, w => w.To);
            var byTarget = graph.Wires.ToLookup(w => w.To, w => w.From);
            PinGroup? ArrayAt(string prefix, string name, string type, string[] fields, bool source) =>
                fields.Length < 2 ? null : Group(prefix, new(name, type, fields), source, true);
            IEnumerable<(string Prefix, string[] Fields)> Matching(PinGroup origin)
            {
                var links = origin.Source ? bySource : byTarget;
                var peers = links[origin.Members[0]].Select(p => Prefix(p, !origin.Source)).Distinct();
                foreach (string prefix in peers)
                {
                    var fields = origin.Members.Select(member => links[member]
                        .Where(p => Prefix(p, !origin.Source) == prefix).ToArray()).ToArray();
                    if (fields.Any(f => f.Length != 1) || fields.Select(f => f[0]).Distinct().Count() != fields.Length) continue;
                    yield return (prefix, fields.Select(f => f[0][prefix.Length..]).ToArray());
                }
            }
            void MatchConsumers(PinGroup producer)
            {
                foreach (var match in Matching(producer))
                    ArrayAt(match.Prefix, producer.Port.Name, producer.Port.Type, match.Fields, false);
            }
        if (mapping is { } map)
        {
            foreach (var (action, sources) in map.Expansion.Sources)
            {
                string name = $"{action}[]";
                var source = ArrayAt(map.Key + ".out.", name, "Mapping sources · " + action, sources, true);
                if (source != null) MatchConsumers(source);
            }
            var targets = map.Expansion.Targets;
            var receiver = ArrayAt(map.Key + ".in.", "Targets[]", "Mapping targets", targets, false);
            if (receiver != null)
                foreach (var match in Matching(receiver))
                {
                    var producer = ArrayAt(match.Prefix, receiver.Port.Name, receiver.Port.Type, match.Fields, true);
                    if (producer != null) MatchConsumers(producer);
                }
        }
        foreach (var (key, node) in graph.Nodes.Where(p => p.Value.Native == ArrayReduction.NativeType))
        {
            var pins = ArrayReduction.Pins(node);
            var reduction = ArrayAt(key + ".in.", "Signals[]", "Boolean array", pins, false);
            if (reduction == null) continue;
            foreach (var match in Matching(reduction))
            {
                var producer = ArrayAt(match.Prefix, reduction.Port.Name, reduction.Port.Type, match.Fields, true);
                if (producer != null) MatchConsumers(producer);
            }
        }
        var edges = Wires.ToHashSet();
        var counts = Wires.SelectMany(w => new[] { w.From, w.To }).ToLookup(p => p);
        foreach (var from in Groups.Values.Where(p => p.Source && !Expanded.Contains(p.Path)))
        {
            var fields = from.Members;
            if (!from.MappingArray && counts[fields[0]].Count() != 1) continue;
            foreach (var target in Wires.Where(w => w.From == fields[0]).Select(w => Fields.GetValueOrDefault(w.To)).OfType<string>().Distinct().ToArray())
            {
                if (Expanded.Contains(target)) continue;
                var to = Groups[target];
                if (from.Port.Type != to.Port.Type && !(from.MappingArray && to.MappingArray) || from.Members.Length != to.Members.Length) continue;
                var raw = fields.Zip(to.Members, (a, b) => new Wire(a, b)).ToArray();
                if (raw.Any(w => !edges.Contains(w) || !from.MappingArray && counts[w.From].Count() != 1 || counts[w.To].Count() != 1 ||
                    graph.Connectors?.Any(c => c.To == w.To) == true)) continue;
                foreach (var wire in raw) Wires.Remove(wire);
                Wires.Add(new(from.Path, to.Path));
            }
        }
        foreach (var wire in Wires)
        {
            if (Fields.TryGetValue(wire.From, out var a)) Expanded.Add(a);
            if (Fields.TryGetValue(wire.To, out var b)) Expanded.Add(b);
        }
        if (DirectCollapsed && Direct is { } direct)
        {
            Wires.RemoveAll(w => w.From.StartsWith(direct.Expand + ".", StringComparison.Ordinal) ||
                w.To.StartsWith(direct.Expand + ".", StringComparison.Ordinal));
            Wires.Add(new(MappingExpansion.Input, direct.Port));
        }
    }

    internal IEnumerable<string> Visible(string prefix, IEnumerable<string> fields)
    {
        var seen = new HashSet<string>();
        foreach (var field in fields)
        {
            if (!Fields.TryGetValue(prefix + field, out var path)) { yield return field; continue; }
            if (!seen.Add(path)) continue;
            var port = Groups[path].Port;
            yield return port.Key;
            if (Expanded.Contains(path))
                foreach (var member in port.Fields) yield return member;
        }
    }
}
