using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LoxoneStudio.Editor;
using LoxoneStudio.Loxone;
using Xunit;

namespace LoxoneStudio.Editor.Tests;

internal static class StudioViews
{
    internal static void Render()
    {
        foreach (var template in new[] { "lighting.json", "shading.json", "stored-switch.json", "shade-control.json" })
            Assert.NotEmpty(MainWindow.LoadTemplate(template).Functions);
        if (Environment.GetEnvironmentVariable("LOXONESTUDIO_TRACE_HOME") is { Length: > 0 } home)
            TestForwardedShade(home);
        TestRoomShade();
        TestExplorer();
        var program = SubgraphProgram.Load(Path.Combine(AppContext.BaseDirectory, "comfort.json"));
        var doc = new BlueprintDocument(program);
        var canvas = new BlueprintCanvas();
        canvas.Refresh(doc);
        var bounds = new Size(1320, 620);
        canvas.Measure(bounds);
        canvas.Arrange(new Rect(bounds));
        canvas.Fit();
        Save(canvas, bounds, "comfort");
        canvas.Selected = "correct";
        canvas.ToggleSelection("hot");
        Assert.True(canvas.Selection.SetEquals(["correct", "hot"]));
        canvas.ToggleSelection("hot");
        Assert.Equal("correct", canvas.Selected);
        canvas.StartBox(new(750, 150), true);
        canvas.UpdateBox(new(465, -25));
        canvas.FinishBox();
        Assert.True(canvas.Selection.SetEquals(["correct", "hot"]));
        canvas.StartBox(new(-100, -100), false);
        canvas.UpdateBox(new(2000, 1000));
        Assert.True(canvas.Selection.SetEquals(doc.Graph.Nodes.Keys));
        canvas.UpdateBox(new(740, 180));
        canvas.FinishBox();
        Assert.True(canvas.Selection.SetEquals(["correct", "hot"]));
        canvas.Commit = doc.Change;
        canvas.BeginGroupDrag();
        canvas.MoveGroup(new Vector(16, 24));
        canvas.FinishGroupDrag();
        Assert.Equal(new NodePosition(236, 24), doc.Graph.Layout!["correct"]);
        Assert.Equal(new NodePosition(516, 24), doc.Graph.Layout!["hot"]);
        doc.History(false);
        Assert.Equal(new NodePosition(220, 0), doc.Graph.Layout!["correct"]);
        Assert.Equal(new NodePosition(500, 0), doc.Graph.Layout!["hot"]);
        var wire = doc.Graph.Wires.First();
        doc.Change(() => doc.ToggleConnector(wire, false));
        var reopened = new BlueprintDocument(SubgraphProgram.Parse(doc.Program.ToJson()));
        canvas.Refresh(reopened);
        Assert.Equal(1, canvas.ConnectorNumber(wire));
        Assert.Equal(program.Functions[doc.Active].Wires.ToArray(), reopened.Graph.Wires.ToArray());
        var tags = canvas.ConnectorBoxes(wire).ToArray();
        Assert.Equal(2, tags.Length);
        canvas.MoveConnector = (w, setting) => reopened.Change(() => reopened.ToggleConnector(w, false, setting));
        Assert.NotEqual(BlueprintCanvas.PairColor(1), BlueprintCanvas.PairColor(2));
        Assert.True(canvas.BeginConnectorMove(Center(tags[0])));
        canvas.DragConnector(new(500, -1200));
        canvas.EndConnectorMove(false);
        var movedGraph = SubgraphProgram.Parse(reopened.Program.ToJson());
        canvas.Refresh(new BlueprintDocument(movedGraph));
        Assert.Contains(canvas.ConnectorBoxes(wire), b => (Center(b) - new Point(500, -1200)).Length < 1);
        Assert.NotNull(canvas.ConnectorSetting(wire)!.FromOffset);
        Assert.Null(canvas.ConnectorSetting(wire)!.ToOffset);
        reopened.History(false);
        canvas.Refresh(reopened);
        Assert.Equal(tags, canvas.ConnectorBoxes(wire));
        Assert.True(canvas.PickConnector(Center(tags[0]), true));
        Assert.Equal(wire.To, canvas.SelectedTarget);
        Assert.Equal(wire, canvas.WireAt(Center(tags[1])));
        reopened.Change(() => reopened.Disconnect(wire.To));
        Assert.Empty(reopened.Graph.Connectors!);
        reopened.History(false);
        Assert.Single(reopened.Graph.Connectors!);
        var floor = new BlueprintDocument(SubgraphProgram.Load(Path.Combine(AppContext.BaseDirectory, "floor.json")));
        floor.Active = "OccupiedRoom";
        const string outputTip = "Lighting request for this room.";
        floor.Change(() => floor.SetMember(Member.Output, "light", "light", tooltip: outputTip));
        var reloaded = SubgraphProgram.Parse(floor.Program.ToJson());
        var code = BlueprintCode.Write(reloaded, "OccupiedRoom");
        floor = new BlueprintDocument(BlueprintCode.Read(reloaded, "OccupiedRoom", code));
        var overview = new BlueprintCanvas();
        overview.Refresh(floor);
        Assert.Equal(outputTip, overview.HelpFor("first.out.light").Description);
        Assert.Equal(outputTip, overview.HelpFor("second.out.light").Description);
        Assert.Contains("Number", overview.HelpFor("in.rooms__0__daylight").Detail);
        overview.Measure(bounds);
        overview.Arrange(new Rect(bounds));
        overview.Fit();
        Save(overview, bounds, "floor");
        overview.Zoom(2);
        overview.Reveal("second");
        overview.UpdateLayout();
        Assert.True(overview.MapEnabled);
        Assert.Equal(4, overview.Positions.Count);
        Assert.True(double.IsFinite(overview.WireCenter("out.lights__0").X));
        Save(overview, bounds, "navigation");
        var sim = new GraphSimulation(program with { Instances = [new("Test", doc.Active, [], [])] });
        var window = SimulationView.Create(null, sim);
        var root = (DockPanel)window.Content;
        var grid = (Grid)window.Body.Child;
        var inputs = (StackPanel)((ScrollViewer)((DockPanel)grid.Children[0]).Children[1]).Content;
        var boxes = inputs.Children.OfType<DockPanel>().SelectMany(r => r.Children.OfType<TextBox>()).ToArray();
        Assert.Equal(3, boxes.Length);
        boxes[0].Text = "25";
        boxes[1].Text = "1";
        var toolbar = window.Header.Children.OfType<WrapPanel>().Single();
        var apply = toolbar.Children.OfType<Button>().Single(b => b.Content.ToString() == "Apply inputs");
        apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(1, sim.Read(0, "root.out.alert"));
        Save(root, new Size(1040, 700), "simulation");
        var changes = Enumerable.Range(1, 84).Select(n => new NativeChange($"Room {n}", "Delay", "Time default", "1", "2")).ToArray();
        var diff = StudioDialog.Diff(null, changes, "Continue to export");
        Assert.Contains("80 of 84", diff.Status.Text);
        diff.Header.Children.OfType<TextBox>().Single().Text = "Room 83";
        Assert.Contains("1 of 1", diff.Status.Text);
        diff.Header.Children.OfType<TextBox>().Single().Text = "Room 1";
        Save((DockPanel)diff.Content, new Size(1100, 690), "changes");
    }

