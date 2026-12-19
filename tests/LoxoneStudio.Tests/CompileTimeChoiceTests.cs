using System.Text.Json;
using LoxoneStudio.Core;
using LoxoneStudio.Editor;
using LoxoneStudio.Loxone;
using static LoxoneStudio.Core.SignalKind;

namespace LoxoneStudio.Tests;

public class CompileTimeChoiceTests
{
    [Fact]
    public void MusicPlayerAcceptsTextAnnouncementsAndNumericFavorites()
    {
        var doc = BlueprintDocument.Blank();
        doc.Graph.Nodes.Add("player", new("MusicPlayer"));
        doc.SetMember(Member.Input, null, "announcement", new(SignalKind.Text));
        doc.SetMember(Member.Input, null, "favorite", new(SignalKind.Number));
        doc.Wire("in.announcement", "player.in.TTS");
        doc.Wire("in.favorite", "player.in.Fav");
        Assert.Throws<InvalidDataException>(() => doc.Wire("in.favorite", "player.in.TTS"));
        var restored = BlueprintCode.Read(doc.Program, doc.Active, BlueprintCode.Write(doc.Program, doc.Active));
        var program = restored with { Instances = [new PageCall("Music", doc.Active, [], [])] };
        var graph = Assert.Single(SubgraphCompiler.Preview(program, true));
        Assert.Contains(graph.Wires, w => w.From == "root.in.announcement" && w.To == "root.player.in.TTS");
        Assert.Contains(graph.Wires, w => w.From == "root.in.favorite" && w.To == "root.player.in.Fav");
    }

    [Theory]
    [InlineData("Audio", "Audio", "MusicPlayer", "Audio", "stream", "audio")]
    [InlineData("Lights", "Light", "LightController2", "Light1", "channel", "on")]
    [InlineData("Heat", "Heating", "IRoomcontrol", "Heating", "relay", "enable")]
    public void RoomOutputsCompileThroughTypedFunctions(string kind, string type, string native,
        string controllerPort, string sourcePin, string field)
    {
        var source = NativeProject.Parse("""
            <ControlList Version="285"><C Type="Document" U="root">
              <C Type="Actor" U="a"/><C Type="VirtualOutCmd" U="b"/><C Type="AudioOut" U="c"/>
              <C Type="Page" U="page" Title="103">
                <C Type="MusicPlayer" U="MusicPlayer"><Co K="VolUp" U="up"/><Co K="VolDown" U="down"/>
                  <Co K="OutAudio" U="stream"/><Co K="OutVolume" U="vol"/></C>
                <C Type="IRoomcontrol" U="IRoomcontrol"><Co K="Q" U="relay"/></C>
                <C Type="LightController2" U="LightController2"><Co K="I1" U="toggle"/><Co K="AQ1" U="channel"/></C>
                <C Type="OutputRef" Ref="a" U="one"><Co K="AI" U="first"/></C>
                <C Type="OutputRef" Ref="b" U="two"><Co K="I" U="second"/></C>
                <C Type="OutputRef" Ref="c" U="speaker" Analog="true"><Co K="AI" U="third"/></C>
              </C>
            </C></ControlList>
            """u8);
        var doc = BlueprintDocument.Blank();
        doc.Graph.Nodes.Add("controller", new(native));
        if (kind == "Lights")
        {
            doc.SetMember(Member.Input, null, "key", new(SignalKind.Boolean, default));
            doc.Wire("in.key", "controller.in.I1");
        }
        doc.SetReference(Member.Output, null, "device", type);
        if (kind == "Audio")
        {
            doc.SetReference(Member.Input, null, "rocker", "Button");
            doc.Wire("in.$ref:rocker", "controller.in.$ref:Volume − / +");
            Assert.Contains(doc.Graph.Wires, w => w.From == "in.rocker__up" && w.To == "controller.in.VolDown");
            Assert.Contains(doc.Graph.Wires, w => w.From == "in.rocker__down" && w.To == "controller.in.VolUp");
        }
        doc.Wire("controller.out.$ref:" + controllerPort, "out.$ref:device");
        Assert.Single(doc.DisplayWires, w => w.To == "out.$ref:device");
        doc.ToggleSplit("out.$ref:device");
        Assert.Contains(doc.DisplayWires, w => w.To == "out.device__" + field);
        var item = new RoomItem(kind, "West") { Reference = kind == "Audio" ? "speaker" : "one" };
        var room = new StudioPage("room", "Office", new() { ["page"] = "Main" }) { Items = [item] };
        var design = new PageDesign { Assets = new() { ["asset:d"] = new(room.Id, item.Id, kind) } };
        design.Nodes["fn"] = new(Call: doc.Active);
        design.Adoptions["fn"] = new() { ["root.controller"] = native };
        design.Feeds["asset:d.in.signal"] = new([], ["fn.out.device__" + field]);
        var program = doc.Program with { Pages = new() { ["page"] = design }, StudioPages = [room] };
        NativeProject Build() => PageCompiler.Build(source, SubgraphProgram.Parse(program.ToJson()), false).Build.Project;
        var wire = Assert.Single(Build().Index.Connections);
        Assert.Equal(sourcePin, wire.Source.Id);
        Assert.Equal(kind == "Audio" ? "third" : "first", wire.Target.Id);
        if (kind == "Audio")
        {
            design.Feeds["asset:d.in.signal"] = new([], ["vol"]);
            Assert.Throws<InvalidDataException>(() => Build());
        }
        else
        {
            room.Items[0] = item with { Reference = "two" };
            Assert.Equal("second", Assert.Single(Build().Index.Connections).Target.Id);
            design.Feeds["second"] = new([], ["channel"]);
            Assert.Throws<InvalidDataException>(() => Build());
        }
        room.Items[0] = item with { Reference = kind == "Audio" ? "one" : "speaker" };
        Assert.Throws<InvalidDataException>(() => Build());
    }

