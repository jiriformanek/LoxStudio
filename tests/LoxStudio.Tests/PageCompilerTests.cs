using LoxStudio.Core;
using LoxStudio.Loxone;

namespace LoxStudio.Tests;

public class PageCompilerTests
{
    [Fact]
    public void GeneratedIdsRemainCompatibleWithPreRenameWorkspaces()
    {
        Assert.Equal("5ea27b93-36f8-c31f-ffff3775044eb503",
            NativeEmitter.StableId("test-page", "root.source", "block"));
    }

    private static NativeProject Source() => NativeProject.Parse("""
        <ControlList Version="285"><C Type="Document" U="root">
        <C Type="Page" U="p" Title="A">
          <C Type="Sensor" U="s"><Co K="Q" U="q"/></C>
          <C Type="Monoflop" U="m" Title="Timer" Other="vendor">
            <Co K="InputTrigger" U="i" Nc="1"><In Input="q" Custom="keep"/></Co>
            <Co K="Time" U="t" Def="4"/><Co K="Remanence" U="r"/><Co K="Q" U="out"/>
          </C>
        </C><C Type="Page" U="p2" Title="B"><C Type="Sensor" U="s2"><Co K="Q" U="other"/></C></C>
        </C></ControlList>
        """u8);

    private static SubgraphProgram Program(PageDesign design) => new(new()
    {
        ["Invert"] = new(new() { ["start"] = SignalKind.Boolean }, new() { ["end"] = SignalKind.Boolean },
            new() { ["gate"] = new(Native: "Not") },
            [new("in.start", "gate.in.I"), new("gate.out.Q", "out.end")])
    }, []) { Pages = new() { ["p"] = design } };

    [Fact]
    public void ForwardedOutputsFollowPageWiresAcrossCallsWithoutAddingBlocks()
    {
        var d = new PageDesign();
        var program = Program(d);
        program.Functions["Trace"] = new(new() { ["signal"] = SignalKind.Boolean },
            new() { ["trace"] = SignalKind.Boolean }, [], [new("in.signal", "out.trace")]);
        d.Nodes["one"] = new(Call: "Trace");
        d.Nodes["two"] = new(Call: "Trace");
        d.Feeds["i"] = new(["q"], ["two.out.trace"]);
        d.Feeds["two.in.signal"] = new([], ["one.out.trace"]);
        d.Feeds["one.in.signal"] = new([], ["q"]);
        var source = Source();
        Assert.Equal(source.ToBytes(), SubgraphCompiler.Compile(source, program).Project.ToBytes());
        d.Feeds.Remove("one.in.signal");
        Assert.Empty(PageCompiler.Build(source, program).Build.Project.Index.Problems);
        Assert.Contains("Trace.signal", Assert.Throws<InvalidDataException>(() =>
            SubgraphCompiler.Compile(source, program)).Message);
        d.Feeds["one.in.signal"] = new([], ["two.out.trace"]);
        Assert.Contains("loop", Assert.Throws<InvalidDataException>(() => PageCompiler.Build(source, program)).Message);
    }

    [Fact]
    public void DraftAllowsMissingHardwareBindingsButExportRequiresThem()
    {
        var program = Program(new()) with { Instances = [new PageCall("A", "Invert", [], [])] };
        var call = Assert.Single(PageCompiler.Build(Source(), program).Calls["p"]);
        Assert.Single(call.Inputs["start"]);
        Assert.Single(call.Outputs["end"]);
        Assert.Contains("input bindings", Assert.Throws<InvalidDataException>(() =>
            SubgraphCompiler.Compile(Source(), program)).Message);
    }

    [Fact]
    public void DraftUsesDeclaredPortsBeforeWiringAndResolvesThemAtExport()
    {
        var design = new PageDesign();
        design.Nodes["left"] = new(Call: "Invert");
        design.Nodes["right"] = new(Call: "Invert");
        var program = Program(design);
        var fn = program.Functions["Invert"];
        fn.Inputs.Add("override", SignalKind.Boolean);
        fn.Outputs.Add("extra", SignalKind.Boolean);
        var draft = PageCompiler.Build(Source(), program);
        Assert.All(draft.Calls["p"], call =>
        {
            Assert.Equal(new[] { "start", "override" }, call.Inputs.Keys);
            Assert.Empty(call.Inputs["override"]);
            Assert.Empty(call.Outputs["extra"]);
        });
        fn.Outputs.Remove("extra");
        design.Feeds["left.in.override"] = new([], ["q"]);
        Assert.Empty(PageCompiler.Build(Source(), program).Calls["p"][0].Inputs["override"]);
        Assert.Contains("override", Assert.Throws<InvalidDataException>(() =>
            SubgraphCompiler.Compile(Source(), program)).Message);
        program.Functions["Invert"] = fn with { Wires = [new("in.override", "gate.in.I"), fn.Wires[1]] };
        var exported = SubgraphCompiler.Compile(Source(), program).Project;
        Assert.Contains(exported.Index.Connections, c => c.Source.Id == "q" && c.Target.Key == "I");
    }

