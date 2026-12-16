using System.Text;
using System.Text.Json;
using LoxoneStudio.Core;
using LoxoneStudio.Editor;
using LoxoneStudio.Loxone;
using static LoxoneStudio.Tests.SubgraphTests;

namespace LoxoneStudio.Tests;

public class WorkspaceTests
{
    [Theory]
    [InlineData("floor")]
    [InlineData("lighting")]
    [InlineData("shading")]
    [InlineData("comfort")]
    public void TextAndVisualFormsRoundTrip(string file)
    {
        var program = Example(file);
        foreach (var function in program.Functions.Keys)
        {
            var code = BlueprintCode.Write(program, function);
            var edited = BlueprintCode.Read(program, function, code);
            Assert.Equal(code, BlueprintCode.Write(edited, function));
            Assert.Equal(program.Functions[function].Wires, edited.Functions[function].Wires);
            Assert.Equal(program.Functions[function].Layout, edited.Functions[function].Layout);
            Assert.Equal(program.ToJson(), edited.ToJson());
        }
    }

    [Fact]
    public void ScenariosCoverArrayFieldsAndReportFailures()
    {
        var p = Example("floor");
        var tests = ScenarioRunner.Run(p);
        Assert.Equal(9, tests.Sum(t => t.Assertions));
        Assert.All(tests, r => Assert.True(r.Passed, r.Detail));
        Assert.All(ScenarioRunner.Run(p with { Optimize = true }), r => Assert.True(r.Passed, r.Detail));
        var fn = p.Functions["Floor"];
        Assert.Equal("rooms[1].daylight", PortGroups.Display("rooms__1__daylight"));
        Assert.Equal(SignalKind.Number, fn.Inputs["rooms__1__daylight"]);
        Assert.Equal(4, fn.Inputs.Count);
        var code = BlueprintCode.Write(p, "OccupiedRoom").Replace("= 30", "= 5");
        var edited = BlueprintCode.Read(p, "OccupiedRoom", code);
        Assert.Contains(ScenarioRunner.Run(edited), r => !r.Passed && r.Detail.Contains("Step 2"));
        p.Scenarios!["Bad pin"] = new("Floor", [new(Expect: new() { ["missing"] = 0 })]);
        Assert.Contains(ScenarioRunner.Run(p), r => !r.Passed && r.Detail.Contains("Unknown output"));
        Assert.Throws<InvalidDataException>(() => PortGroups.WithTypes(p, new() { ["Room"] = new() { ["bad"] = "Room" } }));
        Assert.Throws<InvalidDataException>(() => PortGroups.WithTypes(p, new() { ["Room"] = new() { ["motion"] = "Boolean" } }));
        Assert.Throws<InvalidDataException>(() => BlueprintCode.Read(p, "Floor", "input bad Room[99999]"));
    }

    [Fact]
    public void WholeStructureWiresExpandAndEditorUndoPreservesMetadata()
    {
        var doc = new BlueprintDocument(Example("floor"));
        var floor = BlueprintCode.Read(doc.Program, "Floor", """
            input rooms Room[2]
            output lights Boolean[2]
            call first OccupiedRoom
            call second OccupiedRoom
            wire in.rooms[0].* -> first.in.room.*
            wire in.rooms[1].* -> second.in.room.*
            wire first.out.light -> out.lights[0]
            wire second.out.light -> out.lights[1]
            """);
        Assert.All(ScenarioRunner.Run(floor), test => Assert.True(test.Passed, test.Detail));
        Assert.Contains("in.rooms[0].motion", BlueprintCode.Write(floor, "Floor"));
        var result = BlueprintCode.Read(doc.Program, "Floor", """
            input a Room
            output b Room
            wire in.a.* -> out.b.*
            """);
        Assert.Equal(2, result.Functions["Floor"].Wires.Count);
        Assert.Equal("out.b__motion", result.Functions["Floor"].Wires[0].To);
        var bytes = doc.Program.ToJson();
        doc.Change(() => doc.RenameFunction("Whole floor"));
        Assert.Equal("Whole floor", doc.Program.Scenarios!.First().Value.Function);
        Assert.Equal(2, doc.Program.Functions.Count);
        doc.History(false);
        Assert.Equal(bytes, doc.Program.ToJson());
        Assert.Throws<InvalidDataException>(() => BlueprintCode.Read(result, "Floor", "block a Missing"));
        Assert.Throws<InvalidDataException>(() => BlueprintCode.Read(result, "Floor", "input a Number\noutput b Boolean\nwire in.a -> out.b"));
    }