    [Fact]
    public void TypedPortsSurviveNestedCallsRenamesAndRawPinEdits()
    {
        var doc = BlueprintDocument.Blank();
        var parent = doc.Active;
        doc.SetReference(Member.Input, null, "wall", "Button", "West wall");
        doc.SetReference(Member.Output, null, "drive", "Shade");
        doc.NewFunction();
        string child = doc.Active;
        doc.SetReference(Member.Input, null, "switches", "Button");
        doc.SetReference(Member.Output, null, "blind", "Shade");
        doc.Wire("in.switches__up", "out.blind__motorUp");
        doc.Wire("in.switches__down", "out.blind__motorDown");
        doc.Active = parent;
        doc.Graph.Nodes.Add("inner", new(Call: child));
        doc.Wire("in.$ref:wall", "inner.in.$ref:switches");
        doc.Wire("inner.out.$ref:blind", "out.$ref:drive");
        Assert.Equal(4, doc.Graph.Wires.Count);
        Assert.Equal(2, doc.DisplayWires.Count);
        Assert.Throws<InvalidDataException>(() => doc.Wire("in.$ref:wall", "out.$ref:drive"));
        doc.Change(() => doc.ToggleSplit("in.$ref:wall"));
        Assert.Equal(3, doc.DisplayWires.Count);
        Assert.Contains(doc.DisplayWires, w => w.From == "in.wall__up" && w.To == "inner.in.switches__up");
        var copy = new BlueprintDocument(SubgraphProgram.Parse(doc.Program.ToJson())) { Active = parent };
        Assert.Equal(3, copy.DisplayWires.Count);
        copy.ToggleSplit("inner.in.$ref:switches");
        Assert.Equal(2, copy.DisplayWires.Count);
        copy.SetReference(Member.Input, "wall", "desk", "Button");
        Assert.Contains(copy.DisplayWires, w => w.From == "in.$ref:desk");
        var restored = BlueprintCode.Read(copy.Program, parent, BlueprintCode.Write(copy.Program, parent));
        Assert.Equal(copy.Graph.Wires, restored.Functions[parent].Wires);
        copy.Disconnect("inner.in.$ref:switches");
        Assert.Equal(2, copy.Graph.Wires.Count);
        copy.SetMember(Member.Output, "drive", null);
        Assert.Empty(copy.Graph.Outputs);
        Assert.Empty(copy.Graph.Wires);
        copy.SetReference(Member.Input, null, "keypad", "Button4");
        Assert.Equal(4, new FunctionPins(copy).Groups["in.$ref:keypad"].Members.Length);
    }

    [Fact]
    public void ShadeReferenceCanMixWithDirectWiresAndTracksMotorAssignments()
    {
        var source = NativeProject.Parse("""
            <ControlList Version="285"><C Type="Document" U="root">
              <C Type="Actor" U="a"/><C Type="VirtualOutCmd" U="b"/><C Type="Actor" U="c"/>
              <C Type="Page" U="page" Title="103">
                <C Type="AutoJalousie" U="blind"><Co K="OutputUp" U="up"/><Co K="OutputDown" U="down"/></C>
                <C Type="OutputRef" Ref="a" U="one"><Co K="AI" U="first"/></C>
                <C Type="OutputRef" Ref="b" U="two"><Co K="I" U="second"/></C>
                <C Type="OutputRef" Ref="c" U="three"><Co K="AI" U="third"/></C>
              </C>
            </C></ControlList>
            """u8);
        var window = new RoomItem("Windows", "West", "blind") { Reference = "one", DownReference = "two" };
        var room = new StudioPage("room", "Office", new() { ["page"] = "Main" }) { Items = [window] };
        var design = new PageDesign { Assets = new() { ["asset:m"] = new(room.Id, window.Id, "Shade") } };
        var program = new SubgraphProgram([], []) { Pages = new() { ["page"] = design }, StudioPages = [room] };
        NativeProject Build() => SubgraphCompiler.Compile(source, SubgraphProgram.Parse(program.ToJson())).Project;
        design.Feeds["first"] = new([], ["up"]);
        design.Feeds["asset:m.in.down"] = new([], ["down"]);
        var result = Build();
        Assert.Equal(2, result.Index.Connections.Count);
        Assert.Contains(result.Index.Connections, c => c.Target.Id == "second" && c.Source.Id == "down");
        room.Items[0] = window with { DownReference = "three" };
        Assert.Contains(Build().Index.Connections, c => c.Target.Id == "third" && c.Source.Id == "down");
        room.Items[0] = window with { DownReference = "one" };
        Assert.Contains("different up and down", Assert.Throws<InvalidDataException>(() => Build()).Message);
        room.Items[0] = window;
        design.Feeds["asset:m.in.down"] = new([], ["up"]);
        Assert.Contains("motor direction", Assert.Throws<InvalidDataException>(() => Build()).Message);
    }

