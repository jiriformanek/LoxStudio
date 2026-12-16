using System.Text;
using System.Text.Json;
using LoxoneStudio.Core;
using LoxoneStudio.Loxone;

namespace LoxoneStudio.Tests;

public class SubgraphTests
{
    private const string Template = """
        <ControlList Version="285"><C Type="Document" U="root">
          <C Type="DigitalIn" U="switch"><Co K="Q" U="a"/></C>
          <C Type="Memory" U="memory"><Co K="Q" U="b"/></C>
          <C Type="Actor" U="lamp"/>
          <C Type="Page" Title="Test" U="page">
            <C Type="InputRef" Ref="switch" U="left">
              <Co K="I" U="li" Nc="1"><In Input="a"/></Co><Co K="Q" U="l"/>
            </C>
            <C Type="InputRef" Ref="memory" U="right">
              <Co K="I" U="ri" Nc="1"><In Input="b"/></Co><Co K="Q" U="r"/>
            </C>
            <C Type="OutputRef" Ref="lamp" U="result"><Co K="AI" U="o"/></C>
          </C>
        </C></ControlList>
        """;

    internal static SubgraphProgram Example(string file = "activity") =>
        SubgraphProgram.Load(Path.Combine(AppContext.BaseDirectory, "examples", file + ".json"));

    private static NativeProject Source(string text = Template) => NativeProject.Parse(Encoding.UTF8.GetBytes(text));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ImportTracesDurationAndRemanenceAcrossNestedCalls(bool remember)
    {
        var program = Example();
        var pulse = program.Functions["Pulse"];
        var activity = program.Functions["AnyActivity"];
        pulse.Parameters["retain"] = new(SignalKind.Boolean, JsonSerializer.SerializeToElement(false));
        pulse.Nodes["timer"].Args["Remanence"] = JsonSerializer.SerializeToElement("$retain");
        activity.Parameters["persist"] = new(SignalKind.Boolean, JsonSerializer.SerializeToElement(!remember));
        activity.Nodes["b"].Args["retain"] = JsonSerializer.SerializeToElement("$persist");
        var call = program.Instances.Single();
        call.Args["persist"] = JsonSerializer.SerializeToElement(remember);
        call.Args["hold"] = JsonSerializer.SerializeToElement(0.375m);
        var source = SubgraphCompiler.Compile(Source(), program).Project;
        var empty = call with { Args = [] };
        var recovered = WiringMatcher.Import(source, program, empty);
        Assert.Equal(0.375m, recovered.Args["hold"].GetDecimal());
        Assert.Equal(remember, recovered.Args["persist"].GetBoolean());
        Assert.Empty(empty.Args);
        var rebuilt = SubgraphCompiler.Compile(source, program with { Instances = [recovered] }).Project;
        Assert.True(source.ToBytes().AsSpan().SequenceEqual(rebuilt.ToBytes()));
    }

    [Fact]
    public void ImportRefusesConflictingSharedTimersAndChangedFixedValues()
    {
        var program = Example();
        var source = SubgraphCompiler.Compile(Source(), program).Project;
        var call = program.Instances.Single() with { Args = [] };
        var first = program.Functions["AnyActivity"].Nodes["a"];
        first.Args["seconds"] = JsonSerializer.SerializeToElement("$hold");
        var conflict = Assert.Throws<InvalidDataException>(() => WiringMatcher.Import(source, program, call));
        Assert.Contains("conflicting values for hold", conflict.Message);
        first.Args["seconds"] = JsonSerializer.SerializeToElement(2);
        var mismatch = Assert.Throws<InvalidDataException>(() => WiringMatcher.Import(source, program, call));
        Assert.Contains("fixed value", mismatch.Message);
        Assert.Empty(call.Args);
    }

    [Fact]
    public void ImportRejectsPartialBindingsAndAmbiguousWiring()
    {
        var program = Example();
        var source = SubgraphCompiler.Compile(Source(), program).Project;
        var call = program.Instances.Single() with { Args = [], Outputs = [] };
        Assert.Throws<InvalidDataException>(() => WiringMatcher.Import(source, program, call));
        var ambiguous = Assert.Throws<InvalidDataException>(() =>
            WiringMatcher.Import(source, program, call with { Inputs = [] }));
        Assert.Contains("No unique wiring match", ambiguous.Message);
    }

