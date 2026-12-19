using System.Text.Json;
using LoxoneStudio.Loxone;

namespace LoxoneStudio.Tests;

public class WallHeatingTests
{
    private const string Heater = "root.out.Heater__enable";

    private static GraphSimulation Simulation(bool dependent, bool boost = false, bool external = false)
    {
        var program = SubgraphProgram.Load(Path.Combine(AppContext.BaseDirectory, "examples", "wall-heating.json"));
        var call = new PageCall("Bathroom", "Wall Heating", [], [])
        {
            Args = new()
            {
                ["dependentOnFloor"] = JsonSerializer.SerializeToElement(dependent),
                ["enableBoost"] = JsonSerializer.SerializeToElement(boost),
                ["externalBoostDuration"] = JsonSerializer.SerializeToElement(external)
            }
        };
        return new(program with { Instances = [call] });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ScheduleAndManualControlFollowSelectedMode(bool dependent)
    {
        var simulation = Simulation(dependent);
        simulation.Apply((0, "root.schedule.out.AQ", 1));
        Assert.Equal(dependent ? 0 : 1, simulation.Read(0, Heater));
        simulation.Apply((0, "root.in.floorHeating", 1));
        Assert.Equal(1, simulation.Read(0, Heater));
        simulation.Apply((0, "root.in.floorHeating", 0), (0, "root.manual.out.Q", 1));
        Assert.Equal(1, simulation.Read(0, Heater));
        simulation.Apply((0, "root.schedule.out.AQ", 0), (0, "root.manual.out.Q", 0));
        Assert.Equal(0, simulation.Read(0, Heater));
        Assert.DoesNotContain(simulation.Pages.Single().Blocks, n => n.NativeType == "Monoflop");
    }

    [Fact]
    public void BoostUsesDynamicDurationAndCanBeCancelledIndependently()
    {
        var simulation = Simulation(dependent: true, boost: true, external: true);
        simulation.Apply((0, "root.in.boostHoursInput", 0.001m)); // 3.6 seconds
        void Request()
        {
            simulation.Apply((0, "root.in.boostRequest", 1));
            simulation.Advance(.05m);
            simulation.Apply((0, "root.in.boostRequest", 0));
            simulation.Advance(.15m);
        }

        Request();
        Assert.Equal(1, simulation.Read(0, Heater));
        Assert.Equal(1, simulation.Read(0, "root.out.boostStarted"));
        simulation.Advance(3.59m);
        Assert.Equal(1, simulation.Read(0, Heater));
        simulation.Advance(.01m);
        Assert.Equal(0, simulation.Read(0, Heater));

        Request();
        Assert.Equal(1, simulation.Read(0, Heater));
        simulation.Advance(.2m);
        Request();
        Assert.Equal(0, simulation.Read(0, Heater));
        Assert.Equal(0, simulation.Read(0, "root.out.boostStarted"));
    }
}