    [Fact]
    public void ButtonAssetResolvesTheCurrentContactOnlyWhenWired()
    {
        var source = NativeProject.Parse("""
            <ControlList Version="285"><C Type="Document" U="root">
              <C Type="VirtualIn" U="key1"/><C Type="DigitalIn" U="key2"/>
              <C Type="Page" U="page" Title="103">
                <C Type="InputRef" Ref="key1" U="remote"><Co K="Q" U="remoteQ"/></C>
                <C Type="InputRef" Ref="key2" U="wall"><Co K="AQ" U="wallAQ"/></C>
                <C Type="And" U="gate"><Co K="I1" U="i"/></C>
              </C>
            </C></ControlList>
            """u8);
        var button = new RoomItem("Buttons", "Hall") { ContactCount = 4, OtherContacts = new() { [3] = "remote" } };
        var room = new StudioPage("room", "Office", new() { ["page"] = "Main" }) { Items = [button] };
        var design = new PageDesign { Assets = new() { ["asset:key"] = new(room.Id, button.Id, button.Kind) } };
        var program = new SubgraphProgram([], []) { Pages = new() { ["page"] = design }, StudioPages = [room] };
        NativeProject Build() => SubgraphCompiler.Compile(source, SubgraphProgram.Parse(program.ToJson())).Project;
        Assert.Equal(source.ToBytes(), Build().ToBytes());
        design.Feeds["i"] = new([], ["asset:key.out.3"]);
        Assert.Equal("remoteQ", Assert.Single(Build().Index.Connections).Source.Id);
        room.Items[0] = button with { Name = "Renamed", OtherContacts = new() { [3] = "wall" } };
        Assert.Equal("wallAQ", Assert.Single(Build().Index.Connections).Source.Id);
        design.Feeds["i"] = new([], ["asset:key.out.2"]);
        Assert.Contains("contact 2", Assert.Throws<InvalidDataException>(() => Build()).Message);
    }

    [Fact]
    public void LightTargetsFollowRenamesAndGroupMembershipWithoutReplacingAnotherDriver()
    {
        var source = NativeProject.Parse("""
            <ControlList Version="285"><C Type="Document" U="root">
              <C Type="Actor" U="x"/><C Type="VirtualOutCmd" U="y"/><C Type="Actor" U="z"/>
              <C Type="Page" U="page" Title="103">
                <C Type="LightController2" U="ctrl"><Co K="I1" U="toggle"/><Co K="AQ1" U="channel1"/><Co K="AQ2" U="channel2"/></C>
                <C Type="OutputRef" Ref="x" U="a"><Co K="AI" U="first"><In Input="channel1"/></Co></C>
                <C Type="OutputRef" Ref="y" U="b"><Co K="AI" U="second"/></C>
                <C Type="OutputRef" Ref="z" U="c"><Co K="AI" U="third"><In Input="channel2"/></Co></C>
              </C>
            </C></ControlList>
            """u8);
        var fn = new Subgraph(new() { ["button"] = SignalKind.Boolean }, new() { ["lamp"] = SignalKind.Boolean },
            new() { ["controller"] = new("LightController2") },
            [new("in.button", "controller.in.I1"), new("controller.out.AQ1", "out.lamp")]);
        var room = new StudioPage("room/103", "Office", new() { ["page"] = "Main" })
        {
            Items = [new("Lights", "Desk") { Id = "w1", Reference = "a" }, new("Lights", "Remote") { Id = "w2", Reference = "b" },
                new("Lights", "Hall") { Id = "w3", Reference = "c" }],
            LightGroups = [new("g", "Office", ["w1", "w2"])]
        };
        var design = new PageDesign { LightTargets = new() { ["call"] = new(room.Id, "g", true, "lamp") } };
        design.Nodes["call"] = new(Call: "Lights");
        design.Adoptions["call"] = new() { ["root.controller"] = "ctrl" };
        var program = new SubgraphProgram(new() { ["Lights"] = fn }, [])
            { Pages = new() { ["page"] = design }, StudioPages = [room] };
        PageProjection Build() => PageCompiler.Build(source, SubgraphProgram.Parse(program.ToJson()), false);
        var result = Build();
        Assert.Equal("Office", result.Calls["page"].Single().RoomTarget);
        Assert.Equal(2, result.Build.Project.Index.Connections.Count(c => c.Source.Id == "channel1"));
        room.LightGroups[0] = new("g", "Lamp", ["w1"]);
        Assert.Equal(source.ToBytes(), Build().Build.Project.ToBytes());
        design.LightTargets["call"] = new(room.Id, "w2", false, "lamp");
        Assert.Equal("Remote", Build().Calls["page"].Single().RoomTarget);
        design.LightTargets["call"] = new(room.Id, "w3", false, "lamp");
        Assert.Contains("different driver", Assert.Throws<InvalidDataException>(() => Build()).Message);
    }

