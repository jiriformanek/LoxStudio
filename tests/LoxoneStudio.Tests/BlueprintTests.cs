using LoxoneStudio.Core;
using LoxoneStudio.Editor;
using LoxoneStudio.Loxone;

namespace LoxoneStudio.Tests;

public class BlueprintTests
{
    [Fact]
    public void BuildAFunctionFromBlankAndEditItsPinsAcrossCalls()
    {
        var doc = BlueprintDocument.Blank();
        doc.Change(() =>
        {
            doc.RenameFunction("Relay");
            doc.SetMember(Member.Input, null, "button");
            doc.SetMember(Member.Output, null, "lamp");
            doc.SetMember(Member.Parameter, null, "seconds", new(SignalKind.Duration));
            var pulse = new Node(Native: "Monoflop");
            pulse.Args.Add("Time", BlueprintDocument.Value("$seconds", SignalKind.Duration, doc.Graph));
            doc.Graph.Nodes.Add("pulse", pulse);
            doc.Move("pulse", new(72, 152));
            doc.Wire("in.button", "pulse.in.InputTrigger");
            doc.Wire("pulse.out.Q", "out.lamp");
            doc.SetPage(-1, new("A", "Relay", new() { ["button"] = new("DigitalIn", "Q") },
                new() { ["lamp"] = new("Actor", "AI") })
                { Args = new() { ["seconds"] = BlueprintDocument.Value("1,5", SignalKind.Duration) } });
        });
        doc.Change(() =>
        {
            doc.SetNode("pulse", "timer", doc.Graph.Nodes["pulse"]);
            doc.SetMember(Member.Input, "button", "trigger");
            doc.SetMember(Member.Output, "lamp", "relay");
            doc.SetMember(Member.Parameter, "seconds", "time", new(SignalKind.Duration));
            doc.RenameFunction("Timer");
        });
        var graph = Assert.Single(SubgraphCompiler.Preview(doc.Program));
        Assert.Equal("Timer", graph.Instance.Function);
        Assert.Equal(1.5m, Assert.Single(graph.Blocks).Settings["Time"].GetDecimal());
        Assert.Contains(new Wire("root.in.trigger", "root.timer.in.InputTrigger"), graph.Wires);
        Assert.Contains(new Wire("root.timer.out.Q", "root.out.relay"), graph.Wires);
        Assert.Equal(new NodePosition(72, 152), doc.Graph.Layout!["timer"]);
        doc.History(false);
        Assert.Equal("Relay", doc.Active);
        Assert.Single(SubgraphCompiler.Preview(doc.Program));
        doc.History(true);
        Assert.Equal("Timer", doc.Active);
    }

    [Fact]
    public void NestedReferencesStayValidAfterChangesAndDeletionRemovesWires()
    {
        var doc = new BlueprintDocument(SubgraphTests.Example());
        doc.Change(() =>
        {
            doc.RenameFunction("Hold");
            doc.SetMember(Member.Input, "trigger", "start");
            doc.SetMember(Member.Output, "active", "held");
            doc.SetMember(Member.Parameter, "seconds", "delay", new(SignalKind.Duration,
                BlueprintDocument.Value("2", SignalKind.Duration)));
        });
        var page = Assert.Single(SubgraphCompiler.Preview(doc.Program));
        Assert.Equal(2, page.Blocks.Single(n => n.Path == "root.a.timer").Settings["Time"].GetInt32());
        Assert.Equal(5, page.Blocks.Single(n => n.Path == "root.b.timer").Settings["Time"].GetInt32());
        doc.Change(() => doc.SetMember(Member.Output, "held", null));
        Assert.Single(doc.Program.Functions["Hold"].Wires);
        Assert.Equal(3, doc.Program.Functions["AnyActivity"].Wires.Count);
        doc.History(false);
        Assert.Single(SubgraphCompiler.Preview(doc.Program));
    }

    [Fact]
    public void RewireReplacesOneDriverAndFailedEditRollsBack()
    {
        var doc = new BlueprintDocument(SubgraphTests.Example("lighting"));
        doc.Change(() => doc.Wire("in.motion", "controller.in.I1"));
        Assert.Equal(10, doc.Graph.Wires.Count);
        Assert.Equal("in.motion", doc.Graph.Wires.Single(w => w.To == "controller.in.I1").From);
        var before = doc.Program.ToJson();
        Assert.Throws<InvalidDataException>(() => doc.Change(() =>
        {
            doc.Disconnect("out.lamp");
            doc.SetMember(Member.Input, "motion", "button");
        }));
        Assert.Equal(before, doc.Program.ToJson());
        doc.History(false);
        Assert.False(doc.Dirty);
        doc.Change(() => doc.SetNode("controller", null, null));
        Assert.DoesNotContain(doc.Graph.Wires, w => w.From.StartsWith("controller.") || w.To.StartsWith("controller."));
        Assert.False(doc.CanRedo);
        Assert.Throws<InvalidDataException>(() => SubgraphCompiler.Preview(doc.Program));
    }

    [Fact]
    public void SaveAndReopenPreservesRequiredAndOptionalParameters()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.json");
        try
        {
            var doc = new BlueprintDocument(SubgraphTests.Example("lighting"));
            doc.Change(() => doc.Move("pulse", new(-88, 123)));
            doc.Save(path);
            Assert.False(doc.Dirty);
            var reopened = SubgraphProgram.Load(path);
            Assert.Equal(new NodePosition(-88, 123), reopened.Functions["RoomLight"].Layout!["pulse"]);
            var calls = SubgraphCompiler.Preview(reopened);
            Assert.Equal(2, calls.Count);
            Assert.Equal(300, calls[1].Blocks.Single(n => n.Path == "root.timeout").Settings["Delay"].GetInt32());
            Assert.True(calls[0].Blocks.Single(n => n.Path == "root.timeout").Settings["Remanence"].GetBoolean());
            doc.History(false);
            Assert.True(doc.Dirty);
        }
        finally { File.Delete(path); }
    }
}

public partial class SampleTests
{
    [SampleFact]
    public void EditorLayoutDoesNotChangeNativeOutput()
    {
        var project = NativeProject.Load(SamplePath!);
        var document = new BlueprintDocument(SubgraphTests.Example("lighting"));
        var original = SubgraphCompiler.Compile(project, document.Program).Project;
        document.Change(() => document.Move("controller", new(11, -155)));
        var reopened = SubgraphProgram.Parse(document.Program.ToJson());
        Assert.Equal(original.ToBytes(), SubgraphCompiler.Compile(project, reopened).Project.ToBytes());
    }
}
