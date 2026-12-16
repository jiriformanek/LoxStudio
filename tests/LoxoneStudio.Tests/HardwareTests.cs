using System.Text;
using System.Xml.Linq;
using LoxoneStudio.Loxone;
using LoxoneStudio.Core;

namespace LoxoneStudio.Tests;

public class HardwareTests
{
    private const string Template = """
        <ControlList Version="285"><C Type="Document" U="root">
          <C Type="VirtualIn" U="a" Title="Switch"><Co K="Q" U="aq"/><Co K="Qm" U="aqm"/></C>
          <C Type="VirtualIn" U="b" Title="Switch"><Co K="Q" U="bq"/><Co K="Qm" U="bqm"/></C>
          <C Type="VirtualOut" U="host" Title="Group">
            <C Type="VirtualOutCmd" U="relay" Title="Light" CmdOn='opaque&#13;&#10;'>
              <Co K="I" U="lamp" Extra="a>b"/></C>
          </C>
          <C Type="VirtualOutCmd" U="occupied" Title="Used"><Co K="I" U="busy" Nc="1"><In Input="bq"/></Co></C>
          <C Type="Page" U="page" Title="A"><!-- empty --></C>
          <C Type="Page" U="second" Title="B"><!-- empty --></C>
        </C></ControlList>
        """;

    private static NativeProject Source(string text = Template) => NativeProject.Parse(Encoding.UTF8.GetBytes(text));
    private static PageCall Call(string page = "A") => new(page, "Direct",
        new() { ["trigger"] = new("VirtualIn", "AQ", DeviceId: "a") },
        new() { ["light"] = new("VirtualOutCmd", "AI", DeviceId: "relay") });

    private static SubgraphProgram Program(params PageCall[] pages) => new(new()
    {
        ["Direct"] = new(new() { ["trigger"] = SignalKind.Boolean }, new() { ["light"] = SignalKind.Boolean },
            [], [new("in.trigger", "out.light")])
    }, pages);

    [Fact]
    public void ListsLeafDevicesByDirectionIncludingUnusedCommandsAndDuplicateTitles()
    {
        var catalog = Source().Hardware;
        var inputs = catalog.Choices("A", true, null);
        Assert.Equal(2, inputs.Count);
        Assert.Equal(new[] { "a", "b" }, inputs.Select(c => c.Binding.DeviceId));
        Assert.All(inputs, c => Assert.True(c.Channel.Virtual && c.Channel.Input));
        var outputs = catalog.Choices("A", false, null);
        Assert.Equal("relay", Assert.Single(outputs, o => o.Unavailable == null).Binding.DeviceId);
        Assert.Equal("occupied", Assert.Single(outputs, o => o.Unavailable != null).Binding.DeviceId);
        Assert.Throws<InvalidDataException>(() => catalog.Choices("missing", true, null));
    }

    [Fact]
    public void CreatesNativeReferencesAndPreservesOpaqueCommandBytes()
    {
        var source = Source();
        var program = Program(Call());
        var result = SubgraphCompiler.Compile(source, program).Project;
        Assert.Empty(result.Index.Problems);
        var input = Assert.Single(result.Index.Objects.Values, o => o.Type == "InputRef");
        var output = Assert.Single(result.Index.Objects.Values, o => o.Type == "OutputRef");
        Assert.Equal("a", input.ReferenceId);
        Assert.Equal("relay", output.ReferenceId);
        var links = result.Index.Connections;
        Assert.Contains(links, l => l.Source.Id == "aq" && l.Target.Key == "AI" && l.Target.ObjectId == input.Id);
        Assert.Contains(links, l => l.Source.Id == "aqm" && l.Target.Key == "I" && l.Target.ObjectId == input.Id);
        Assert.Contains(links, l => l.Source.ObjectId == input.Id && l.Target.ObjectId == output.Id);
        Assert.Contains(links, l => l.Source.ObjectId == output.Id && l.Target.Id == "lamp");
        Assert.Contains("CmdOn='opaque&#13;&#10;'", Encoding.UTF8.GetString(result.ToBytes()));
        Assert.Equal(result.ToBytes(), SubgraphCompiler.Compile(result, program).Project.ToBytes());
        Assert.Equal(Encoding.UTF8.GetBytes(Template), source.ToBytes());
    }

    [Theory]
    [InlineData("occupied")]
    [InlineData("missing")]
    [InlineData("wrong direction")]
    [InlineData("foreign slot")]
    [InlineData("duplicate")]
    public void RejectsConflictingOrStaleSelections(string problem)
    {
        var call = Call();
        switch (problem)
        {
            case "occupied": call.Outputs["light"] = new("VirtualOutCmd", "AI", DeviceId: "occupied"); break;
            case "missing": call.Inputs["trigger"] = new("VirtualIn", "AQ", DeviceId: "missing"); break;
            case "wrong direction": call.Inputs["trigger"] = new("VirtualOutCmd", "AQ", DeviceId: "relay"); break;
            case "foreign slot": call.Inputs["trigger"] = new("VirtualIn", "AQ", "second", "a"); break;
        }
        var plan = problem == "duplicate" ? Program(call, Call("B")) : Program(call);
        Assert.Throws<InvalidDataException>(() => SubgraphCompiler.Compile(Source(), plan));
    }

