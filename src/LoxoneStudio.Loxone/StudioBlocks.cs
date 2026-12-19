using System.Text.Json;
using LoxoneStudio.Core;

namespace LoxoneStudio.Loxone;

internal sealed partial record Primitive
{
    internal static bool IsVariable(string? type) => type is "Variable" or "ReadVariable" or "NumberVariable" or "ReadNumber";
    internal static bool IsChoice(string? type) => type is "IfElse" or "NumberIfElse" or "ExecIfElse" or "IfNumberEquals";
    internal static bool IsStudio(string? type) => IsVariable(type) || IsChoice(type) || type is MappingExpansion.NativeType or ArrayReduction.NativeType ||
        type is "Constant" or "NumberConstant" or "Reroute" or "NumberReroute" or "ExecReroute" or "Event" or "Branch" or "Sequence" or "Delay" or "Pulse" or "ToNumber";
    internal static bool Arithmetic(string type) => type is "Add" or "Sub" or "Mult" or
        "Greater" or "GreaterEqual" or "Less" or "LessEqual" or "Equal";

    private static IEnumerable<Primitive> Additional()
    {
        yield return new(new(MappingExpansion.NativeType, [], []), [], [], []);
        static Field Num(string name) => new(name, new Scalar(SignalKind.Number));
        static Field Exec(string name) => new(name, new Scalar(SignalKind.Execution));
        static Parameter Number(decimal value) => new(SignalKind.Number, JsonSerializer.SerializeToElement(value));
        static Parameter Seconds(decimal value) => new(SignalKind.Duration, JsonSerializer.SerializeToElement(value));
        yield return new(new(ArrayReduction.NativeType, [new("Values", new FixedArray(Bit, ArrayReduction.Maximum))], [Port("Q")]),
            [], [], new() { ["Capacity"] = Number(8), ["Count"] = Number(8) });

        foreach (var type in new[] { "Add", "Sub", "Mult", "Greater", "GreaterEqual", "Less", "LessEqual", "Equal" })
        {
            var output = type is "Add" or "Sub" or "Mult" ? Num("AQ") : Port("Q");
            yield return new(new(type, [Num("Input1"), Num("Input2")], [output]), ["Input1"],
                ["Input1", "Input2", output.Name], new() { ["Input2"] = Number(type == "Mult" ? 1 : 0) });
        }
        yield return new(new("AnalogScaler", [Num("Input")], [Num("AQ")]), ["Input"],
            ["Input", "Src1", "Dst1", "Src2", "Dst2", "AQ"],
            new() { ["Src1"] = Number(0), ["Dst1"] = Number(0), ["Src2"] = Number(1), ["Dst2"] = Number(1) });
        yield return new(new("AnalogThresholdTrigger", [Num("Input"), Num("On"), Num("Off")], [Port("Q"), Port("RisingEdge"), Port("FallingEdge")]),
            ["Input"], ["Input", "On", "Off", "Remanence", "PulseTime", "Q", "RisingEdge", "FallingEdge"],
            new() { ["On"] = Number(1), ["Off"] = Number(0), ["PulseTime"] = Seconds(.1m) });
        yield return new(new("AMemory", [Num("Input"), Port("Trigger"), Port("Reset")], [Num("AQ")]),
            ["Input", "Trigger"], ["Input", "Trigger", "Reset", "Remanence", "AQ"], []);

        // Studio instructions have typed interfaces but no native connector layout.
        foreach (var (type, kind) in new[] { ("IfElse", SignalKind.Boolean), ("NumberIfElse", SignalKind.Number),
                     ("ExecIfElse", SignalKind.Execution) })
        {
            var signal = new Scalar(kind);
            yield return new(new(type, [new("Then", signal), new("Else", signal)], [new("Value", signal)]),
                [], [], new() { ["Condition"] = new(SignalKind.Boolean, JsonSerializer.SerializeToElement(false)) });
        }
        yield return new(new("IfNumberEquals", [Port("Then"), Port("Else")], [Port("Value")]),
            [], [], new() { ["Selection"] = Number(0), ["Equals"] = Number(0) });
        yield return new(new("ToNumber", [Port("Value")], [Num("Value")]), ["Value"], [], []);
        yield return new(new("Variable", [Port("Set"), Port("Reset")], [Port("Value")]), [],
            ["Remanence"], []);
        yield return new(new("NumberVariable", [Num("Value"), Port("Write"), Port("Reset")], [Num("Value")]),
            ["Value", "Write"], ["Remanence"], []);
        yield return new(new("ReadVariable", [], [Port("Value")]), [], [], []);
        yield return new(new("ReadNumber", [], [Num("Value")]), [], [], []);
        yield return new(new("Event", [Port("Trigger")], [Exec("Then")]), ["Trigger"], [],
            new() { ["Time"] = Seconds(.1m) });
        yield return new(new("Branch", [Exec("Exec"), Port("Condition")], [Exec("True"), Exec("False")]),
            ["Exec", "Condition"], [], []);
        yield return new(new("Sequence", [Exec("Exec")], [Exec("First"), Exec("Second")]), ["Exec"], [],
            new() { ["Delay"] = Seconds(.2m), ["Time"] = Seconds(.1m) });
        yield return new(new("Delay", [Exec("Exec")], [Exec("Then")]), ["Exec"], [],
            new() { ["Delay"] = Seconds(1), ["Time"] = Seconds(.1m) });
        yield return new(new("Pulse", [Exec("Exec")], [Port("Q")]), ["Exec"], [],
            new() { ["Time"] = Seconds(.1m) });
    }
}
