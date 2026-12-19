using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using LoxoneStudio.Loxone;

namespace LoxoneStudio.Tests;

public class ShadingTests
{
    [Fact]
    public void PropertyChoicesPreserveConfigCodesAndQuantitiesUseSuffixes()
    {
        var properties = ShadingSettings.Fields;
        Assert.Equal("36 s", properties["TimeEnd"].Format("36"));
        Assert.Equal("90°", properties["Dir"].Format("90"));
        Assert.Equal("-30 min", properties["SSoff"].Format("-30"));
        Assert.Equal("60 mm", properties["Space"].Format("60"));
        Assert.All(properties.Values, property => Assert.False(string.IsNullOrWhiteSpace(property.Help)));
        foreach (var (key, count) in new Dictionary<string, int>
            { ["Type"] = 7, ["WP"] = 3, ["AutoShadeEnd"] = 4, ["AutMode"] = 4, ["Rdd"] = 2 })
        {
            var field = properties[key];
            Assert.Equal(Enumerable.Range(0, count), field.Options!.Keys);
            foreach (int code in field.Options.Keys) field.Validate(key, code);
            Assert.Throws<InvalidDataException>(() => field.Validate(key, count));
            Assert.Throws<InvalidDataException>(() => field.Validate(key, .5m));
        }
    }

    [Fact]
    public void RoomShadeExposesTwoButtonInputsAndTwoMotorOutputsWithInheritedConfig()
    {
        var program = SubgraphTests.Example("shade-control");
        var room = program.Functions["Room Shade"];
        Assert.Equal(["up", "down", "wind protection", "wake", "wakeReset", "wakePermitted", "wakeEnabled", "wakeWeatherOpen"], room.Inputs.Keys);
        Assert.Equal(["motorUp", "motorDown"], room.Outputs.Keys);
        var spec = Primitive.Get("AutoJalousie");
        Assert.Equal(23, spec.Parameters.Count);
        Assert.Equal(16, spec.Block.Inputs.Count);
        Assert.Equal(15, Primitive.Get("CentralShade").Block.Inputs.Count);
        Assert.All(spec.Parameters.Keys, key => Assert.True(room.Parameters[key].Inherit));
        var pins = spec.Block.Inputs.Concat(spec.Block.Outputs).Select(f => f.Name).Concat(spec.Parameters.Keys);
        var source = NativeProject.Parse(Encoding.UTF8.GetBytes($"""
            <ControlList Version="285"><C Type="Document" U="root"><C Type="Page" Title="A" U="p">
              <C Type="InputRef" Ref="a" U="s"><Co K="Q" U="up"/><Co K="AQ" U="down"/></C>
              <C Type="DigitalIn" U="a"/>
              <C Type="AutoJalousie" U="blind">
                {string.Concat(pins.Select(key => new XElement("Co", new XAttribute("K", key), new XAttribute("U", key),
                    key == "TimeEnd" ? new XAttribute("Def", "36") : null)))}
              </C>
              <C Type="CentralShade" U="group" rec="blind"/>
              <C Type="Sink" U="motor"><Co K="I1" U="raise"><In Input="OutputUp"/></Co>
                <Co K="I2" U="lower"><In Input="OutputDown"/></Co></C>
            </C></C></ControlList>
            """));
        var design = new PageDesign();
        var node = design.Nodes["room"] = new(Call: "Room Shade");
        design.Adoptions["room"] = new() { ["root.blind"] = "blind" };
        design.Feeds["room.in.up"] = new([], ["up"]);
        design.Feeds["room.in.down"] = new([], ["down"]);
        program = program with { Pages = new() { ["p"] = design } };
        NativeProject Compile() => SubgraphCompiler.Compile(source, SubgraphProgram.Parse(program.ToJson())).Project;
        var first = Compile();
        Assert.Empty(first.Index.Problems);
        Assert.DoesNotContain(first.Index.Objects.Values, b => b.Type == "RSFlipFlop");
        Assert.Equal("36", first.Index.Connectors["TimeEnd"].DefaultValue);
        Assert.Null(first.Index.Connectors["TimeEndDown"].DefaultValue);
        Assert.Contains(first.Index.Connections, c => c.Source.Id == "OutputUp" && c.Target.Id == "raise");
        Assert.Contains(first.Index.Connections, c => c.Source.Id == "OutputDown" && c.Target.Id == "lower");
        foreach (var target in new[] { "InputTriggerUp", "InputTriggerDown", "EndUp", "EndDown", "Shade", "AutoShade", "ReactAutoShade" })
            Assert.Single(first.Index.Connections, c => c.Target.Id == target);
        var roundTrip = BlueprintCode.Read(program, "Room Shade", BlueprintCode.Write(program, "Room Shade"));
        Assert.Equal(first.ToBytes(), SubgraphCompiler.Compile(source, roundTrip).Project.ToBytes());
        node.Args["TimeEnd"] = JsonSerializer.SerializeToElement(47.5);
        Assert.Equal("TimeEnd default", Assert.Single(first.CompareTo(Compile())).Change);
        node.Args.Clear();
        foreach (var key in spec.Parameters.Keys) node.Args[key] = JsonSerializer.SerializeToElement(1);
        Assert.Equal(23, first.CompareTo(Compile()).Count);
        node.Args["Dir"] = JsonSerializer.SerializeToElement(400);
        Assert.Throws<InvalidDataException>(() => Compile());
        node.Args.Clear();
        design.ShadeGroups = new() { ["group"] = [] };
        Assert.Equal("Assigned blinds", Assert.Single(first.CompareTo(Compile())).Change);
        design.ShadeGroups["group"] = ["group"];
        Assert.Throws<InvalidDataException>(() => Compile());
    }