    [Fact]
    public void PureOptimizationPreservesStateAndReusesExpressions()
    {
        var p = BlueprintCode.Read(Example("floor"), "Floor", """
            input a Number
            input b Boolean
            output x Number
            output y Number
            output flag Boolean
            output scaled Number
            block one NumberConstant
              arg Value = 2
            block two NumberConstant
              arg Value = 3
            block mul Mult
            block left Add
              arg Input2 = 4
            block right Add
              arg Input2 = 4
            block yes Constant
              arg Value = true
            block gate And
            block unused Not
            block state RSFlipFlop
            wire in.a -> left.in.Input1
            wire in.a -> right.in.Input1
            wire left.out.AQ -> out.x
            wire right.out.AQ -> out.y
            wire one.out.Value -> mul.in.Input1
            wire two.out.Value -> mul.in.Input2
            wire mul.out.AQ -> out.scaled
            wire in.b -> gate.in.I1
            wire yes.out.Value -> gate.in.I2
            wire gate.out.Q -> out.flag
            wire in.b -> unused.in.I
            """) with { Instances = [new("Test", "Floor", [], [])] };
        var cost = GraphOptimizer.Estimate(p);
        Assert.Equal(9, cost.Before.Blocks);
        Assert.Equal(3, cost.After.Blocks);
        Assert.Equal(1, cost.After.Stateful);
        foreach (bool optimize in new[] { true, false })
        {
            var sim = new GraphSimulation(p with { Optimize = optimize });
            sim.Apply((0, "root.in.a", 7), (0, "root.in.b", 1));
            Assert.Equal(11, sim.Read(0, "root.out.x"));
            Assert.Equal(11, sim.Read(0, "root.out.y"));
            Assert.Equal(6, sim.Read(0, "root.out.scaled"));
            Assert.Equal(1, sim.Read(0, "root.out.flag"));
        }
    }

    [Fact]
    public void LayoutCopyAndRerouteKeepInternalWires()
    {
        var p = Example("floor");
        var g = GraphEdits.Arrange(p, "OccupiedRoom");
        Assert.True(g.Layout!["dark"].X < g.Layout["active"].X);
        var clip = GraphEdits.Copy(g, ["dark", "active"], g.Layout);
        var pasted = GraphEdits.Paste(g, clip, new(200, 300));
        Assert.Equal(5, pasted.Nodes.Count);
        Assert.Equal(g.Wires.Count + 1, pasted.Wires.Count);
        var link = Assert.Single(clip.Wires);
        Assert.Contains(link with { From = link.From.Replace("dark.", "dark2."), To = link.To.Replace("active.", "active2.") }, pasted.Wires);
        p.Functions["OccupiedRoom"] = GraphEdits.Reroute(p, "OccupiedRoom", "dark.in.Input1", new(0, 0));
        Assert.All(ScenarioRunner.Run(p), t => Assert.True(t.Passed, t.Detail));
        Assert.Equal(6, GraphOptimizer.Estimate(p).Before.Blocks);
    }

    private const string Template = """
        <ControlList Version="285"><C Type="Document" U="root">
          <C Type="VirtualIn" U="sensor" Title="Sensor"><Co K="Q" U="a"/><Co K="Qm" U="b"/></C>
          <C Type="VirtualOutCmd" U="relay" Title="Relay"><Co K="I" U="c"/></C>
          <C Type="Page" Title="First" U="p"></C>
        </C></ControlList>
        """;

    private static NativeProject Source(string xml = Template) => NativeProject.Parse(Encoding.UTF8.GetBytes(xml));

