using System.Text.Json;
using LoxoneStudio.Core;
using LoxoneStudio.Editor;
using LoxoneStudio.Loxone;
using static LoxoneStudio.Core.SignalKind;

namespace LoxoneStudio.Tests;

public class StudioTests
{
    private static SubgraphProgram Example()
    {
        var p = SubgraphTests.Example("comfort");
        return p with { Instances = [new("A", "ComfortAlert", [], [])] };
    }

    [Fact]
    public void ExtractKeepsIdentitiesAndForwardsParametersWithUndo()
    {
        var doc = new BlueprintDocument(SubgraphTests.Example("lighting"));
        var original = doc.Program.ToJson();
        var before = SubgraphCompiler.Preview(doc.Program);
        doc.Change(() => doc.Extract(["active", "start", "timeout"], "AutoOff"));
        var fn = doc.Program.Functions["AutoOff"];
        Assert.Equal(3, fn.Inputs.Count);
        Assert.Single(fn.Outputs);
        Assert.Equal(4, fn.Parameters.Count);
        Assert.Equal("$remember", doc.Graph.Nodes["AutoOff"].Args["remember"].GetString());
        var after = SubgraphCompiler.Preview(doc.Program);
        for (int i = 0; i < 2; i++)
        {
            Assert.True(before[i].Wires.ToHashSet().SetEquals(after[i].Wires));
            Assert.Equal(before[i].Blocks.Select(b => b.Path).Order(), after[i].Blocks.Select(b => b.Path).Order());
        }
        doc.History(false);
        Assert.Equal(original, doc.Program.ToJson());
        doc.History(true);
        Assert.Contains("AutoOff", doc.Graph.Nodes.Keys);
    }

    [Fact]
    public void ExtractPromotesConstantsAndPreservesFanOut()
    {
        var program = Example();
        var graph = program.Functions["ComfortAlert"];
        graph.Nodes["correct"].Args["Input2"] = JsonSerializer.SerializeToElement(-3);
        graph.Outputs.Add("display", Number);
        program.Functions["ComfortAlert"] = graph with { Wires = [.. graph.Wires, new("correct.out.AQ", "out.display")] };
        var updated = FunctionExtraction.Extract(program, "ComfortAlert", ["correct"], "Calibrate");
        var child = updated.Functions["Calibrate"];
        Assert.Equal(-3, child.Parameters["Input2"].Default.GetDecimal());
        Assert.Equal(Number, Assert.Single(child.Outputs).Value);
        Assert.Equal(2, updated.Functions["ComfortAlert"].Wires.Count(w => w.From == "Calibrate.out.AQ"));
        var sim = new GraphSimulation(updated);
        sim.Apply((0, "root.in.temperature", 5));
        Assert.Equal(2, sim.Read(0, "root.out.display"));
    }

    [Fact]
    public void BranchSequenceAndTimerAdvanceAcrossIntermediateDeadlines()
    {
        var sim = new GraphSimulation(Example());
        sim.Apply((0, "root.in.enabled", 1), (0, "root.in.temperature", 24.5m));
        Assert.Equal(0, sim.Read(0, "root.out.alert"));
        sim.Apply((0, "root.in.temperature", 25));
        Assert.Equal(1, sim.Read(0, "root.out.alert"));
        Assert.Equal(0, sim.Read(0, "root.out.muted"));
        sim.Advance(1.999m);
        Assert.Equal(0, sim.Read(0, "root.out.reminder"));
        sim.Advance(.001m);
        Assert.Equal(1, sim.Read(0, "root.out.reminder"));
        sim.Advance(.5m);
        Assert.Equal(0, sim.Read(0, "root.out.reminder"));
        sim.Restart(true);
        Assert.Equal(1, sim.Read(0, "root.out.alert"));
        sim.Restart(false);
        sim.Apply((0, "root.in.temperature", 25));
        Assert.Equal(0, sim.Read(0, "root.out.alert"));
        Assert.Equal(1, sim.Read(0, "root.out.muted"));
        Assert.Throws<InvalidDataException>(() => sim.Apply((0, "root.in.enabled", 2)));
    }

