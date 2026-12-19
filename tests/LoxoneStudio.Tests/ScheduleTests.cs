using System.Text;
using System.Xml.Linq;
using LoxoneStudio.Loxone;

namespace LoxoneStudio.Tests;

public class ScheduleTests
{
    private static readonly string Modes = "vacation," +
        string.Join(",", Enumerable.Range(4, 7).Select(day => $"00000000-0000-{day:x4}-1500000000000000"));
    private static NativeProject Source() => NativeProject.Parse(Encoding.UTF8.GetBytes($"""
        <ControlList Version="285"><C Type="Document" U="root" Title="Home">
          <C Type="Place" U="office" Title="Office" PType="4"/>
          <C Type="Category" U="heating" Title="Heating"/>
          <C Type="Page" U="page" Title="205">
            <C Type="IRoomcontrol" U="old" Title="Legacy" Desc="Study">
              <Co K="TComfort" U="target" Def="21"/>
              <TimerHeat M="1" N="2" UserModes="1" Modes="{Modes}" DefValue="0">
                <Entry From="330" To="700" Ix="1" V="1"/>
                <Entry To="1440" V="4"/>
              </TimerHeat>
              <TimerCool M="2" N="1" UserModes="1" Modes="{Modes}"><Entry To="1440" V="5"/></TimerCool>
              <IoData Visu="true" UseInFav="true" Pr="office" Cr="heating" Rating="8" Ugr="keep"/>
            </C>
            <C Type="HeatIRoomController2" U="new" Title="New">
              <Timer M="5" N="1" UserModes="1" Modes="{Modes}"><Entry To="1440" V="2"/></Timer>
              <IoData Visu="true" Pr="office"/>
            </C>
            <C Type="DayTimer" U="day" Title="Timer" Analog="true" Modes="{Modes}" DefValue="7">
              <IoData UseInFav="true"/>
            </C>
          </C>
        </C></ControlList>
        """));

    private static NativeProject Build(NativeProject file, string id, params ScheduleEdit[] edits)
    {
        var program = new SubgraphProgram([], []) { Pages = new()
        {
            ["page"] = new() { Schedules = new() { [id] = edits } }
        }};
        return SubgraphCompiler.Compile(file, SubgraphProgram.Parse(program.ToJson())).Project;
    }
    private static XElement Node(NativeProject file, string id) =>
        file.CopyPage("page").Elements("C").Single(b => (string?)b.Attribute("U") == id);

    [Fact]
    public void EditsOnlyTheChosenTimerAndWeekday()
    {
        var source = Source();
        var result = Build(source, "old", new ScheduleEdit("TimerHeat", 0, [new(991, 1440), new(0, 381)]));
        var after = Node(result, "old");
        var before = Node(source, "old");
        var heat = after.Element("TimerHeat")!;
        Assert.Equal(3, (int)heat.Attribute("N")!);
        Assert.Equal("1", (string?)heat.Elements("Entry").First().Attribute("Ix"));
        Assert.Null(heat.Elements("Entry").First().Attribute("From"));
        Assert.True(XNode.DeepEquals(before.Element("TimerHeat")!.Elements("Entry").Last(), heat.Elements("Entry").Last()));
        Assert.True(XNode.DeepEquals(before.Element("TimerCool"), after.Element("TimerCool")));
        Assert.True(XNode.DeepEquals(before.Element("IoData"), after.Element("IoData")));
        Assert.True(XNode.DeepEquals(Node(source, "new"), Node(result, "new")));
        Assert.Equal("00:00–06:21, 16:31–24:00", Assert.Single(source.CompareTo(result)).After);
        var cleared = Build(result, "old", new ScheduleEdit("TimerHeat", 0, []));
        Assert.Single(Node(cleared, "old").Element("TimerHeat")!.Elements("Entry"));
        Assert.Empty(WeeklySchedule.Read(Node(cleared, "old"))[0].Week[0]);
    }

    [Fact]
    public void CombinedControllerAndAnalogueTimerRoundTrip()
    {
        var combined = Build(Source(), "new", new ScheduleEdit("Timer", 6, [new(20, 1440)]));
        var timer = Node(combined, "new").Element("Timer")!;
        Assert.Equal(7, (int)timer.Elements("Entry").Last().Attribute("Ix")!);
        Assert.Equal("2", (string?)timer.Elements("Entry").First().Attribute("V"));
        var result = Build(combined, "day", new ScheduleEdit("C", 2, [new(0, 300, 0), new(300, 620, 1.5m)]));
        var day = Node(result, "day");
        Assert.Equal("7", (string?)day.Attribute("DefValue"));
        Assert.Null(day.Elements("Entry").First().Attribute("V"));
        Assert.Equal(1.5m, WeeklySchedule.Read(day).Single().Week[2].Last().Value);
        Assert.Single(combined.CompareTo(result));
    }

    [Fact]
    public void InvalidSchedulesAndAmbiguousWeekdaysAreRejected()
    {
        var source = Source();
        void Reject(params ScheduleEdit[] edits) => Assert.Throws<InvalidDataException>(() => Build(source, "old", edits));
        Reject(new ScheduleEdit("TimerHeat", 7, []));
        Reject(new ScheduleEdit("TimerHeat", -1, []));
        Reject(new ScheduleEdit("Timer", 0, []));
        Reject(new ScheduleEdit("TimerHeat", 0, []), new ScheduleEdit("TimerHeat", 0, []));
        Reject(new ScheduleEdit("TimerHeat", 1, [new(0, 20), new(19, 40)]));
        Reject(new ScheduleEdit("TimerHeat", 1, [new(0, 1441)]));
        Reject(new ScheduleEdit("TimerHeat", 1, [new(0, 0)]));
        Reject(new ScheduleEdit("TimerHeat", 1, [new(60, 30)]));
        Reject(new ScheduleEdit("TimerHeat", 1, [new(60, 90, 4)]));
        var block = Node(source, "old");
        block.Element("TimerHeat")!.SetAttributeValue("Modes", "unknown");
        Assert.Throws<InvalidDataException>(() => WeeklySchedule.Read(block));
    }

    [Fact]
    public void PreviewFollowsCompiledPresentationAndExcludesHiddenFavourites()
    {
        var source = Source();
        var visible = source.VisibleTiles();
        Assert.Equal(2, visible.Length);
        Assert.Equal("Home", source.AppTitle);
        var first = visible[0];
        Assert.Equal("Study", first.Name);
        Assert.Equal("Office", first.Room);
        Assert.Equal("Heating", first.Category);
        Assert.True(first.Central && first.Favourite && first.Scheduled);
        Assert.Equal("21", first.Target);
        Assert.Equal("New", visible[1].Name);
        var program = new SubgraphProgram([], []) { Pages = new() { ["page"] = new()
        {
            BlockProperties = new()
            {
                ["new"] = new() { ["App.Visu"] = "" },
                ["day"] = new() { ["App.Visu"] = "true", ["App.Rating"] = "10", ["App.Desc"] = "Water" }
            }
        }}};
        var tiles = SubgraphCompiler.Compile(source, program).Project.VisibleTiles();
        Assert.Equal(new[] { "Water", "Study" }, tiles.Select(t => t.Name));
    }
}