    [Fact]
    public void SyncUsesIdsForRenamesAndBlocksMissingOrIncompatibleHardware()
    {
        var p = new SubgraphProgram(new()
        {
            ["Test"] = new(new() { ["x"] = SignalKind.Boolean }, new() { ["y"] = SignalKind.Boolean },
                [], [new("in.x", "out.y")])
        }, [new("First", "Test", new() { ["x"] = new("VirtualIn", "AQ", DeviceId: "sensor") },
            new() { ["y"] = new("VirtualOutCmd", "AI", DeviceId: "relay") })]);
        var old = Source();
        var updated = Source(Template.Replace("First", "Updated").Replace("Sensor", "Renamed"));
        var plan = HardwareSync.Compare(old, updated, p);
        Assert.True(plan.CanApply);
        Assert.Equal("First", p.Instances[0].Page);
        Assert.Equal("Updated", plan.Program.Instances[0].Page);
        Assert.Equal("sensor", plan.Program.Instances[0].Inputs["x"].DeviceId);
        Assert.Contains(plan.Changes, d => d.Category == "Changed");
        Assert.False(HardwareSync.Compare(old, Source(Template.Replace("sensor", "new")), p).CanApply);
        Assert.False(HardwareSync.Compare(old, Source(Template.Replace("VirtualIn", "VirtualIn\" Analog=\"true")), p).CanApply);
    }

    [Fact]
    public void ImportedControllerPreservesUnownedWiringAndMetadata()
    {
        var source = Source(Template.Replace("U=\"p\">", """
            U="p"><C Type="HVACController" U="hvac" Calibration="keep">
            <Co K="Temp" U="t" Nc="1"><In Input="a"/></Co>
            <Co K="Boost" U="boost"/><Co K="Stop" U="s"/><Co K="HeatAvailable" U="ha"/>
            <Co K="CoolAvailable" U="ca"/><Co K="ManualHeat" U="man"/>
            <Co K="OutHeat1" U="h1"/><Co K="OutHeat2" U="h2"/><Co K="OutCool1" U="c1"/>
            <Co K="OutCool2" U="c2"/><Co K="OutFan" U="fan"/><Co K="OutFilter" U="filter"/>
            <Co K="OutAverageTemp" U="avg"/><Co K="OutError" U="error"/><Co K="Private" U="other"/></C>
            """));
        var lib = BlockLibrary.Inspect(source).Single(b => b.Type == "HVACController");
        Assert.Contains("Private", lib.OtherConnectors);
        Assert.Equal("Existing", lib.Mode);
        var p = new SubgraphProgram(new()
        {
            ["Heat"] = new(new() { ["heat"] = SignalKind.Boolean }, [], new() { ["ctrl"] = new("HVACController") },
                [new("in.heat", "ctrl.in.ManualHeat")])
        }, [new("First", "Heat", new() { ["heat"] = new("VirtualIn", "AQ", DeviceId: "sensor") }, [])]);
        var result = SubgraphCompiler.Compile(source, p);
        Assert.Contains(result.Project.Index.Connections, c => c.Target.Id == "t" && c.Source.Id == "a");
        Assert.Contains(result.Project.Index.Connections, c => c.Target.Id == "man");
        Assert.Contains("Calibration=\"keep\"", Encoding.UTF8.GetString(result.Project.ToBytes()));
    }
}

public partial class SampleTests
{
    [SampleFact]
    public void WholeHouseBatchPassesCombinedReviewAndSync()
    {
        var source = NativeProject.Load(SamplePath!);
        var library = Example("lighting");
        foreach (var (key, fn) in Example("shading").Functions) library.Functions.Add(key, fn);
        var migration = HouseMigration.Scan(source, library);
        var calls = migration.Groups.SelectMany(g => g.Calls).ToArray();
        Assert.True(calls.Length >= 39);
        Assert.Contains(calls, c => c.Function == "RoomLight" && c.Page == "202");
        var reconstructed = migration.Select(source, calls);
        var result = SubgraphCompiler.Compile(source, reconstructed);
        Assert.Empty(source.CompareTo(result.Project));
        Assert.Equal(source.ToBytes(), result.Project.ToBytes());
        Assert.True(HardwareSync.Compare(source, source, reconstructed).CanApply);
        Assert.Empty(result.Project.Index.Problems);
    }
}
