using System.Text.Json;
using LoxoneStudio.Loxone;

namespace LoxoneStudio.Tests;

public class HouseFeatureTests
{
    [Fact]
    public void SensorBindingsResolveReadingsAndMotionWithoutUsingTheFaultContact()
    {
        var source = NativeProject.Parse("""
            <ControlList Version="285"><C Type="Document" U="root">
              <C Type="TreeSensor" U="pir"><Co K="Q" U="movement"/><Co K="Qe" U="fault"/></C>
              <C Type="Lox1wireAsensor" U="thermometer"><Co K="AQ" U="value"/></C>
              <C Type="VirtualIn" U="virtual"/>
              <C Type="Page" U="page" Title="101">
                <C Type="InputRef" Ref="pir" U="presence">
                  <Co K="AI" U="ai"><In Input="movement"/></Co><Co K="I" U="i"><In Input="fault"/></Co>
                  <Co K="Q" U="error"/><Co K="AQ" U="motion"/>
                </C>
                <C Type="InputRef" Ref="thermometer" Analog="true" U="room">
                  <Co K="AI" U="temp"><In Input="value"/></Co><Co K="Q" U="alarm"/><Co K="AQ" U="reading"/>
                </C>
                <C Type="InputRef" Ref="virtual" U="remote"><Co K="Q" U="digital"/></C>
                <C Type="And" U="gate"><Co K="I1" U="event"/></C>
                <C Type="IRoomcontrol" U="heating"><Co K="Temp" U="measured"/></C>
              </C>
            </C></ControlList>
            """u8);
        var motion = new RoomItem(RoomAsset.Motion, "Hall") { Reference = "presence" };
        var temp = new RoomItem(RoomAsset.Temperature, "Air") { Reference = "room" };
        var room = new StudioPage("room/101", "Hall", new() { ["page"] = "101" }) { Items = [motion, temp] };
        var design = new PageDesign { Assets = new()
        {
            ["asset:motion"] = new(room.Id, motion.Id, motion.Kind),
            ["asset:temp"] = new(room.Id, temp.Id, temp.Kind)
        }};
        var program = new SubgraphProgram([], []) { Pages = new() { ["page"] = design }, StudioPages = [room] };
        NativeProject Build() => SubgraphCompiler.Compile(source, SubgraphProgram.Parse(program.ToJson())).Project;
        Assert.Equal(source.ToBytes(), Build().ToBytes());
        design.Feeds["event"] = new([], ["asset:motion.out.1"]);
        design.Feeds["measured"] = new([], ["asset:temp.out.1"]);
        var result = Build();
        Assert.Equal("motion", Assert.Single(result.Hardware.Drivers("event")).Source.Id);
        Assert.Equal("reading", Assert.Single(result.Hardware.Drivers("measured")).Source.Id);
        room.Items[0] = motion with { Reference = "remote" };
        Assert.Equal("digital", Assert.Single(Build().Hardware.Drivers("event")).Source.Id);
        room.Items[1] = temp with { Reference = null };
        Assert.Contains("Air", Assert.Throws<InvalidDataException>(() => Build()).Message);
    }

    private static NativeProject Source() => NativeProject.Parse("""
        <ControlList Version="285"><C Type="Document" U="root">
          <C Type="Memory" U="device"><Co K="AQ" U="origin"/></C>
          <C Type="Actor" U="relay"><Co K="I" U="r"><In Input="q"/></Co></C>
          <C Type="Page" U="first" Title="A">
            <C Type="InputRef" Ref="device" U="source"><Co K="AI" U="ai" Nc="1"><In Input="origin"/></Co><Co K="AQ" U="out"/></C>
            <C Type="OutputRef" Ref="relay" U="free"><Co K="AI" U="raw"/><Co K="AQ" U="q"/></C>
          </C>
          <C Type="Page" U="target" Title="B">
            <C Type="And" U="gate"><Co K="I1" U="in"/><Co K="Q" U="g"/></C>
            <C Type="PulseAt" Sec="79200" U="clock"><Co K="Time" U="duration" Def="1"/></C>
            <C Type="Radio" U="album" T1="One" T2="Two"><Co K="Max" U="max"/><Co K="Mode" U="mode"/></C>
          </C>
        </C></ControlList>
        """u8);

    private static SubgraphProgram Program(PageDesign design) => new([], [])
        { Pages = new() { ["target"] = design }, HouseIo = new() { ["device"] = "Wind", ["relay"] = "Garden" } };

