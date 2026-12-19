using System.Xml.Linq;
using LoxoneStudio.Loxone;

namespace LoxoneStudio.Tests;

public partial class SampleTests
{
    [SampleFact]
    public void UpgradedHeatingControllerKeepsCalendarAndWiredConnectorIdentities()
    {
        var source = NativeProject.Load(SamplePath!);
        string page = source.Index.Pages.Single(p => p.Title == "203").Id;
        string templatePage = source.Index.Pages.Single(p => p.Title == "105").Id;
        string BlockId(string onPage, string type) => source.Index.Objects.Values
            .Single(o => o.PageId == onPage && o.Type == type).Id;
        string thermostat = BlockId(page, "IRoomcontrol");
        var upgrade = new HeatingUpgrade(thermostat, BlockId(templatePage, "HeatIRoomController2"), BlockId(templatePage, "HVACController"));
        string heater = upgrade.SourceId(page);
        var design = new PageDesign { HeatingUpgrades = [upgrade] };
        var program = new SubgraphProgram([], []) { Pages = new() { [page] = design } };
        var actual = PageCompiler.Build(source, program, false).Build.Project;
        XElement Block(NativeProject file, string id) => file.CopyPage(page).Elements("C").Single(b => (string?)b.Attribute("U") == id);
        XElement old = Block(source, thermostat);
        XElement modern = Block(actual, thermostat);
        Assert.Equal("HeatIRoomController2", (string?)modern.Attribute("Type"));
        Assert.Equal(heater, (string?)modern.Attribute("Objects"));
        Assert.Equal(source.Hardware.Port(thermostat, "Q")!.Id, actual.Hardware.Port(heater, "OutHeat1")!.Id);
        Assert.Equal(source.Hardware.Port(thermostat, "Stop")!.Id, actual.Hardware.Port(heater, "Stop")!.Id);
        Assert.Equal(source.Hardware.Port(thermostat, "Temp")!.Id, actual.Hardware.Port(thermostat, "Temp")!.Id);
        Assert.Equal(source.Hardware.Port(thermostat, "TComfort")!.DefaultValue, actual.Hardware.Port(thermostat, "TComfort")!.DefaultValue);
        Assert.Equal(source.Hardware.Port(thermostat, "TSave")!.DefaultValue, actual.Hardware.Port(thermostat, "TSaveL")!.DefaultValue);
        Assert.True(WeeklySchedule.Read(old)[0].Week.Zip(WeeklySchedule.Read(modern).Single().Week)
            .All(p => p.First.SequenceEqual(p.Second)));
        Assert.Equal((string?)old.Element("TimerHeat")!.Attribute("Modes"), (string?)modern.Element("Timer")!.Attribute("Modes"));
        Assert.Empty(actual.Index.Problems);
        Assert.Equal(actual.ToBytes(), PageCompiler.Build(source, SubgraphProgram.Parse(program.ToJson()), false).Build.Project.ToBytes());

        design.Schedules = new() { [thermostat] = [new("Timer", 0, [new(420, 540)])] };
        var edited = PageCompiler.Build(source, program, false).Build.Project;
        Assert.Equal(new SchedulePeriod(420, 540), Assert.Single(WeeklySchedule.Read(Block(edited, thermostat)).Single().Week[0]));
        Assert.Equal(WeeklySchedule.Read(modern).Single().Week[1], WeeklySchedule.Read(Block(edited, thermostat)).Single().Week[1]);
        Assert.Equal(source.Hardware.Port(thermostat, "Q")!.Id, edited.Hardware.Port(heater, "OutHeat1")!.Id);
    }
}