    [Theory]
    [InlineData(.3, 0, 0, 0)]
    [InlineData(1, .2, 0, 90)]
    [InlineData(.3, 1, 0, 180)]
    [InlineData(0, .2, 0, 270)]
    [InlineData(.3, 1, 60, 240)]
    [InlineData(0, .2, 120.5, 30.5)]
    public void ReferencingAWindowSuppliesDirectionAndKeepsMotorPin(double x, double y, double bearing, double angle)
    {
        var source = NativeProject.Parse("""
            <ControlList Version="285"><C Type="Document" U="root"><C Type="Page" U="page" Title="103">
              <C Type="AutoJalousie" U="a"><Co K="OutputUp" U="up"/><Co K="Dir" U="direction" Def="20"/></C>
            </C></C></ControlList>
            """u8);
        var node = new Node("AutoJalousie") { Args = { ["Dir"] = JsonSerializer.SerializeToElement("$angle") } };
        var fn = new Subgraph([], new() { ["motor"] = SignalKind.Boolean }, new() { ["blind"] = node },
            [new("blind.out.OutputUp", "out.motor")]) { Parameters = { ["angle"] = new(Number) } };
        var room = new StudioPage("r", "Office", new() { ["page"] = "Main" })
        {
            PlanBearing = bearing == 0 ? null : (decimal)bearing,
            Items = [new("Windows", "Office") { Id = "w", Symbol = new(x, y), FollowWall = true, ShadeSettings = new() { ["Dir"] = 43 } }]
        };
        var design = new PageDesign { WindowRooms = new() { ["call"] = room.Id }, WindowItems = new() { ["call"] = "w" },
            WindowBindings = new() { ["call"] = new() { ["w"] = "a" } } };
        design.Nodes["call"] = new(Call: "Shade");
        var program = new SubgraphProgram(new() { ["Shade"] = fn }, []) { Pages = new() { ["page"] = design }, StudioPages = [room] };
        var result = PageCompiler.Build(source, SubgraphProgram.Parse(program.ToJson()), false);
        var call = result.Calls["page"].Single();
        Assert.Equal("up", Assert.Single(call.Outputs["motor"]));
        Assert.Equal((decimal)angle, call.Graph.Instance.Args["angle"].GetDecimal());
        Assert.Equal(((decimal)angle).ToString(System.Globalization.CultureInfo.InvariantCulture),
            result.Build.Project.Index.Connectors["direction"].DefaultValue);
        room.Items[0] = room.Items[0] with { FollowWall = null };
        Assert.Equal("43", SubgraphCompiler.Compile(source, program).Project.Index.Connectors["direction"].DefaultValue);
        var doc = new BlueprintDocument(program);
        const string input = "blind.in.$window";
        Assert.Contains(doc.DisplayWires, wire => wire.To == input);
        Assert.Throws<InvalidDataException>(() => doc.Wire("blind.out.OutputUp", input));
        doc.Change(() => doc.Disconnect(input));
        Assert.DoesNotContain(doc.DisplayWires, wire => wire.To == input);
        var restored = new BlueprintDocument(SubgraphProgram.Parse(doc.Program.ToJson()));
        Assert.Contains("◇ Window", Assert.Throws<InvalidDataException>(() =>
            SubgraphCompiler.Compile(source, restored.Program)).Message);
        restored.Change(() => restored.Wire("in.$window", input));
        Assert.Equal("43", SubgraphCompiler.Compile(source, restored.Program).Project.Index.Connectors["direction"].DefaultValue);
    }

