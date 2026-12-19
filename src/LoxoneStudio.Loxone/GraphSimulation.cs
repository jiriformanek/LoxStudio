using LoxoneStudio.Core;

namespace LoxoneStudio.Loxone;

public sealed record SimulationPin(int Instance, string Path, SignalKind Type, bool Mock = false);

// Logical time only. No project, device transports, system clock or background threads.
public sealed class GraphSimulation
{
    private sealed class State
    {
        internal decimal Value;
        internal bool Last, PreviousOff;
        internal decimal? Start, End;
        internal int Count;
    }

    private readonly Dictionary<(int Page, string Pin), decimal> values = [];
    private readonly Dictionary<(int Page, string Pin), (int Page, string Pin)> drivers = [];
    private readonly List<(int Page, NativeNode Node, State Memory)> blocks = [];
    private readonly Dictionary<(int, string), SimulationPin> inputs = [];
    public IEnumerable<SimulationPin> Inputs => inputs.Values;
    public IReadOnlyList<PageGraph> Pages { get; }
    public decimal Time { get; private set; }

    public GraphSimulation(SubgraphProgram program)
    {
        Pages = SubgraphCompiler.Preview(program, true);
        var ids = Pages.Select((g, i) => (g.Instance, i)).ToDictionary(x => x.Instance, x => x.i);
        for (int i = 0; i < Pages.Count; i++)
        {
            var graph = Pages[i];
            foreach (var (key, type) in program.Functions[graph.Instance.Function].Inputs)
                inputs.Add((i, "root.in." + key), new(i, "root.in." + key, type));
            foreach (var (key, binding) in graph.PublishedInputs)
                inputs.TryAdd((i, "root.in." + key), new(i, "root.in." + key, binding.Type, true));
            foreach (var wire in graph.Wires)
                drivers.Add((i, wire.To), graph.External.TryGetValue(wire.From, out var source)
                    ? (ids[source.Writer], source.Path + ".out." + source.Pin) : (i, wire.From));
            foreach (var node in graph.Blocks)
            {
                if (Primitive.Get(node.NativeType).PreserveUnused ||
                    node.NativeType is "LightController2" or "CentralShade" or "AutoJalousie")
                {
                    foreach (var pin in Primitive.Get(node.NativeType).Block.Outputs)
                    {
                        string path = node.Path + ".out." + pin.Name;
                        var kind = node.DigitalTimer && pin.Name == "AQ" ? SignalKind.Boolean : ((Scalar)pin.Type).Kind;
                        inputs.Add((i, path), new(i, path, kind, true));
                    }
                }
                else blocks.Add((i, node, new()));
            }
        }
        Settle();
    }

    public decimal Read(int page, string path) =>
        values.GetValueOrDefault(drivers.GetValueOrDefault((page, path), (page, path)));

    public void Apply(params (int Page, string Pin, decimal Value)[] edits)
    {
        foreach (var (page, pin, value) in edits)
            if (!inputs.TryGetValue((page, pin), out var slot) ||
                slot.Type != SignalKind.Number && value is not (0 or 1))
                throw new InvalidDataException($"Invalid simulated input {pin}. Use 0 or 1 for digital pins.");
        foreach (var (page, pin, value) in edits) values[(page, pin)] = value;
        Settle();
    }

    public void Advance(decimal seconds, CancellationToken token = default)
    {
        if (seconds < 0) throw new InvalidDataException("Time cannot run backwards.");
        decimal finish = Time + seconds;
        int budget = 100_000;
        while (Time < finish)
        {
            token.ThrowIfCancellationRequested();
            if (--budget < 0) throw new InvalidDataException("Too many transitions. Choose a smaller time step.");
            decimal next = finish;
            foreach (var (_, _, state) in blocks)
            {
                if (state.Start is decimal s && s > Time) next = Math.Min(next, s);
                if (state.End is decimal e && e > Time) next = Math.Min(next, e);
            }
            Time = next;
            Settle();
        }
    }

    public void Restart(bool retain)
    {
        Time = 0;
        values.Clear();
        for (int i = 0; i < blocks.Count; i++)
        {
            var (page, node, state) = blocks[i];
            bool keep = retain && node.Settings.TryGetValue("Remanence", out var r) && r.GetBoolean();
            blocks[i] = (page, node, new() { Value = keep ? state.Value : 0 });
        }
        Settle();
    }

