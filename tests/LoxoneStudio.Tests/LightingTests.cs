using System.Text;
using System.Xml.Linq;
using LoxoneStudio.Loxone;

namespace LoxoneStudio.Tests;

public class LightingTests
{
    // Deliberately omit the four helpers and ALL local In records. Only the
    // imported device bindings and controller profile exist in this fixture.
    private const string EmptyRoom = """
        <ControlList Version="285"><C Type="Document" U="root">
          <C Type="DigitalIn" U="switch"><Co K="Q" U="physicalButton"/></C>
          <C Type="Memory" U="memory"><Co K="Q" U="physicalMotion"/></C>
          <C Type="Actor" U="actor"/>
          <C Type="Page" Title="Test" U="page">
            <C Type="InputRef" Ref="switch" U="button">
              <Co K="I" U="buttonIn" Nc="1"><In Input="physicalButton"/></Co>
              <Co K="AQ" U="buttonOut"/>
            </C>
            <C Type="InputRef" Ref="memory" U="motion">
              <Co K="AI" U="motionIn" Nc="1"><In Input="physicalMotion"/></Co>
              <Co K="Q" U="motionOut"/>
            </C>
            <C Type="OutputRef" Ref="actor" U="lamp"><Co K="AI" U="lampIn"/></C>
            <C Type="LightController2" V="179" U="controller" Px="10656" Py="6144">
              <Co K="I1" U="toggle"/><Co K="Reset" U="off"/><Co K="AQ1" U="light"/>
              <LightscenesC><Custom attr="ü &amp; text"/></LightscenesC>
            </C>
          </C>
          <!-- Everything below must be preserved verbatim -->
          <C Type='VirtualOutCmd' U='cmd' CmdOn='x&#13;&#10;'/></C></ControlList>
        """;

    private static readonly LightingRoom Room = new("Test", new("DigitalIn", "AQ"), new("Memory", "Q"), 1, 600);
    private static readonly LightingPlan Plan = new(0.5m, 0.1m, [Room]);
    private static NativeProject Parse(string xml = EmptyRoom) => NativeProject.Parse(Encoding.UTF8.GetBytes(xml));

    [Fact]
    public void BuildsFromUnwiredControllerAndBoundIo()
    {
        var source = Parse();
        var result = LightingCompiler.Compile(source, Plan);
        var index = result.Project.Index;
        Assert.Empty(index.Problems);
        Assert.Equal(5, result.Graph.Blocks.Count);
        Assert.Equal(10, result.Graph.Wires.Count);
        Assert.Equal(4, index.Objects.Count - source.Index.Objects.Count);
        Assert.Equal(20, index.Connectors.Count - source.Index.Connectors.Count);
        string Label(Connector p)
        {
            var owner = index.Objects[p.ObjectId];
            return (owner.Title == "" ? owner.Id : owner.Title) + "." + p.Key;
        }
        var wires = index.Connections.Where(c => c.Target.ObjectId is not ("button" or "motion"))
            .Select(c => $"{Label(c.Source)} -> {Label(c.Target)}").Order().ToArray();
        string[] expected =
        [
            "button.AQ -> controller.I1", "button.AQ -> Wait Test.InputTrigger",
            "motion.Q -> Pulse Test.InputTrigger", "Pulse Test.Q -> Lit Test.I1",
            "controller.AQ1 -> Lit Test.I2", "controller.AQ1 -> lamp.AI",
            "Lit Test.Q -> Wait Test.InputTrigger", "Lit Test.Q -> Off Test.Reset",
            "Wait Test.Q -> Off Test.InputTrigger", "Off Test.Q -> controller.Reset"
        ];
        Assert.Equal(expected.Order(), wires);
        var xml = Encoding.UTF8.GetString(result.Project.ToBytes());
        Assert.EndsWith(EmptyRoom[EmptyRoom.IndexOf("<!--", StringComparison.Ordinal)..], xml);
        Assert.Contains("ü &amp; text", xml);
        Assert.Equal(result.Project.ToBytes(), LightingCompiler.Compile(result.Project, Plan).Project.ToBytes());
        Assert.Equal(result.Project.ToBytes(), LightingCompiler.Compile(Parse(), Plan).Project.ToBytes());
    }

