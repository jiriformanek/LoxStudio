using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using LoxoneStudio.Loxone;
using Xunit;

namespace LoxoneStudio.Editor.Tests;

public class StoredSwitchTests
{
    private static BlueprintDocument Example() =>
        new(SubgraphProgram.Load(Path.Combine(AppContext.BaseDirectory, "stored-switch.json")));

    private static NativeProject Fixture()
    {
        var xml = new StringBuilder("<ControlList Version='285'><C Type='Document' U='root'>");
        foreach (var (n, name) in new[] { (1, "Entry"), (2, "Hall"), (3, "Desk"), (4, "Hall") })
            xml.Append($"""
                <C Type="VirtualIn" U="on{n}" Title="{name} on"><Co K="Q" U="a{n}"/></C>
                <C Type="DigitalIn" U="off{n}" Title="{name} off"><Co K="Q" U="b{n}"/></C>
                """);
        xml.Append("<C Type='Page' Title='Controls' U='page'>");
        foreach (var (n, name) in new[] { (1, "Entry"), (2, "Hall"), (3, "Desk"), (4, "Hall") })
            xml.Append($"""
                <C Type="InputRef" Ref="on{n}" U="set{n}">
                  <Co K="AI" U="readA{n}" Nc="1"><In Input="a{n}"/></Co><Co K="AQ" U="aq{n}"/>
                </C>
                <C Type="InputRef" Ref="off{n}" U="clear{n}">
                  <Co K="AI" U="readB{n}" Nc="1"><In Input="b{n}"/></Co><Co K="AQ" U="bq{n}"/>
                </C>
                <C Type="PushButton2" U="switch{n}" Title="{name}">
                  <Co K="InputTriggerOn" U="setPin{n}" Nc="1"><In Input="aq{n}"/></Co>
                  <Co K="InputTriggerOff" U="clearPin{n}" Nc="1"><In Input="bq{n}"/></Co>
                  <Co K="Remanence" U="rem{n}" {(n % 2 == 1 ? "Inv='true'" : "")}/>
                  <Co K="Reset" U="r{n}"/><Co K="InputDisable" U="stop{n}"/><Co K="Q" U="q{n}"/>
                </C>
                <C Type="Memory" U="mem{n}" Tp="0">
                  <Co K="Input" U="i{n}" Nc="1"><In Input="q{n}"/></Co><Co K="Q" U="value{n}"/>
                </C>
                """);
        xml.Append("</C></C></ControlList>");
        return NativeProject.Parse(Encoding.UTF8.GetBytes(xml.ToString()));
    }

    private static XElement Xml(NativeProject project) => XElement.Load(new MemoryStream(project.ToBytes()));

    [Fact]
    public void RepeatedCallsCanBeEditedRemovedRediscoveredAndUndoneIndividually()
    {
        var doc = Example();
        var source = Fixture();
        var batch = new InstanceBatch(doc, source);
        var matches = batch.Discovery().Scan();
        Assert.Equal(4, matches.Length);
        Assert.All(matches, r => Assert.True(r.Ready, r.Detail));
        Assert.Equal(4, matches.Select(m => m.Title).Distinct().Count());
        batch.ImportPages(matches);
        Assert.Throws<InvalidDataException>(() => batch.ImportPages(matches));
        Assert.Equal(4, batch.Rows.Count);
        foreach (var r in batch.Rows) r.Selected = r.Call.Anchor!.Id == "switch3";
        batch.RemoveSelected();
        var next = batch.Discovery().Scan();
        Assert.Equal(3, next.Count(m => m.State == MatchState.Mapped));
        var available = Assert.Single(next, m => m.Ready);
        Assert.Equal("switch3", available.Call!.Anchor!.Id);
        batch.ImportPages([available]);
        doc.Change(() => doc.ReplaceInstances(batch.Prepare()));
        Assert.True(XNode.DeepEquals(Xml(source), Xml(SubgraphCompiler.Compile(source, doc.Program).Project)));
        var last = doc.Program.Instances.Last();
        doc.Change(() => doc.SetPage(3, last with { Args = [] }));
        AssertOnlyRemanenceChanges(source, doc.Program, "switch3");
        doc.History(false);
        Assert.True(XNode.DeepEquals(Xml(source), Xml(SubgraphCompiler.Compile(source, doc.Program).Project)));
        doc.History(false);
        Assert.Empty(doc.Program.Instances);
    }

    [Fact]
    public void RejectsDuplicateAnchorsSharedReferencesMissingAnchorsAndNonDigitalMemory()
    {
        var source = Fixture();
        var batch = new InstanceBatch(Example(), source);
        batch.ImportPages(batch.Discovery().Scan());
        var program = batch.Prepare();
        var a = program.Instances[0];
        var b = program.Instances[1];
        Assert.Throws<InvalidDataException>(() => SubgraphCompiler.Preview(program with { Instances = [a, a] }));
        Assert.Throws<InvalidDataException>(() => SubgraphCompiler.Preview(program with { Instances = [a with { Anchor = null }] }));
        Assert.Throws<InvalidDataException>(() => SubgraphCompiler.Compile(source,
            program with { Instances = [a, b with { Inputs = a.Inputs }] }));
        var xml = Xml(source);
        xml.Descendants("C").Single(c => (string?)c.Attribute("U") == "mem1").SetAttributeValue("Tp", "1");
        var changed = NativeProject.Parse(Encoding.UTF8.GetBytes(xml.ToString()));
        Assert.Equal(3, new InstanceBatch(Example(), changed).Discovery().Scan().Count(m => m.Ready));
        Assert.Throws<InvalidDataException>(() => SubgraphCompiler.Compile(changed, program));
    }