    private static NativeProject Native() => NativeProject.Parse("""
        <ControlList Version="285"><C Type="Document" U="root">
        <C Type="VirtualIn" U="temp" Analog="true"><Co K="Q" U="t"/><Co K="Qm" U="tm"/></C>
        <C Type="VirtualIn" U="enabled"><Co K="Q" U="e"/><Co K="Qm" U="em"/></C>
        <C Type="VirtualIn" U="reset"><Co K="Q" U="r"/><Co K="Qm" U="rm"/></C>
        <C Type="VirtualOutCmd" U="alert" CmdOn="sensitive"><Co K="I" U="ao"/></C>
        <C Type="VirtualOutCmd" U="reminder"><Co K="I" U="ro"/></C>
        <C Type="VirtualOutCmd" U="muted"><Co K="I" U="mo"/></C>
        <C Type="Page" U="a" Title="A"></C><C Type="Page" U="b" Title="B"></C>
        </C></ControlList>
        """u8);

    [Fact]
    public void NativeOutputUsesRealBlocksAndDiffReportsOnlyChangedSettingOnRebuild()
    {
        var source = Native();
        var program = Example();
        var call = program.Instances[0];
        foreach (var name in program.Functions[call.Function].Inputs.Keys)
            call.Inputs.Add(name, new("VirtualIn", "AQ", DeviceId: name == "temperature" ? "temp" : name));
        foreach (var name in program.Functions[call.Function].Outputs.Keys)
            call.Outputs.Add(name, new("VirtualOutCmd", "AI", DeviceId: name));
        var result = SubgraphCompiler.Compile(source, program);
        Assert.Empty(result.Project.Index.Problems);
        var types = result.Pages[0].Blocks.Select(n => n.NativeType).Distinct().Order().ToArray();
        Assert.Equal(new[] { "Add", "And", "Greater", "Monoflop", "Not", "OnPulseDelay", "RSFlipFlop" }, types);
        var changes = source.CompareTo(result.Project);
        Assert.Contains(changes, c => c.Change == "Add block" && c.Block.StartsWith("Greater"));
        Assert.Contains(changes, c => c.Change == "Connect Input1");
        Assert.DoesNotContain(changes, c => c.ToString().Contains("sensitive"));
        Assert.Empty(result.Project.CompareTo(SubgraphCompiler.Compile(result.Project, program).Project));
        call.Args["limit"] = JsonSerializer.SerializeToElement(26);
        var diff = Assert.Single(result.Project.CompareTo(SubgraphCompiler.Compile(result.Project, program).Project));
        Assert.Equal(("Input2 default", "24", "26"), (diff.Change, diff.Before, diff.After));
        call.Inputs["temperature"] = new("VirtualIn", "AQ", DeviceId: "reset");
        var error = Assert.Throws<InvalidDataException>(() => SubgraphCompiler.Compile(source, program));
        Assert.Contains("analog channel", error.Message);
    }