    private static Point Center(Rect rect) => new(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2);

    private static void ConnectorAction(MainWindow window, string name) =>
        window.Inspector.Children.OfType<Button>().Single(b => b.Content.ToString() == name)
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void PressDelete(MainWindow window)
    {
        using var source = new HwndSource(new HwndSourceParameters("Keyboard test") { WindowStyle = 0 });
        var key = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Delete)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        window.RaiseEvent(key);
        Assert.True(key.Handled);
    }

    private static void TestForwardedShade(string home)
    {
        var editor = new MainWindow();
        editor.OpenHome(home);
        Assert.True(editor.NativeSurface.PageEditable, editor.PreviewReason.Text);
        var scene = editor.Scene!;
        var call = Assert.Single(scene.Blocks.Values, b => b.Call?.Name == "Room Shade");
        var input = call.Ports.Single(p => p.Name == "heating");
        var output = call.Ports.Single(p => p.Name == "trace");
        var source = Assert.Single(scene.Wires, w => w.To == input.Path).From;
        var target = Assert.Single(scene.Wires, w => w.From == output.Path).To;
        Assert.DoesNotContain(scene.Wires, w => w.From == source && w.To == target);
        Assert.DoesNotContain("No internal wire", editor.NativeSurface.HelpFor(output.Path).Description);
        var result = editor.BuildProject().Project;
        Assert.Empty(result.Index.Problems);
        Assert.Contains(result.Index.Connections, c => c.Source.Id == scene.Ports[source].Address &&
            c.Target.Id == scene.Ports[target].Address);
        var main = (Grid)editor.Content;
        main.Background = editor.Background;
        var size = new Size(1600, 960);
        main.Measure(size);
        main.Arrange(new Rect(size));
        main.UpdateLayout();
        editor.NativeSurface.Reveal(call.Id);
        Save(main, size, "verified-205");
        editor.WireOnPage(null, target, output.Path);
        Assert.DoesNotContain(editor.Scene!.Wires, w => w.To == target);
        editor.History(false);
        Assert.Contains(editor.Scene!.Wires, w => w.From == output.Path && w.To == target);
        editor.WireOnPage(null, input.Path);
        Assert.True(editor.NativeSurface.PageEditable);
        Assert.Contains("heating", Assert.Throws<InvalidDataException>(() => editor.BuildProject()).Message);
        editor.History(false);
        Assert.Equal(result.ToBytes(), editor.BuildProject().Project.ToBytes());
    }

    private static void TestRoomShade()
    {
        var window = new MainWindow();
        var main = (Grid)window.Content;
        main.Background = window.Background;
        var source = NativeProject.Parse("""
            <ControlList Version="285"><C Type="Document" U="root">
              <C Type="DigitalIn" U="a"><Co U="p1" K="AQ"/></C>
              <C Type="DigitalIn" U="b"><Co U="p2" K="AQ"/></C>
              <C Type="Actor" U="c"/><C Type="Actor" U="d"/>
              <C Type="Page" U="page" Title="103">
                <C Type="InputRef" Ref="a" Title="Up button" U="up"><Co K="AI" U="ai"><In Input="p1"/></Co><Co K="AQ" U="u"/></C>
                <C Type="InputRef" Ref="b" Title="Down button" U="down"><Co K="AI" U="bi"><In Input="p2"/></Co><Co K="AQ" U="d1"/></C>
                <C Type="AutoJalousie" U="blind" Title="Window">
                  <Co K="InputTriggerUp" U="i1"/><Co K="InputTriggerDown" U="i2"/>
                  <Co K="EndUp" U="i3"/><Co K="EndDown" U="i4"/><Co K="Shade" U="i5"/>
                  <Co K="AutoShade" U="i6"/><Co K="ReactAutoShade" U="i7"/>
                  <Co K="TimeEnd" U="t" Def="34"/><Co K="TimeEndDown" U="td" Def="40"/>
                  <Co K="OutputUp" U="o1"/><Co K="OutputDown" U="o2"/>
                </C>
                <C Type="OutputRef" Ref="c" Title="Motor up" U="out1"><Co K="AI" U="x"><In Input="o1"/></Co></C>
                <C Type="OutputRef" Ref="d" Title="Motor down" U="out2"><Co K="AI" U="y"><In Input="o2"/></Co></C>
              </C>
            </C></ControlList>
            """u8);
        window.SetSource(source, "Example.Loxone");
        window.OpenPage(window.Pages.Single());
        var size = new Size(1440, 880);
        main.Measure(size);
        main.Arrange(new Rect(size));
        main.UpdateLayout();
        var canvas = window.NativeSurface;
        canvas.Library(new Point(120, 110));
        window.LibraryList.Children.OfType<Button>().Single(b => b.Tag is string t && t.StartsWith("Room Shade ", StringComparison.Ordinal))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var shade = Assert.Single(window.Scene!.Blocks.Values, b => b.Call != null);
        Assert.Equal("Room Shade", shade.Title);
        Assert.Equal(shade.Id, canvas.Selected);
        Assert.Equal(4, shade.Ports.Count);
        Assert.Contains(window.Inspector.Children.OfType<TextBlock>(), label => label.Text == "Config   34");
        foreach (var direction in new[] { "up", "down" })
        {
            string from = window.Scene.Blocks[direction].Ports.Single(p => p.Name == "AQ").Path;
            window.WireOnPage(from, shade.Ports.Single(p => p.Name == direction).Path);
        }
        Assert.Equal(4, window.Scene.Wires.Count);
        window.ArrangePage();
        canvas.InspectNative!(shade.Id);
        canvas.Fit();
        Save(main, size, "room-shade");
        var before = canvas.Positions;
        var a = before["up"];
        var b = before["down"];
        canvas.StartBox(new(a.X - 10, Math.Min(a.Y, b.Y) - 10), false);
        canvas.UpdateBox(new(b.X + 245, Math.Max(a.Y, b.Y) + 100));
        Save(main, size, "selection-box");
        canvas.FinishBox();
        Assert.True(canvas.Selection.SetEquals(["up", "down"]));
        canvas.ToggleSelection(shade.Id);
        Assert.Equal(3, canvas.Selection.Count);
        canvas.ToggleSelection(shade.Id);
        canvas.BeginGroupDrag();
        canvas.MoveGroup(new Vector(-40, 32));
        canvas.FinishGroupDrag();
        Assert.True(canvas.Selection.SetEquals(["up", "down"]));
        Assert.Equal(new NodePosition(a.X - 40, a.Y + 32), canvas.Positions["up"]);
        Assert.Equal(new NodePosition(b.X - 40, b.Y + 32), canvas.Positions["down"]);
        Assert.Equal(before[shade.Id], canvas.Positions[shade.Id]);
        Assert.Equal(4, window.Scene!.Wires.Count);
        window.History(false);
        Assert.Equal(before, canvas.Positions);
        canvas.InspectNative!(shade.Id);
        PressDelete(window);
        Assert.DoesNotContain(shade.Id, window.Scene!.Blocks.Keys);
        Assert.Contains("blind", window.Scene.Blocks.Keys);
        Assert.Equal(2, window.Scene.Wires.Count);
        window.History(false);
        Assert.Equal(before, canvas.Positions);
        Assert.Equal(4, window.Scene!.Wires.Count);
        var cachedProject = window.Scene.Project;
        canvas.OpenCall(shade.Id);
        main.UpdateLayout();
        window.FunctionLayout.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(11, window.Surface.WirePaths.Count());
        foreach (var rect in window.Surface.CardBounds)
        {
            var obstacle = new RectangleGeometry(Rect.Inflate(rect, -1, -1));
            Assert.DoesNotContain(window.Surface.WirePaths, path =>
                path.StrokeContainsWithDetail(new Pen(Brushes.Black, 1), obstacle) != IntersectionDetail.Empty);
        }
        Assert.Contains("Wind alarm", window.Surface.HelpFor("blind.in.Safety").Description);
        Assert.Contains("Boolean", window.Surface.HelpFor("buttons.in.up").Detail);
        window.Surface.Fit();
        Save(main, size, "room-shade-function");
        var blind = window.Surface.Positions["blind"];
        window.Surface.HoverAt(new(blind.X + 32, blind.Y + 64 + 8 * 29));
        window.Surface.ShowHelp();
        Save(main, size, "room-shade-tooltip");
        void Inspect(string caption) => window.Inspector.Children.OfType<Button>()
            .Single(b => b.Content.ToString() == caption).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.Surface.Select("in");
        Inspect("+ Add input");
        var fields = window.Inspector.Children.OfType<TextBox>().ToArray();
        fields[0].Text = "wind";
        const string tip = "Connect the weather station wind alarm.";
        fields[2].Text = tip;
        window.ShowOriginal.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var wind = window.Scene!.Blocks[shade.Id].Ports.Single(p => p.Name == "wind");
        Assert.Same(cachedProject, window.Scene.Project);
        Assert.Empty(wind.Pins);
        Assert.Contains(tip, canvas.HelpFor(wind.Path).Description);
        var button = window.Scene.Blocks["up"].Ports.Single(p => p.Name == "AQ").Path;
        window.WireOnPage(button, wind.Path);
        Assert.Contains(window.Scene!.Wires, w => w.From == button && w.To == wind.Path);
        canvas.OpenCall(shade.Id);
        Assert.Contains(tip, window.Surface.HelpFor("in.wind").Description);
        window.Surface.Select("in");
        Inspect("wind");
        window.Inspector.Children.OfType<TextBox>().First().Text = "windAlarm";
        window.ShowOriginal.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var renamed = window.Scene!.Blocks[shade.Id].Ports.Single(p => p.Name == "windAlarm");
        Assert.Contains(tip, canvas.HelpFor(renamed.Path).Description);
        Assert.Contains(window.Scene.Wires, w => w.From == button && w.To == renamed.Path);
        window.WireOnPage(null, renamed.Path);
        Assert.DoesNotContain(window.Scene!.Wires, w => w.To == renamed.Path);
        canvas.OpenCall(shade.Id);
        window.Surface.Library(new Point(12, 12));
        window.NodeSearch.Text = "blinds";
        Assert.Equal(2, window.LibraryList.Children.OfType<Button>().Count(b => b.Visibility == Visibility.Visible));
        window.NodeSearch.Text = "AutoJalousie";
        var item = Assert.Single(window.LibraryList.Children.OfType<Button>(), b => b.Visibility == Visibility.Visible);
        Assert.Contains(((StackPanel)item.Content).Children.OfType<TextBlock>(), t => t.Text == "Automatic Shading");
    }

    private static void TestExplorer()
    {
        var program = SubgraphProgram.Load(Path.Combine(AppContext.BaseDirectory, "lighting.json"));
        var pages = ExplorerPage.Index(null, program);
        Assert.Equal(2, pages.Length);
        Assert.Single(pages.Single(p => p.Name == "103").Calls);
        var native = NativeProject.Parse("""
          <ControlList Version="285"><C Type="Document" U="root">
          <C Type="Page" U="p" Title="103"><C Type="Sensor" U="in"><Co K="Q" U="q"/></C>
          <C Type="Logic" U="out"><Co K="I" U="i" Nc="1"><In Input="q"/></Co></C></C>
          <C Type="Page" U="second" Title="Other"/></C></ControlList>
          """u8);
        Assert.Equal(3, ExplorerPage.Index(native, program).Length);
        var nativeCanvas = new BlueprintCanvas { InspectNative = _ => { } };
        nativeCanvas.ShowNative(native, "p");
        Assert.Equal(2, nativeCanvas.BlockCount);
        Assert.Equal(1, nativeCanvas.InternalLinks);
        nativeCanvas.ShowNative(native, "second");
        Assert.Equal(0, nativeCanvas.BlockCount);
        var shared = new MainWindow();
        shared.SetSource(NativeProject.Parse("""
            <ControlList Version="285"><C Type="Document" U="root"><C Type="Page" U="p" Title="111">
              <C Type="Sensor" U="in"><Co K="Q" U="q"/></C>
              <C Type="Sensor" U="in2"><Co K="Q" U="q2"/></C>
              <C Type="Logic" U="out"><Co K="I" U="i" Nc="2"><In Input="q"/><In Input="q2"/></Co></C>
            </C><C Type="Page" U="music" Title="111 Music"/></C></ControlList>
            """u8), "demo.Loxone");
        Assert.Equal(2, Assert.Single(shared.Rooms).Sections.Count);
        shared.OpenRoom(Assert.Single(shared.Rooms));
        shared.StudioPageName!.Text = "  Bedroom  ";
        shared.Inspector.Children.OfType<WrapPanel>().SelectMany(row => row.Children.OfType<Button>())
            .Single(button => button.Content.ToString() == "Rename").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("Bedroom", Assert.Single(shared.Rooms).Name);
        Assert.Equal("Bedroom", shared.NativeTitle.Text);
        Assert.Equal("111", shared.Pages.First(p => p.Id == "p").Name);
        shared.History(false);
        Assert.Equal("Room 111", Assert.Single(shared.Rooms).Name);
        shared.SelectEdge(shared.Scene!.Wires.First(w => shared.Scene.Ports[w.From].Address == "q"));
        var chosen = shared.NativeSurface.PageWire!;
        ConnectorAction(shared, "Use connector");
        Assert.Equal(1, shared.NativeSurface.ConnectorNumber(chosen));
        Assert.Equal(2, shared.NativeSurface.ConnectorBoxes(chosen).Count());
        var sharedCanvas = shared.NativeSurface;
        var beforeTags = sharedCanvas.ConnectorBoxes(chosen).ToArray();
        Assert.True(sharedCanvas.BeginConnectorMove(Center(beforeTags[1])));
        sharedCanvas.DragConnector(new(600, -700));
        sharedCanvas.EndConnectorMove(true);
        Assert.Equal(beforeTags, sharedCanvas.ConnectorBoxes(chosen));
        Assert.True(sharedCanvas.BeginConnectorMove(Center(beforeTags[1])));
        sharedCanvas.DragConnector(new(600, -700));
        sharedCanvas.EndConnectorMove(false);
        Assert.NotNull(sharedCanvas.ConnectorSetting(chosen)!.ToOffset);
        Assert.Equal(chosen, sharedCanvas.WireAt(new(600, -700)));
        ConnectorAction(shared, "Reset positions");
        Assert.Equal(beforeTags, sharedCanvas.ConnectorBoxes(chosen));
        shared.History(false);
        Assert.NotNull(sharedCanvas.ConnectorSetting(chosen)!.ToOffset);
        shared.History(false);
        Assert.Null(sharedCanvas.ConnectorSetting(chosen)!.ToOffset);
        Assert.Equal(2, shared.Scene.Wires.Count);
        Assert.Single(shared.Scene.Wires, w => shared.NativeSurface.ConnectorNumber(w) == null);
        shared.History(false);
        Assert.Null(shared.NativeSurface.ConnectorNumber(chosen));
        shared.History(true);
        Assert.Equal(1, shared.NativeSurface.ConnectorNumber(chosen));
        shared.NativeSurface.InspectNative!("in");
        PressDelete(shared);
        Assert.DoesNotContain("in", shared.Scene!.Blocks.Keys);
        Assert.Equal("q2", Assert.Single(shared.Scene.Project.Index.Connections).Source.Id);
        Assert.Empty(shared.Scene.Project.Index.Problems);
        shared.History(false);
        Assert.Equal(1, shared.NativeSurface.ConnectorNumber(chosen));
        shared.NativeSurface.ToggleSelection("in");
        shared.NativeSurface.ToggleSelection("in2");
        PressDelete(shared);
        Assert.Empty(shared.Scene!.Wires);
        Assert.Equal("out", Assert.Single(shared.Scene.Blocks.Keys));
        shared.History(false);
        Assert.Equal(2, shared.Scene!.Wires.Count);
        shared.SelectEdge(chosen);
        PressDelete(shared);
        Assert.Null(shared.NativeSurface.ConnectorNumber(chosen));
        var remainingDriver = Assert.Single(shared.Scene!.Project.Index.Connections);
        Assert.Equal("q2", remainingDriver.Source.Id);
        shared.History(false);
        Assert.Equal(2, shared.Scene!.Project.Index.Connections.Count);
        Assert.Equal(1, shared.NativeSurface.ConnectorNumber(chosen));
        if (Environment.GetEnvironmentVariable("LOXONESTUDIO_LOCAL_HOME") is not { Length: > 0 } path) return;
        var editor = new MainWindow();
        editor.OpenHome(path);
        using var home = JsonDocument.Parse(File.ReadAllText(path));
        string HomeFile(string property) => Path.Combine(Path.GetDirectoryName(path)!, home.RootElement.GetProperty(property).GetString()!);
        var house = SubgraphProgram.Load(HomeFile("Blueprint"));
        var source = NativeProject.Load(HomeFile("Project"));
        var homeBuild = editor.BuildProject();
        Assert.Empty(homeBuild.Project.Index.Problems);
        // Verify the edited home first. The remaining import checks exercise the
        // original room wiring, so use a separate copy for the placement test.
        var study = source.Index.Pages.Single(p => p.Title == "205");
        if (house.Pages?.GetValueOrDefault(study.Id) is { } design &&
            design.Nodes.Any(p => p.Value.Call == "Room Shade"))
        {
            editor.OpenRoom(editor.Rooms.Single(p => p.Id == "room/205"));
            var scene = editor.Scene!;
            var originalControl = scene.Blocks.Values.Single(b => b.Title == "ShadeControl");
            var replacement = scene.Blocks.Values.Single(b => b.Title == "Room Shade");
            if (!scene.Wires.Any(w => scene.Ports[w.To].Block == originalControl.Id))
                foreach (string part in originalControl.Call!.Blocks.Values)
                    Assert.DoesNotContain(part, homeBuild.Project.Index.Objects.Keys);
            var controllerId = replacement.Call!.Blocks["root.blind"];
            foreach (var link in source.Index.Connections.Where(c => c.Source.ObjectId == controllerId &&
                c.Source.Key is "OutputUp" or "OutputDown"))
                Assert.Contains(link, homeBuild.Project.Index.Connections);
            editor.NativeSurface.ToggleSelection(originalControl.Id);
            editor.NativeSurface.ToggleSelection(replacement.Id);
            var oldLayout = editor.NativeSurface.Positions;
            editor.NativeSurface.BeginGroupDrag();
            editor.NativeSurface.MoveGroup(new Vector(16, 8));
            editor.NativeSurface.FinishGroupDrag();
            Assert.Equal(2, editor.NativeSurface.Selection.Count);
            Assert.True(homeBuild.Project.ToBytes().AsSpan().SequenceEqual(editor.BuildProject().Project.ToBytes()));
            editor.History(false);
            Assert.Equal(oldLayout, editor.NativeSurface.Positions);
            editor.NativeSurface.InspectNative!(originalControl.Id);
            PressDelete(editor);
            Assert.DoesNotContain(originalControl.Id, editor.Scene!.Blocks.Keys);
            foreach (var part in originalControl.Call!.Blocks.Values)
                Assert.DoesNotContain(part, editor.Scene.Project.Index.Objects.Keys);
            Assert.Contains(replacement.Id, editor.Scene.Blocks.Keys);
            Assert.True(homeBuild.Project.ToBytes().AsSpan().SequenceEqual(editor.BuildProject().Project.ToBytes()));
            editor.History(false);
            Assert.Equal(oldLayout, editor.NativeSurface.Positions);

            foreach (var key in design.Nodes.Keys.Where(k => design.Nodes[k].Call == "Room Shade").ToArray())
            {
                design.Nodes.Remove(key);
                design.Adoptions.Remove(key);
            }
            design.Feeds.Clear();
            var temp = Path.GetTempFileName();
            try
            {
                File.WriteAllBytes(temp, house.ToJson());
                editor.LoadFile(temp, true);
            }
            finally { File.Delete(temp); }
            editor.OpenRoom(editor.Rooms.Single(p => p.Id == "room/103"));
        }
        var main = (Grid)editor.Content;
        main.Background = editor.Background;
        var size = new Size(1440, 880);
        Save(main, size, "home-pages");
        void CheckGrip(GridSplitter grip, int side)
        {
            var column = editor.Workspace.ColumnDefinitions[side];
            var before = column.ActualWidth;
            var peer = new System.Windows.Automation.Peers.GridSplitterAutomationPeer(grip);
            var transform = (System.Windows.Automation.Provider.ITransformProvider)peer;
            transform.Move(26, 0);
            main.UpdateLayout();
            Assert.NotEqual(before, column.ActualWidth);
            transform.Move(-26, 0);
            main.UpdateLayout();
            Assert.Equal(before, column.ActualWidth, 1);
        }
        CheckGrip(editor.LeftGrip, 0);
        CheckGrip(editor.RightGrip, 2);
        editor.DockTo(editor.DetailsPane, Dock.Left);
        main.UpdateLayout();
        Assert.Equal(3, editor.LeftDock.Children.Count);
        Assert.Empty(editor.RightDock.Children);
        editor.DockTo(editor.ExplorerPane, Dock.Right);
        editor.DockTo(editor.DetailsPane, Dock.Bottom);
        main.UpdateLayout();
        Assert.True(editor.BottomDock.ActualHeight > 120);
        var settings = editor.DockSettings();
        editor.ResetDocks();
        editor.RestoreDocks(settings);
        Save(main, size, "home-docked");
        Assert.Single(editor.RightDock.Children);
        Assert.Single(editor.BottomDock.Children);
        Assert.Empty(editor.LeftDock.Children);
        editor.DockTo(editor.ExplorerPane, Dock.Top);
        main.UpdateLayout();
        Assert.True(editor.TopDock.ActualHeight > 120);
        Assert.True(editor.PageScroll.ActualHeight > 0);
        editor.ResetDocks();
        main.UpdateLayout();
        Assert.Equal(49, editor.Pages.Count);
        var hasShades = house.Functions.ContainsKey("ShadeControl");
        var gestures = house.Functions.ContainsKey("ShadeAuto");
        Assert.Equal(gestures ? 43 : hasShades ? 48 : 47, editor.Pages.Sum(p => p.Calls.Length));
        Assert.Equal(gestures ? 5 : hasShades ? 10 : 9, editor.Pages.Count(p => p.Calls.Length > 0));
        var room = Assert.Single(editor.Scene!.Blocks.Values, b => b.Call != null);
        Assert.Equal("RoomLight", room.Title);
        Assert.Equal(4, editor.NativeSurface.BlockCount);
        Assert.True(editor.NativeSurface.PageEditable);
        Assert.Contains(room.Ports, p => p.Name == "button");
        Assert.Contains(room.Ports, p => p.Name == "lamp");
        editor.NativeSurface.InspectNative!(room.Id);
        Save(main, size, "home-call");
        editor.NativeSurface.OpenCall(room.Id);
        Assert.Contains(editor.CurrentCall, editor.Pages.Single(p => p.Name == "103").Calls);
        Assert.Equal(Visibility.Visible, editor.Surface.Visibility);
        editor.ShowOriginal.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.NotNull(editor.Scene);
        var originalBytes = editor.Scene!.Project.ToBytes();
        Assert.True(originalBytes.AsSpan().SequenceEqual(editor.BuildProject().Project.ToBytes()));
        editor.NativeSurface.InspectNative!(room.Id);
        var timeout = Assert.Single(editor.Inspector.Children.OfType<TextBox>(), t => t.Text == "600");
        timeout.Text = "625";
        var apply = editor.Inspector.Children.OfType<WrapPanel>().Last().Children.OfType<Button>().First();
        apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var differences = NativeProject.Parse(originalBytes).CompareTo(editor.BuildProject().Project);
        Assert.Contains(differences, change => change.After == "625");
        Assert.All(differences, change => Assert.Equal("103", change.Page));
        editor.History(false);
        var button = room.Ports.Single(p => p.Name == "button");
        var motion = room.Ports.Single(p => p.Name == "motion");
        var motionWire = editor.Scene.Wires.Single(w => w.To == motion.Path);
        int before = editor.Scene.Project.Index.Connections.Count;
        editor.WireOnPage(motionWire.From, button.Path);
        Assert.Equal(before, editor.Scene!.Project.Index.Connections.Count);
        Assert.True(editor.Scene.Project.ToBytes().AsSpan().SequenceEqual(editor.BuildProject().Project.ToBytes()));
        foreach (var target in button.Pins)
            Assert.Contains(editor.Scene.Project.Index.Connections, c => c.Target.Id == target &&
                c.Source.Id == editor.Scene.Ports[motionWire.From].Pins[0]);
        editor.History(false);
        Assert.True(originalBytes.AsSpan().SequenceEqual(editor.Scene!.Project.ToBytes()));
        editor.History(true);
        Assert.Equal(2, editor.Scene!.Wires.Count(w => w.From == motionWire.From));
        editor.History(false);
        var wireCenter = editor.NativeSurface.WireCenter(motionWire.To);
        var picked = editor.NativeSurface.WireAt(new(wireCenter.X + 112, wireCenter.Y + 64));
        Assert.True(picked == motionWire, $"Wire center {wireCenter} · {string.Join(", ", editor.NativeSurface.Positions.Values)}");
        editor.NativeSurface.PickPageWire!(motionWire);
        Save(main, size, "home-wire");
        editor.DeleteEdge();
        Assert.DoesNotContain(motionWire, editor.Scene!.Wires);
        Assert.Equal(2, editor.Scene.Wires.Count);
        editor.History(false);
        Assert.True(originalBytes.AsSpan().SequenceEqual(editor.BuildProject().Project.ToBytes()));
        editor.PageSearch.Text = "202";
        var match = Assert.Single(editor.PageList.Children.OfType<Button>());
        match.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("RoomLight", Assert.Single(editor.Scene!.Blocks.Values, b => b.Call != null).Title);
        editor.PageSearch.Clear();
        editor.BackToBP.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(8, editor.NativeSurface.BlockCount);
        editor.BackToBP.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(editor.NativeSurface.PageEditable);
        var entry = editor.Pages.Single(p => p.Name == "101");
        editor.OpenPage(entry);
        Assert.Equal(19, editor.NativeSurface.BlockCount);
        Assert.Equal(Visibility.Collapsed, editor.Surface.Visibility);
        main.UpdateLayout();
        editor.NativeSurface.Fit();
        Save(main, size, "home-config");
        if (hasShades)
        {
            Assert.True(originalBytes.AsSpan().SequenceEqual(source.ToBytes()));
            if (gestures)
            {
                var test = SubgraphProgram.Parse(house.ToJson());
                var buttons = test.Functions["ShadeControl"].Parameters;
                buttons["hold"] = buttons["hold"] with { Default = JsonSerializer.SerializeToElement(0.30m) };
                var timingChanges = source.CompareTo(SubgraphCompiler.Compile(source, test).Project);
                Assert.Equal(6, timingChanges.Count);
                Assert.All(timingChanges, change =>
                {
                    Assert.Contains(change.Page, new[] { "205", "206", "208" });
                    Assert.Equal("Max default", change.Change);
                    Assert.StartsWith("LongClick ", change.Block);
                });
            }
            var parameters = house.Functions["ShadeWake"].Parameters;
            parameters["width"] = parameters["width"] with { Default = JsonSerializer.SerializeToElement(0.7m) };
            var changes = source.CompareTo(SubgraphCompiler.Compile(source, house).Project);
            Assert.Equal(5, changes.Count);
            Assert.Equal(5, changes.Select(c => c.Page).Distinct().Count());
            Assert.All(changes, c =>
            {
                Assert.StartsWith("Monoflop ", c.Block);
                Assert.Equal("Time default", c.Change);
                Assert.Equal("0.7", c.After);
            });
        }
        int wakeCalls = 0, buttonPairs = 0;
        var expected = source.Index.Objects.Values.ToLookup(o => o.ParentId);
        foreach (var row in editor.Pages)
        {
            editor.OpenPage(row);
            Assert.True(editor.NativeSurface.PageEditable);
            Assert.Equal(expected[row.Id].Count(), editor.Scene!.Owners.Count);
            int wake = editor.Scene.Blocks.Values.Count(b => b.Call != null && b.Title == "ShadeWake");
            wakeCalls += wake;
            Assert.Equal(row.Calls.Length + (gestures ? 3 : 1) * wake, editor.Scene.Blocks.Values.Count(b => b.Call != null));
            if (gestures && wake != 0)
            {
                var scene = editor.Scene;
                var control = Assert.Single(scene.Blocks.Values, b => b.Title == "ShadeControl");
                buttonPairs++;
                var links = scene.Wires.Where(w => scene.Ports[w.From].Block == control.Id)
                    .ToLookup(w => scene.Ports[w.From].Name, w => scene.Ports[w.To]);
                Assert.Equal("InputTriggerUp", Assert.Single(links["stepUp"]).Name);
                Assert.Equal("InputTriggerDown", Assert.Single(links["stepDown"]).Name);
                Assert.Equal("Shade", Assert.Single(links["horizontalShade"]).Name);
                Assert.Equal("EndUp", Assert.Single(links["fullyUp"]).Name);
                Assert.Equal("EndDown", Assert.Single(links["fullyDown"]).Name);
                Assert.Equal("ShadeAuto", scene.Blocks[Assert.Single(links["automaticMode"]).Block].Title);
                if (row.Name.StartsWith("102", StringComparison.Ordinal))
                    Assert.Equal("Hala vstávání", scene.Blocks[Assert.Single(links["morning"]).Block].Title);
                else Assert.Empty(links["morning"]);
                var down = Assert.Single(links["fullyDown"]);
                var downWire = scene.Wires.Single(w => w.To == down.Path && scene.Ports[w.From].Name == "fullyDown");
                var drivers = scene.Ports[downWire.From].Pins;
                editor.SelectEdge(downWire);
                editor.DeleteEdge();
                var project = editor.BuildProject().Project;
                Assert.Equal(source.Index.Connections.Count - drivers.Length, project.Index.Connections.Count);
                Assert.DoesNotContain(project.Index.Connections, c => c.Target.Id == down.Pins.Single() && drivers.Contains(c.Source.Id));
                editor.History(false);
                Assert.True(originalBytes.AsSpan().SequenceEqual(editor.BuildProject().Project.ToBytes()));
            }
            Assert.Equal(editor.Scene.Wires.Count, editor.NativeSurface.InternalLinks);
            nativeCanvas.ShowNative(source, row.Id!);
            Assert.Equal(expected[row.Id].Count(), nativeCanvas.BlockCount);
            Assert.Equal(source.Index.Connections.Count(c => source.Index.Objects[c.Source.ObjectId].ParentId == row.Id &&
                source.Index.Objects[c.Target.ObjectId].ParentId == row.Id), nativeCanvas.InternalLinks);
        }
        Assert.Equal(hasShades ? 5 : 0, wakeCalls);
        Assert.Equal(gestures ? 5 : 0, buttonPairs);
        if (hasShades)
        {
            editor.OpenRoom(editor.Rooms.Single(p => p.Id == "room/206"));
            main.UpdateLayout();
            editor.NativeSurface.Fit();
            Save(main, size, "home-shade-room");
            editor.NativeSurface.OpenCall(editor.Scene!.Blocks.Values.Single(b => b.Title == (gestures ? "ShadeControl" : "RoomShade")).Id);
            if (!gestures) editor.Surface.OpenCall("ShadeControl");
            main.UpdateLayout();
            editor.Surface.Fit();
            Save(main, size, "home-shade-control");
            if (gestures)
            {
                var target = "out.horizontalShade";
                editor.Surface.SelectedTarget = target;
                editor.Surface.Select(null);
                ConnectorAction(editor, "Use connector");
                var link = house.Functions["ShadeControl"].Wires.Single(w => w.To == target);
                Assert.Equal(2, editor.Surface.ConnectorBoxes(link).Count());
                Assert.True(originalBytes.AsSpan().SequenceEqual(editor.BuildProject().Project.ToBytes()));
                ConnectorAction(editor, "Show full wire");
                Assert.Null(editor.Surface.ConnectorNumber(link));
                editor.Surface.SelectedTarget = null;
                editor.Surface.Select(null);
                var uses = editor.Inspector.Children.OfType<Button>().Where(b => b.Content is StackPanel p &&
                    p.Children.OfType<TextBlock>().Any(label => label.Text.StartsWith("Page ", StringComparison.Ordinal))).ToList();
                Assert.Equal(5, uses.Count);
                uses.First().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal("ShadeControl", editor.Scene!.Blocks[editor.NativeSurface.Selected!].Title);
                editor.NativeSurface.OpenCall(editor.Scene.Blocks.Values.Single(b => b.Title == "ShadeWake").Id);
            }
            else editor.Surface.OpenCall("ShadeWake");
            main.UpdateLayout();
            editor.Surface.Fit();
            Save(main, size, "home-shade-wake");
        }
        var report = new List<string>();
        foreach (var numbered in editor.Rooms.Where(room => room.Id.StartsWith("room/", StringComparison.Ordinal)))
        {
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            editor.OpenRoom(numbered);
            elapsed.Stop();
            var scene = editor.Scene!;
            Assert.Equal(numbered.Sections.Keys.Sum(id => expected[id].Count()), scene.Owners.Count);
            Assert.Equal(scene.Blocks.Count, scene.BlockSections.Count);
            Assert.Equal(scene.Wires.Count, editor.NativeSurface.InternalLinks);
            var cards = editor.NativeSurface.CardBounds.Select(box => Rect.Inflate(box, -1, -1)).ToArray();
            var obstacles = cards.Select(r => new RectangleGeometry(r)).ToArray();
            var pen = new Pen(Brushes.Black, 1);
            var collisions = editor.NativeSurface.WirePaths.Sum(path => obstacles.Count(r =>
                path.Bounds.IntersectsWith(r.Bounds) && path.StrokeContainsWithDetail(pen, r) != IntersectionDetail.Empty));
            Assert.True(collisions == 0, $"{numbered.Name} has {collisions} wire intersections with cards.");
            var sections = scene.BlockSections.Values.Distinct().ToArray();
            Assert.Equal(RoomSections.Names.Where(sections.Contains), editor.NativeSurface.Frames.Keys);
            bool shade = scene.Blocks.Values.Any(b => b.Type is "CentralShade" or "AutoJalousie");
            Assert.Equal(shade, sections.Contains("Shades"));
            Assert.Equal(scene.Blocks.Values.Any(b => b.Type == "MusicPlayer"), sections.Contains("Audio"));
            foreach (var block in scene.Blocks.Values)
            {
                var name = scene.Section(block.Id);
                if (block.Type.StartsWith("LightController", StringComparison.Ordinal) || block.Title == "RoomLight")
                    Assert.Equal("Lights", name);
                if (block.Type is "CentralShade" or "AutoJalousie" || block.Title == "ShadeControl")
                    Assert.Equal("Shades", name);
                if (block.Type is "IRoomcontrol" or "HeatIRoomController2" or "HVACController")
                    Assert.Equal("Heat", name);
                var sourcePage = source.Index.Objects[scene.Sources[block.Id]].Title ?? "";
                if (block.Type == "MusicPlayer" || sourcePage.EndsWith(" Music", StringComparison.Ordinal))
                    Assert.Equal("Audio", name);
                if (sourcePage == "208" && block.Title.StartsWith("repro ", StringComparison.Ordinal))
                    Assert.Equal("Heat", name);
            }
            report.Add(numbered.Name + $" {elapsed.ElapsedMilliseconds}ms  " + string.Join("  ", scene.Captions.Keys.Select(k =>
                $"{k} {scene.BlockSections.Values.Count(v => v == k)}")));
            foreach (var section in scene.Captions.Keys)
                report.Add(section + "  " + string.Join(" | ", scene.Blocks.Values.Where(b => scene.Section(b.Id) == section)
                    .Select(b => b.Title.StartsWith('O') && b.Title.Skip(1).All(char.IsDigit) ? b.Type : b.Title)));
            if (numbered.Id == "room/205")
            {
                main.UpdateLayout();
                editor.FocusSection("Audio");
                Save(main, size, "home-205-audio");
                editor.FocusSection("Shades");
                Save(main, size, "home-205-shades");
                var control = scene.Blocks.Values.Single(b => b.Title == "ShadeControl");
                var controller = scene.Blocks.Values.Single(b => b.Type == "CentralShade");
                var coords = editor.NativeSurface.Positions;
                var a = coords[control.Id];
                var b = coords[controller.Id];
                editor.NativeSurface.Zoom(1.33);
                editor.NativeSurface.Jump(new((a.X + b.X) / 2 + 160, a.Y + 105));
                Save(main, size, "home-205-routing");
                var command = scene.Wires.Single(w => scene.Ports[w.From].Block == control.Id &&
                    scene.Ports[w.From].Name == "fullyDown");
                editor.SelectEdge(command);
                if (editor.NativeSurface.ConnectorNumber(command) != null)
                    ConnectorAction(editor, "Show full wire");
                ConnectorAction(editor, "Use connector");
                var markers = editor.NativeSurface.ConnectorBoxes(command).ToArray();
                Assert.Equal(2, markers.Length);
                foreach (var marker in markers)
                    Assert.Equal(command, editor.NativeSurface.WireAt(Center(marker)));
                Assert.True(originalBytes.AsSpan().SequenceEqual(editor.BuildProject().Project.ToBytes()));
                Save(main, size, "home-connector");
                var extra = scene.Wires.Where(w => w != command && editor.NativeSurface.ConnectorNumber(w) == null && scene.Ports[w.From].Block == control.Id &&
                    scene.Ports[w.To].Block == controller.Id).Take(3).ToArray();
                foreach (var other in extra)
                {
                    editor.SelectEdge(other);
                    ConnectorAction(editor, "Use connector");
                }
                var surface = editor.NativeSurface;
                var start = Center(markers[0]);
                Assert.True(surface.BeginConnectorMove(start));
                surface.DragConnector(start + new Vector(360, 20));
                surface.EndConnectorMove(false);
                Assert.NotNull(surface.ConnectorSetting(command)!.FromOffset);
                Assert.True(originalBytes.AsSpan().SequenceEqual(editor.BuildProject().Project.ToBytes()));
                surface.InspectNative!(null);
                Assert.Null(surface.PageWire);
                Save(main, size, "home-connector-colors");
                surface.HoverAt(Center(markers[1]));
                Save(main, size, "home-connector-hover");
                Assert.Null(surface.PageWire);
                editor.SelectEdge(command);
                ConnectorAction(editor, "Reset positions");
                foreach (var other in extra)
                {
                    editor.SelectEdge(other);
                    ConnectorAction(editor, "Show full wire");
                }
                Assert.True(editor.NativeSurface.PickConnector(Center(markers[0]), true));
                Assert.Equal(command, editor.NativeSurface.PageWire);
                ConnectorAction(editor, "Show full wire");
                Assert.Empty(editor.NativeSurface.ConnectorBoxes(command));
                Assert.Contains(command, editor.Scene!.Wires);
                editor.SetBlockSection(control.Id, "Others");
                Assert.Equal("Others", editor.Scene!.Section(control.Id));
                Assert.Equal(scene.Sources[control.Id], editor.Scene.Sources[control.Id]);
                Assert.True(originalBytes.AsSpan().SequenceEqual(editor.BuildProject().Project.ToBytes()));
                editor.History(false);
                Assert.Equal("Shades", editor.Scene!.Section(control.Id));
                // Exercise the real two-button circuit without saving any changes to the home.
                var blind = scene.Blocks.Values.Single(b => b.Type == "AutoJalousie");
                editor.FocusSection("Shades");
                editor.AddPageBlock.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                editor.LibraryList.Children.OfType<Button>().Single(b => b.Tag is string tag &&
                    tag.StartsWith("Room Shade ", StringComparison.Ordinal)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var wrapped = Assert.Single(editor.Scene!.Blocks.Values, b => b.Title == "Room Shade");
                foreach (var direction in new[] { "up", "down" })
                {
                    var input = scene.Wires.Single(w => scene.Ports[w.To].Block == control.Id &&
                        scene.Ports[w.To].Name == direction);
                    editor.WireOnPage(input.From, wrapped.Ports.Single(p => p.Name == direction).Path);
                }
                var built = editor.BuildProject().Project;
                foreach (var key in new[] { "OutputUp", "OutputDown" })
                {
                    var wire = Assert.Single(source.Index.Connections, c => c.Source.ObjectId == blind.Id && c.Source.Key == key);
                    Assert.Equal("OutputRef", source.Index.Objects[wire.Target.ObjectId].Type);
                    Assert.Contains(wire, built.Index.Connections);
                }
                foreach (var key in new[] { "TimeEnd", "TimeEndDown" })
                    Assert.Equal(source.Hardware.Port(blind.Id, key), built.Hardware.Port(blind.Id, key));
                for (int step = 0; step < 3; step++) editor.History(false);
                Assert.True(originalBytes.AsSpan().SequenceEqual(editor.BuildProject().Project.ToBytes()));
            }
        }
        if (Environment.GetEnvironmentVariable("LOXONESTUDIO_STUDIO_PREVIEW") is { Length: > 0 } dir)
            File.WriteAllLines(Path.Combine(dir, "room-sections.txt"), report);
        var studio = editor.Rooms.Single(p => p.Id == "room/102");
        Assert.Equal(3, studio.Sections.Count);
        editor.OpenRoom(studio);
        main.UpdateLayout();
        editor.NativeSurface.Fit();
        Assert.Equal(RoomSections.Names, editor.NativeSurface.Frames.Keys);
        Assert.Equal(studio.Sections.Keys.Sum(id => expected[id].Count()), editor.Scene!.Owners.Count);
        Save(main, size, "home-room");
        editor.ArrangePage();
        Assert.True(originalBytes.AsSpan().SequenceEqual(editor.BuildProject().Project.ToBytes()));
        editor.FocusSection("Shades");
        Save(main, size, "home-section");
        var mapping = editor.MappingDialog();
        Save((UIElement)mapping.Content, new(930, 690), "home-mapping");
        mapping.Close();
        var multi = new StudioPage("pair", "Both lights", editor.Pages
            .Where(p => p.Name is "103" or "202").ToDictionary(p => p.Id!, p => p.Name));
        editor.SaveMapping([.. editor.Rooms, multi], multi.Id);
        Assert.Equal(2, editor.Scene!.Blocks.Values.Count(b => b.Call != null));
        Assert.Equal(2, editor.Rooms.Count(p => p.Sections.ContainsKey(multi.Sections.Keys.First())));
        var secondId = multi.Sections.Keys.Last();
        var secondCall = editor.Scene.Blocks.Values.Single(b => b.Call != null && editor.Scene.Sources[b.Id] == secondId);
        editor.NativeSurface.InspectNative!(secondCall.Id);
        Assert.True(originalBytes.AsSpan().SequenceEqual(editor.BuildProject().Project.ToBytes()));
        var firstCall = editor.Scene.Blocks.Values.Single(b => b.Call != null && b != secondCall);
        editor.NativeSurface.ToggleSelection(firstCall.Id);
        PressDelete(editor);
        Assert.DoesNotContain(editor.Scene!.Blocks.Values, b => b.Call != null);
        Assert.Empty(editor.BuildProject().Project.Index.Problems);
        editor.History(false);
        Assert.True(originalBytes.AsSpan().SequenceEqual(editor.BuildProject().Project.ToBytes()));
        Assert.Equal(2, editor.Scene!.Blocks.Values.Count(b => b.Call != null));
        var secondWire = editor.Scene.Wires.First(w => editor.Scene.Ports[w.To].Block == secondCall.Id);
        var remaining = editor.Scene.Wires.Where(w => w != secondWire).ToHashSet();
        editor.SelectEdge(secondWire);
        editor.DeleteEdge();
        Assert.True(remaining.SetEquals(editor.Scene!.Wires));
        Assert.Equal(3, editor.Scene.Wires.Count(w => editor.Scene.Sources[editor.Scene.Ports[w.To].Block] != secondId));
        editor.History(false);
        editor.History(false);
        Assert.DoesNotContain(editor.Rooms, p => p.Id == multi.Id);
        editor.OpenPage(entry);
        var beforeLayout = editor.NativeSurface.Positions;
        editor.ArrangePage();
        Assert.NotEqual(beforeLayout.Values.ToArray(), editor.NativeSurface.Positions.Values.ToArray());
        Save(main, size, "home-arranged");
        editor.History(false);
        Assert.Equal(beforeLayout, editor.NativeSurface.Positions);
        var nativeBlock = editor.Scene!.Blocks.Values.First(b => b.Type == "MultiClick");
        editor.NativeSurface.InspectNative!(nativeBlock.Id);
        editor.Inspector.Children.OfType<TextBox>().First().Text = "Local test title";
        editor.Inspector.Children.OfType<WrapPanel>().Last().Children.OfType<Button>().First()
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("Local test title", editor.BuildProject().Project.Index.Objects[nativeBlock.Id].Title);
        editor.History(false);
        Assert.True(originalBytes.AsSpan().SequenceEqual(editor.BuildProject().Project.ToBytes()));
        editor.NativeSurface.Library(new Point(120, 110));
        Assert.Equal(Visibility.Visible, editor.Library.Visibility);
        Assert.Contains(editor.LibraryList.Children.OfType<Button>(), b => b.Tag is string t && t.StartsWith("ShadeButton ", StringComparison.Ordinal));
        Save(main, size, "home-page-picker");
        editor.NodeSearch.Text = "not";
        editor.LibraryList.Children.OfType<Button>().Single(b => b.Tag as string == "Not" && b.Visibility == Visibility.Visible)
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(Visibility.Collapsed, editor.Library.Visibility);
        Assert.Equal(20, editor.NativeSurface.BlockCount);
        editor.Place(new(Call: "ShadeButton") { Args = new()
        {
            ["hold"] = System.Text.Json.JsonSerializer.SerializeToElement(1),
            [hasShades ? "clickWindow" : "window"] = System.Text.Json.JsonSerializer.SerializeToElement(1),
            ["pulse"] = System.Text.Json.JsonSerializer.SerializeToElement(1)
        } }, new(400, 6), []);
        Assert.Equal(21, editor.NativeSurface.BlockCount);
        Assert.Equal("ShadeButton", editor.Scene!.Blocks[editor.NativeSurface.Selected!].Title);
        editor.FunctionsTab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        editor.FunctionProperties.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        editor.Inspector.Children.OfType<TextBox>().ElementAt(1).Text = "Lighting test";
        editor.Inspector.Children.OfType<StackPanel>().Last().Children.OfType<Button>().First()
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Contains(editor.FunctionLibrary.Children.OfType<DockPanel>(), row =>
            row.Children.OfType<TextBlock>().Any(label => label.Text == "LIGHTING TEST"));
        editor.History(false);
        Save(main, size, "home-library");
        editor.AddNode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(Visibility.Visible, editor.Library.Visibility);
        Save(main, size, "home-picker");
    }

    private static void Save(UIElement root, Size size, string name)
    {
        root.Measure(size);
        root.Arrange(new Rect(size));
        root.UpdateLayout();
        var image = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        image.Render(root);
        if (Environment.GetEnvironmentVariable("LOXONESTUDIO_STUDIO_PREVIEW") is not { Length: > 0 } dir) return;
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(Path.Combine(dir, name + ".png"));
        encoder.Save(stream);
    }
}
