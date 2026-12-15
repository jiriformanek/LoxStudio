using LoxoneStudio.Core;

namespace LoxoneStudio.Tests;

public class ExpansionTests
{
    private static readonly Scalar Bit = new(SignalKind.Boolean);
    private static readonly Scalar Number = new(SignalKind.Number);
    private static readonly Structure Sensors = new("Sensors", [new("button", Bit), new("motion", Bit)]);

    private static StudioProgram Rooms(int count)
    {
        var either = new NativeBlock("Or", [new("I1", Bit), new("I2", Bit)], [new("Q", Bit)]);
        var room = new Function("AnyActivity", [new("sensors", Sensors)], [new("active", Bit)],
            [new("combine", either)],
            [
                new("in.sensors.button", "combine.in.I1"),
                new("in.sensors.motion", "combine.in.I2"),
                new("combine.out.Q", "out.active")
            ],
            [new("previous", Bit, Scope.Instance, Remanent: true), new("scratch", Number, Scope.Local)]);

        var house = new Function("House",
            [new("rooms", new FixedArray(Sensors, count))],
            [new("activity", new FixedArray(Bit, count))],
            [new("room", room, count)],
            [
                new("in.rooms[]", "room[].in.sensors", count),
                new("room[].out.active", "out.activity[]", count)
            ], []);
        return new(house, [new("nightMode", Bit, Scope.Global)]);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(1000)]
    public void ExpandsOneDefinitionAcrossRoomsWithIndependentState(int count)
    {
        var result = Expansion.Expand(Rooms(count));
        Assert.Equal(count, result.Blocks.Count);
        Assert.Equal(count * 3, result.Wires.Count);
        Assert.Equal(count * 2 + 1, result.Storage.Count);
        Assert.Equal(count, result.Storage.Count(s => s.Remanent));
        Assert.Single(result.Storage, s => s.Scope == Scope.Global && !s.Remanent);
        Assert.Equal(result.Storage.Count, result.Storage.Select(s => s.Path).Distinct().Count());
        int i = count - 1;
        Assert.Contains(new Block($"root.room[{i}].combine", "Or"), result.Blocks);
        Assert.Contains(new Wire($"root.in.rooms[{i}].motion", $"root.room[{i}].combine.in.I2"), result.Wires);
        Assert.Contains(new Wire($"root.room[{i}].combine.out.Q", $"root.out.activity[{i}]"), result.Wires);
        Assert.Contains(new Storage($"root.room[{i}].previous", SignalKind.Boolean, Scope.Instance, true), result.Storage);
    }

    [Fact]
    public void WholeArrayWireFlattensNestedFields()
    {
        var shape = new FixedArray(Sensors, 2);
        var root = new Function("Mirror", [new("a", shape)], [new("b", shape)], [], [new("in.a", "out.b")], []);
        var result = Expansion.Expand(new(root, []));
        Assert.Equal(4, result.Wires.Count);
        Assert.Contains(new Wire("root.in.a[1].button", "root.out.b[1].button"), result.Wires);
    }

    [Fact]
    public void ExecutionAndDataPinsCannotBeInterchanged()
    {
        var root = new Function("Trigger", [new("run", new Scalar(SignalKind.Execution))],
            [new("level", Bit)], [], [new("in.run", "out.level")], []);
        Assert.Throws<InvalidDataException>(() => Expansion.Expand(new(root, [])));
    }

    [Fact]
    public void RejectsMismatchedStructuresEvenWhenLeafCountsAgree()
    {
        var other = new Structure("Other", [new("button", Bit), new("lux", Number)]);
        var root = new Function("Bad", [new("a", Sensors)], [new("b", other)], [], [new("in.a", "out.b")], []);
        Assert.Throws<InvalidDataException>(() => Expansion.Expand(new(root, [])));
    }

    [Fact]
    public void RejectsDisconnectedOrMultiplyDrivenFunctionInputs()
    {
        var (root, globals) = Rooms(2);
        Assert.Throws<InvalidDataException>(() => Expansion.Expand(new(root with { Wires = [root.Wires[1]] }, globals)));
        Assert.Throws<InvalidDataException>(() => Expansion.Expand(new(root with { Wires = [..root.Wires, root.Wires[0]] }, globals)));
    }

    [Fact]
    public void ProtectsAgainstRecursionAndOversizedExpansion()
    {
        var children = new List<Instance>();
        var cycle = new Function("Cycle", [], [], children, [], []);
        children.Add(new("self", cycle));
        Assert.Throws<InvalidDataException>(() => Expansion.Expand(new(cycle, [])));
        Assert.Throws<InvalidDataException>(() => Expansion.Expand(Rooms(100), maxItems: 40));
    }

    [Fact]
    public void RejectsRemanentCallLocalStorageAndMisplacedGlobals()
    {
        var (root, globals) = Rooms(1);
        var local = new Variable("temp", Bit, Scope.Local, Remanent: true);
        Assert.Throws<InvalidDataException>(() => Expansion.Expand(new(root with { Variables = [local] }, [])));
        Assert.Throws<InvalidDataException>(() => Expansion.Expand(new(root with { Variables = globals }, [])));
    }
}
