using LoxoneStudio.Core;
using LoxoneStudio.Loxone;

namespace LoxoneStudio.Tests;

public class PublishedSignalTests
{
    [Theory]
    [InlineData("HVACController", "OutHeat1", true)]
    [InlineData("IRoomcontrol", "Q", true)]
    [InlineData("IRoomcontrol", "Q", false)]
    public void FloorHeatingRetainsTheNativeLimitAndTariffLock(string controller, string output, bool alreadyLocked)
    {
        string highDriver = alreadyLocked ? "<In Input=\"highOut\"/>" : "";
        var source = NativeProject.Parse(System.Text.Encoding.UTF8.GetBytes($$"""
            <ControlList Version="285"><C Type="Document" U="root">
              <C Type="ConstantCaption" U="constants" Title="Constants">
                <C Type="Constant" U="constant" Title="Floor limit" Analog="true" AnalogConstant="33"><Co K="AQ" U="limit"/></C>
              </C>
              <C Type="Page" U="service" Title="Service">
                <C Type="Memory" U="tariffMemory" Title="High tariff" Tp="0"><Co K="Input" U="write"/><Co K="AQ" U="stored"/><Co K="Q" U="tariff"/></C>
              </C>
              <C Type="Page" U="room" Title="101">
                <C Type="InputRef" U="max" Ref="constant" Analog="true" LinkRefType="17"><Co K="AI" U="maxIn"><In Input="limit"/></Co><Co K="AQ" U="maxOut"/></C>
                <C Type="InputRef" U="high" Ref="tariffMemory" LinkRefType="320"><Co K="AI" U="highIn"><In Input="stored"/></Co><Co K="Q" U="highOut"/></C>
                <C Type="Greater" U="comparison"><Co K="Input1" U="floorIn"><In Input="maxOut"/></Co><Co K="Input2" U="maximum"><In Input="maxOut"/></Co><Co K="Q" U="overheat"/></C>
                <C Type="{{controller}}" U="heater"><Co K="Stop" U="stopIn" Nc="{{(alreadyLocked ? 2 : 1)}}"><In Input="overheat"/>{{highDriver}}</Co><Co K="{{output}}" U="heat"/></C>
              </C>
              <C Type="Page" U="another" Title="Other"><C Type="Greater" U="otherComparison"><Co K="Input1" U="otherIn"/><Co K="Input2" U="otherLimit"/><Co K="Q" U="otherQ"/></C></C>
            </C></ControlList>
            """));
        var graph = new Subgraph(new() { ["floor"] = SignalKind.Number, ["limit"] = SignalKind.Number, ["highTariff"] = SignalKind.Boolean },
            new() { ["heat"] = SignalKind.Boolean }, new()
            {
                ["limit"] = new("Greater"),
                ["block"] = new("Or"),
                ["source"] = new(controller)
            },
            [new("in.floor", "limit.in.Input1"), new("in.limit", "limit.in.Input2"),
             new("limit.out.Q", "block.in.I1"), new("in.highTariff", "block.in.I2"),
             new("block.out.Q", "source.in.Stop"), new("source.out." + output, "out.heat")])
        { PublishedInputs = new() { ["limit"] = "limit", ["highTariff"] = "tariff" } };
        var design = new PageDesign();
        design.Nodes.Add("floorHeating", new(Call: "Floor Heating"));
        design.Adoptions.Add("floorHeating", new() { ["root.limit"] = "comparison", ["root.block"] = "@combine", ["root.source"] = "heater" });
        design.Feeds.Add("floorHeating.in.floor", new(["maxOut"], ["maxOut"]));
        var program = new SubgraphProgram(new() { ["Floor Heating"] = graph }, [])
        {
            PublishedSignals = new()
            {
                ["limit"] = new("Floor limit", "Heating", "", "constants", SignalKind.Number),
                ["tariff"] = new("High tariff", "Energy", "", "service", SignalKind.Boolean)
            },
            Pages = new() { ["room"] = design }
        };
        var compiled = PageCompiler.Build(source, program, false).Build.Project;
        if (alreadyLocked) Assert.Empty(source.CompareTo(compiled));
        Assert.Equal(new[] { "overheat", "highOut" }, compiled.Hardware.Drivers("stopIn").Select(w => w.Source.Id));
        Assert.DoesNotContain(compiled.Index.Objects.Values, o => o.Type == "Or");

        // A per-call maximum replaces only the wired comparator operand.
        // Both controller generations retain the floor and tariff locks.
        graph.Inputs.Remove("limit");
        graph.PublishedInputs!.Remove("limit");
        graph.Parameters["maxFloorTemperature"] = new(SignalKind.Number, System.Text.Json.JsonSerializer.SerializeToElement(33));
        graph.Nodes["limit"].Args["Input2"] = System.Text.Json.JsonSerializer.SerializeToElement("$maxFloorTemperature");
        program.Functions["Floor Heating"] = graph with { Wires = graph.Wires.Where(w => w.From != "in.limit").ToArray() };
        design.Feeds["maximum"] = new(["maxOut"], []);
        design.Nodes["floorHeating"].Args["maxFloorTemperature"] = System.Text.Json.JsonSerializer.SerializeToElement(31.5m);
        var adjusted = PageCompiler.Build(source, program, false).Build.Project;
        Assert.Empty(adjusted.Hardware.Drivers("maximum"));
        Assert.Equal("31.5", adjusted.Index.Connectors["maximum"].DefaultValue);
        Assert.Equal(new[] { "overheat", "highOut" }, adjusted.Hardware.Drivers("stopIn").Select(w => w.Source.Id));

        // A new room uses the native analog constant directly, without
        // allocating an intermediate memory or touching the constant value.
        var next = new PageDesign { Assets = new() { ["asset:max"] = new("", "limit", RoomAsset.Published) } };
        next.Feeds.Add("otherLimit", new([], ["asset:max.out.1"]));
        program.Pages!["another"] = next;
        var reused = PageCompiler.Build(source, program, false).Build.Project;
        var pin = Assert.Single(reused.Hardware.Drivers("otherLimit")).Source;
        var reference = reused.Index.Objects[pin.ObjectId];
        Assert.Equal("constant", reference.ReferenceId);
        Assert.Equal("17", (string?)reused.CopyPage("another").Elements("C").Single(n => (string?)n.Attribute("U") == reference.Id).Attribute("LinkRefType"));
        Assert.Single(reused.Index.Objects.Values, o => o.Type == "Memory");
        Assert.Empty(reused.Index.Problems);
    }