    private static void AssertOnlyRemanenceChanges(NativeProject source, SubgraphProgram program, string id)
    {
        var expected = Xml(source);
        var pin = expected.Descendants("C").Single(c => (string?)c.Attribute("U") == id)
            .Elements("Co").Single(p => (string?)p.Attribute("K") == "Remanence");
        Assert.Equal("true", (string?)pin.Attribute("Inv"));
        pin.SetAttributeValue("Inv", null);
        var result = SubgraphCompiler.Compile(source, program).Project;
        Assert.Empty(result.Index.Problems);
        Assert.True(XNode.DeepEquals(expected, Xml(result)), "An unrelated native setting or connection changed.");
    }

    private sealed class SampleFactAttribute : FactAttribute
    {
        public SampleFactAttribute()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("LOXONESTUDIO_SAMPLE")))
                Skip = "Set LOXONESTUDIO_SAMPLE to run the private integration test.";
        }
    }

    [SampleFact]
    public void ImportsOnlyTheThirtyThreeIsolatedPairsAndChangesExactlyOneOfThirtyOne()
    {
        var source = NativeProject.Load(Environment.GetEnvironmentVariable("LOXONESTUDIO_SAMPLE")!);
        var batch = new InstanceBatch(Example(), source);
        var results = batch.Discovery().Scan();
        Assert.Equal(3, results.Count(m => m.State == MatchState.Review));
        batch.ImportPages(results.Where(m => m.Ready));
        var program = SubgraphProgram.Parse(batch.Prepare().ToJson());
        Assert.Equal(new[] { 2, 31 }, program.Instances.GroupBy(c => c.Page).Select(g => g.Count()).Order());
        Assert.Equal(66, program.Instances.SelectMany(c => c.Inputs.Values).Select(b => b.DeviceId).Distinct().Count());
        Assert.Equal(20, program.Instances.Count(c => c.Args.TryGetValue("remember", out var v) && v.GetBoolean()));
        var generated = SubgraphCompiler.Compile(source, program);
        Assert.Equal(66, generated.Pages.Sum(p => p.Blocks.Count));
        Assert.Equal(99, generated.Pages.Sum(p => p.Wires.Count));
        Assert.True(XNode.DeepEquals(Xml(source), Xml(generated.Project)));
        var row = batch.Rows.GroupBy(r => r.Call.Page).Single(g => g.Count() == 31)
            .First(r => r.Values.GetValueOrDefault("remember") == "true");
        foreach (var item in batch.Rows) item.Selected = item == row;
        batch.SetSelected("remember", "false");
        AssertOnlyRemanenceChanges(source, batch.Prepare(), row.Call.Anchor!.Id);
    }

    internal static void Render()
    {
        var doc = Example();
        var batch = new InstanceBatch(doc, Fixture());
        batch.ImportPages(batch.Discovery().Scan());
        foreach (var row in batch.Rows) row.Selected = row.Call.Args.ContainsKey("remember");
        var table = new InstanceTable(null, batch);
        var content = (Grid)table.Content;
        table.Content = null;
        var root = new Border { Background = table.Background, Child = content, UseLayoutRounding = true };
        TextElement.SetForeground(root, table.Foreground);
        TextElement.SetFontFamily(root, table.FontFamily);
        var canvas = new BlueprintCanvas();
        canvas.Refresh(doc);
        void Draw(FrameworkElement element, int w, int h, string variable)
        {
            element.Measure(new Size(w, h));
            element.Arrange(new Rect(0, 0, w, h));
            if (element is BlueprintCanvas bp) bp.Fit();
            element.UpdateLayout();
            if (Environment.GetEnvironmentVariable(variable) is not { Length: > 0 } path) return;
            var bitmap = new RenderTargetBitmap(w * 3 / 2, h * 3 / 2, 144, 144, PixelFormats.Pbgra32);
            bitmap.Render(element);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Open(path, FileMode.Create, FileAccess.Write);
            encoder.Save(stream);
        }
        Draw(canvas, 1210, 370, "LOXONESTUDIO_SWITCH_PREVIEW");
        Draw(root, 974, 620, "LOXONESTUDIO_SWITCH_TABLE");
        Assert.Equal(4, table.Rows.Children.Count);
        Assert.Equal(Visibility.Collapsed, table.Add.Visibility);
        table.CheckAll();
        Assert.Contains("4 instances", table.Message.Text);
        table.Search.Text = "hall off";
        Assert.False(table.Remove.IsEnabled);
        var selectAll = (CheckBox)((DockPanel)table.Columns.Children[0]).Children[0];
        selectAll.IsChecked = true;
        selectAll.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        Assert.Equal("2 selected", table.Selection.Text);
        table.SetValues("false");
        Assert.Equal(new[] { "true", "false", "true", "false" }, batch.Rows.Select(r => r.Values["remember"]));
        table.Search.Text = "absent channel";
        Assert.Equal(Visibility.Visible, table.Empty.Visibility);
        Assert.False(table.Set.IsEnabled);
        table.ClearSearch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.All(table.Rows.Children.Cast<StackPanel>(), p => Assert.Equal(Visibility.Visible, p.Visibility));
    }
}