    [Fact]
    public void CompilesNestedCallsWithIndependentDefaultsWithoutALightingController()
    {
        var program = Example();
        var result = SubgraphCompiler.Compile(Source(), program);
        var graph = Assert.Single(result.Pages);
        Assert.Equal(3, graph.Blocks.Count);
        Assert.Equal(5, graph.Wires.Count);
        var index = result.Project.Index;
        Assert.Empty(index.Problems);
        var times = index.Connectors.Values.Where(p => p.Key == "Time")
            .ToDictionary(p => index.Objects[p.ObjectId].Title, p => p.DefaultValue);
        Assert.Equal("1", times["a.timer Test"]);
        Assert.Equal("5", times["b.timer Test"]);
        string Display(Connector p) => index.Objects[p.ObjectId].Title + "." + p.Key;
        var links = index.Connections.ToDictionary(c => c.Target.Id, c => Display(c.Source));
        Assert.Equal("either Test.Q", links["o"]);
        Assert.Contains(index.Connections, c => c.Source.Id == "l" && Display(c.Target) == "a.timer Test.InputTrigger");
        Assert.Contains(index.Connections, c => c.Source.Id == "r" && Display(c.Target) == "b.timer Test.InputTrigger");
        Assert.Contains(index.Connections, c => Display(c.Source) == "b.timer Test.Q" && Display(c.Target) == "either Test.I2");
        Assert.Equal(result.Project.ToBytes(), SubgraphCompiler.Compile(result.Project, program).Project.ToBytes());

        // Editing one definition changes both instances without changing the enclosing function.
        var pulse = program.Functions["Pulse"];
        pulse.Nodes.Add("invert", new(Native: "Not"));
        program.Functions["Pulse"] = pulse with { Wires = [
            new("in.trigger", "invert.in.I"),
            new("invert.out.Q", "timer.in.InputTrigger"),
            new("timer.out.Q", "out.active")
        ] };
        var changed = SubgraphCompiler.Compile(Source(), program);
        Assert.Equal(2, changed.Project.Index.Objects.Values.Count(o => o.Type == "Not"));
        Assert.Equal(7, changed.Pages[0].Wires.Count);
        Assert.Empty(changed.Project.Index.Problems);
    }

    [Fact]
    public void AllowsExplicitReferenceSelectionAndRejectsAmbiguousBindings()
    {
        var program = Example();
        var source = Source(Template.Replace("<C Type=\"OutputRef\"", """
            <C Type="InputRef" Ref="switch" U="extra">
              <Co K="I" U="xi" Nc="1"><In Input="a"/></Co><Co K="Q" U="x"/>
            </C>
            <C Type="OutputRef"
            """));
        Assert.Throws<InvalidDataException>(() => SubgraphCompiler.Compile(source, program));
        program.Instances[0].Inputs["left"] = new("DigitalIn", "Q", "extra");
        var result = SubgraphCompiler.Compile(source, program);
        Assert.Contains(result.Project.Index.Connections, c => c.Source.Id == "x");
    }

    [Fact]
    public void ParametersAreTypedAndScopedToEachCall()
    {
        var program = Example("lighting");
        program.Instances[0].Args["remember"] = JsonSerializer.SerializeToElement(false);
        var pages = SubgraphCompiler.Preview(program);
        var times = pages.Select(p => p.Blocks.Single(b => b.Path == "root.timeout").Settings).ToArray();
        Assert.False(times[0]["Remanence"].GetBoolean());
        Assert.True(times[1]["Remanence"].GetBoolean());
        Assert.Equal(600, times[0]["Delay"].GetInt32());
        Assert.Equal(300, times[1]["Delay"].GetInt32());
    }

