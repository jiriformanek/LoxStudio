using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LoxoneStudio.Core;
using LoxoneStudio.Loxone;
using Xunit;

namespace LoxoneStudio.Editor.Tests;

public class InstanceTests
{
    private static BlueprintDocument Example() =>
        new(SubgraphProgram.Load(Path.Combine(AppContext.BaseDirectory, "lighting.json")));

    [Fact]
    public void AddPagesAndFillRequiredValuesWithoutCopyingHardware()
    {
        var doc = Example();
        var original = doc.Program.ToJson();
        var batch = new InstanceBatch(doc, null);
        Assert.Throws<InvalidDataException>(() => batch.Add(["301", "103"]));
        Assert.Throws<InvalidDataException>(() => batch.Add(["301", "301"]));
        Assert.Equal(2, batch.Rows.Count);
        batch.Add(["301", "302", "303"]);
        Assert.Equal(3, batch.Rows.Count(r => r.Selected));
        Assert.All(batch.Rows.Skip(2), row =>
        {
            Assert.Empty(row.Call.Inputs);
            Assert.Empty(row.Call.Outputs);
            Assert.Equal("Required", batch.ParameterIssue(row, "timeout"));
            Assert.Null(batch.ParameterIssue(row, "startDelay"));
        });
        batch.SetSelected("timeout", "420");
        batch.SetSelected("startDelay", "0,75");
        Assert.Throws<InvalidDataException>(() => batch.SetSelected("startDelay", "-3"));
        batch.SetSelected("remember", "false");
        var result = batch.Prepare();
        Assert.All(result.Instances.Skip(2), call =>
        {
            Assert.Equal(420, call.Args["timeout"].GetInt32());
            Assert.Equal(0.75m, call.Args["startDelay"].GetDecimal());
            Assert.False(call.Args["remember"].GetBoolean());
        });
        Assert.Equal(600, result.Instances[0].Args["timeout"].GetInt32());
        Assert.Equal(300, result.Instances[1].Args["timeout"].GetInt32());
        Assert.Equal(original, doc.Program.ToJson());
        doc.Change(() => doc.ReplaceInstances(result));
        batch.SetSelected("timeout", "120");
        batch.Prepare();
        Assert.Equal(420, doc.Program.Instances[2].Args["timeout"].GetInt32());
        doc.History(false);
        Assert.Equal(original, doc.Program.ToJson());
        doc.History(true);
        Assert.Equal(5, doc.Program.Instances.Count);
    }

    [Fact]
    public void EditingOneFunctionPreservesOtherCallsAndExposesInvalidCells()
    {
        var doc = Example();
        doc.Change(() =>
        {
            doc.NewFunction();
            doc.SetPage(-1, new("300", doc.Active, [], []));
        });
        doc.Active = "RoomLight";
        var batch = new InstanceBatch(doc, null);
        Assert.Equal(2, batch.Rows.Count);
        Assert.Throws<InvalidDataException>(() => batch.Add(["300"]));
        batch.Rows[0].Selected = true;
        batch.RemoveSelected();
        batch.Rows[0].Values["timeout"] = "off";
        Assert.NotNull(batch.ParameterIssue(batch.Rows[0], "timeout"));
        var error = Assert.Throws<InvalidDataException>(() => batch.Prepare());
        Assert.Contains("202 / timeout", error.Message);
        batch.Rows[0].Values["timeout"] = "60";
        batch.Rows[0].Selected = true;
        batch.SetSelected("startDelay", "");
        var result = batch.Prepare();
        Assert.Equal(new[] { "202", "300" }, result.Instances.Select(c => c.Page));
        Assert.False(result.Instances[0].Args.ContainsKey("startDelay"));
        Assert.Equal("Function", result.Instances[1].Function);
    }