    [Fact]
    public void SchematicLinksNeverRewireAndOnlyExplicitWindowOverridesCompile()
    {
        var source = NativeProject.Parse("""
            <ControlList Version="285"><C Type="Document" U="root"><C Type="Page" U="page" Title="103">
              <C Type="Actor" U="lamp"/>
              <C Type="OutputRef" U="output" Ref="lamp"><Co K="AI" U="i"/></C>
              <C Type="AutoJalousie" U="a" Title="A"><Co K="TimeEnd" U="time" Def="17"/>
                <Co K="OutputUp" U="up"/><Co K="Dir" U="direction"><In Input="up"/></Co>
              </C>
            </C></C></ControlList>
            """u8);
        var blind = new RoomItem("Windows", "North", "a") { Symbol = new(.25, 0), Reference = "output" };
        var lamp = new RoomItem("Lights", "Desk") { Symbol = new(.3, .7), Reference = "output" };
        var room = new StudioPage("room/103", "Office", new() { ["page"] = "Main" })
        {
            Outline = new(70, 90, 600, 400), Items = [blind, lamp],
            LightGroups = [new("g1", "Desk", [lamp.Id]), new("g2", "All", [lamp.Id])]
        };
        var program = new SubgraphProgram([], []) { StudioPages = [room] };
        NativeProject Build() => PageCompiler.Build(source, SubgraphProgram.Parse(program.ToJson()), false).Build.Project;
        var loaded = SubgraphProgram.Parse(program.ToJson()).StudioPages!.Single();
        Assert.Equal(room.Outline, loaded.Outline);
        Assert.All(loaded.LightGroups!, g => Assert.Equal(lamp.Id, Assert.Single(g.LightIds)));
        Assert.Equal(lamp.Symbol, loaded.Items!.Last().Symbol);
        Assert.Equal(source.ToBytes(), Build().ToBytes());
        room.Items[0] = blind with { ShadeSettings = new() { ["TimeEnd"] = 20.5m } };
        Assert.Equal("20.5", Build().Index.Connectors["time"].DefaultValue);
        Assert.Equal("17", source.Index.Connectors["time"].DefaultValue);
        room.Items[0] = blind with { ShadeSettings = new() { ["TimeEnd"] = -1 } };
        Assert.Throws<InvalidDataException>(() => Build());
        room.Items[0] = blind with { ShadeSettings = new() { ["Dir"] = 45 } };
        Assert.Throws<InvalidDataException>(() => Build());
    }

    [Fact]
    public void OverlappingShadingGroupsShareABlindAndKeepSeparateCommands()
    {
        var source = NativeProject.Parse("""
            <ControlList Version="285"><C Type="Document" U="root"><C Type="Page" U="page" Title="103">
              <C Type="AutoJalousie" U="a" Title="A"><Co K="OutputUp" U="motorA"/></C>
              <C Type="AutoJalousie" U="b" Title="B"><Co K="OutputUp" U="motorB"/><Co K="TimeEnd" U="opening" Def="21"/></C>
              <C Type="AutoJalousie" U="c" Title="C"><Co K="OutputUp" U="motorC"/></C>
              <C Type="CentralShade" U="south" Title="South"><Co K="InputTriggerUp" U="upSouth"/></C>
              <C Type="CentralShade" U="west" Title="West"><Co K="InputTriggerUp" U="upWest"/></C>
            </C><C Type="Page" U="annex" Title="103 Annex">
              <C Type="AutoJalousie" U="d" Title="D"><Co K="OutputUp" U="motorD"/></C>
            </C></C></ControlList>
            """u8);
        var fn = new Subgraph(new() { ["up"] = SignalKind.Boolean }, [],
            new() { ["central"] = new("CentralShade") }, [new("in.up", "central.in.InputTriggerUp")]);
        var room = new StudioPage("room/103", "Office", new() { ["page"] = "Main" })
        {
            Items = [new("Windows", "Left") { Id = "w1" }, new("Windows", "Corner") { Id = "w2" },
                new("Windows", "Right") { Id = "w3" }],
            ShadingGroups = [new("s", "South", ["w1", "w2"]), new("w", "West", ["w2", "w3"])]
        };
        var design = new PageDesign
        {
            WindowRooms = new() { ["first"] = room.Id, ["second"] = room.Id },
            WindowGroups = new() { ["first"] = "s", ["second"] = "w" },
            WindowBindings = new()
            {
                ["first"] = new() { ["w1"] = "a", ["w2"] = "b" },
                ["second"] = new() { ["w2"] = "b", ["w3"] = "c" }
            }
        };
        design.Nodes["first"] = new(Call: "Shade");
        design.Nodes["second"] = new(Call: "Shade");
        design.Adoptions["first"] = new() { ["root.central"] = "south" };
        design.Adoptions["second"] = new() { ["root.central"] = "west" };
        var program = new SubgraphProgram(new() { ["Shade"] = fn }, [])
            { Pages = new() { ["page"] = design }, StudioPages = [room] };
        var saved = SubgraphProgram.Parse(program.ToJson());
        var projection = PageCompiler.Build(source, saved, false);
        var page = projection.Build.Project.CopyPage("page");
        string? Members(string id) => (string?)page.Elements("C").Single(c => (string?)c.Attribute("U") == id).Attribute("rec");
        Assert.Equal("a,b", Members("south"));
        Assert.Equal("b,c", Members("west"));
        Assert.Equal(3, page.Elements("C").Count(c => (string?)c.Attribute("Type") == "AutoJalousie"));
        Assert.Equal(["upSouth", "upWest"], projection.Calls["page"].Select(c => Assert.Single(c.Inputs["up"])));
        design.Adoptions["second"]["root.central"] = PageCompiler.NewShadingGroup;
        var generated = PageCompiler.Build(source, program, false);
        var again = PageCompiler.Build(source, program, false);
        Assert.Equal(generated.Build.Project.ToBytes(), again.Build.Project.ToBytes());
        var reopened = NativeProject.Parse(generated.Build.Project.ToBytes());
        Assert.Empty(reopened.Index.Problems);
        var newId = generated.Calls["page"].Last().Blocks["root.central"];
        var group = reopened.CopyPage("page").Elements("C").Single(n => (string?)n.Attribute("U") == newId);
        Assert.Equal("b,c", (string?)group.Attribute("rec"));
        Assert.Equal("West", (string?)group.Attribute("Title"));
        Assert.Equal(18, group.Elements("Co").Count());
        Assert.Equal(3, reopened.Index.Objects.Values.Count(n => n.Type == "CentralShade"));
        Assert.NotEqual("upWest", Assert.Single(generated.Calls["page"].Last().Inputs["up"]));
        design.Adoptions["second"]["root.central"] = "west";
        room.ShadingGroups[0] = new("s", "Morning", ["w2"]);
        page = PageCompiler.Build(source, program, false).Build.Project.CopyPage("page");
        Assert.Equal("b", Members("south"));
        Assert.Equal("b,c", Members("west"));
        design.WindowBindings!["second"]["w3"] = "d";
        Assert.Throws<InvalidDataException>(() => PageCompiler.Build(source, program, false));
        room.Sections["annex"] = "Extension";
        page = PageCompiler.Build(source, program, false).Build.Project.CopyPage("page");
        Assert.Equal("b,d", Members("west"));
        room.Items![1] = room.Items[1] with { ShadeSettings = new() { ["TimeEnd"] = 26 } };
        Assert.Equal("26", PageCompiler.Build(source, program, false).Build.Project.Index.Connectors["opening"].DefaultValue);
        design.WindowGroups["first"] = "deleted";
        Assert.Throws<InvalidDataException>(() => PageCompiler.Build(source, program, false));
    }

