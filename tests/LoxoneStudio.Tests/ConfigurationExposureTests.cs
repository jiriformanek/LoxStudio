using LoxoneStudio.Core;
using LoxoneStudio.Loxone;

namespace LoxoneStudio.Tests;

public class ConfigurationExposureTests
{
    [Fact]
    public void ExposedConfigurationPassesThroughEnabledNestedCallsOnly()
    {
        var meter = new Subgraph(new() { ["on"] = SignalKind.Boolean }, [],
            new() { ["native"] = new("MeterDig") { ExposeConfiguration = true, ConfigurationLabel = "Energy meter" } },
            [new("in.on", "native.in.A")]);
        var heating = new Subgraph(new() { ["on"] = SignalKind.Boolean }, [],
            new()
            {
                ["left"] = new(Call: "Meter") { ExposeConfiguration = true, ConfigurationLabel = "Floor" },
                ["right"] = new(Call: "Meter") { ExposeConfiguration = true, ConfigurationLabel = "Radiator" },
                ["private"] = new(Call: "Meter") { ExposeConfiguration = false }
            },
            [new("in.on", "left.in.on"), new("in.on", "right.in.on"), new("in.on", "private.in.on")]);
        var room = new Subgraph(new() { ["on"] = SignalKind.Boolean }, [],
            new() { ["heating"] = new(Call: "Heating") { ExposeConfiguration = true, ConfigurationLabel = "Heating" } },
            [new("in.on", "heating.in.on")]);
        var program = new SubgraphProgram(new() { ["Meter"] = meter, ["Heating"] = heating, ["Room"] = room },
            [new("Room", "Room", [], [])]);

        PageGraph Preview() => SubgraphCompiler.Preview(program, true).Single();
        var graph = Preview();
        Assert.Equal(3, graph.Blocks.Count);
        Assert.Equal(new[] { "Heating / Floor / Energy meter", "Heating / Radiator / Energy meter" },
            graph.Blocks.Where(b => b.ConfigurationExposed).Select(b => b.ConfigurationCaption));
        Assert.False(graph.Blocks.Single(b => b.Path == "root.heating.private.native").ConfigurationExposed);

        room.Nodes["heating"] = room.Nodes["heating"] with { ExposeConfiguration = false };
        Assert.All(Preview().Blocks, b => Assert.False(b.ConfigurationExposed));
        room.Nodes["heating"] = room.Nodes["heating"] with { ExposeConfiguration = true };
        meter.Nodes["native"] = meter.Nodes["native"] with { ExposeConfiguration = false };
        Assert.All(Preview().Blocks, b => Assert.False(b.ConfigurationExposed));
        meter.Nodes["native"] = meter.Nodes["native"] with { ExposeConfiguration = true };

        var copy = SubgraphProgram.Parse(program.ToJson());
        var code = BlueprintCode.Write(copy, "Heating");
        var reloaded = BlueprintCode.Read(copy, "Heating", code);
        Assert.Equal("Floor", reloaded.Functions["Heating"].Nodes["left"].ConfigurationLabel);
        Assert.False(reloaded.Functions["Heating"].Nodes["private"].ExposeConfiguration);
    }

    [Fact]
    public void ExtractingAnExposedBlockRetainsItsPublicConfiguration()
    {
        var function = new Subgraph(new() { ["on"] = SignalKind.Boolean }, [],
            new() { ["meter"] = new("MeterDig") { ExposeConfiguration = true, ConfigurationLabel = "Consumption" } },
            [new("in.on", "meter.in.A")]);
        var original = new SubgraphProgram(new() { ["Heating"] = function }, [new("Room", "Heating", [], [])]);
        var extracted = FunctionExtraction.Extract(original, "Heating", ["meter"], "Energy");
        var block = Assert.Single(SubgraphCompiler.Preview(extracted, true).Single().Blocks);
        Assert.Equal("root.meter", block.Path);
        Assert.True(block.ConfigurationExposed);
        Assert.Equal("Energy / Consumption", block.ConfigurationCaption);
    }
}