    [Fact]
    public void PageInventoryExcludesUsedAndAmbiguousNames()
    {
        var source = NativeProject.Parse(Encoding.UTF8.GetBytes("""
            <ControlList Version="285"><C Type="Document" U="root">
              <C Type="Page" Title="103" U="one"/>
              <C Type="Page" Title="A" U="two"/>
              <C Type="Page" Title="A" U="three"/>
              <C Type="Page" Title="B" U="four"><C Type="LightController2" U="light"/></C>
            </C></ControlList>
            """));
        var batch = new InstanceBatch(Example(), source);
        var page = Assert.Single(batch.AvailablePages);
        Assert.Equal("B", page.Title);
        Assert.Equal(1, page.Controllers);
        Assert.Throws<InvalidDataException>(() => batch.Add(["A"]));
        batch.Add(["B"]);
        Assert.Empty(batch.AvailablePages);
        batch.RemoveSelected();
        Assert.Single(batch.AvailablePages);
    }

    [Fact]
    public void DiscoveryFindsTheExampleAndLeavesOtherRoomsUntouched()
    {
        var program = Example().Program;
        var sample = Environment.GetEnvironmentVariable("LOXONESTUDIO_SAMPLE");
        var source = string.IsNullOrEmpty(sample) ? DiscoveryProject(program) : NativeProject.Load(sample);
        var doc = new BlueprintDocument(program with { Instances = [] });
        var batch = new InstanceBatch(doc, source);
        var scan = batch.Discovery();
        Assert.Throws<OperationCanceledException>(() => scan.Scan(new CancellationToken(true)));
        var results = scan.Scan();
        Assert.Equal(source.Index.Pages.Select(p => p.Title).Distinct().Count(), results.Length);
        Assert.Equal(2, results.Count(r => r.Ready));
        var rooms = results.Where(r => r.Title is "103" or "202").ToArray();
        Assert.Equal(2, rooms.Length);
        Assert.All(rooms, r => Assert.True(r.Ready));
        Assert.Contains("600 s", rooms[0].Detail);
        Assert.Contains("300 s", rooms[1].Detail);
        var other = results.First(r => r.State == MatchState.Review);
        Assert.False(other.Ready);
        Assert.Throws<InvalidDataException>(() => batch.ImportPages([rooms[0], other]));
        Assert.Empty(batch.Rows);
        batch.ImportPages(rooms);
        Assert.All(batch.Rows, r => Assert.True(r.Selected));
        Assert.Empty(doc.Program.Instances);
        var next = batch.Discovery().Scan();
        Assert.Equal(2, next.Count(r => r.State == MatchState.Mapped));
        Assert.Throws<InvalidDataException>(() => batch.ImportPages(rooms));
        Assert.Equal(2, batch.Rows.Count);
        doc.Change(() => doc.ReplaceInstances(batch.Prepare()));
        var expected = SubgraphCompiler.Compile(source, program).Project.ToBytes();
        var actual = SubgraphCompiler.Compile(source, doc.Program).Project.ToBytes();
        Assert.True(expected.AsSpan().SequenceEqual(actual));
        doc.History(false);
        Assert.Empty(doc.Program.Instances);
    }

    [Fact]
    public void DiscoveryRefusesSharedOutputsAndRechecksReservationsBeforeAddingRows()
    {
        var program = Example().Program;
        var source = DiscoveryProject(program, shared: true);
        var doc = new BlueprintDocument(program with { Instances = [] });
        var batch = new InstanceBatch(doc, source);
        var matches = batch.Discovery().Scan().Where(m => m.Title is "103" or "202").ToArray();
        Assert.Equal(2, matches.Length);
        Assert.All(matches, m =>
        {
            Assert.Equal(MatchState.Review, m.State);
            Assert.Contains("same output", m.Detail);
        });
        batch.Add(["103"]);
        var offer = Assert.Single(batch.Discovery().Scan(), m => m.Ready);
        Assert.Equal("202", offer.Title);
        Assert.Equal(1, batch.MatchSelected(importSettings: true).Matched);
        Assert.Throws<InvalidDataException>(() => batch.ImportPages([offer]));
        Assert.Single(batch.Rows);
        Assert.DoesNotContain(batch.Discovery().Scan(), m => m.Ready);
    }