    [Fact]
    public void RejectsWrongBindingsDuplicateTargetsAndInvalidTiming()
    {
        void Reject(params LightingRoom[] rooms) => Assert.Throws<InvalidDataException>(() =>
            LightingCompiler.Compile(Parse(), Plan with { Rooms = rooms }));
        Reject(Room, Room);
        Reject(Room with { Page = "unknown" });
        Reject(Room with { Motion = new("TreeSensor", "AQ") });
        Reject(Room with { Button = new("DigitalIn", "I") });
        Reject(Room with { TimeoutSeconds = 0 });
        Reject(Room with { StartDelaySeconds = -1 });
    }

    [Fact]
    public void RejectsAnUnrelatedDriverInsteadOfDisconnectingIt()
    {
        var changed = EmptyRoom.Replace("<Co K=\"Reset\" U=\"off\"/>",
            "<Co K=\"Reset\" U=\"off\" Nc=\"1\"><In Input=\"physicalMotion\"/></Co>");
        Assert.Throws<InvalidDataException>(() => LightingCompiler.Compile(Parse(changed), Plan));
    }
}

public partial class SampleTests
{
    private static readonly LightingRoom Storage = new("103", new("VoltageIn", "AQ"), new("TreeSensor", "AQ"), 1, 600);
    private static readonly LightingRoom Upstairs = new("202", new("DigitalIn", "AQ"), new("Memory", "Q"), 0.5m, 300);
    private static readonly LightingPlan Both = new(0.5m, 0.1m, [Storage, Upstairs]);

    [SampleFact]
    public void PreservesNativePinsConnectionsScenesAndOtherPages()
    {
        var original = NativeProject.Load(SamplePath!);
        var build = LightingCompiler.Compile(original, Both);
        Assert.Equal(10, build.Graph.Blocks.Count);
        Assert.Equal(20, build.Graph.Wires.Count);
        Assert.Equal(original.Index.Connections, build.Project.Index.Connections);
        Assert.Equal(original.Index.Connectors, build.Project.Index.Connectors);
        Assert.Equal(original.Index.Objects.Keys.Order(), build.Project.Index.Objects.Keys.Order());
        Assert.Equal(150, build.Project.Index.CrossPageCount);
        Assert.Empty(build.Project.Index.Problems);
        var before = XDocument.Load(SamplePath!);
        var after = XDocument.Load(new MemoryStream(build.Project.ToBytes()));
        var old = before.Descendants("C").ToDictionary(e => (string)e.Attribute("U")!);
        int changed = 0;
        foreach (var node in after.Descendants("C"))
        {
            var prior = old[(string)node.Attribute("U")!];
            if ((string?)node.Attribute("Title") == (string?)prior.Attribute("Title")) continue;
            Assert.Contains((string?)node.Parent?.Attribute("Title"), new[] { "103", "202" });
            Assert.Contains((string?)node.Attribute("Type"), new[] { "And", "OnPulseDelay", "Monoflop" });
            node.SetAttributeValue("Title", (string?)prior.Attribute("Title"));
            changed++;
        }
        Assert.Equal(8, changed);
        Assert.True(XNode.DeepEquals(before, after));
        var again = LightingCompiler.Compile(build.Project, Both with { Rooms = [Upstairs, Storage] });
        Assert.True(build.Project.ToBytes().AsSpan().SequenceEqual(again.Project.ToBytes()));
    }

    [SampleFact]
    public void PerRoomAndSharedParametersReachOnlyTheirIntendedConnectors()
    {
        var source = NativeProject.Load(SamplePath!);
        var plan = Both with { Rooms = [Storage with { TimeoutSeconds = 420 }, Upstairs], MotionPulseSeconds = 0.75m };
        var result = LightingCompiler.Compile(source, plan).Project;
        var changed = result.Index.Connectors.Values.Where(c => c != source.Index.Connectors[c.Id])
            .ToDictionary(c => result.Index.Objects[c.ObjectId].Title, c => c.DefaultValue);
        Assert.Equal(3, changed.Count);
        Assert.Equal("420", changed["Off 103"]);
        Assert.Equal("0.75", changed["Pulse 103"]);
        Assert.Equal("0.75", changed["Pulse 202"]);
    }
}
