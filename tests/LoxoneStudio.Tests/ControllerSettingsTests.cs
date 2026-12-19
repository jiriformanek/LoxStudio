using System.Text.Json;
using System.Xml.Linq;
using LoxoneStudio.Loxone;

namespace LoxoneStudio.Tests;

public class ControllerSettingsTests
{
    private static NativeProject Source() => NativeProject.Parse("""
        <ControlList Version="285"><C Type="Document" U="root">
          <C Type="Place" U="hall" Title="Hall"/>
          <C Type="Place" U="office" Title="Office" Icon="00000052-00ff-0000-0000000000000000"/>
          <C Type="Category" U="heat" Title="Heating"/>
          <C Type="Page" Title="205" U="page">
            <C Type="HeatIRoomController2" U="controller" Title="Heating" Desc="Study">
              <Co K="Temp" U="temp"/><Co K="TComfort" U="target" Def="21"/>
              <Co K="AMode" U="mode"/><Co K="TWin" U="delay" Def="300"/>
              <Co K="AQh" U="heatPin"/>
              <IoData Visu="true" Pr="hall" Cr="heat" Ugr="read" Ugx="operate"/>
              <Timer><Entry Value="12"/></Timer>
            </C>
            <C Type="Memory" U="mem"><Display Unit="&lt;v.1&gt;" StateOnly="true"/><IoData/></C>
            <C Type="Not" U="gate"><Co K="I" U="in"/><Co K="Q" U="out"/></C>
          </C>
        </C></ControlList>
        """u8);

    private static SubgraphProgram Program(PageDesign design) => new([], []) { Pages = new() { ["page"] = design } };
    private static XElement Block(NativeProject project, string id) =>
        project.CopyPage("page").Elements("C").Single(b => (string?)b.Attribute("U") == id);

    [Fact]
    public void ReferencedDeviceHasOnePresentationAndKeepsItsNativeConnections()
    {
        var source = NativeProject.Parse("""
            <ControlList Version="285"><C Type="Document" U="root">
              <C Type="VirtualIn" U="device" Title="Switch" Alias="keep">
                <Co K="Q" U="q"/><Display Unit="&lt;v&gt;" StateOnly="true"/><IoData Ugr="keep"/>
              </C>
              <C Type="Page" U="one" Title="101">
                <C Type="InputRef" Ref="device" U="first"><Co K="AI" U="ai"><In Input="q"/></Co></C>
              </C>
              <C Type="Page" U="two" Title="102">
                <C Type="InputRef" Ref="device" U="second"><Co K="AI" U="bi"><In Input="q"/></Co></C>
              </C>
            </C></ControlList>
            """u8);
        var program = new SubgraphProgram([], []) { DevicePresentation = new()
            { ["device"] = new() { ["Visu"] = "true", ["Desc"] = "Shared switch" } } };
        var result = SubgraphCompiler.Compile(source, SubgraphProgram.Parse(program.ToJson())).Project;
        var device = result.PresentationOf("device")!;
        Assert.Equal("Shared switch", AppPresentation.Read(device, "Desc"));
        Assert.Equal("true", AppPresentation.Read(device, "Visu"));
        Assert.Equal("true", AppPresentation.Read(device, "StateOnly"));
        Assert.Equal("keep", (string?)device.Element("IoData")!.Attribute("Ugr"));
        Assert.Null(device.Attribute("Alias"));
        Assert.Contains("Alias=\"keep\"", System.Text.Encoding.UTF8.GetString(result.ToBytes()));
        Assert.Equal(source.Index.Connections, result.Index.Connections);
        Assert.Equal(2, source.CompareTo(result).Count);
        program.DevicePresentation["one"] = new() { ["Visu"] = "true" };
        Assert.Throws<InvalidDataException>(() => SubgraphCompiler.Compile(source, program));
    }