    private static NativeProject Source() => NativeProject.Parse("""
        <ControlList Version="285"><C Type="Document" U="root">
          <C Type="Place" U="office" Title="Office"/>
          <C Type="Page" U="service" Title="Sensors">
            <C Type="Memory" U="pir" Title="Motion" Tp="0">
              <Co K="Input" U="write"/><Co K="AQ" U="stored"/><Co K="Q" U="motion"/>
              <IoData Pr="office" Ugr="keep"/>
            </C>
            <C Type="Memory" U="temp" Tp="1" Title="Air">
              <Co K="Input" U="set"/><Co K="AQ" U="value"/><Co K="Q" U="state"/>
            </C>
            <C Type="Not" U="invert"><Co K="I" U="local"/><Co K="Q" U="output"/></C>
          </C>
          <C Type="Page" U="one" Title="Room">
            <C Type="And" U="logic"><Co K="I1" U="first"/><Co K="I2" U="second"/><Co K="Q" U="out"/></C>
            <C Type="IRoomcontrol" U="thermo"><Co K="Temp" U="reading"/></C>
          </C>
          <C Type="Page" U="two" Title="Hall">
            <C Type="InputRef" U="existing" Ref="pir" LinkRefType="320">
              <Co K="AI" U="ai"><In Input="stored"/></Co><Co K="Q" U="reuse"/>
            </C>
            <C Type="Not" U="gate"><Co K="I" U="third"/><Co K="Q" U="q"/></C>
          </C>
        </C></ControlList>
        """u8);