    [Fact]
    public void GlobalInputFansOutAndOutputMovesOnceKeepingDeviceConnections()
    {
        var source = Source();
        var design = new PageDesign { HousePlacements = new() { ["device"] = "source", ["relay"] = "free" } };
        string clone = NativeEmitter.StableId("target", "house/device", "AQ");
        design.Feeds["in"] = new([], [clone]);
        design.Feeds["raw"] = new([], ["g"]);
        var program = Program(design);
        var result = SubgraphCompiler.Compile(source, program).Project;
        Assert.Equal("first", source.Index.Objects["free"].ParentId);
        Assert.Equal("target", result.Index.Objects["free"].ParentId);
        Assert.Equal(2, result.Index.Connections.Count(c => c.Source.ObjectId == "device"));
        Assert.Single(result.Index.Connections, c => c.Target.ObjectId == "relay");
        Assert.Contains(result.Index.Connections, c => c.Source.ObjectId == "gate" && c.Target.ObjectId == "free");
        Assert.Contains(result.Index.Connections, c => c.Source.ObjectId == result.Index.Connectors[clone].ObjectId && c.Target.ObjectId == "gate");
        Assert.Equal(result.ToBytes(), SubgraphCompiler.Compile(source, program with { HouseIo = null }).Project.ToBytes());
        var secondWriter = new SubgraphProgram([], [])
            { Pages = new() { ["first"] = new() { HousePlacements = new() { ["relay"] = "free" } } } };
        Assert.Throws<InvalidDataException>(() => HouseReference.Materialize(result, secondWriter));
    }

    [Fact]
    public void NativeSettingsRoundTripAndCannotOverwriteOtherAttributes()
    {
        var source = Source();
        var design = new PageDesign
        {
            BlockProperties = new() { ["clock"] = new() { ["Sec"] = "7:05:01" }, ["album"] = new() { ["T1"] = "Jazz & blues" } },
            Defaults = new() { ["duration"] = "0.5", ["mode"] = "1", ["max"] = "6" }
        };
        NativeProject Build() => SubgraphCompiler.Compile(source, Program(design)).Project;
        var result = Build();
        var elements = result.CopyPage("target").Elements("C").ToDictionary(n => (string)n.Attribute("U")!);
        Assert.Equal("25501", (string?)elements["clock"].Attribute("Sec"));
        Assert.Equal("Jazz & blues", (string?)elements["album"].Attribute("T1"));
        Assert.Equal("Two", (string?)elements["album"].Attribute("T2"));
        Assert.Equal("0.5", result.Index.Connectors["duration"].DefaultValue);
        Assert.Equal("6", result.Index.Connectors["max"].DefaultValue);
        Assert.Equal("1", result.Index.Connectors["mode"].DefaultValue);
        design.BlockProperties["clock"]["Sec"] = "24:01";
        Assert.Throws<InvalidDataException>(() => Build());
        design.BlockProperties["clock"] = new() { ["U"] = "changed" };
        Assert.Throws<InvalidDataException>(() => Build());
    }

    [Fact]
    public void LightingTimeoutIsOptionalSharedAndCancelledByBothOff()
    {
        var call = new PageCall("205", "Room Lighting", [], []);
        var program = SubgraphTests.Example("room-lighting") with { Instances = [call] };
        Assert.Single(SubgraphCompiler.Preview(program, true).Single().Blocks);
        call.Args["autoOff"] = JsonSerializer.SerializeToElement(true);
        call.Args["autoOffAfter"] = JsonSerializer.SerializeToElement(10);
        var sim = new GraphSimulation(program);
        void Light(int n, int value) => sim.Apply((0, "root.controller.out.AQ" + n, value));
        decimal Reset() => sim.Read(0, "root.controller.in.Reset");
        Light(1, 1);
        sim.Advance(4);
        Light(1, 0);
        sim.Advance(6);
        Assert.Equal(0m, Reset());
        Light(2, 1);
        sim.Advance(6);
        Light(1, 1);
        Light(2, 0);
        sim.Advance(3);
        Assert.Equal(0m, Reset());
        sim.Advance(1);
        Assert.Equal(1m, Reset());
        sim.Advance(0.1m);
        Assert.Equal(0m, Reset());
    }