    [Fact]
    public void WiringMatchUsesVirtualConnectionsAndSkipsPartialRows()
    {
        var source = NativeProject.Parse("""
            <ControlList Version="285"><C Type="Document" U="root">
              <C Type="VirtualIn" U="switch"><Co K="Q" U="signal"/></C>
              <C Type="VirtualOutCmd" U="command"><Co K="I" U="act"><In Input="send"/></Co></C>
              <C Type="Page" Title="A" U="page">
                <C Type="InputRef" U="in" Ref="switch">
                  <Co K="AI" U="read"><In Input="signal"/></Co><Co K="AQ" U="button"/>
                </C>
                <C Type="Not" U="invert">
                  <Co K="I" U="i"><In Input="button"/></Co><Co K="Q" U="q"/>
                </C>
                <C Type="OutputRef" U="out" Ref="command">
                  <Co K="AI" U="lamp"><In Input="q"/></Co><Co K="AQ" U="send"/>
                </C>
              </C>
            </C></ControlList>
            """u8.ToArray());
        var graph = new Subgraph(new() { ["trigger"] = SignalKind.Boolean }, new() { ["result"] = SignalKind.Boolean },
            new() { ["gate"] = new("Not", Adopt: new()) },
            [new("in.trigger", "gate.in.I"), new("gate.out.Q", "out.result")]);
        var doc = new BlueprintDocument(new(new() { ["Invert"] = graph }, []));
        var batch = new InstanceBatch(doc, source);
        var proposed = Assert.Single(batch.Discovery().Scan());
        Assert.True(proposed.Ready);
        Assert.Contains("VirtualOutCmd", proposed.Detail);
        batch.Add(["A"]);
        var row = Assert.Single(batch.Rows);
        Assert.Equal(1, batch.MatchSelected().Matched);
        Assert.Equal("switch", row.Call.Inputs["trigger"].DeviceId);
        Assert.Equal("command", row.Call.Outputs["result"].DeviceId);
        Assert.Empty(SubgraphCompiler.Compile(source, batch.Prepare()).Project.Index.Problems);
        row.Call.Outputs.Clear();
        Assert.Equal(1, batch.MatchSelected().Skipped);
        Assert.Empty(row.Call.Outputs);
        Assert.Empty(doc.Program.Instances);
    }

