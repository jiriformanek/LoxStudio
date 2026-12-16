using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using LoxoneStudio.Loxone;

namespace LoxoneStudio.Tests;

public class ShadingTests
{
    // An existing actuator profile and an unrelated click detector. The detector
    // on the same page must not be adopted as one of the direction buttons.
    private const string Template = """
        <ControlList Version="285"><C Type="Document" U="root">
          <C Type="DigitalIn" U="a"><Co K="Q" U="a1"/></C>
          <C Type="DigitalIn" U="b"><Co K="Q" U="b1"/></C>
          <C Type="Memory" U="c"><Co K="AQ" U="c1"/></C>
          <C Type="Actor" U="d"/><C Type="Actor" U="e"/>
          <C Type="Page" Title="Test" U="page">
            <C Type="InputRef" Ref="a" U="up"><Co K="AI" U="ai"><In Input="a1"/></Co><Co K="AQ" U="aq"/></C>
            <C Type="InputRef" Ref="b" U="down"><Co K="AI" U="bi"><In Input="b1"/></Co><Co K="AQ" U="bq"/></C>
            <C Type="InputRef" Ref="c" U="reset"><Co K="AI" U="ci"><In Input="c1"/></Co><Co K="Q" U="cq"/></C>
            <C Type="OutputRef" Ref="d" U="raise"><Co K="AI" U="di"/></C>
            <C Type="OutputRef" Ref="e" U="lower"><Co K="AI" U="ei"/></C>
            <C Type="LongClick" U="unrelated"><Co K="Max" U="other" Def="5"/></C>
            <C Type="AutoJalousie" U="blind">
              <Co K="InputTriggerUp" U="u"/><Co K="InputTriggerDown" U="v"/>
              <Co K="OutputUp" U="ou"/><Co K="OutputDown" U="od"/>
              <Co K="TimeEnd" U="travel" Def="42"/>
            </C>
          </C>
        </C></ControlList>
        """;

    private static NativeProject Create()
    {
        var program = SubgraphTests.Example("shading");
        foreach (var graph in program.Functions.Values)
            foreach (var (key, node) in graph.Nodes.ToArray())
                graph.Nodes[key] = node with { Adopt = null };
        var call = new PageCall("Test", "RoomShade",
            new() { ["up"] = new("DigitalIn", "AQ", "up"), ["down"] = new("DigitalIn", "AQ", "down"),
                ["reset"] = new("Memory", "Q", "reset") },
            new() { ["raise"] = new("Actor", "AI", "raise"), ["lower"] = new("Actor", "AI", "lower") });
        return SubgraphCompiler.Compile(NativeProject.Parse(Encoding.UTF8.GetBytes(Template)),
            program with { Instances = [call] }).Project;
    }

    [Fact]
    public void GeneratesNativeHelpersThenRecoversBothDirectionsWithoutPageSpecificSelectors()
    {
        var generated = Create();
        Assert.Empty(generated.Index.Problems);
        Assert.Equal(4, generated.Index.Connectors.Values.Count(c => c.Key == "V4" && c.DefaultValue == "4"));
        var program = SubgraphTests.Example("shading");
        var call = WiringMatcher.Import(generated, program, new("Test", "RoomShade", [], []));
        Assert.Equal("up", call.Inputs["up"].Id);
        Assert.Equal("down", call.Inputs["down"].Id);
        Assert.Equal("raise", call.Outputs["raise"].Id);
        Assert.Equal("lower", call.Outputs["lower"].Id);
        Assert.Empty(call.Args);
        call.Args["hold"] = JsonSerializer.SerializeToElement(0.4m);
        var bound = program with { Instances = [call] };
        var result = SubgraphCompiler.Compile(generated, bound).Project;
        Assert.Equal(2, result.Index.Connectors.Values.Count(c => c.Key == "Max" && c.DefaultValue == "0.4"));
        Assert.Equal("5", result.Index.Connectors["other"].DefaultValue);
        Assert.Equal("42", result.Index.Connectors["travel"].DefaultValue);
        Assert.True(result.ToBytes().AsSpan().SequenceEqual(SubgraphCompiler.Compile(result, bound).Project.ToBytes()));
    }

    [Fact]
    public void MissingOrAmbiguousWiredBlocksNeverFallBackToCreation()
    {
        var program = SubgraphTests.Example("shading");
        var empty = new PageCall("Test", "RoomShade", [], []);
        var source = NativeProject.Parse(Encoding.UTF8.GetBytes(Template));
        Assert.Throws<InvalidDataException>(() => WiringMatcher.Import(source, program, empty));
        var generated = Create();
        var original = WiringMatcher.Import(generated, program, empty);
        var xml = XElement.Load(new MemoryStream(generated.ToBytes()));
        var up = xml.Descendants("Co").Single(p => (string?)p.Attribute("U") == "u");
        var down = xml.Descendants("Co").Single(p => (string?)p.Attribute("U") == "v");
        up.Add(new XElement(down.Element("In")!));
        up.SetAttributeValue("Nc", 2);
        var ambiguous = NativeProject.Parse(Encoding.UTF8.GetBytes(xml.ToString()));
        Assert.Empty(ambiguous.Index.Problems);
        Assert.Throws<InvalidDataException>(() => WiringMatcher.Import(ambiguous, program, empty));
        Assert.Throws<InvalidDataException>(() => SubgraphCompiler.Compile(ambiguous, program with { Instances = [original] }));
        Assert.Throws<InvalidDataException>(() => SubgraphCompiler.Compile(source, program with { Instances = [original] }));
    }
}