    [Fact]
    public void GlobalSampleAndHoldHasOneWriterAndConnectsAcrossPages()
    {
        var store = new Node("NumberVariable") { Variable = "Latest", Scope = Scope.Global };
        store.Args["Remanence"] = JsonSerializer.SerializeToElement(true);
        var writer = new Subgraph(new() { ["n"] = Number, ["write"] = SignalKind.Boolean }, [],
            new() { ["store"] = store }, [new("in.n", "store.in.Value"), new("in.write", "store.in.Write")]);
        var reader = new Subgraph([], new() { ["alarm"] = SignalKind.Boolean },
            new() { ["get"] = new("ReadNumber") { Variable = "Latest", Scope = Scope.Global }, ["check"] = new("Less") },
            [new("get.out.Value", "check.in.Input1"), new("check.out.Q", "out.alarm")]);
        var p = new SubgraphProgram(new() { ["Store"] = writer, ["Check"] = reader },
            [new("B", "Check", [], new() { ["alarm"] = new("VirtualOutCmd", "AI", DeviceId: "alert") }),
             new("A", "Store", new() { ["n"] = new("VirtualIn", "AQ", DeviceId: "temp"),
                 ["write"] = new("VirtualIn", "AQ", DeviceId: "enabled") }, [])]);
        var sim = new GraphSimulation(p);
        sim.Apply((1, "root.in.n", -12.7m), (1, "root.in.write", 1));
        sim.Apply((1, "root.in.n", 30));
        Assert.Equal(1, sim.Read(0, "root.out.alarm"));
        sim.Restart(true);
        Assert.Equal(1, sim.Read(0, "root.out.alarm"));
        var compiled = SubgraphCompiler.Compile(Native(), p).Project;
        Assert.Empty(compiled.Index.Problems);
        Assert.Contains(compiled.Index.Connections, c => compiled.Index.Objects[c.Source.ObjectId].Type == "AMemory" &&
            compiled.Index.Objects[c.Target.ObjectId].Type == "Less");
        writer.Nodes["other"] = store with { Native = "Variable" };
        Assert.Throws<InvalidDataException>(() => SubgraphCompiler.Preview(p));
    }

    [Fact]
    public void AnalogAndExecutionPinsRejectImplicitMixing()
    {
        var p = Example();
        var fn = p.Functions["ComfortAlert"];
        fn.Inputs["temperature"] = SignalKind.Boolean;
        Assert.Throws<InvalidDataException>(() => new GraphSimulation(p));
        fn.Inputs["temperature"] = Number;
        fn.Nodes["route"] = new("Sequence");
        Assert.Throws<InvalidDataException>(() => new GraphSimulation(p));
        Assert.Equal(-1.25m, BlueprintDocument.Value("-1,25", Number).GetDecimal());
    }

    [Fact]
    public void LocalStorageStaysIndependentAcrossCallsAndRejectsSharedWriters()
    {
        var local = new Subgraph(new() { ["trigger"] = SignalKind.Boolean }, new() { ["active"] = SignalKind.Boolean },
            new() { ["writer"] = new("Variable") { Variable = "Flag" },
                ["reader"] = new("ReadVariable") { Variable = "Flag" } },
            [new("in.trigger", "writer.in.Set"), new("reader.out.Value", "out.active")]);
        var p = SubgraphTests.Example();
        p.Functions["Pulse"] = local;
        p.Functions["AnyActivity"].Nodes["b"].Args.Clear();
        var sim = new GraphSimulation(p);
        sim.Apply((0, "root.in.left", 1));
        Assert.Equal(1, sim.Read(0, "root.a.writer.out.Q"));
        Assert.Equal(0, sim.Read(0, "root.b.writer.out.Q"));
        Assert.Throws<InvalidDataException>(() => FunctionExtraction.Extract(p, "Pulse", ["writer"], "Broken"));
        local.Nodes["writer"] = local.Nodes["writer"] with { Scope = Scope.Instance };
        Assert.Throws<InvalidDataException>(() => new GraphSimulation(p));
    }

