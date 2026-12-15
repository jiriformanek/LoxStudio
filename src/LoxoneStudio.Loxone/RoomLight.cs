using LoxoneStudio.Core;

namespace LoxoneStudio.Loxone;

public sealed record InputBinding(string Source, string Pin);
public sealed record LightingRoom(string Page, InputBinding Button, InputBinding Motion,
    decimal StartDelaySeconds, decimal TimeoutSeconds);
public sealed record LightingPlan(decimal MotionPulseSeconds, decimal TimerPulseSeconds,
    IReadOnlyList<LightingRoom> Rooms);

/// <summary>One function, independent of page names, native IDs and physical device types.</summary>
public static class RoomLight
{
    private static readonly Scalar Signal = new(SignalKind.Boolean);
    private static Field Pin(string name) => new(name, Signal);

    public static Function Definition() => new("RoomLight", [Pin("button"), Pin("motion")], [Pin("lamp")],
        [
            new("controller", new NativeBlock("LightController2", [Pin("I1"), Pin("Reset")], [Pin("AQ1")])),
            new("pulse", new NativeBlock("Monoflop", [Pin("InputTrigger")], [Pin("Q")])),
            new("active", new NativeBlock("And", [Pin("I1"), Pin("I2")], [Pin("Q")])),
            // Each slot has a single driver in Studio. The backend lowers both
            // to separate In records on the same native InputTrigger connector.
            new("start", new NativeBlock("OnPulseDelay",
                [new Field("InputTrigger", new FixedArray(Signal, 2))], [Pin("Q")])),
            new("timeout", new NativeBlock("OnPulseDelay", [Pin("InputTrigger"), Pin("Reset")], [Pin("Q")]))
        ],
        [
            new("in.button", "controller.in.I1"),
            new("in.motion", "pulse.in.InputTrigger"),
            new("pulse.out.Q", "active.in.I1"),
            new("controller.out.AQ1", "active.in.I2"),
            new("in.button", "start.in.InputTrigger[0]"),
            new("active.out.Q", "start.in.InputTrigger[1]"),
            new("start.out.Q", "timeout.in.InputTrigger"),
            new("active.out.Q", "timeout.in.Reset"),
            new("timeout.out.Q", "controller.in.Reset"),
            new("controller.out.AQ1", "out.lamp")
        ], []);

    public static ExpandedGraph Expand(int count)
    {
        var signals = new FixedArray(Signal, count);
        var root = new Function("Lighting", [new("button", signals), new("motion", signals)],
            [new("lamp", signals)], [new("room", Definition(), count)],
            [
                new("in.button[]", "room[].in.button", count),
                new("in.motion[]", "room[].in.motion", count),
                new("room[].out.lamp", "out.lamp[]", count)
            ], []);
        return Expansion.Expand(new(root, []));
    }
}