    private static SubgraphProgram Program() => new([], [])
    {
        PublishedSignals = Source().MemorySignals("service", "EZS"),
        StudioPages = [new("office", "Office", new() { ["one"] = "Main" })
        {
            Items = [
                new("Motion", "Detector") { Id = "pir", Reference = "published:motion" },
                new("Windows", "Window") { Id = "blind", OpenReference = "published:motion", Reference = "up", DownReference = "down" },
                new("Temperature", "Sensor") { Id = "air", Reference = "published:value" }]
        }],
        Pages = new()
        {
            ["one"] = new() { Assets = new() {
                ["asset:m"] = new("office", "pir", "Motion"), ["asset:w"] = new("office", "blind", "Windows"),
                ["asset:t"] = new("office", "air", "Temperature") } },
            ["two"] = new() { Assets = new() { ["asset:p"] = new("", "motion", "Published") } }
        }
    };

    private static NativeProject Build(SubgraphProgram p) =>
        SubgraphCompiler.Compile(Source(), SubgraphProgram.Parse(p.ToJson())).Project;
    private static Connector Driver(NativeProject file, string pin) => Assert.Single(file.Hardware.Drivers(pin)).Source;

    [Fact]
    public void MetadataOnlyUntilUsedAndReusesLocalReference()
    {
        var p = Program();
        Assert.Equal("EZS / Office / Motion", p.PublishedSignals!["motion"].Path);
        Assert.Equal(Source().ToBytes(), Build(p).ToBytes());
        p.Pages!["two"].Feeds.Add("third", new([], ["asset:p.out.1"]));
        var result = Build(p);
        Assert.Equal("reuse", Driver(result, "third").Id);
        Assert.Equal(Source().Index.Objects.Count, result.Index.Objects.Count);
        p.PublishedSignals["motion"] = p.PublishedSignals["motion"] with { Name = "Renamed" };
        Assert.Equal(result.ToBytes(), Build(p).ToBytes());
    }

    [Fact]
    public void SharedContactAndNumericInputUseTypedConfigReferences()
    {
        var p = Program();
        var design = p.Pages!["one"];
        design.Feeds.Add("first", new([], ["asset:m.out.1"]));
        design.Feeds.Add("second", new([], ["asset:w.out.open"]));
        design.Feeds.Add("reading", new([], ["asset:t.out.1"]));
        var result = Build(p);
        Assert.Equal(Driver(result, "first"), Driver(result, "second"));
        Assert.Equal("Q", Driver(result, "first").Key);
        Assert.Equal("AQ", Driver(result, "reading").Key);
        Assert.Equal("temp", result.Index.Objects[Driver(result, "reading").ObjectId].ReferenceId);
        Assert.Equal(2, result.Index.Objects.Values.Count(n => n.Type == "InputRef" && n.PageId == "one"));
        Assert.Equal("true", (string?)result.CopyPage("one").Elements("C").Single(n => (string?)n.Attribute("Ref") == "temp").Attribute("Analog"));
        Assert.Equal(result.ToBytes(), Build(p).ToBytes());
        var items = p.StudioPages![0].Items!;
        items[1] = items[1] with { InvertContact = true };
        var inverted = Build(p);
        var gate = Driver(inverted, "second");
        Assert.Equal("Not", inverted.Index.Objects[gate.ObjectId].Type);
        Assert.Equal(Driver(result, "first"), Driver(inverted, inverted.Hardware.Port(gate.ObjectId, "I")!.Id));
        Assert.Equal(Driver(result, "first"), Driver(inverted, "first"));
    }

    [Fact]
    public void AppOnlyPublicationKeepsItsMemoryButCannotDriveBlueprintLogic()
    {
        var program = Program();
        program.PublishedSignals!["motion"] = program.PublishedSignals["motion"] with { Blueprint = false };
        var result = Build(program);
        Assert.Equal(Source().ToBytes(), result.ToBytes());
        Assert.Equal("published:motion", program.StudioPages![0].Items![1].OpenReference);
        program.Pages!["one"].Feeds["first"] = new([], ["asset:m.out.1"]);
        Assert.Contains("disabling its Blueprint publication", Assert.Throws<InvalidDataException>(() => Build(program)).Message);
    }