    [Fact]
    public void PageOnlyEditsRoundTripAndPreserveUnmanagedFields()
    {
        var source = Source();
        var design = new PageDesign { Layout = { ["m"] = new(10, 20) } };
        Assert.Equal(source.ToBytes(), SubgraphCompiler.Compile(source, Program(design)).Project.ToBytes());
        design.Titles.Add("m", "Updated");
        design.Defaults.Add("t", "8.5");
        design.Inverted.Add("r", true);
        var saved = SubgraphProgram.Parse(Program(design).ToJson());
        Assert.Equal(10, saved.Pages!["p"].Layout["m"].X);
        var result = SubgraphCompiler.Compile(source, saved).Project;
        Assert.Equal("Updated", result.Index.Objects["m"].Title);
        Assert.Equal("8.5", result.Index.Connectors["t"].DefaultValue);
        Assert.Equal(3, source.CompareTo(result).Count);
        Assert.Contains("Custom=\"keep\"", result.CopyPage("p").ToString());
        Assert.Contains("Other=\"vendor\"", result.CopyPage("p").ToString());
        Assert.Equal("Timer", source.Index.Objects["m"].Title);
    }

    [Fact]
    public void GeneratedLogicFollowsItsInputWithoutOverlappingExistingBlocks()
    {
        var source = NativeProject.Parse("""
            <ControlList Version="285"><C Type="Document" U="root"><C Type="Page" U="p" Title="A">
              <C Type="Sensor" U="s" Px="576" Py="5280" Px2="2688" Py2="5472"><Co K="Q" U="q"/></C>
              <C Type="AlarmClock" U="alarm" Px="3264" Py="4992" Px2="4608" Py2="6264"/>
              <C Type="Sink" U="end"><Co K="I" U="in"><In Input="q"/></Co></C>
            </C></C></ControlList>
            """u8);
        var d = new PageDesign();
        d.Nodes["last"] = new(Call: "Invert");
        d.Nodes["first"] = new(Call: "Invert");
        d.Feeds["first.in.start"] = new([], ["q"]);
        d.Feeds["last.in.start"] = new([], ["first.out.end"]);
        d.Feeds["in"] = new(["q"], ["last.out.end"]);
        var result = SubgraphCompiler.Compile(source, Program(d)).Project;
        var blocks = result.CopyPage("p").Elements("C").ToDictionary(c => (string)c.Attribute("U")!);
        var first = blocks.Values.Single(b => (string?)b.Attribute("Type") == "Not" &&
            b.Descendants("In").Any(w => (string?)w.Attribute("Input") == "q"));
        var last = blocks.Values.Single(b => (string?)b.Attribute("Type") == "Not" && b != first);
        Assert.Equal(3264, (int)blocks["alarm"].Attribute("Px")!);
        Assert.True((int)first.Attribute("Px")! > 2688);
        Assert.True((int)first.Attribute("Py2")! < 4992 || (int)first.Attribute("Py")! > 6264 ||
            (int)first.Attribute("Px")! > 4608);
        Assert.True((int)last.Attribute("Px")! > (int)first.Attribute("Px2")!);
        Assert.Equal(result.ToBytes(), SubgraphCompiler.Compile(source, Program(d)).Project.ToBytes());
    }