    private void Settle()
    {
        int budget = 2 * blocks.Count + 8;
        while (--budget > 0)
        {
            bool changed = false;
            // Resolve combinational paths fully before sampling any edges. Commit
            // stateful outputs together so JSON node order does not affect a tick.
            var pending = new Dictionary<(int, string), decimal>();
            foreach (bool sequential in new[] { false, true })
            {
                do
                {
                    changed = false;
                    foreach (var (page, node, m) in blocks)
                    {
                        var type = node.NativeType;
                        bool simple = Primitive.Arithmetic(type) || type is "And" or "Or" or "Not" or "Memory" or "AnalogScaler";
                        if (simple == sequential) continue;
                        decimal Setting(string key) => node.Settings.TryGetValue(key, out var v) ? v.GetDecimal() : 0;
                        decimal In(string pin) => drivers.TryGetValue((page, node.Path + ".in." + pin), out var from)
                            ? values.GetValueOrDefault(from) : Setting(pin);
                        bool On(string pin) => In(pin) != 0;
                        void Out(string pin, decimal v)
                        {
                            var key = (page, node.Path + ".out." + pin);
                            if (values.GetValueOrDefault(key) == v) return;
                            if (sequential) pending[key] = v;
                            else values[key] = v;
                            changed = true;
                        }
                        void Bit(string pin, bool value) => Out(pin, value ? 1 : 0);
                        bool Rising(bool value)
                        {
                            bool edge = value && !m.Last;
                            m.Last = value;
                            return edge;
                        }
                        if (Primitive.Arithmetic(type))
                        {
                            var a = In("Input1");
                            var b = In("Input2");
                            switch (type)
                            {
                                case "Add": Out("AQ", a + b); break;
                                case "Sub": Out("AQ", a - b); break;
                                case "Mult": Out("AQ", a * b); break;
                                case "Greater": Bit("Q", a > b); break;
                                case "GreaterEqual": Bit("Q", a >= b); break;
                                case "Less": Bit("Q", a < b); break;
                                case "LessEqual": Bit("Q", a <= b); break;
                                case "Equal": Bit("Q", a == b); break;
                            }
                            continue;
                        }
                        switch (type)
                        {
                            case "And": Bit("Q", On("I1") && On("I2")); break;
                            case "Or": Bit("Q", On("I1") || On("I2")); break;
                            case "Not": Bit("Q", !On("I")); break;
                            case "Memory": Bit("Q", On("Input")); break;
                            case "AnalogScaler":
                                Out("AQ", Setting("Dst1") + (In("Input") - Setting("Src1")) *
                                    (Setting("Dst2") - Setting("Dst1")) / (Setting("Src2") - Setting("Src1")));
                                break;
                            case "AnalogThresholdTrigger":
                                var previous = m.Value;
                                decimal turnOn = In("On"), turnOff = In("Off");
                                bool ascending = turnOn >= turnOff;
                                if (ascending ? In("Input") >= turnOn : In("Input") <= turnOn) m.Value = 1;
                                else if (ascending ? In("Input") <= turnOff : In("Input") >= turnOff) m.Value = 0;
                                if (previous != m.Value) m.End = Time + Setting("PulseTime");
                                Out("Q", m.Value);
                                Bit("RisingEdge", m.Value == 1 && Time < m.End);
                                Bit("FallingEdge", m.Value == 0 && Time < m.End);
                                break;
                            case "RSFlipFlop":
                                bool toggle = Rising(On("InputTrigger"));
                                if (On("InputR")) m.Value = 0;
                                else if (On("InputS")) m.Value = 1;
                                else if (toggle) m.Value = 1 - m.Value;
                                Out("Q", m.Value);
                                break;
                            case "AMemory":
                                if (Rising(On("Trigger"))) m.Value = In("Input");
                                if (On("Reset")) m.Value = 0;
                                Out("AQ", m.Value);
                                break;
                            case "PushButton2":
                                if (Rising(On("InputTriggerOn")) && !On("InputDisable")) m.Value = 1;
                                if (On("InputTriggerOff") && !m.PreviousOff && !On("InputDisable") || On("Reset")) m.Value = 0;
                                m.PreviousOff = On("InputTriggerOff");
                                Out("Q", m.Value);
                                break;
                            case "Monoflop":
                            case "OnPulseDelay":
                                if (Rising(type == "Monoflop" ? On("InputTrigger") :
                                    On("InputTrigger[0]") || On("InputTrigger[1]")))
                                {
                                    m.Start = Time + Setting("Delay");
                                    m.End = m.Start + In("Time");
                                }
                                if (On("Reset")) m.Start = m.End = null;
                                Bit("Q", Time >= m.Start && Time < m.End);
                                break;
                            case "LongClick":
                                // Simulate the short/held distinction used by the shade buttons.
                                // A short release emits Q1. Crossing Max emits one held
                                // pulse on Q2, without a second click on release.
                                bool pressed = On("InputTrigger");
                                bool released = m.Last && !pressed;
                                if (Rising(pressed))
                                {
                                    m.Count = 2;
                                    m.Start = Time + Setting("Max");
                                    m.End = m.Start + Setting("Time");
                                }
                                if (released && Time < m.Start)
                                {
                                    m.Count = 1;
                                    m.Start = Time;
                                    m.End = Time + Setting("Time");
                                }
                                if (On("Reset")) m.Start = m.End = null;
                                Bit("Q1", m.Count == 1 && Time >= m.Start && Time < m.End);
                                Bit("Q2", m.Count == 2 && Time >= m.Start && Time < m.End);
                                break;
                            case "MultiClick":
                                if (Rising(On("InputTrigger")))
                                {
                                    m.Count = m.Start > Time ? Math.Min(m.Count + 1, 4) : 1;
                                    m.Start = Time + Setting("Max");
                                    m.End = m.Start + Setting("Time");
                                }
                                if (On("Reset")) m.Start = m.End = null;
                                for (int index = 1; index <= 4; index++)
                                    Bit("Q" + index, m.Count == index && Time >= m.Start && Time < m.End);
                                break;
                            default: throw new InvalidDataException($"No simulation model for {type}.");
                        }
                    }
                    if (!sequential && changed && --budget <= 0) throw new InvalidDataException("Unstable combinational loop.");
                } while (!sequential && changed);
            }
            if (!changed) return;
            foreach (var (key, value) in pending) values[key] = value;
        }
        throw new InvalidDataException("Simulation did not settle. Check feedback and delays.");
    }
}