    [Fact]
    public void LightingInactivityTimerRestartsAfterMotionAndHonoursPresence()
    {
        var call = new PageCall("205", "Room Lighting", new() { ["motion"] = new("DigitalIn", "Q") }, []);
        var program = SubgraphTests.Example("room-lighting") with { Instances = [call] };
        call.Args["autoOff"] = JsonSerializer.SerializeToElement(true);
        call.Args["autoOffAfter"] = JsonSerializer.SerializeToElement(10);
        var sim = new GraphSimulation(program);
        void Set(string pin, int value) => sim.Apply((0, pin, value));
        decimal Reset() => sim.Read(0, "root.controller.in.Reset");
        Set("root.in.motion", 1);
        Set("root.controller.out.AQ1", 1);
        sim.Advance(20);
        Assert.Equal(0m, Reset());
        Set("root.in.motion", 0);
        sim.Advance(7);
        Set("root.in.motion", 1);
        sim.Advance(12);
        Assert.Equal(0m, Reset());
        Set("root.in.motion", 0);
        sim.Advance(9);
        Set("root.controller.out.AQ2", 1);
        Assert.Equal(0m, Reset());
        sim.Advance(1);
        Assert.Equal(1m, Reset());
        sim.Advance(0.1m);
        Assert.Equal(0m, Reset());
        Set("root.controller.out.AQ1", 0);
        Set("root.controller.out.AQ2", 0);
        sim.Advance(20);
        Assert.Equal(0m, Reset());
        var withoutMotion = program with { Instances = [call with { Inputs = [] }] };
        var graph = SubgraphCompiler.Preview(withoutMotion, true).Single();
        Assert.DoesNotContain(graph.Blocks, b => b.Path.EndsWith(".absence") || b.Path.EndsWith(".idle"));
        Assert.Contains("motion", graph.InactiveInputs);
    }

    [Fact]
    public void LightingMotionActivationIsOptionalAndSharesThePresenceInput()
    {
        var call = new PageCall("205", "Room Lighting", new() { ["motion"] = new("DigitalIn", "Q") }, []);
        var program = SubgraphTests.Example("room-lighting") with { Instances = [call] };
        PageGraph Preview() => SubgraphCompiler.Preview(program, true).Single();
        var off = Preview();
        Assert.DoesNotContain(off.Wires, wire => wire.To == "root.controller.in.Move");
        Assert.Contains("motion", off.InactiveInputs);
        call.Args["motionOn"] = JsonSerializer.SerializeToElement(true);
        var on = Preview();
        Assert.Contains(on.Wires, wire => wire.From == "root.in.motion" && wire.To == "root.controller.in.Move");
        Assert.Single(on.Blocks); // The compile-time route adds no native helper.
        Assert.DoesNotContain("motion", on.InactiveInputs);
        call.Args["autoOff"] = JsonSerializer.SerializeToElement(true);
        var both = Preview();
        Assert.Contains(both.Wires, wire => wire.From == "root.in.motion" && wire.To == "root.controller.in.Move");
        Assert.Contains(both.Wires, wire => wire.From == "root.in.motion" && wire.To == "root.timer.absence.in.I");
        Assert.Contains(both.Wires, wire => wire.To == "root.controller.in.Reset");
        call.Args["motionOn"] = JsonSerializer.SerializeToElement(false);
        Assert.DoesNotContain(Preview().Wires, wire => wire.To == "root.controller.in.Move");
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(4, 5)]
    [InlineData(8, 20)]
    public void LightingCircuitAndButtonCountsSpecializeEveryCall(int buttons, int lights)
    {
        var call = new PageCall("205", "Room Lighting", [], []);
        var program = SubgraphTests.Example("room-lighting") with { Instances = [call] };
        call.Args["buttonCount"] = JsonSerializer.SerializeToElement(buttons);
        call.Args["lightCount"] = JsonSerializer.SerializeToElement(lights);
        call.Args["autoOff"] = JsonSerializer.SerializeToElement(true);
        call.Args["autoOffAfter"] = JsonSerializer.SerializeToElement(10);
        var graph = SubgraphCompiler.Preview(program, true).Single();
        Assert.Equal(8 - buttons, graph.InactiveInputs.Count(p => p == "second" || p.StartsWith("contact")));
        Assert.Equal(20 - lights, graph.InactiveOutputs.Count);
        Assert.Equal(lights - 1, graph.Blocks.Count(b => b.NativeType == "Or"));
        Assert.Equal(buttons, graph.Wires.Count(w => w.To.StartsWith("root.controller.in.I")));
        var simulation = new GraphSimulation(program);
        simulation.Apply((0, "root.controller.out.AQ" + lights, 1));
        simulation.Advance(10);
        Assert.Equal(1m, simulation.Read(0, "root.controller.in.Reset"));
    }
}
