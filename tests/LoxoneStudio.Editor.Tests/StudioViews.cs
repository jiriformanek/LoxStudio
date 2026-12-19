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

internal static partial class StudioViews
{
    // Optional local checks are implemented in a Git-ignored partial class.
    static partial void RenderPrivate();
    static partial void ExplorerPrivate();

    internal static void Render()
    {
        foreach (var template in new[] { "lighting.json", "shading.json", "stored-switch.json", "shade-control.json", "room-lighting.json", "wall-heating.json" })
            Assert.NotEmpty(MainWindow.LoadTemplate(template).Functions);
        RenderPrivate();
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
        // Selection is established programmatically in this fixture. Remove
        // any text-field focus retained from the preceding dialog first.
        Keyboard.ClearFocus();
        using var source = new HwndSource(new HwndSourceParameters("Keyboard test") { WindowStyle = 0 });
        var key = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Delete)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        window.RaiseEvent(key);
        Assert.True(key.Handled);
    }

    private static void TestRoomShade()
    {
        var virtualSource = NativeProject.Parse("""
            <ControlList Version="285"><C Type="Document" U="root">
              <C Type="VirtualIn" U="key" Title="Remote"><Co K="Q" U="keyQ"/></C>
              <C Type="VirtualOutCmd" U="cmd" Title="Command"/>
              <C Type="Memory" U="mem"/>
              <C Type="Page" U="page" Title="103">
                <C Type="InputRef" Ref="mem" U="internal"><Co K="Q" U="memoryQ"/></C>
                <C Type="InputRef" Ref="key" U="remote"><Co K="I" U="in"><In Input="keyQ"/></Co><Co K="AQ" U="out"/></C>
                <C Type="OutputRef" Ref="cmd" U="command"><Co K="AI" U="dest"><In Input="out"/></Co></C>
              </C>
            </C></ControlList>
            """u8);
        var summary = PlanBindings.From(PageCompiler.Build(virtualSource, new([], [])))(
            new StudioPage("room/103", "Office", new() { ["page"] = "Main" }));
        Assert.Equal(1, summary.Inputs);
        Assert.Equal(1, summary.Outputs);
        Assert.Equal(["key", "cmd"], summary.Rows.Select(r => r.DeviceId));
        Assert.All(summary.Rows, row => Assert.True(row.Virtual));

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
        var bindingDialog = window.RoomLayoutDialog(window.Rooms.Single());
        var sketch = ((RoomDesigner)bindingDialog.Tag).Canvas;
        Assert.Null(sketch.BindingIssue!(Assert.Single(sketch.Items)));
        var rocker = new RoomItem("Buttons", "Test rocker")
        {
            Symbol = new(.25, .6), ContactCount = 2, Reference = "up"
        };
        sketch.Items.Add(rocker);
        Assert.Contains("2 · Bottom", sketch.BindingIssue!(rocker)!);
        Assert.Null(sketch.BindingIssue(rocker with { OtherContacts = new() { [2] = "down" } }));
        var lamp = new RoomItem("Lights", "Unmapped light") { Symbol = new(.75, .6) };
        sketch.Items.Add(lamp);
        Assert.Contains("Missing binding", sketch.BindingIssue(lamp)!);
        Save((UIElement)bindingDialog.Content, new(1430, 870), "room-binding-badges");
        bindingDialog.Close();
        var house = window.HouseDialog();
        Save((UIElement)house.Content, new(1100, 660), "house-view");
        var inventory = (StackPanel)((ScrollViewer)((Grid)house.Body.Child).Children[1]).Content;
        var east = Assert.Single(inventory.Children.OfType<DockPanel>(), row => Equals(row.Tag, "Windows"));
        ((TextBox)east.Children[0]).Text = "East office";
        house.Actions.Children.OfType<Button>().Single(b => Equals(b.Content, "Apply"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("East office", Assert.Single(window.Rooms.Single().Items!).Name);
        var table = window.WindowTableDialog();
        Save((UIElement)table.Content, new(1140, 500), "window-table");
        table.Close();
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
        Assert.Equal(8, shade.Ports.Count(p => p.Members == null));
        Assert.Contains(shade.Call!.Graph.InactiveInputs, p => p == "wake");
        Assert.Single(shade.Ports, p => p.Name == "◇ Window" && !p.Output);
        Assert.Contains(window.Inspector.Children.OfType<TextBlock>(), label => label.Text == "Config   34 s");
        foreach (var direction in new[] { "up", "down" })
        {
            string from = window.Scene.Blocks[direction].Ports.Single(p => p.Name == "AQ").Path;
            window.WireOnPage(from, shade.Ports.Single(p => p.Name == direction).Path);
        }
        Assert.Equal(4, window.Scene.Wires.Count);
        var room = window.Rooms.Single();
        var baseline = window.Scene.Project.ToBytes();
        window.PlaceAsset(new(room.Id, room.Items!.Single().Id, "Windows"), new(-500, 300));
        var windowAsset = window.Scene!.Blocks[canvas.Selected!];
        string windowPort = shade.Ports.Single(p => p.Name == "◇ Window").Path;
        window.WireOnPage(windowAsset.Ports.Single(p => RoomAsset.IsWindow(p.Address)).Path, windowPort);
        bool HasShadeOverride() => window.Inspector.Children.OfType<DockPanel>()
            .SelectMany(p => p.Children.OfType<TextBox>()).Any(b => Equals(b.Tag, "TimeEnd"));
        Assert.False(HasShadeOverride());
        Assert.DoesNotContain(window.Inspector.Children.OfType<ComboBox>(), b => Equals(b.Tag, "WP"));
        Assert.Contains(window.Inspector.Children.OfType<Button>(), b => Equals(b.Content, "Edit window settings…"));
        Assert.Contains(window.Inspector.Children.OfType<ComboBox>(), b => Equals(b.Tag, "EnableWake"));
        Assert.Equal(baseline, window.Scene!.Project.ToBytes());
        window.WireOnPage(null, windowPort);
        Assert.True(HasShadeOverride());
        Assert.Contains(window.Inspector.Children.OfType<ComboBox>(), b => Equals(b.Tag, "WP"));
        window.History(false);
        window.History(false);
        window.History(false);
        Assert.Equal(baseline, window.Scene!.Project.ToBytes());
        window.PlaceAsset(new(room.Id, room.Items!.Single().Id, RoomAsset.Shade), new(900, 0));
        var group = window.Scene!.Blocks[shade.Id].Ports.Single(p => p.Members != null && p.Output);
        var motor = window.Scene.Blocks[canvas.Selected!].Ports.Single(p => p.Members != null);
        Assert.Throws<InvalidDataException>(() => window.WireOnPage(group.Path, shade.Ports.Single(p => p.Name == "up").Path));
        window.WireOnPage(group.Path, motor.Path);
        Assert.Single(window.Scene!.Wires, w => w.From == group.Path && w.To == motor.Path);
        Assert.Equal(3, window.Scene.Wires.Count);
        Assert.Equal(2, window.Scene.HiddenIo.Count);
        Assert.Equal(baseline, window.Scene.Project.ToBytes());
        window.History(false);
        window.History(false);
        Assert.Equal(4, window.Scene!.Wires.Count);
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
        Assert.Equal(25, window.Surface.WirePaths.Count());
        foreach (var rect in window.Surface.CardBounds)
        {
            var obstacle = new RectangleGeometry(Rect.Inflate(rect, -1, -1));
            Assert.DoesNotContain(window.Surface.WirePaths, path =>
                path.StrokeContainsWithDetail(new Pen(Brushes.Black, 1), obstacle) != IntersectionDetail.Empty);
        }
        Assert.Contains("Wind alarm", window.Surface.HelpFor("blind.in.Safety").Description);
        Assert.Contains("Button", window.Surface.HelpFor("buttons.in.$ref:Button").Detail);
        window.Surface.Fit();
        Save(main, size, "room-shade-function");
        window.Surface.Select("out");
        void InvokeButton(string caption) => window.Inspector.Children.OfType<Button>().Single(b => Equals(b.Content, caption))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        InvokeButton("+ Add output");
        var newPort = window.Inspector.Children.OfType<TextBox>().ToArray();
        newPort[0].Text = "east";
        newPort[1].Text = "Shade";
        window.ShowOriginal.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Contains(window.Scene!.Blocks[shade.Id].Ports, p => p.Name == "◇ east" && p.Output && p.Members?.Length == 2);
        window.History(false);
        window.History(false);
        cachedProject = window.Scene!.Project;
        canvas.OpenCall(shade.Id);
        main.UpdateLayout();
        window.Surface.Fit();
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
        ExplorerPrivate();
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
