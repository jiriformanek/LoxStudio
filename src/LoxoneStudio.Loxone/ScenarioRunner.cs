using System.Text.Json;
using System.Globalization;

namespace LoxoneStudio.Loxone;

public sealed record TestScenario(string Function, IReadOnlyList<TestStep> Steps)
{
    public Dictionary<string, JsonElement> Args { get; init; } = [];
    public string? Instance { get; init; }
    public decimal Tolerance { get; init; }
}

public sealed record TestStep(Dictionary<string, decimal>? Set = null, decimal Advance = 0,
    Dictionary<string, decimal>? Expect = null, bool? Restart = null);
public sealed record ScenarioResult(string Name, bool Passed, int Assertions, decimal Time, string Detail);

public static class ScenarioRunner
{
    public static ScenarioResult[] Run(SubgraphProgram program, CancellationToken token = default)
    {
        if (program.Scenarios == null) return [];
        var results = new List<ScenarioResult>();
        foreach (var (name, test) in program.Scenarios)
        {
            token.ThrowIfCancellationRequested();
            GraphSimulation? sim = null;
            int assertions = 0, index = 0;
            try
            {
                if (!program.Functions.TryGetValue(test.Function, out var graph))
                    throw new InvalidDataException("Unknown function " + test.Function);
                if (test.Tolerance < 0 || test.Steps.Count > 10_000)
                    throw new InvalidDataException("Use nonnegative tolerance and at most 10,000 steps.");
                int page = 0;
                var call = new PageCall("Test", test.Function, [], []) { Args = test.Args };
                if (test.Instance == null) sim = new(program with { Instances = [call] });
                else
                {
                    var calls = program.Instances.ToArray();
                    var matches = Enumerable.Range(0, calls.Length).Where(i => calls[i].Function == test.Function &&
                        calls[i].DisplayName == test.Instance).ToArray();
                    if (matches.Length != 1) throw new InvalidDataException("Expected a unique page instance.");
                    page = matches[0];
                    calls[page] = calls[page] with { Args = new(calls[page].Args) };
                    foreach (var (key, value) in test.Args) calls[page].Args[key] = value;
                    sim = new(program with { Instances = calls });
                }
                var observable = graph.Outputs.Keys.Select(k => "root.out." + k).ToHashSet();
                foreach (var block in sim.Pages[page].Blocks)
                    foreach (var pin in Primitive.Get(block.NativeType).Block.Outputs)
                        observable.Add(block.Path + ".out." + pin.Name);
                foreach (var step in test.Steps)
                {
                    token.ThrowIfCancellationRequested();
                    index++;
                    if (step.Restart is bool retain) sim.Restart(retain);
                    if (step.Set != null) sim.Apply(step.Set.Select(kv => (page,
                        kv.Key.StartsWith("root.", StringComparison.Ordinal) ? kv.Key : "root.in." + kv.Key, kv.Value)).ToArray());
                    sim.Advance(step.Advance, token);
                    if (step.Expect == null) continue;
                    foreach (var (key, value) in step.Expect)
                    {
                        var pin = key.StartsWith("root.", StringComparison.Ordinal) ? key : "root.out." + key;
                        if (!observable.Contains(pin)) throw new InvalidDataException($"Unknown output {key}.");
                        assertions++;
                        var actual = sim.Read(page, pin);
                        if (Math.Abs(actual - value) > test.Tolerance)
                            throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture,
                                $"{key} expected {value}, observed {actual}."));
                    }
                }
                if (assertions == 0) throw new InvalidDataException("Include at least one expectation.");
                results.Add(new(name, true, assertions, sim.Time, $"{index} steps completed"));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                results.Add(new(name, false, assertions, sim?.Time ?? 0, $"Step {index} — {ex.Message}"));
            }
        }
        return results.ToArray();
    }
}