    [Theory]
    [InlineData("up", 1, "stepUp")]
    [InlineData("down", 1, "stepDown")]
    [InlineData("up", 2, "horizontalShade")]
    [InlineData("down", 2, "automaticMode")]
    [InlineData("up", 3, "morning")]
    [InlineData("down", 3, "")]
    [InlineData("up", 0, "fullyUp")]
    [InlineData("down", 0, "fullyDown")]
    public void ButtonPairEmitsOneCommand(string direction, int clicks, string command)
    {
        var call = new PageCall("Test", "ShadeControl", [], []);
        call.Args["hold"] = JsonSerializer.SerializeToElement(0.35m);
        var program = SubgraphTests.Example("shade-control") with { Instances = [call] };
        var buttons = SubgraphCompiler.Preview(program, true).Single().Blocks.Where(b => b.NativeType == "LongClick").ToArray();
        Assert.Equal(2, buttons.Length);
        Assert.All(buttons, b => Assert.Equal(0.35m, b.Settings["Max"].GetDecimal()));
        var sim = new GraphSimulation(program);
        var ports = program.Functions["ShadeControl"].Outputs.Keys;
        Assert.Equal(7, ports.Count);
        void Check(string active = "")
        {
            foreach (var pin in ports)
                Assert.Equal(active == pin ? 1m : 0m, sim.Read(0, "root.out." + pin));
        }
        void Press(int value) => sim.Apply((0, "root.in." + direction, value));
        if (clicks == 0)
        {
            Press(1);
            sim.Advance(0.34m);
            Check();
            sim.Advance(0.01m);
            Check(command);
            sim.Advance(0.3m);
            Check();
            Press(0);
        }
        else
        {
            for (int i = 0; i < clicks; i++)
            {
                Press(1);
                sim.Advance(0.05m);
                Press(0);
                sim.Advance(0.12m);
                Check();
            }
            sim.Advance(0.38m);
            Check(command);
        }
        sim.Advance(0.1m);
        Check();
        sim.Advance(0.4m);
        Check();
    }

    [Fact]
    public void AutomaticModeLatchesAndReactivatesAfterDelay()
    {
        var program = SubgraphTests.Example("shade-control") with { Instances = [new("Test", "ShadeAuto", [], [])] };
        var sim = new GraphSimulation(program);
        sim.Apply((0, "root.in.enable", 1));
        sim.Apply((0, "root.in.enable", 0));
        Assert.Equal(1, sim.Read(0, "root.out.autoRequest"));
        Assert.Equal(0, sim.Read(0, "root.out.reactivate"));
        sim.Advance(1);
        Assert.Equal(1, sim.Read(0, "root.out.reactivate"));
        sim.Advance(10);
        Assert.Equal(0, sim.Read(0, "root.out.reactivate"));
        sim.Apply((0, "root.in.reset", 1));
        Assert.Equal(0, sim.Read(0, "root.out.autoRequest"));
    }

    [Fact]
    public void WakeWaitsForPermissionAndResetClearsTheRememberedRequest()
    {
        var program = SubgraphTests.Example("shade-control") with { Instances = [new("Test", "ShadeWake", [], [])] };
        var simulation = new GraphSimulation(program);
        decimal Pulse() => simulation.Read(0, "root.out.pulse");
        simulation.Apply((0, "root.in.wake", 1));
        simulation.Apply((0, "root.in.wake", 0));
        simulation.Advance(10);
        Assert.Equal(0, Pulse());
        simulation.Restart(true);
        simulation.Apply((0, "root.in.permitted", 1));
        Assert.Equal(1, Pulse());
        simulation.Advance(0.49m);
        Assert.Equal(1, Pulse());
        simulation.Advance(0.01m);
        Assert.Equal(0, Pulse());
        simulation.Apply((0, "root.in.reset", 1), (0, "root.in.permitted", 0));
        simulation.Apply((0, "root.in.reset", 0), (0, "root.in.permitted", 1));
        Assert.Equal(0, Pulse());
    }