    // Called on the same STA and with the same App resources as the picker test.
    internal static void RenderTable()
    {
        var doc = Example();
        var xml = new StringBuilder("<ControlList Version='285'><C Type='Document' U='root'>");
        foreach (var (n, button, motion, lamp) in new[]
        {
            ("103", "Entry switch", "Ceiling sensor", "Entry light"),
            ("202", "Desk switch", "Hall activity", "Desk lamp"),
            ("203", "Wall switch", "Room activity", "Reading lamp"),
            ("204", "Bedside switch", "Room sensor", "Pendant light")
        })
        {
            bool first = n == "103";
            var b = new Binding(first ? "VoltageIn" : "DigitalIn", "AQ");
            var m = new Binding(first ? "TreeSensor" : "Memory", first ? "AQ" : "Q");
            var l = new Binding(n == "203" ? "VirtualOutCmd" : "Actor", "AI");
            xml.Append($"<C Type='{b.Type}' U='b{n}' Title='{button}'/><C Type='{m.Type}' U='m{n}' Title='{motion}'/>" +
                $"<C Type='{l.Type}' U='l{n}' Title='{lamp}'/><C Type='Page' Title='{n}' U='p{n}'>" +
                $"<C Type='InputRef' U='rb{n}' Ref='b{n}'><Co K='{b.Pin}' U='pb{n}'/></C>" +
                $"<C Type='InputRef' U='rm{n}' Ref='m{n}'><Co K='{m.Pin}' U='pm{n}'/></C>" +
                $"<C Type='OutputRef' U='rl{n}' Ref='l{n}'><Co K='{l.Pin}' U='pl{n}'/></C></C>");
            if (n == "203") doc.SetPage(-1, new(n, doc.Active,
                new() { ["button"] = b, ["motion"] = m }, new() { ["lamp"] = l })
                { Args = new() { ["timeout"] = JsonSerializer.SerializeToElement(420) } });
        }
        xml.Append("</C></ControlList>");
        var source = NativeProject.Parse(Encoding.UTF8.GetBytes(xml.ToString()));
        var batch = new InstanceBatch(doc, source);
        batch.Add(["204"]);
        foreach (var row in batch.Rows) row.Selected = row.Call.Page is "202" or "203";
        var table = new InstanceTable(null, batch);
        var content = (Grid)table.Content;
        table.Content = null;
        var root = new Border { Background = table.Background, Child = content, UseLayoutRounding = true };
        TextElement.SetForeground(root, table.Foreground);
        TextElement.SetFontFamily(root, table.FontFamily);
        table.Value.Text = "480";
        var size = new Size(1290, 610);
        root.Measure(size);
        root.Arrange(new Rect(size));
        root.UpdateLayout();
        Assert.Equal("2 selected", table.Selection.Text);
        Assert.Equal("4 pages   ·   1 incomplete", table.Summary.Text);
        Assert.Equal(4, table.Rows.Children.Count);
        Assert.True(table.Set.IsEnabled);
        Assert.True(table.Import.IsEnabled);
        Assert.False(table.Match.IsEnabled);
        if (Environment.GetEnvironmentVariable("LOXONESTUDIO_INSTANCES_PREVIEW") is { Length: > 0 } path)
        {
            var bitmap = new RenderTargetBitmap(1935, 915, 144, 144, PixelFormats.Pbgra32);
            bitmap.Render(root);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Open(path, FileMode.Create, FileAccess.Write);
            encoder.Save(stream);
        }
        table.Import.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Contains("Skipped 2", table.Message.Text);
        Assert.Equal("300", batch.Rows[1].Values["timeout"]);
        table.SetValues("480");
        Assert.Equal("480", batch.Rows[1].Values["timeout"]);
        Assert.Equal("480", batch.Rows[2].Values["timeout"]);
        Assert.Equal("600", batch.Rows[0].Values["timeout"]);
        Assert.Throws<InvalidDataException>(table.CheckAll);
        Assert.Equal(3, doc.Program.Instances.Count);
        RenderDiscovery();
        RenderShadeButtons();
        StoredSwitchTests.Render();
        StudioViews.Render();
    }

    private static void RenderShadeButtons()
    {
        var doc = new BlueprintDocument(SubgraphProgram.Load(Path.Combine(AppContext.BaseDirectory, "shading.json")));
        var canvas = new BlueprintCanvas();
        var size = new Size(1220, 690);
        foreach (var name in doc.Program.Functions.Keys)
        {
            doc.Active = name;
            canvas.Refresh(doc);
            canvas.Measure(size);
            canvas.Arrange(new Rect(size));
            canvas.Fit();
            canvas.UpdateLayout();
            if (name != "ShadeButtons" ||
                Environment.GetEnvironmentVariable("LOXONESTUDIO_SHADING_PREVIEW") is not { Length: > 0 } path) continue;
            var bitmap = new RenderTargetBitmap(1830, 1035, 144, 144, PixelFormats.Pbgra32);
            bitmap.Render(canvas);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Open(path, FileMode.Create, FileAccess.Write);
            encoder.Save(stream);
        }
    }