    [Fact]
    public void TwoCallsAndANativeNodeExpandToDistinctEditableBlocks()
    {
        var d = new PageDesign();
        d.Nodes.Add("left", new(Call: "Invert"));
        d.Nodes.Add("right", new(Call: "Invert"));
        d.Nodes.Add("native", new(Native: "Not"));
        var doc = Program(d);
        var draft = PageCompiler.Build(Source(), doc);
        var empty = SubgraphCompiler.Compile(Source(), doc);
        Assert.Equal(3, empty.OmittedBlocks);
        Assert.Equal(Source().ToBytes(), empty.Project.ToBytes());
        var pins = draft.Build.Project.Index.Connectors.Values.Where(c =>
            c.ObjectId == PageCompiler.NativeId("p", "native")).ToDictionary(c => c.Key, c => c.Id);
        d.Feeds.Add("left.in.start", new([], ["q"]));
        d.Feeds.Add("right.in.start", new([], ["left.out.end"]));
        d.Feeds.Add(pins["I"], new([], ["right.out.end"]));
        d.Feeds.Add("i", new(["q"], [pins["Q"]]));
        var saved = SubgraphProgram.Parse(doc.ToJson());
        var result = SubgraphCompiler.Compile(Source(), saved).Project;
        Assert.Empty(result.Index.Problems);
        Assert.Equal(3, result.Index.Objects.Values.Count(n => n.Type == "Not"));
        Assert.Equal(4, result.Index.Connections.Count);
        Assert.Contains(result.Index.Connections, c => c.Target.Id == "i" && c.Source.Id == pins["Q"]);
        Assert.Equal(result.ToBytes(), SubgraphCompiler.Compile(Source(), doc).Project.ToBytes());
    }

    [Fact]
    public void DisconnectedAdoptedCallIsOmittedOnlyOnExportAndSharedDriversSurvive()
    {
        var source = NativeProject.Parse("""
            <ControlList Version="285"><C Type="Document" U="root"><C Type="Page" U="p" Title="A">
              <C Type="Sensor" U="s"><Co K="Q" U="q"/></C>
              <C Type="Not" U="g"><Co K="I" U="i" Nc="1"><In Input="q"/></Co><Co K="Q" U="o"/></C>
              <C Type="Not" U="unrelated"><Co K="I" U="other"/></C>
              <C Type="Sink" U="end"><Co K="I" U="in" Nc="2"><In Input="o"/><In Input="q" Custom="keep"/></Co></C>
            </C></C></ControlList>
            """u8);
        var design = new PageDesign();
        design.Nodes["old"] = new(Call: "Invert");
        design.Adoptions["old"] = new() { ["root.gate"] = "g" };
        design.Feeds["old.in.start"] = new(["q"], []);
        var program = Program(design);
        var draft = PageCompiler.Build(source, program).Build.Project;
        Assert.Contains("g", draft.Index.Objects.Keys);
        Assert.Equal(2, draft.Index.Connections.Count);
        var result = SubgraphCompiler.Compile(source, program);
        Assert.Equal(1, result.OmittedBlocks);
        Assert.DoesNotContain("g", result.Project.Index.Objects.Keys);
        Assert.Contains("unrelated", result.Project.Index.Objects.Keys);
        Assert.Equal("q", Assert.Single(result.Project.Index.Connections).Source.Id);
        Assert.Contains("Custom=\"keep\"", result.Project.CopyPage("p").ToString());
        Assert.Empty(result.Project.Index.Problems);
        design.Feeds.Clear();
        Assert.Equal(source.ToBytes(), SubgraphCompiler.Compile(source, program).Project.ToBytes());
    }

    [Fact]
    public void DisconnectedOriginalBlockIsSkippedUnlessAnotherPageDependsOnIt()
    {
        var d = new PageDesign { Feeds = { ["i"] = new(["q"], []) } };
        var local = SubgraphCompiler.Compile(Source(), Program(d));
        Assert.Equal(1, local.OmittedBlocks);
        Assert.DoesNotContain("m", local.Project.Index.Objects.Keys);
        var shared = Source().RewritePages(new Dictionary<string, Action<System.Xml.Linq.XElement>>
        {
            ["p2"] = page => page.Add(System.Xml.Linq.XElement.Parse(
                """<C Type="Sink" U="sink"><Co K="I" U="input"><In Input="out"/></Co></C>"""))
        });
        var result = SubgraphCompiler.Compile(shared, Program(d));
        Assert.Equal(0, result.OmittedBlocks);
        Assert.Contains("m", result.Project.Index.Objects.Keys);
        Assert.Equal("out", Assert.Single(result.Project.Index.Connections).Source.Id);
        Assert.Empty(result.Project.Index.Problems);
    }