    [Fact]
    public void RoomShadeMorningWaitsForPermissionAndWindSafetyAndRespectsRoomSwitch()
    {
        var program = SubgraphTests.Example("shade-control");
        var instance = new PageCall("Test", "Room Shade", [], []);
        program = program with { Instances = [instance] };
        var off = SubgraphCompiler.Preview(program, true).Single();
        Assert.Contains("wake", off.InactiveInputs);
        Assert.DoesNotContain(off.Blocks, b => b.Path.StartsWith("root.morning."));
        Assert.StartsWith("root.buttons.", Assert.Single(off.Wires, w => w.To == "root.blind.in.EndUp").From);
        instance.Args["EnableWake"] = JsonSerializer.SerializeToElement(true);
        instance.Args["MorningPosition"] = JsonSerializer.SerializeToElement(1);
        instance.Args["UseWakeSwitch"] = JsonSerializer.SerializeToElement(true);
        instance.Args["UseWindProtection"] = JsonSerializer.SerializeToElement(true);
        var sim = new GraphSimulation(program);
        decimal Raise() => sim.Read(0, "root.blind.in.EndUp");
        void Set(string pin, int value) => sim.Apply((0, "root.in." + pin, value));
        Set("wake", 1);
        Set("wake", 0);
        Set("wakeEnabled", 1);
        Set("wakePermitted", 1);
        Assert.Equal(0, Raise());
        Set("wakePermitted", 0);
        Set("wind protection", 1);
        Set("wake", 1);
        Set("wake", 0);
        Set("wakePermitted", 1);
        Assert.Equal(0, Raise());
        Set("wakeEnabled", 0);
        Set("wind protection", 0);
        Assert.Equal(0, Raise());
        Set("wakeEnabled", 1);
        Assert.Equal(1, Raise());
        sim.Advance(0.5m);
        Assert.Equal(0, Raise());
        Set("wakeReset", 1);
        Set("wakeReset", 0);
        Set("wakePermitted", 0);
        Set("wakePermitted", 1);
        Assert.Equal(0, Raise());
        Assert.Equal(0, sim.Read(0, "root.blind.in.EndDown"));
    }

    [Theory]
    [InlineData(0, 0, 0, 1)]
    [InlineData(1, 0, 1, 0)]
    [InlineData(2, 0, 0, 1)]
    [InlineData(2, 1, 1, 0)]
    public void MorningPositionSelectsOneCommandAndSamplesWeather(int mode, int weather, int raise, int horizontal)
    {
        var program = SubgraphTests.Example("shade-control");
        var instance = new PageCall("Test", "Room Shade", [], []);
        program = program with { Instances = [instance] };
        instance.Args["EnableWake"] = JsonSerializer.SerializeToElement(true);
        if (mode != 0) instance.Args["MorningPosition"] = JsonSerializer.SerializeToElement(mode);
        var sim = new GraphSimulation(program);
        var graph = sim.Pages.Single();
        Assert.Equal(mode == 2, graph.Blocks.Any(b => b.Path == "root.morningPosition.sample"));
        Assert.Equal(mode != 2, graph.InactiveInputs.Contains("wakeWeatherOpen"));
        sim.Apply((0, "root.in.wakePermitted", 1), (0, "root.in.wakeWeatherOpen", weather));
        sim.Apply((0, "root.in.wake", 1));
        sim.Apply((0, "root.in.wake", 0));
        if (mode == 2)
        {
            // Weather changes before the delayed command. The sample taken at
            // release determines the position for the entire pulse.
            sim.Apply((0, "root.in.wakeWeatherOpen", 1 - weather));
            sim.Advance(0.1m);
        }
        Assert.Equal(raise, sim.Read(0, "root.blind.in.EndUp"));
        Assert.Equal(horizontal, sim.Read(0, "root.blind.in.Shade"));
        sim.Advance(0.5m);
        Assert.Equal(0, sim.Read(0, "root.blind.in.EndUp"));
        Assert.Equal(0, sim.Read(0, "root.blind.in.Shade"));
        instance.Args["MorningPosition"] = JsonSerializer.SerializeToElement(3);
        Assert.Throws<InvalidDataException>(() => SubgraphCompiler.Preview(program, true));
    }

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