    private static NativeProject DiscoveryProject(SubgraphProgram program, bool shared = false)
    {
        var xml = new StringBuilder("<ControlList Version='285'><C Type='Document' U='root'>");
        foreach (var call in program.Instances)
        {
            string n = call.Page;
            bool first = n == "103";
            var b = call.Inputs["button"];
            var m = call.Inputs["motion"];
            xml.Append($"""
                <C Type="{b.Type}" U="b{n}" Title="{(first ? "Entry switch" : "Desk switch")}"><Co K="Q" U="bs{n}"/></C>
                <C Type="{m.Type}" U="m{n}" Title="{(first ? "Ceiling sensor" : "Hall activity")}"><Co K="Q" U="ms{n}"/></C>
                <C Type="Actor" U="l{n}" Title="{(first ? "Entry light" : "Desk lamp")}"/>
                <C Type="Page" Title="{n}" U="p{n}">
                  <C Type="InputRef" U="rb{n}" Ref="b{n}">
                    <Co K="AI" U="bi{n}"><In Input="bs{n}"/></Co><Co K="{b.Pin}" U="pb{n}"/>
                  </C>
                  <C Type="InputRef" U="rm{n}" Ref="m{n}">
                    <Co K="AI" U="mi{n}"><In Input="ms{n}"/></Co><Co K="{m.Pin}" U="pm{n}"/>
                  </C>
                  <C Type="OutputRef" U="rl{n}" Ref="l{(shared ? "103" : n)}"><Co K="AI" U="pl{n}"/></C>
                  <C Type="LightController2" U="light{n}">
                    <Co K="I1" U="on{n}"/><Co K="Reset" U="reset{n}"/><Co K="AQ1" U="lamp{n}"/>
                  </C>
                </C>
                """);
        }
        xml.Append("""
            <C Type="Page" Title="203" U="three"><C Type="LightController2" U="lc"/></C>
            <C Type="Page" Title="204" U="four"/>
            <C Type="Page" Title="Heating" U="heat"/>
            </C></ControlList>
            """);
        return SubgraphCompiler.Compile(NativeProject.Parse(Encoding.UTF8.GetBytes(xml.ToString())), program).Project;
    }

    private static void RenderDiscovery()
    {
        var program = Example().Program;
        var source = DiscoveryProject(program);
        var doc = new BlueprintDocument(program with { Instances = [] });
        var batch = new InstanceBatch(doc, source);
        batch.Add(["204"]);
        var scan = batch.Discovery();
        var matches = scan.Scan();
        var dialog = new FindPages(null, scan);
        dialog.ShowResults(matches);
        var content = (Grid)dialog.Content;
        dialog.Content = null;
        var root = new Border { Background = dialog.Background, Child = content, UseLayoutRounding = true };
        TextElement.SetForeground(root, dialog.Foreground);
        TextElement.SetFontFamily(root, dialog.FontFamily);
        var size = new Size(960, 602);
        void Layout()
        {
            root.Measure(size);
            root.Arrange(new Rect(size));
            root.UpdateLayout();
        }
        Layout();
        Assert.Equal(5, dialog.Pages.Items.Count);
        Assert.False(dialog.Import.IsEnabled);
        Assert.Equal(2, matches.Count(m => m.Ready));
        dialog.SelectReady.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Layout();
        Assert.Equal(2, dialog.Selection.Length);
        Assert.True(dialog.Import.IsEnabled);
        if (Environment.GetEnvironmentVariable("LOXONESTUDIO_DISCOVERY_PREVIEW") is { Length: > 0 } path)
        {
            var bitmap = new RenderTargetBitmap(1440, 903, 144, 144, PixelFormats.Pbgra32);
            bitmap.Render(root);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Open(path, FileMode.Create, FileAccess.Write);
            encoder.Save(stream);
        }
        dialog.Search.Text = "desk lamp";
        Assert.Single(dialog.Pages.Items.Cast<PageMatch>());
        Assert.Contains("1 selected outside", dialog.Hint.Text);
        dialog.SelectReady.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("103", Assert.Single(dialog.Selection).Title);
        dialog.Search.Text = "";
        var review = dialog.Filters.Children.Cast<Button>().Single(b => b.Tag is MatchState.Review);
        review.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("203", Assert.Single(dialog.Pages.Items.Cast<PageMatch>()).Title);
        Assert.False(dialog.SelectReady.IsEnabled);
        Assert.Contains("Monoflop", dialog.Detail.Text);
        Assert.Single(batch.Rows);
        batch.ImportPages(dialog.Selection);
        Assert.Equal("103", Assert.Single(batch.Rows, r => r.Selected).Call.Page);
        Assert.Empty(doc.Program.Instances);
    }
}
