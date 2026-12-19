using LoxoneStudio.Core;
using LoxoneStudio.Loxone;
using Xunit;

namespace LoxoneStudio.Tests;

public sealed class RoomMappingTests
{
    [Fact]
    public void RoomLightAssetPreservesAnExistingNumericRelayWire()
    {
        var source = NativeProject.Parse("""
            <ControlList Version="285"><C Type="Document" U="root">
              <C Type="Actor" U="relay"/>
              <C Type="Page" U="page" Title="102">
                <C Type="LightController" U="controller"><Co K="AQ1" U="old"/><Co K="AQ2" U="other"/></C>
                <C Type="OutputRef" Ref="relay" U="output"><Co K="AI" U="input" Nc="1"><In Input="old"/></Co></C>
              </C>
            </C></ControlList>
            """u8);
        var item = new RoomItem("Lights", "Lamp") { Reference = "output" };
        var room = new StudioPage("room/102", "Hall", new() { ["page"] = "Main" }) { Items = [item] };
        var design = new PageDesign { Assets = new() { ["asset:light"] = new(room.Id, item.Id, item.Kind) } };
        design.Feeds.Add("asset:light.in.signal", new(["old"], ["old"]));
        var program = new SubgraphProgram([], []) { StudioPages = [room], Pages = new() { ["page"] = design } };
        Assert.Empty(source.CompareTo(PageCompiler.Build(source, program, false).Build.Project));
        design.Feeds["asset:light.in.signal"] = new(["old"], ["other"]);
        Assert.Contains("analog output", Assert.Throws<InvalidDataException>(() => PageCompiler.Build(source, program, false)).Message);
    }

    [Fact]
    public void MappingInputAutomaticallyGeneratesTheNativeControllerBank()
    {
        var graph = new Subgraph([], [], new() { ["controller"] = new("LightController2") }, [])
        { MappingInput = new("Lighting mapping", MappingType.Lighting) };
        var program = new SubgraphProgram(new() { ["Room"] = graph }, []);
        graph = MappingExpansion.AutoConfigure(program, graph, "mapping", MappingType.Lighting);
        Assert.Equal(8, MappingExpansion.Find(graph)!.Value.Expansion.Sources["Toggle"].Length);
        Assert.Equal(20, MappingExpansion.Find(graph)!.Value.Expansion.Targets.Length);
        graph = DirectLightingMapping.Connect(program, graph, "controller");
        Assert.NotNull(DirectLightingMapping.Find(program, graph));
        Assert.Equal(29, graph.Wires.Count);
        Assert.Equal("Lighting mapping", graph.MappingInput!.Name);
    }