    [Theory]
    [InlineData("missing", "Missing argument")]
    [InlineData("unknown", "Unknown argument")]
    [InlineData("reference", "Unknown parameter")]
    [InlineData("default", "Duration")]
    [InlineData("negative", "Duration")]
    [InlineData("type", "Duration")]
    [InlineData("loop", "Recursive")]
    [InlineData("both", "exactly one")]
    [InlineData("native", "Unsupported native")]
    [InlineData("port", "Unknown pin")]
    [InlineData("unwired", "Missing driver")]
    [InlineData("binding", "bindings")]
    [InlineData("cycle", "Circular")]
    [InlineData("duplicate", "Multiple drivers")]
    public void DiagnosesInvalidDefinitionsBeforeExport(string issue, string message)
    {
        var program = Example();
        var outer = program.Functions["AnyActivity"];
        var call = program.Instances[0];
        switch (issue)
        {
            case "missing": call.Args.Clear(); break;
            case "unknown": call.Args["typo"] = JsonSerializer.SerializeToElement(1); break;
            case "reference": outer.Nodes["b"].Args["seconds"] = JsonSerializer.SerializeToElement("$typo"); break;
            case "default": program.Functions["Pulse"].Parameters["seconds"] =
                new(SignalKind.Duration, JsonSerializer.SerializeToElement(false)); break;
            case "negative": call.Args["hold"] = JsonSerializer.SerializeToElement(-1); break;
            case "type": call.Args["hold"] = JsonSerializer.SerializeToElement(true); break;
            case "loop": outer.Nodes["a"] = new(Call: "AnyActivity"); break;
            case "both": outer.Nodes["a"] = new(Native: "Not", Call: "Pulse"); break;
            case "native": outer.Nodes["a"] = new(Native: "ArbitraryXml"); break;
            case "port": ReplaceWire(4, new("either.out.Unknown", "out.active")); break;
            case "unwired": program.Functions["AnyActivity"] = outer with { Wires = outer.Wires.Take(4).ToArray() }; break;
            case "binding": call.Inputs.Remove("left"); break;
            case "cycle": ReplaceWire(2, new("either.out.Q", "either.in.I1")); break;
            case "duplicate": ReplaceWire(2, new("a.out.active", "either.in.I2")); break;
        }
        var error = Assert.Throws<InvalidDataException>(() => SubgraphCompiler.Preview(program));
        Assert.Contains(message, error.Message);
        Assert.Contains("Test", error.Message);

        void ReplaceWire(int index, Wire wire)
        {
            var wires = outer.Wires.ToArray();
            wires[index] = wire;
            program.Functions["AnyActivity"] = outer with { Wires = wires };
        }
    }

    [Fact]
    public void RejectsUnknownAndDuplicateJsonProperties()
    {
        Assert.Throws<JsonException>(() => SubgraphProgram.Parse("""{"functions":{},"instances":[],"typo":1}"""u8));
        Assert.Throws<JsonException>(() => SubgraphProgram.Parse("""{"functions":{},"functions":{},"instances":[]}"""u8));
    }
}

public partial class SampleTests
{
    [SampleFact]
    public void JsonGraphCanOverrideOneRoomAndRecompileWithStableIdentities()
    {
        var source = NativeProject.Load(SamplePath!);
        var program = SubgraphTests.Example("lighting");
        var baseline = SubgraphCompiler.Compile(source, program);
        Assert.Equal(source.Index.Connections, baseline.Project.Index.Connections);
        Assert.Equal(source.Index.Connectors, baseline.Project.Index.Connectors);
        program.Instances[0].Args["remember"] = JsonSerializer.SerializeToElement(false);
        program.Instances[0].Args["timeout"] = JsonSerializer.SerializeToElement(420);
        var adjusted = SubgraphCompiler.Compile(source, program).Project;
        var changed = Assert.Single(adjusted.Index.Connectors.Values.Where(p => p != source.Index.Connectors[p.Id]));
        Assert.Equal("Off 103", adjusted.Index.Objects[changed.ObjectId].Title);
        Assert.Equal("420", changed.DefaultValue);
        Assert.Equal(adjusted.ToBytes(), SubgraphCompiler.Compile(adjusted, program).Project.ToBytes());
    }
}