    [Fact]
    public void OptionalMorningDoesNotDuplicateOrRemoveSharedGestures()
    {
        var doc = new BlueprintDocument(SubgraphTests.Example("shade-control")) { Active = "Room Shade" };
        var program = doc.Program with { Instances = [new("205", doc.Active, [], [])] };
        var before = SubgraphCompiler.Preview(program, true).Single();
        Assert.True(doc.CanAddMorning);
        doc.AddMorningOption();
        var off = SubgraphCompiler.Preview(program, true).Single();
        Assert.Equal(before.Wires.ToArray(), off.Wires.ToArray());
        Assert.Contains("morning", off.InactiveOutputs);
        program.Instances[0].Args["EnableMorning"] = JsonSerializer.SerializeToElement(true);
        var on = SubgraphCompiler.Preview(program, true).Single();
        Assert.Equal(before.Blocks.Select(b => b.Path), on.Blocks.Select(b => b.Path));
        Assert.Equal("root.out.morning", Assert.Single(on.Wires.Except(off.Wires)).To);
        Assert.Empty(on.InactiveOutputs);
    }

    [Fact]
    public void GuardedSectionOmitsAllBlocksAndCanBeExtracted()
    {
        var fn = new Subgraph(new() { ["trigger"] = SignalKind.Boolean }, new() { ["pulse"] = SignalKind.Boolean },
            new() { ["invert"] = new("Not"), ["again"] = new("Not") },
            [new("in.trigger", "invert.in.I"), new("invert.out.Q", "again.in.I"), new("again.out.Q", "out.pulse")])
        { Parameters = { ["Enable"] = new(SignalKind.Boolean, JsonSerializer.SerializeToElement(false)) } };
        foreach (var id in fn.Nodes.Keys.ToList()) fn.Nodes[id] = fn.Nodes[id] with { When = new("Enable", true) };
        var doc = new BlueprintDocument(new(new() { ["Fn"] = fn }, [new("Page", "Fn", [], [])]));
        doc.Extract(["invert", "again"], "Section");
        var off = SubgraphCompiler.Preview(doc.Program, true).Single();
        Assert.Empty(off.Blocks);
        Assert.Empty(off.Wires);
        Assert.Contains("trigger", off.InactiveInputs);
        Assert.Contains("pulse", off.InactiveOutputs);
        doc.Program.Instances[0].Args["Enable"] = JsonSerializer.SerializeToElement(true);
        Assert.Equal(2, SubgraphCompiler.Preview(doc.Program, true).Single().Blocks.Count);
    }

