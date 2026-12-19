using System.Text.Json;
using LoxoneStudio.Core;

namespace LoxoneStudio.Loxone;

internal static class StudioLowering
{
    private record Address(PageCall? Instance, string? Function, string Name);
    private static Address Key(PageCall call, NativeNode node) => new(
        node.Scope == Scope.Global ? null : call,
        node.Scope == Scope.Local ? node.LocalOwner : null,
        node.Variable ?? node.Path.Split('.')[^1]);

    public static PageGraph[] Lower(List<PageGraph> pages)
    {
        var writers = new Dictionary<Address, (PageCall Call, NativeNode Node)>();
        foreach (var graph in pages)
            foreach (var node in graph.Blocks.Where(b => b.NativeType is "Variable" or "NumberVariable"))
            {
                var key = Key(graph.Instance, node);
                if (!writers.TryAdd(key, (graph.Instance, node)))
                    throw new InvalidDataException($"Multiple writers for {node.Scope} variable {key.Name}.");
            }

        PageGraph Translate(PageGraph graph)
        {
            var blocks = new List<NativeNode>();
            var wires = new List<Wire>();
            var result = graph with { Blocks = blocks, Wires = wires };
            var driver = graph.Wires.ToDictionary(w => w.To, w => w.From);
            var aliases = new Dictionary<string, string>();
            foreach (var node in graph.Blocks)
            {
                string path = node.Path;
                string? Source(string input) => driver.GetValueOrDefault($"{path}.in.{input}");
                void Link(string? source, string pin)
                {
                    if (source != null) wires.Add(new(source, path + ".in." + pin));
                }
                void Output(string pin, string source) => aliases.Add(path + ".out." + pin, source);
                void Native(string type, Dictionary<string, JsonElement>? settings = null) =>
                    blocks.Add(new(path, type, node.Label, null, settings ?? node.Settings));

                switch (node.NativeType)
                {
                    case "DigitalDayTimer":
                        blocks.Add(node with { NativeType = "DayTimer", CreateConfigurable = true, DigitalTimer = true });
                        break;
                    case "AppSwitch":
                        blocks.Add(node with { NativeType = "PushButton", CreateConfigurable = true });
                        break;
                    case "AppPulse":
                        blocks.Add(node with { NativeType = "PButtonT", CreateConfigurable = true });
                        break;
                    case "Reroute":
                    case "NumberReroute":
                    case "ExecReroute":
                        Output("Value", Source("Value")!);
                        break;
                    case "Constant":
                    case "NumberConstant":
                        bool numeric = node.NativeType == "NumberConstant";
                        Native(numeric ? "Add" : "Greater", new()
                        {
                            ["Input1"] = numeric ? node.Settings["Value"] :
                                JsonSerializer.SerializeToElement(node.Settings["Value"].GetBoolean() ? 1 : 0),
                            ["Input2"] = JsonSerializer.SerializeToElement(0)
                        });
                        Output("Value", path + (numeric ? ".out.AQ" : ".out.Q"));
                        break;
                    case "ToNumber":
                        Native("Mult", new() { ["Input2"] = JsonSerializer.SerializeToElement(1) });
                        Link(Source("Value"), "Input1");
                        Output("Value", path + ".out.AQ");
                        break;
                    case "Variable":
                        Native("RSFlipFlop");
                        Link(Source("Set"), "InputS");
                        Link(Source("Reset"), "InputR");
                        Output("Value", path + ".out.Q");
                        break;
                    case "NumberVariable":
                        Native("AMemory");
                        Link(Source("Write"), "Trigger");
                        Link(Source("Value"), "Input");
                        Link(Source("Reset"), "Reset");
                        Output("Value", path + ".out.AQ");
                        break;
                    case "ReadNumber":
                    case "ReadVariable":
                        var key = Key(graph.Instance, node);
                        if (!writers.TryGetValue(key, out var writer))
                            throw new InvalidDataException($"No writer for {node.Scope} variable {key.Name} at {path}.");
                        bool number = node.NativeType == "ReadNumber";
                        if (number != (writer.Node.NativeType == "NumberVariable"))
                            throw new InvalidDataException($"Type mismatch reading variable {key.Name}.");
                        var pin = number ? "AQ" : "Q";
                        if (graph.Instance == writer.Call) Output("Value", writer.Node.Path + ".out." + pin);
                        else result.External.Add(path + ".out.Value", (writer.Call, writer.Node.Path, pin));
                        break;
                    case "Event":
                    case "Pulse":
                        Native("Monoflop");
                        Link(Source(node.NativeType == "Event" ? "Trigger" : "Exec"), "InputTrigger");
                        if (node.NativeType == "Event") Output("Then", path + ".out.Q");
                        break;
                    case "Sequence":
                    case "Delay":
                        Native("OnPulseDelay");
                        Link(Source("Exec"), "InputTrigger[0]");
                        if (node.NativeType == "Sequence") Output("First", Source("Exec")!);
                        Output(node.NativeType == "Sequence" ? "Second" : "Then", path + ".out.Q");
                        break;
                    case "Branch":
                        Native("And");
                        Link(Source("Exec"), "I1");
                        Link(Source("Condition"), "I2");
                        blocks.Add(new(path + ".invert", "Not", null, null, []));
                        blocks.Add(new(path + ".otherwise", "And", null, null, []));
                        wires.Add(new(Source("Condition")!, path + ".invert.in.I"));
                        wires.Add(new(Source("Exec")!, path + ".otherwise.in.I1"));
                        wires.Add(new(path + ".invert.out.Q", path + ".otherwise.in.I2"));
                        Output("True", path + ".out.Q");
                        Output("False", path + ".otherwise.out.Q");
                        break;
                    default:
                        blocks.Add(node);
                        break;
                }
            }

            var simple = graph.Blocks.Where(n => !Primitive.IsStudio(n.NativeType)).Select(n => n.Path).ToHashSet();
            wires.AddRange(graph.Wires.Where(w => w.To.StartsWith("root.out.", StringComparison.Ordinal) ||
                simple.Contains(w.To[..w.To.LastIndexOf(".in.", StringComparison.Ordinal)])));
            string? Resolve(string from)
            {
                int remaining = aliases.Count;
                while (from != null && aliases.TryGetValue(from, out var next))
                {
                    if (--remaining < 0) throw new InvalidDataException("Execution cycle without a delay.");
                    from = next;
                }
                return from;
            }
            for (int i = 0; i < wires.Count; i++) wires[i] = wires[i] with { From = Resolve(wires[i].From)! };
            return result with { SignalSources = graph.SignalSources.Select(p => (p.Key, Value: Resolve(p.Value)))
                .Where(p => p.Value != null).ToDictionary(p => p.Key, p => p.Value!) };
        }
        return pages.Select(Translate).ToArray();
    }
}