    [Fact]
    public void RefusesToChangeASharedInputReference()
    {
        var created = SubgraphCompiler.Compile(Source(), Program(Call())).Project;
        var reference = created.Index.Objects.Values.Single(o => o.Type == "InputRef");
        var driver = created.Index.Connectors.Values.Single(p => p.ObjectId == reference.Id && p.Key == "AQ");
        var source = Source(Encoding.UTF8.GetString(created.ToBytes()).Replace("Title=\"B\"><!-- empty -->",
            $"Title=\"B\"><C U=\"unrelated\" Type=\"Not\"><Co U=\"other\" K=\"I\"><In Input=\"{driver.Id}\"/></Co></C>"));
        var call = Call();
        call.Inputs["trigger"] = new("VirtualIn", "AQ", reference.Id, "b");
        var ex = Assert.Throws<InvalidDataException>(() => SubgraphCompiler.Compile(source, Program(call)));
        Assert.Contains("shared input", ex.Message);
    }
}

public partial class SampleTests
{
    [SampleFact]
    public void ReplacingMemoryWithVirtualInputMovesConsumersToTheCorrectPin()
    {
        var source = NativeProject.Load(SamplePath!);
        var plan = SubgraphTests.Example("lighting");
        var room = plan.Instances.Single(p => p.Page == "202");
        var choices = source.Hardware.Choices(room.Page, true, room.Inputs["motion"]);
        var memory = Assert.Single(choices, x => x.Selected);
        Assert.Equal("Q", memory.Binding.Pin);
        var replacement = choices.First(x => x.Channel.Type == "VirtualIn" && !x.Channel.Analog);
        Assert.Equal(memory.Binding.Id, replacement.Binding.Id);
        Assert.Equal("AQ", replacement.Binding.Pin);
        room.Inputs["motion"] = replacement.Binding;
        var result = SubgraphCompiler.Compile(source, plan).Project;
        var output = Assert.Single(result.Index.Connections, c => c.Source.ObjectId == memory.Binding.Id);
        Assert.Equal("AQ", output.Source.Key);
        Assert.Equal("Pulse 202", result.Index.Objects[output.Target.ObjectId].Title);
        Assert.Equal(replacement.Channel.Id, result.Index.Objects[memory.Binding.Id!].ReferenceId);
        Assert.Empty(result.Index.Problems);
    }

    [SampleFact]
    public void VisualSelectionsRoundTripAndRebindOnlyRequestedChannels()
    {
        var project = NativeProject.Load(SamplePath!);
        var program = SubgraphTests.Example("lighting");
        var before = SubgraphCompiler.Compile(project, program).Project;
        var catalog = project.Hardware;
        foreach (var call in program.Instances)
        {
            foreach (var map in new[] { call.Inputs, call.Outputs })
                foreach (var (name, value) in map.ToArray())
                    map[name] = Assert.Single(catalog.Choices(call.Page, map == call.Inputs, value), c => c.Selected).Binding;
        }
        Assert.Equal(before.ToBytes(), SubgraphCompiler.Compile(project, program).Project.ToBytes());
        var room = program.Instances[0];
        var old = room.Outputs["lamp"];
        var inputs = catalog.Choices(room.Page, true, room.Inputs["button"]);
        var virtualInput = inputs.First(i => i.Channel.Type == "VirtualIn" && !i.Channel.Analog);
        var http = catalog.Choices(room.Page, true, room.Inputs["motion"]).First(i => i.Channel.Type == "VirtualHttpInCmd");
        var commands = catalog.Choices(room.Page, false, old).Where(c => c.Channel.Type == "VirtualOutCmd").ToArray();
        Assert.Contains(commands, c => c.Unavailable != null);
        var command = commands.First(c => c.Unavailable == null);
        room.Inputs["button"] = virtualInput.Binding;
        room.Inputs["motion"] = http.Binding;
        room.Outputs["lamp"] = command.Binding;
        var saved = SubgraphProgram.Parse(program.ToJson());
        var result = SubgraphCompiler.Compile(project, saved).Project;
        Assert.Empty(result.Index.Problems);
        Assert.Equal(before.Index.Objects.Count, result.Index.Objects.Count);
        Assert.Equal(before.Index.Connectors.Count, result.Index.Connectors.Count);
        Assert.Equal(before.Index.Connections.Count, result.Index.Connections.Count);
        Assert.Equal(command.Channel.Id, result.Index.Objects[old.Id!].ReferenceId);
        Assert.DoesNotContain(result.Index.Connections, c => c.Target.ObjectId == old.DeviceId);
        Assert.Contains(result.Index.Connections, c => c.Target.ObjectId == command.Channel.Id && c.Source.ObjectId == old.Id);
        Assert.Contains(result.Index.Connections, c => c.Source.ObjectId == virtualInput.Channel.Id &&
            c.Source.Key == "Qm" && c.Target.ObjectId == virtualInput.Binding.Id);
        Assert.Contains(result.Index.Connections, c => c.Source.ObjectId == http.Channel.Id &&
            c.Source.Key == "AQ" && c.Target.ObjectId == http.Binding.Id);
        var beforeXml = XDocument.Load(new MemoryStream(before.ToBytes()));
        var afterXml = XDocument.Load(new MemoryStream(result.ToBytes()));
        XElement Page202(XDocument doc) => doc.Descendants("C").Single(n =>
            (string?)n.Attribute("Type") == "Page" && (string?)n.Attribute("Title") == "202");
        Assert.True(XNode.DeepEquals(Page202(beforeXml), Page202(afterXml)));
        Assert.True(result.ToBytes().AsSpan().SequenceEqual(SubgraphCompiler.Compile(result, saved).Project.ToBytes()));
    }
}