    [Fact]
    public void ScalerHysteresisConversionAndDelayHaveDefinedSimulationBehaviour()
    {
        var fn = new Subgraph(new() { ["x"] = Number }, new() { ["y"] = Number },
            new() { ["scale"] = new("AnalogScaler"), ["check"] = new("AnalogThresholdTrigger"),
                ["rise"] = new("Event"), ["wait"] = new("Delay"), ["fire"] = new("Pulse"), ["convert"] = new("ToNumber") },
            [new("in.x", "scale.in.Input"), new("scale.out.AQ", "check.in.Input"),
             new("check.out.Q", "rise.in.Trigger"), new("rise.out.Then", "wait.in.Exec"),
             new("wait.out.Then", "fire.in.Exec"), new("fire.out.Q", "convert.in.Value"),
             new("convert.out.Value", "out.y")]);
        fn.Nodes["scale"].Args["Dst2"] = JsonSerializer.SerializeToElement(10);
        var p = new SubgraphProgram(new() { ["Test"] = fn }, [new("A", "Test", [], [])]);
        var sim = new GraphSimulation(p);
        sim.Apply((0, "root.in.x", .2m));
        sim.Apply((0, "root.in.x", .05m));
        Assert.Equal(.5m, sim.Read(0, "root.scale.out.AQ"));
        Assert.Equal(1, sim.Read(0, "root.check.out.Q"));
        Assert.Equal(0, sim.Read(0, "root.out.y"));
        sim.Advance(1.05m);
        Assert.Equal(1, sim.Read(0, "root.out.y"));
        sim.Advance(.05m);
        Assert.Equal(0, sim.Read(0, "root.out.y"));
        fn.Nodes["scale"].Args["Src2"] = JsonSerializer.SerializeToElement(0);
        Assert.Throws<InvalidDataException>(() => new GraphSimulation(p));
    }

    [Fact]
    public void DetectsTypedNeighbourPatternsAndWiringVariants()
    {
        var fn = new Subgraph(new() { ["x"] = SignalKind.Boolean, ["y"] = SignalKind.Boolean }, [], new()
        {
            ["a"] = new("Not"), ["b"] = new("Not"), ["c"] = new("Not"), ["d"] = new("Not")
        }, [new("in.x", "a.in.I"), new("in.y", "b.in.I"), new("a.out.Q", "c.in.I"), new("b.out.Q", "d.in.I")]);
        var groups = PatternDiscovery.Scan(fn, "Test");
        Assert.Equal(2, groups.Length);
        Assert.All(groups, g => { Assert.Equal(2, g.Variants); Assert.Equal(2, g.Matches.Length); });
    }
}

public partial class SampleTests
{
    [SampleFact]
    public void DiscoverStoredSwitchesAndVerifyRoomExtractionAgainstOriginal()
    {
        var source = NativeProject.Load(SamplePath!);
        var groups = PatternDiscovery.Scan(source);
        var repeated = groups.First(g => g.Type == "PushButton2");
        Assert.True(repeated.Matches.Length >= 33);
        Assert.Contains(repeated.Matches, m => m.Settings.Contains("Remanence=true"));
        Assert.Contains(repeated.Matches, m => m.Settings.Contains("Remanence=false"));
        var draft = PatternDraft.Create(source, repeated.Matches[0]);
        Assert.Equal(2, draft.Inputs.Count);
        Assert.Equal(2, draft.Nodes.Count);
        Assert.True(draft.Parameters.ContainsKey("Remanence"));
        var reusable = new SubgraphProgram(new() { ["StoreSwitch"] = draft }, []);
        var calls = repeated.Matches.Take(33).Select(m => WiringMatcher.Import(source, reusable,
            new(m.Location, "StoreSwitch", [], []) { Anchor = new(m.Center, "Switch") })).ToArray();
        var rebuilt = SubgraphCompiler.Compile(source, reusable with { Instances = calls }).Project;
        Assert.Empty(source.CompareTo(rebuilt));
        var p = SubgraphTests.Example("lighting");
        var extracted = FunctionExtraction.Extract(p, "RoomLight", ["pulse", "active", "start", "timeout"], "AutoOff");
        var before = SubgraphCompiler.Compile(source, p);
        var after = SubgraphCompiler.Compile(source, extracted);
        Assert.Equal(before.Project.ToBytes(), after.Project.ToBytes());
        Assert.Empty(before.Project.CompareTo(after.Project));
        Assert.Empty(after.Project.Index.Problems);
        var imported = WiringMatcher.Import(after.Project, extracted, extracted.Instances[0] with { Args = [] });
        Assert.Equal(600, imported.Args["timeout"].GetDecimal());
    }
}