    [Fact]
    public void AppChangesOnlyTouchChosenFieldsAndAreReviewed()
    {
        var source = Source();
        var design = new PageDesign { BlockProperties = new()
        {
            ["controller"] = new()
            {
                ["App.Visu"] = "", ["App.Desc"] = "Desk & heating", ["App.Pr"] = "office",
                ["App.IconV"] = "00000052-00ff-0000-0000000000000000", ["App.Rating"] = "8"
            },
            ["mem"] = new()
            {
                ["App.Visu"] = "true", ["App.Cr"] = "heat", ["App.StateOnly"] = "",
                ["App.UseInFav"] = "true", ["App.Unit"] = "<v.2> °C"
            }
        }};
        var result = SubgraphCompiler.Compile(source, SubgraphProgram.Parse(Program(design).ToJson())).Project;
        var block = Block(result, "controller");
        Assert.Null(AppPresentation.Read(block, "Visu"));
        Assert.Equal("office", AppPresentation.Read(block, "Pr"));
        Assert.Equal("heat", AppPresentation.Read(block, "Cr"));
        Assert.Equal("Desk & heating", (string?)block.Attribute("Desc"));
        Assert.Equal("read", (string?)block.Element("IoData")!.Attribute("Ugr"));
        Assert.Equal("operate", (string?)block.Element("IoData")!.Attribute("Ugx"));
        Assert.True(XNode.DeepEquals(Block(source, "controller").Element("Timer"), block.Element("Timer")));
        Assert.Equal("<v.2> °C", AppPresentation.Read(Block(result, "mem"), "Unit"));
        Assert.Equal(10, source.CompareTo(result).Count);
        Assert.Equal("true", AppPresentation.Read(Block(source, "controller"), "Visu"));
    }

    [Theory]
    [InlineData("controller", "App.Pr", "heat")]
    [InlineData("controller", "App.Cr", "office")]
    [InlineData("controller", "App.Ugx", "edit")]
    [InlineData("controller", "App.Rating", "11")]
    [InlineData("controller", "App.IconV", "unused")]
    [InlineData("controller", "App.Unit", "wrong")]
    [InlineData("gate", "App.Visu", "true")]
    public void RejectsUnknownAppSettingsAndUnrelatedIds(string id, string field, string change)
    {
        var design = new PageDesign { BlockProperties = new() { [id] = new() { [field] = change } } };
        Assert.Throws<InvalidDataException>(() => SubgraphCompiler.Compile(Source(), Program(design)));
    }

    [Fact]
    public void SharedControllerInheritsLocalDefaultsAndExposesTypedParameters()
    {
        var source = Source();
        var design = new PageDesign();
        var program = Program(design);
        var node = new Node("HeatIRoomController2");
        var graph = new Subgraph([], [], new() { ["heat"] = node }, []);
        program.Functions["Heating"] = graph;
        design.Nodes["fn"] = new(Call: "Heating");
        design.Adoptions["fn"] = new() { ["root.heat"] = "controller" };
        NativeProject Build() => SubgraphCompiler.Compile(source, SubgraphProgram.Parse(program.ToJson())).Project;
        Assert.Equal(source.ToBytes(), Build().ToBytes());
        design.Defaults["target"] = "22.5";
        design.Defaults["delay"] = "0";
        design.BlockProperties = new() { ["controller"] = new() { ["App.Desc"] = "Local" } };
        var local = Build();
        Assert.Equal("22.5", local.Hardware.Port("controller", "TComfort")!.DefaultValue);
        Assert.Equal("0", local.Hardware.Port("controller", "TWin")!.DefaultValue);
        Assert.Equal("Local", AppPresentation.Read(Block(local, "controller"), "Desc"));
        var schema = Primitive.Get(node.Native!).Parameters;
        graph.Parameters["setpoint"] = schema["TComfort"];
        node.Args["TComfort"] = JsonSerializer.SerializeToElement("$setpoint");
        Assert.Equal("22.5", Build().Index.Connectors["target"].DefaultValue);
        design.Nodes["fn"].Args["setpoint"] = JsonSerializer.SerializeToElement(23);
        Assert.Equal("23", Build().Index.Connectors["target"].DefaultValue);
        node.Args["AMode"] = JsonSerializer.SerializeToElement(6);
        Assert.Throws<InvalidDataException>(() => Build());
        node.Args["AMode"] = JsonSerializer.SerializeToElement(2);
        Assert.Equal("2", Build().Index.Connectors["mode"].DefaultValue);
        design.Defaults["delay"] = "-1";
        Assert.Throws<InvalidDataException>(() => Build());
    }
}
