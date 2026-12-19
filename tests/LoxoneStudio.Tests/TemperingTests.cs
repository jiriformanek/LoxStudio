using System.Text.Json;
using LoxoneStudio.Core;
using LoxoneStudio.Loxone;

namespace LoxoneStudio.Tests;

public class TemperingTests
{
    [Fact]
    public void OptionalTemperingCreatesDigitalControlsAndRetainsScheduleEdits()
    {
        var source = NativeProject.Parse("""
            <ControlList Version="285"><C Type="Document" U="root">
              <C Type="ConstantCaption" U="constants"><C Type="Constant" U="floor" Analog="true" AnalogConstant="24"><Co K="AQ" U="value"/></C></C>
              <C Type="Page" U="room" Title="Room">
                <C Type="InputRef" U="reference" Ref="floor" Analog="true"><Co K="AI" U="input"><In Input="value"/></Co><Co K="AQ" U="reading"/></C>
                <C Type="Greater" U="limit"><Co K="Input1" U="limitIn"><In Input="reading"/></Co><Co K="Input2" U="limitValue" Def="33"/><Co K="Q" U="limitOut"/></C>
              </C>
            </C></ControlList>
            """u8);
        var condition = new CompileWhen("enabled", true);
        JsonElement J<T>(T value) => JsonSerializer.SerializeToElement(value);
        var fn = new Subgraph(new() { ["floor"] = SignalKind.Number },
            new() { ["overheat"] = SignalKind.Boolean, ["tempering"] = SignalKind.Boolean },
            new()
            {
                ["limit"] = new("Greater") { Args = new() { ["Input2"] = J(33) } },
                ["target"] = new("NumberConstant") { When = condition, Args = new() { ["Value"] = J(26) } },
                ["offset"] = new("Add") { When = condition, Args = new() { ["Input2"] = J(-.5m) } },
                ["threshold"] = new("AnalogThresholdTrigger") { When = condition },
                ["timer"] = new("DigitalDayTimer") { When = condition, ExposeConfiguration = true },
                ["switch"] = new("AppSwitch") { When = condition, ExposeConfiguration = true },
                ["enable"] = new("Or") { When = condition },
                ["demand"] = new("And") { When = condition }
            },
            [new("in.floor", "limit.in.Input1"), new("limit.out.Q", "out.overheat"),
             new("in.floor", "threshold.in.Input"), new("target.out.Value", "offset.in.Input1"),
             new("target.out.Value", "threshold.in.Off"), new("offset.out.AQ", "threshold.in.On"),
             new("timer.out.AQ", "enable.in.I1"), new("switch.out.Q", "enable.in.I2"),
             new("enable.out.Q", "demand.in.I1"), new("threshold.out.Q", "demand.in.I2"),
             new("demand.out.Q", "out.tempering")])
        { Parameters = new() { ["enabled"] = new(SignalKind.Boolean, J(false)) } };
        var design = new PageDesign();
        design.Nodes["heat"] = new(Call: "Floor");
        design.Adoptions["heat"] = new() { ["root.limit"] = "limit" };
        design.Feeds["heat.in.floor"] = new(["reading"], ["reading"]);
        var program = new SubgraphProgram(new() { ["Floor"] = fn }, []) { Pages = new() { ["room"] = design } };
        PageProjection Build() => PageCompiler.Build(source, program, false);
        Assert.Single(Build().Calls["room"].Single().Blocks);
        design.Nodes["heat"].Args["enabled"] = J(true);
        var enabled = Build();
        var call = enabled.Calls["room"].Single();
        var compiled = enabled.Build.Project;
        var timer = call.Blocks["root.timer"];
        var toggle = call.Blocks["root.switch"];
        Assert.Equal("DayTimer", compiled.Index.Objects[timer].Type);
        Assert.Equal("PushButton", compiled.Index.Objects[toggle].Type);
        Assert.Equal("26", compiled.Hardware.Port(call.Blocks["root.target"], "Input1")!.DefaultValue);
        Assert.Equal("reading", Assert.Single(compiled.Hardware.Drivers(compiled.Hardware.Port(call.Blocks["root.threshold"], "Input")!.Id)).Source.Id);
        Assert.Empty(compiled.Index.Problems);
        design.Schedules = new() { [timer] = [new("C", 0, [new(360, 480)])] };
        design.Nodes["heat"].Args["enabled"] = J(false);
        Assert.DoesNotContain(timer, Build().Build.Project.Index.Objects.Keys);
        design.Nodes["heat"].Args["enabled"] = J(true);
        var edited = Build().Build.Project.CopyPage("room").Elements("C").Single(b => (string?)b.Attribute("U") == timer);
        Assert.Equal(new SchedulePeriod(360,480), Assert.Single(WeeklySchedule.Read(edited).Single().Week[0]));
    }

    [Fact]
    public void ThresholdSimulationUsesTheWiredHysteresisTargets()
    {
        var fn = new Subgraph(new() { ["floor"] = SignalKind.Number, ["on"] = SignalKind.Number, ["off"] = SignalKind.Number },
            new() { ["heat"] = SignalKind.Boolean }, new() { ["threshold"] = new("AnalogThresholdTrigger") },
            [new("in.floor", "threshold.in.Input"), new("in.on", "threshold.in.On"), new("in.off", "threshold.in.Off"),
             new("threshold.out.Q", "out.heat")]);
        var simulation = new GraphSimulation(new(new() { ["Floor"] = fn }, [new("Room","Floor",[],[])]));
        simulation.Apply((0,"root.in.on",25.5m),(0,"root.in.off",26m),(0,"root.in.floor",24m));
        Assert.Equal(1, simulation.Read(0,"root.out.heat"));
        simulation.Apply((0,"root.in.floor",25.8m));
        Assert.Equal(1, simulation.Read(0,"root.out.heat"));
        simulation.Apply((0,"root.in.floor",26.1m));
        Assert.Equal(0, simulation.Read(0,"root.out.heat"));
        simulation.Apply((0,"root.in.floor",25.8m));
        Assert.Equal(0, simulation.Read(0,"root.out.heat"));
    }
}