    [Fact]
    public void HouseLinksSurviveSaveAndArePrunedWhenMappingsAreDeleted()
    {
        var doc = BlueprintDocument.Blank();
        StudioPage room = new("room/205", "Office", new() { ["205"] = "Main" });
        StudioPage page = new("charging", "Charging", new() { ["EV"] = "Car" }) { LinkedRooms = [room.Id] };
        doc.SetStudioPages([room, page], [new("Car", [room.Id, page.Id])]);
        var saved = SubgraphProgram.Parse(doc.Program.ToJson());
        Assert.Equal([room.Id, page.Id], saved.Accessories!.Single().Pages);
        Assert.Equal([room.Id], saved.StudioPages!.Last().LinkedRooms!);
        doc.SetStudioPages([page]);
        Assert.Equal([page.Id], doc.Program.Accessories!.Single().Pages);
        Assert.Empty(doc.Program.StudioPages!.Single().LinkedRooms!);
    }

    [Fact]
    public void ChoicesSpecializeEachCallAndKeepSharedLogic()
    {
        var select = new Node("IfElse") { Args = { ["Condition"] = JsonSerializer.SerializeToElement("$UseHeating") } };
        var fn = new Subgraph(new() { ["button"] = SignalKind.Boolean, ["heat"] = SignalKind.Boolean }, new() { ["command"] = SignalKind.Boolean },
            new() { ["combine"] = new("Or"), ["pick"] = select },
            [new("in.button", "combine.in.I1"), new("in.heat", "combine.in.I2"),
             new("combine.out.Q", "pick.in.Then"), new("in.button", "pick.in.Else"), new("pick.out.Value", "out.command")])
        { Parameters = { ["UseHeating"] = new(SignalKind.Boolean, JsonSerializer.SerializeToElement(false)) } };
        var program = new SubgraphProgram(new() { ["Shade"] = fn },
            [new("A", "Shade", [], []), new("B", "Shade", [], []) { Args = { ["UseHeating"] = JsonSerializer.SerializeToElement(true) } }]);
        var pages = SubgraphCompiler.Preview(program, true);
        Assert.Empty(pages[0].Blocks);
        Assert.Contains("heat", pages[0].InactiveInputs);
        Assert.Equal(new Wire("root.in.button", "root.out.command"), Assert.Single(pages[0].Wires));
        Assert.Equal("Or", Assert.Single(pages[1].Blocks).NativeType);
        Assert.Contains(new Wire("root.combine.out.Q", "root.out.command"), pages[1].Wires);
        fn.Outputs.Add("trace", SignalKind.Boolean);
        program.Functions["Shade"] = fn with { Wires = [.. fn.Wires, new("combine.out.Q", "out.trace")] };
        Assert.All(SubgraphCompiler.Preview(program, true), page => Assert.Single(page.Blocks));
        select.Args["Condition"] = JsonSerializer.SerializeToElement("$Unknown");
        Assert.Throws<InvalidDataException>(() => SubgraphCompiler.Preview(program, true));
    }

    [Theory]
    [InlineData("NumberIfElse", Number)]
    [InlineData("ExecIfElse", Execution)]
    public void ChoiceOnlyNeedsTheSelectedSignal(string type, SignalKind kind)
    {
        var fn = new Subgraph(new() { ["source"] = kind }, new() { ["target"] = kind }, new() { ["pick"] = new(type) },
            [new("in.source", "pick.in.Else"), new("pick.out.Value", "out.target")]);
        var program = new SubgraphProgram(new() { ["Fn"] = fn }, [new("A", "Fn", [], [])]);
        Assert.Equal(new Wire("root.in.source", "root.out.target"), Assert.Single(SubgraphCompiler.Preview(program, true).Single().Wires));
        fn.Nodes["pick"].Args["Condition"] = JsonSerializer.SerializeToElement(true);
        Assert.Contains("Then", Assert.Throws<InvalidDataException>(() => SubgraphCompiler.Preview(program, true)).Message);
    }

    [Fact]
    public void RoomShadeSpecializesWithoutChangingDirectWiring()
    {
        var doc = new BlueprintDocument(SubgraphTests.Example("shade-control")) { Active = "Room Shade" };
        var program = doc.Program with { Instances = [new("205", doc.Active, [], [])] };
        var direct = SubgraphCompiler.Preview(program, true).Single();
        doc.AddCentralOption();
        doc.SetMember(Member.Parameter, "UseCentral", "Group", new(SignalKind.Boolean, JsonSerializer.SerializeToElement(false)));
        Assert.Throws<InvalidDataException>(() => doc.SetMember(Member.Parameter, "Group", null));
        program = BlueprintCode.Read(program, doc.Active, BlueprintCode.Write(program, doc.Active));
        var after = SubgraphCompiler.Preview(program, true).Single();
        Assert.Equal(direct.Wires.ToArray(), after.Wires.ToArray());
        Assert.Contains(after.Blocks, b => b.NativeType == "AutoJalousie");
        program.Instances[0].Args["Group"] = JsonSerializer.SerializeToElement(true);
        var central = SubgraphCompiler.Preview(program, true).Single();
        Assert.Contains(central.Blocks, b => b.NativeType == "CentralShade");
        Assert.DoesNotContain(central.Blocks, b => b.NativeType == "AutoJalousie");
        Assert.True(central.InactiveOutputs.SetEquals(["motorUp", "motorDown"]));
        Assert.Equal(7, central.Wires.Count(w => w.To.StartsWith("root.central.in.", StringComparison.Ordinal)));
    }