    [Fact]
    public void DisconnectedButtonBranchLeavesTheOtherDirectionWorking()
    {
        var d = new PageDesign();
        d.Nodes["controls"] = new(Call: "ShadeControl");
        d.Feeds["controls.in.down"] = new([], ["q"]);
        d.Feeds["i"] = new(["q"], ["controls.out.fullyDown"]);
        var program = SubgraphTests.Example("shade-control") with { Pages = new() { ["p"] = d } };
        var result = SubgraphCompiler.Compile(Source(), program);
        Assert.Equal(4, result.OmittedBlocks);
        Assert.Single(result.Project.Index.Objects.Values, n => n.Type == "LongClick");
        Assert.Single(result.Project.Index.Connections, c => c.Target.Id == "i");
        Assert.Empty(result.Project.Index.Problems);
    }

    [Fact]
    public void DisconnectingLocalDriverRetainsExternalCommands()
    {
        var source = NativeProject.Parse("""
            <ControlList Version="285"><C Type="Document" U="root">
              <C Type="Page" U="p" Title="A">
                <C Type="Sensor" U="s"><Co K="Q" U="q"/></C>
                <C Type="Logic" U="g"><Co K="I" U="i" Nc="2">
                  <In Input="q"/><In Input="other" Custom="preserve"/>
                </Co></C>
              </C>
              <C Type="Page" U="p2" Title="B"><C Type="Sensor" U="s2"><Co K="Q" U="other"/></C></C>
            </C></ControlList>
            """u8);
        var design = new PageDesign();
        design.Feeds["i"] = new(["q", "other"], ["other"]);
        var result = SubgraphCompiler.Compile(source, Program(design)).Project;
        Assert.Equal("other", Assert.Single(result.Index.Connections).Source.Id);
        Assert.Contains("Custom=\"preserve\"", result.CopyPage("p").ToString());
        design.Feeds["i"] = new(["q", "other"], ["q"]);
        Assert.Throws<InvalidDataException>(() => SubgraphCompiler.Compile(source, Program(design)));
    }

    [Fact]
    public void NewButtonPairCanOptInToMorningPerCall()
    {
        var design = new PageDesign();
        design.Nodes["pair"] = new(Call: "ShadeControl");
        design.Feeds["pair.in.up"] = new([], ["q"]);
        design.Feeds["pair.in.down"] = new([], ["q"]);
        var program = SubgraphTests.Example("shade-control") with { Pages = new() { ["p"] = design } };
        var project = SubgraphCompiler.Compile(Source(), program).Project;
        Assert.Equal(2, project.Index.Objects.Values.Count(n => n.Type == "LongClick"));
        Assert.Equal(2, project.Index.Objects.Values.Count(n => n.Type == "MultiClick"));
        Assert.DoesNotContain(project.Index.Connections, c => c.Source.Key == "Q3" &&
            project.Index.Objects[c.Source.ObjectId].Type == "MultiClick");
        design.Feeds["i"] = new(["q"], ["pair.out.morning"]);
        var changed = SubgraphCompiler.Compile(Source(), SubgraphProgram.Parse(program.ToJson())).Project;
        var morning = Assert.Single(changed.Index.Connections, c => c.Target.Id == "i");
        Assert.Equal("Q3", morning.Source.Key);
        Assert.Equal("MultiClick", changed.Index.Objects[morning.Source.ObjectId].Type);
    }

    [Fact]
    public void GateCycleAndInvalidTimeAreRejected()
    {
        var d = new PageDesign { Nodes = { ["first"] = new(Call: "Invert"), ["second"] = new(Call: "Invert") } };
        d.Feeds.Add("first.in.start", new([], ["second.out.end"]));
        d.Feeds.Add("second.in.start", new([], ["first.out.end"]));
        Assert.Contains("Circular", Assert.Throws<InvalidDataException>(() =>
            SubgraphCompiler.Compile(Source(), Program(d))).Message);
        Assert.Throws<InvalidDataException>(() =>
            SubgraphCompiler.Compile(Source(), Program(new() { Defaults = { ["t"] = "0" } })));
    }

    [Theory]
    [InlineData("out", "missing")]
    [InlineData("other", "q")]
    [InlineData("absent", "q")]
    public void ConflictsAndCrossPageRewiringFailClosed(string source, string prior)
    {
        var doc = Program(new() { Feeds = { ["i"] = new([prior], [source]) } });
        Assert.Throws<InvalidDataException>(() => SubgraphCompiler.Compile(Source(), doc));
    }
}