    [Fact]
    public void PublicationIdentitySurvivesMovingToAnotherConnectorAndSharingItsSource()
    {
        var program = Program();
        var page = program.Pages!["one"];
        page.Feeds["first"] = new([], ["asset:m.out.1"]);
        program.PublishedSignals!["motion"] = program.PublishedSignals["motion"] with { Source = "output" };
        program.PublishedSignals["second-publication"] = new("Alias", "EZS", "Office", "service", SignalKind.Boolean)
            { Source = "output" };
        page.Assets!["asset:alias"] = new("", "second-publication", "Published");
        page.Feeds["second"] = new([], ["asset:alias.out.1"]);
        var compiled = Build(program);
        var driver = Driver(compiled, "first");
        Assert.Equal(driver, Driver(compiled, "second"));
        var memory = compiled.Index.Objects[driver.ObjectId].ReferenceId!;
        Assert.Equal("output", Driver(compiled, compiled.Hardware.Port(memory, "Input")!.Id).Id);
        Assert.Equal("published:motion", program.StudioPages![0].Items![0].Reference);
    }

    [Fact]
    public void DirectSourceNeedsNoStorageLocallyAndOneMemoryAcrossPages()
    {
        var p = Program();
        p.PublishedSignals!["output"] = new("Demand", "Heating", "", "service", SignalKind.Boolean);
        var design = p.Pages!["service"] = new() { Assets = new() { ["asset:source"] = new("", "motion", "Published") } };
        design.Feeds["local"] = new([], ["asset:source.out.1"]);
        Assert.Equal("motion", Driver(Build(p), "local").Id);
        p.Pages["two"].Assets!["asset:x"] = new("", "output", "Published");
        p.Pages["two"].Feeds["third"] = new([], ["asset:x.out.1"]);
        p.Pages["one"].Assets!["asset:y"] = new("", "output", "Published");
        p.Pages["one"].Feeds["first"] = new([], ["asset:y.out.1"]);
        var result = Build(p);
        var storage = Assert.Single(result.Index.Objects.Values, n => n.Type == "Memory" && n.Title == "Demand");
        Assert.Equal("output", Driver(result, result.Hardware.Port(storage.Id, "Input")!.Id).Id);
        Assert.Equal(2, result.Index.Objects.Values.Count(n => n.ReferenceId == storage.Id));
        Assert.Empty(result.Index.Problems);
    }

    [Fact]
    public void FunctionDefaultsResolveAcrossPagesAndNestedCallsWithOverrides()
    {
        var program = Program();
        program.PublishedSignals!["output"] = new("Alternative", "House", "", "service", SignalKind.Boolean);
        var inner = new Subgraph(new() { ["motion"] = SignalKind.Boolean }, new() { ["value"] = SignalKind.Boolean },
            new() { ["not"] = new("Not") }, [new("in.motion", "not.in.I"), new("not.out.Q", "out.value")])
        { PublishedInputs = new() { ["motion"] = "motion" } };
        program.Functions.Add("Inner", inner);
        program.Functions.Add("Outer", new([], new() { ["value"] = SignalKind.Boolean }, new() { ["inner"] = new(Call: "Inner") },
            [new("inner.out.value", "out.value")]));
        var design = program.Pages!["two"];
        design.Nodes.Add("default", new(Call: "Inner"));
        design.Nodes.Add("nested", new(Call: "Outer"));
        design.Nodes.Add("alternative", new(Call: "Inner") { PublishedOverrides = new() { ["motion"] = "output" } });
        design.Nodes.Add("local", new(Call: "Inner") { PublishedOverrides = new() { ["motion"] = "" } });
        design.Feeds.Add("local.in.motion", new([], ["q"]));
        var result = PageCompiler.Build(Source(), program, false);
        var calls = result.Calls["two"].ToDictionary(c => c.Id);
        string DriverFor(string id, string path) => Driver(result.Build.Project, result.Build.Project.Hardware.Port(calls[id].Blocks[path], "I")!.Id).Id;
        Assert.Equal("reuse", DriverFor("default", "root.not"));
        Assert.Equal("reuse", DriverFor("nested", "root.inner.not"));
        Assert.Equal("q", DriverFor("local", "root.not"));
        var alternate = result.Build.Project.Index.Connectors[DriverFor("alternative", "root.not")];
        var memory = result.Build.Project.Index.Objects[result.Build.Project.Index.Objects[alternate.ObjectId].ReferenceId!];
        Assert.Equal("output", Driver(result.Build.Project, result.Build.Project.Hardware.Port(memory.Id, "Input")!.Id).Id);
        Assert.Equal(result.Build.Project.ToBytes(), Build(program).ToBytes());
        var text = BlueprintCode.Write(program, "Inner");
        Assert.Equal("motion", BlueprintCode.Read(program, "Inner", text).Functions["Inner"].PublishedInputs!["motion"]);
        // A nested override can also supply an ordinary input on its parent.
        program.Functions["Outer"] = program.Functions["Outer"] with
        {
            Inputs = new() { ["manual"] = SignalKind.Boolean },
            Nodes = new() { ["inner"] = new(Call: "Inner") { PublishedOverrides = new() { ["motion"] = "" } } },
            Wires = [new("in.manual", "inner.in.motion"), new("inner.out.value", "out.value")]
        };
        design.Feeds.Add("nested.in.manual", new([], ["q"]));
        var nested = PageCompiler.Build(Source(), program, false);
        var nestedCall = nested.Calls["two"].Single(c => c.Id == "nested");
        Assert.Equal("q", Driver(nested.Build.Project, nested.Build.Project.Hardware.Port(nestedCall.Blocks["root.inner.not"], "I")!.Id).Id);
    }