    [Fact]
    public void CustomMappingTypeExpandsGroupedTargetsAndSharedCommands()
    {
        var source = NativeProject.Parse("""
            <ControlList Version="285"><C Type="Document" U="root">
              <C Type="DigitalIn" U="button1"><Co K="Q" U="button1Q"/></C>
              <C Type="DigitalIn" U="button2"><Co K="Q" U="button2Q"/></C>
              <C Type="DigitalIn" U="button3"><Co K="Q" U="button3Q"/></C>
              <C Type="Actor" U="lamp1"/><C Type="Actor" U="lamp2"/>
              <C Type="Page" U="page" Title="103">
                <C Type="InputRef" Ref="button1" U="r1"><Co K="I" U="r1I"><In Input="button1Q"/></Co><Co K="Q" U="r1Q"/></C>
                <C Type="InputRef" Ref="button2" U="r2"><Co K="I" U="r2I"><In Input="button2Q"/></Co><Co K="Q" U="r2Q"/></C>
                <C Type="InputRef" Ref="button3" U="r3"><Co K="I" U="r3I"><In Input="button3Q"/></Co><Co K="Q" U="r3Q"/></C>
                <C Type="LightController2" U="controller"><Co K="I1" U="start"/><Co K="Reset" U="stop"/><Co K="AQ1" U="light"/></C>
                <C Type="OutputRef" Ref="lamp1" U="out1"><Co K="AI" U="out1AI"/></C>
                <C Type="OutputRef" Ref="lamp2" U="out2"><Co K="AI" U="out2AI"/></C>
              </C>
            </C></ControlList>
            """u8);
        var type = new MappingType(["Buttons"], [RoomMapping.LightGroupKind], new() { ["Switch"] = true, ["Stop"] = false });
        var mapping = new RoomMapping("mapping", "Office lights", "Custom", [new(1, new(RoomMapping.LightGroupKind, "group", "signal"))],
            [new(new("Buttons", "b1", "1"), "Switch", 1), new(new("Buttons", "b2", "1"), "Switch", 1), new(new("Buttons", "b3", "1"), "Stop")]);
        var room = new StudioPage("room/103", "Office", new() { ["page"] = "Main" })
        {
            Items = [new("Buttons", "One") { Id = "b1", Reference = "r1" }, new("Buttons", "Two") { Id = "b2", Reference = "r2" },
                new("Buttons", "Three") { Id = "b3", Reference = "r3" }, new("Lights", "Lamp1") { Id = "l1", Reference = "out1" },
                new("Lights", "Lamp2") { Id = "l2", Reference = "out2" }],
            LightGroups = [new("group", "Both lights", ["l1", "l2"])], Mappings = [mapping]
        };
        var function = new Subgraph(new() { ["switch"] = SignalKind.Boolean, ["stop"] = SignalKind.Boolean },
            new() { ["lamp"] = SignalKind.Boolean }, new() { ["controller"] = new("LightController2") },
            [new("in.switch", "controller.in.I1"), new("in.stop", "controller.in.Reset"), new("controller.out.AQ1", "out.lamp")]);
        var design = new PageDesign { Assets = new() { ["asset:map"] = new(room.Id, mapping.Id, RoomAsset.Mapping) },
            MappingBindings = new() { ["call"] = "asset:map" } };
        design.Nodes.Add("call", new(Call: "Office logic"));
        design.Adoptions.Add("call", new() { ["root.controller"] = "controller" });
        var program = new SubgraphProgram(new() { ["Office logic"] = function }, [])
        { StudioPages = [room], MappingTypes = new() { ["Custom"] = type }, Pages = new() { ["page"] = design } };
        program.Functions["Office logic"] = MappingExpansion.Embed(program, function, "expand", new("Custom",
            new() { ["Switch"] = ["switch"], ["Stop"] = ["stop"] }, ["lamp"]));
        program = BlueprintCode.Read(program, "Office logic", BlueprintCode.Write(program, "Office logic"));
        room = program.StudioPages!.Single();
        design = program.Pages!["page"];
        NativeProject Build() => PageCompiler.Build(source, SubgraphProgram.Parse(program.ToJson()), false).Build.Project;
        var result = Build();
        Assert.Equal(new[] { "r1Q", "r2Q" }, result.Index.Connections.Where(c => c.Target.Id == "start").Select(c => c.Source.Id).Order());
        Assert.Contains(result.Index.Connections, c => c.Target.Id == "stop" && c.Source.Id == "r3Q");
        Assert.Equal(2, result.Index.Connections.Count(c => c.Source.Id == "light"));
        Assert.Empty(design.Feeds);
        Assert.DoesNotContain(result.Index.Objects.Values, o => o.Type == MappingExpansion.NativeType);
        // Changes to group membership resolve live and do not leave a generated wire.
        room.LightGroups![0] = room.LightGroups[0] with { LightIds = ["l1"] };
        Assert.Single(Build().Index.Connections, c => c.Source.Id == "light");
        room.LightGroups[0] = room.LightGroups[0] with { LightIds = ["l1", "l1"] };
        Assert.Throws<InvalidDataException>(() => Build());
    }
}