    [Fact]
    public void WindowRowsUseIndependentSettingsAndMotorPinsAndOneSharedGroup()
    {
        var source = NativeProject.Parse("""
            <ControlList Version="285"><C Type="Document" U="root"><C Type="Page" U="page" Title="103">
              <C Type="AutoJalousie" U="a" Title="A"><Co K="OutputUp" U="ua"/><Co K="InputTriggerUp" U="ia"/><Co K="TimeEnd" U="ta" Def="34"/></C>
              <C Type="AutoJalousie" U="b" Title="B"><Co K="OutputUp" U="ub"/><Co K="InputTriggerUp" U="ib"/><Co K="TimeEnd" U="tb" Def="40"/></C>
              <C Type="CentralShade" U="group" Title="Group"><Co K="InputTriggerUp" U="ig"/></C>
            </C></C></ControlList>
            """u8);
        var fn = new Subgraph(new() { ["up"] = SignalKind.Boolean }, new() { ["motor"] = SignalKind.Boolean },
            new() { ["blind"] = new("AutoJalousie") }, [new("in.up", "blind.in.InputTriggerUp"), new("blind.out.OutputUp", "out.motor")]);
        var design = new PageDesign { WindowTables = new() { ["call"] = "Office" } };
        design.Nodes["call"] = new(Call: "Shade");
        design.Adoptions["call"] = new() { ["root.blind"] = "a", ["root.central"] = "group" };
        var doc = new BlueprintDocument(new(new() { ["Shade"] = fn }, []) { Pages = new() { ["page"] = design } });
        doc.AddCentralOption();
        var first = new WindowRow("East", "row1", new() { ["TimeEnd"] = 25 });
        var second = new WindowRow("West", "row2", []);
        Assert.Throws<InvalidDataException>(() => doc.SetWindowTable("Office", [first, first]));
        Assert.Throws<InvalidDataException>(() => doc.SetWindowTable("Office", [first with { Settings = new() { ["TimeEnd"] = -1 } }]));
        doc.SetWindowTable("Office", [first, second]);
        Assert.Throws<InvalidDataException>(() => PageCompiler.Build(source, doc.Program, false));
        design.WindowBindings = new() { ["call"] = new() { ["row1"] = "a", ["row2"] = "b" } };
        var program = SubgraphProgram.Parse(doc.Program.ToJson());
        var projection = PageCompiler.Build(source, program, false);
        var call = Assert.Single(projection.Calls["page"]);
        Assert.Equal(2, call.Blocks.Count);
        Assert.Equal(["ia", "ib"], call.Inputs["up"]);
        Assert.Equal("ua", Assert.Single(call.Outputs["motor[a]"]));
        Assert.Equal("ub", Assert.Single(call.Outputs["motor[b]"]));
        Assert.Equal("East · motor", call.Graph.WindowOutputs["motor[a]"]);
        Assert.Equal("25", projection.Build.Project.Hardware.Port("a", "TimeEnd")?.DefaultValue);
        Assert.Equal("40", projection.Build.Project.Hardware.Port("b", "TimeEnd")?.DefaultValue);
        program.WindowTables!["Office"][0] = first with { Name = "Renamed east" };
        var renamed = PageCompiler.Build(source, program, false);
        Assert.Equal("Renamed east · motor", renamed.Calls["page"].Single().Graph.WindowOutputs["motor[a]"]);
        Assert.Equal(projection.Build.Project.ToBytes(), renamed.Build.Project.ToBytes());
        program.Pages!["page"].Nodes["call"].Args["UseCentral"] = JsonSerializer.SerializeToElement(true);
        var central = PageCompiler.Build(source, program, false);
        Assert.Equal("group", Assert.Single(Assert.Single(central.Calls["page"]).Blocks).Value);
        Assert.Equal("a,b", (string?)central.Build.Project.CopyPage("page").Elements("C").Last().Attribute("rec"));
        Assert.Equal("25", central.Build.Project.Hardware.Port("a", "TimeEnd")?.DefaultValue);
        program.Pages["page"].WindowTables!.Clear();
        program.Pages["page"].WindowRooms = new() { ["call"] = "room/103" };
        program = program with { StudioPages = [new("room/103", "Office", new() { ["page"] = "Main" })
            { Items = [new("Windows", "West") { Id = "office" }, new("Windows", "Planned"), new("Heat", "Heating")] }] };
        program.Pages["page"].WindowBindings!["call"] = new() { ["office"] = "b" };
        var fromRoom = PageCompiler.Build(source, program, false);
        Assert.Equal("b", (string?)fromRoom.Build.Project.CopyPage("page").Elements("C").Last().Attribute("rec"));
        program.Pages["page"].Nodes["call"].Args.Clear();
        var directRoom = PageCompiler.Build(source, program, false);
        Assert.Equal("b", Assert.Single(directRoom.Calls["page"].Single().Blocks).Value);
    }
}