    [Fact]
    public void PublishedDefaultsWorkForHardwareInstancesAndArePrunedWhenDisabled()
    {
        var program = Program();
        var fn = new Subgraph(new() { ["motion"] = SignalKind.Boolean }, [],
            new() { ["not"] = new("Not") { When = new("Use", true) } }, [new("in.motion", "not.in.I")])
        { PublishedInputs = new() { ["motion"] = "motion" }, Parameters = new() { ["Use"] = new(SignalKind.Boolean, System.Text.Json.JsonSerializer.SerializeToElement(true)) } };
        program.Functions.Add("UsesSignal", fn);
        var instance = new PageCall("Hall", "UsesSignal", [], []);
        program = program with { Instances = [instance] };
        var build = PageCompiler.Build(Source(), program, false);
        var call = build.Calls["two"].Single();
        Assert.Equal("reuse", Driver(build.Build.Project, build.Build.Project.Hardware.Port(call.Blocks["root.not"], "I")!.Id).Id);
        instance.Args["Use"] = System.Text.Json.JsonSerializer.SerializeToElement(false);
        Assert.Equal(Source().ToBytes(), Build(program).ToBytes());
        program.PublishedSignals!.Remove("motion");
        Assert.Throws<InvalidDataException>(() => Build(program));
    }

    [Fact]
    public void PublishedDefaultCanBeForwardedWithoutGeneratingALogicBlock()
    {
        var program = Program();
        program.Functions.Add("Forward", new(new() { ["source"] = SignalKind.Boolean }, new() { ["value"] = SignalKind.Boolean }, [],
            [new("in.source", "out.value")]) { PublishedInputs = new() { ["source"] = "motion" } });
        var page = program.Pages!["two"];
        page.Nodes.Add("forward", new(Call: "Forward"));
        page.Feeds.Add("third", new([], ["forward.out.value"]));
        var result = Build(program);
        Assert.Equal("reuse", Driver(result, "third").Id);
        Assert.Equal(Source().Index.Objects.Count, result.Index.Objects.Count);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("wrongKind")]
    [InlineData("notOutput")]
    [InlineData("conflict")]
    [InlineData("removed")]
    [InlineData("numberOnBoolean")]
    public void InvalidBindingsFailBeforeExport(string scenario)
    {
        var p = Program();
        var signals = p.PublishedSignals!;
        switch (scenario)
        {
            case "missing": signals.Remove("motion"); break;
            case "wrongKind": signals["motion"] = signals["motion"] with { Type = SignalKind.Number }; break;
            case "notOutput": signals.Add("local", new("Input", "N", "", "service", SignalKind.Boolean)); break;
            case "conflict": signals["value"] = new("Motion", "EZS", "Office", "service", SignalKind.Number); break;
            case "removed": p.Pages!["service"] = new() { Removed = new() { ["temp"] = "Memory" } }; break;
            case "numberOnBoolean": p.Pages!["one"].Feeds.Add("first", new([], ["asset:t.out.1"])); break;
        }
        Assert.Throws<InvalidDataException>(() => Build(p));
    }
}
