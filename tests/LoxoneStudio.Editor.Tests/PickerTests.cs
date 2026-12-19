using System.IO;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LoxoneStudio.Loxone;
using Xunit;

namespace LoxoneStudio.Editor.Tests;

public class PickerTests
{
    // Use the real dialog's visual tree without showing a window, focusing controls
    // or reading the desktop. Only the fictional project can produce a preview.
    [Fact]
    public void RendersEditorDialogsAndChecksFilterAndBulkEditState()
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { RenderExample(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
    }

    private static void RenderLive()
    {
        var source = NativeProject.Parse("""
            <ControlList Version="285"><C Type="Document" U="root">
              <C Type="LoxLIVE" Serial="504F94112233" U="test"/>
              <C Type="Page" U="p" Title="Study">
                <C Type="Sensor" U="button"><Co K="Q" U="12345678-9abc-def0-1122334455667788"/></C>
                <C Type="Logic" U="11112222-3333-4444-5555666677778888"><Co K="I" U="target" Nc="1"><In Input="12345678-9abc-def0-1122334455667788"/></Co></C>
              </C>
              <C Type="Page" U="q" Title="Office"/>
            </C></ControlList>
            """u8);
        var window = new MainWindow();
        window.SetSource(source, "Study.Loxone");
        window.Server.Profiles.ProfileName.Text = "Study";
        window.Server.Host.Text = "studio.test";
        var bar = window.ConnectionBar;
        var panel = window.Monitor;
        var grid = (Grid)window.Content;
        window.Content = null;
        var root = new Border { Background = window.Background, Child = grid, UseLayoutRounding = true };
        TextElement.SetForeground(root, window.Foreground);
        TextElement.SetFontFamily(root, window.FontFamily);
        var size = new Size(1360, 830);
        void Layout()
        {
            root.Measure(size);
            root.Arrange(new Rect(size));
            root.UpdateLayout();
        }
        Layout();
        var id = Guid.NewGuid();
        var motion = Guid.NewGuid();
        var lamp = Guid.NewGuid();
        Guid sensor = new("12345678-9abc-def0-1122-334455667788");
        window.BeginLive([new(sensor, "Study / Button"),
            new(id, "Study / Lamp · active", new Guid("11112222-3333-4444-5555-666677778888"), "active")]);
        Assert.Equal(Visibility.Visible, panel.Visibility);
        Assert.Equal("Connected", bar.ConnectionState.Text);
        Assert.True(bar.Settings.IsEnabled);
        Assert.Equal("Study", bar.ServerName.Text);
        Assert.Equal("STOP", bar.LiveLabel.Text);
        Assert.False(bar.Upload.IsEnabled);
        Assert.True(window.Tools.IsEnabled && window.GraphBar.IsEnabled && window.AddPageBlock.IsEnabled);
        Assert.True(window.FunctionsTab.IsEnabled && window.Actions.IsEnabled && bar.Validate.IsEnabled);
        Assert.Equal(Visibility.Visible, window.DetailsPane.Visibility);
        Assert.Equal(3, window.RightDock.Children.Count);
        Assert.NotNull(window.NativeSurface.MonitorPin);
        panel.ApplyReadings(new() { [sensor] = new(12), [id] = new(1) });
        Assert.Equal("active 1", Assert.Single(window.NativeSurface.BlockReadings).Value);
        Assert.All(window.NativeSurface.Readings.Values, reading => Assert.Equal(12, reading.Number));
        Assert.Equal(2, window.NativeSurface.Readings.Count);
        var link = Assert.Single(window.Scene!.Wires);
        window.SelectEdge(link);
        window.DeleteEdge();
        Assert.Empty(window.Scene.Wires);
        Assert.Single(window.NativeSurface.Readings);
        window.History(false);
        Assert.Single(window.Scene.Wires);
        Assert.Equal(2, window.NativeSurface.Readings.Count);
        window.DockTo(window.LivePane, Dock.Left);
        Assert.Single(window.RightDock.Children);
        Assert.Equal(3, window.LeftDock.Children.Count);
        window.ResetDocks();
        window.OpenPage(window.Pages[1]);
        Assert.Empty(window.NativeSurface.BlockReadings);
        Assert.Empty(window.NativeSurface.Readings);
        window.ShowNative(window.Pages[0]);
        Assert.Equal(2, window.NativeSurface.Readings.Count);
        window.EndLive("Live stopped.");
        Assert.Null(window.NativeSurface.MonitorPin);
        Assert.Empty(window.NativeSurface.Readings);
        Assert.Equal(Visibility.Collapsed, panel.Visibility);
        Assert.Equal("LIVE", bar.LiveLabel.Text);
        Assert.True(bar.Download.IsEnabled && bar.Upload.IsEnabled && bar.Validate.IsEnabled);
        bar.Present("Study", true, false, "studio.test");
        Assert.Equal("Ready", bar.ConnectionState.Text);
        Layout();
        if (Environment.GetEnvironmentVariable("LOXONESTUDIO_PANEL_PREVIEW") is { Length: > 0 } panelFile)
        {
            var bitmap = new RenderTargetBitmap((int)bar.ActualWidth, (int)bar.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            var visual = new DrawingVisual();
            using (var context = visual.RenderOpen())
                context.DrawRectangle(new VisualBrush(bar), null, new Rect(bar.RenderSize));
            bitmap.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var output = File.Create(panelFile);
            encoder.Save(output);
        }
        bar.Notify("A test message", true);
        Assert.Equal(Visibility.Visible, bar.Unread.Visibility);
        window.LoadFile(Path.Combine(AppContext.BaseDirectory, "lighting.json"));
        window.BeginLive([new(id, "Study / Wall switch · active"), new(motion, "Study / Motion · active"),
            new(lamp, "Study / Ceiling light · active"), new(Guid.NewGuid(), "Hall / Presence · active")]);
        void Click(Button b)
        {
            Assert.True(b.IsEnabled);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        panel.Search.Text = "Study";
        Assert.Equal(3, panel.States.Items.Count);
        panel.States.SelectedIndex = 0;
        Click(panel.Add);
        window.Surface.MonitorPin!("in.button");
        Click(panel.Link);
        panel.States.SelectedIndex = 1;
        window.Surface.MonitorPin("in.motion");
        Click(panel.Link);
        panel.States.SelectedIndex = 2;
        window.Surface.MonitorPin("out.lamp");
        Click(panel.Link);
        Click(panel.Add);
        panel.ApplyReadings(new() { [id] = new(1), [motion] = new(0), [lamp] = new(1) });
        Assert.True(window.Surface.Readings["controller.in.I1"].Active);
        Assert.True(window.Surface.Readings["start.in.InputTrigger[0]"].Active);
        Assert.Equal("0", window.Surface.Readings["in.motion"].Display);
        Assert.True(window.Surface.Readings["controller.out.AQ1"].Active);
        Layout();
        static IEnumerable<string> Labels(DependencyObject node)
        {
            if (node is TextBlock label) yield return label.Text;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                foreach (string text in Labels(VisualTreeHelper.GetChild(node, i))) yield return text;
        }
        Assert.Contains("Study / Ceiling light · active", Labels(panel.Watch));
        Assert.Contains("1", Labels(panel.Watch));
        if (Environment.GetEnvironmentVariable("LOXONESTUDIO_LIVE_PREVIEW") is { Length: > 0 } file)
        {
            var bitmap = new RenderTargetBitmap(1360, 830, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(root);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var output = File.Create(file);
            encoder.Save(output);
        }
        window.Surface.Library(new Point(120, 110));
        Assert.Equal(Visibility.Visible, window.Library.Visibility);
        Click(window.LibraryList.Children.OfType<Button>().Single(b => b.Tag as string == "Not"));
        Assert.Equal(Visibility.Collapsed, window.Library.Visibility);
        Assert.True(window.Surface.Readings["controller.in.I1"].Active);
        window.History(false);
        window.ShowCall(1);
        Assert.Empty(window.Surface.Readings);
        Assert.Equal(2, panel.Watch.Items.Count);
        window.ShowCall(0);
        window.Surface.MonitorPin("controller.in.I1");
        Click(panel.Unlink);
        Assert.False(window.Surface.Readings.ContainsKey("in.button"));
        window.Surface.MonitorPin("out.lamp");
        window.EndLive("Live stopped.");
        Assert.Null(window.Surface.MonitorPin);
        Assert.Empty(window.Surface.Readings);
        Assert.Empty(panel.Watch.Items);
        Assert.Empty(panel.States.Items);
        window.Close();
    }

    private static void RenderExample()
    {
        var app = new App();
        app.InitializeComponent();
        RenderLive();
        var server = new MiniserverDialog();
        var serverGrid = (Grid)server.Content;
        serverGrid.Measure(new Size(580, 610));
        serverGrid.Arrange(new Rect(0, 0, 580, 610));
        serverGrid.UpdateLayout();
        Assert.Equal("21", server.Port.Text);
        Assert.Equal("443", server.Https.Text);
        server.SetGeneration("504F94112233");
        Assert.Equal("80", server.Gen1Port.Text);
        Assert.Equal(Visibility.Visible, server.Gen1PortFields.Visibility);
        Assert.Equal(Visibility.Collapsed, server.TlsPortFields.Visibility);
        Assert.Contains("Gen 1", server.TransportNotice.Text);
        server.SetGeneration("504F94A12233");
        Assert.Equal(Visibility.Collapsed, server.Gen1PortFields.Visibility);
        Assert.Equal(Visibility.Visible, server.TlsPortFields.Visibility);
        server.SetGeneration("504F94112233");
        serverGrid.UpdateLayout();
        Assert.True(server.Start.IsEnabled);
        Assert.True(server.Read.IsEnabled);
        Assert.False(server.Send.IsEnabled);
        Assert.False(server.LoadCopy.IsEnabled);
        Assert.False(server.Restart.IsEnabled);
        Assert.True(server.Restart.ActualWidth > 100);
        Assert.True(server.Send.ActualWidth > 100 && server.Password.ActualHeight > 20);
        Assert.False(server.Profiles.Remember.IsChecked);
        Assert.False(server.Profiles.Automatic.IsEnabled);
        Assert.True(server.Profiles.Saved.ActualWidth > 120);
        if (Environment.GetEnvironmentVariable("LOXONESTUDIO_FTP_PREVIEW") is { Length: > 0 } preview)
        {
            var bitmap = new RenderTargetBitmap(580, 610, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(serverGrid);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var output = File.Create(preview);
            encoder.Save(output);
        }
        server.Host.Text = "localhost";
        server.Password.Password = "test";
        Assert.False(server.Send.IsEnabled);
        server.Shutdown();
        Assert.Empty(server.Password.Password);
        var project = NativeProject.Parse(Encoding.UTF8.GetBytes("""
            <ControlList Version="285"><C Type="Document" U="root">
              <C Type="Page" U="floor" Title="103">
                <C Type="OutputRef" U="out" Ref="v103"><Co K="AI" U="i1"/><Co K="AQ" U="q1"/></C>
              </C>
              <C Type="Actor" U="relay" Title="Relay 1"><Co K="I" U="a"/></C>
              <C Type="VirtualOut" U="host">
                <C Type="VirtualOutCmd" U="v103" Title="Ceiling light"><Co K="I" U="b"><In Input="q1"/></Co></C>
                <C Type="VirtualOutCmd" U="v104" Title="Desk lamp"><Co K="I" U="c"/></C>
                <C Type="VirtualOutCmd" U="v105" Title="Hallway pendant"><Co K="I" U="d"><In Input="q1"/></Co></C>
                <C Type="VirtualOutCmd" U="v106" Title="Reading light"><Co K="I" U="e"/></C>
                <C Type="VirtualOutCmd" U="v107" Title="Wall lights"><Co K="I" U="f"/></C>
              </C>
            </C></ControlList>
            """));
        var call = new PageCall("103", "RoomLight", [], new() { ["lamp"] = new("VirtualOutCmd", "AI", "out") });
        var rows = HardwareSelection.Channels(project, new([], [call]), call, "lamp", false);
        var picker = new HardwarePicker(null, "RoomLight    /    Page 103", "Choose output   ·   lamp", rows);
        var content = (Grid)picker.Content;
        picker.Content = null;
        var root = new Border { Background = picker.Background, Child = content, UseLayoutRounding = true };
        TextElement.SetForeground(root, picker.Foreground);
        TextElement.SetFontFamily(root, picker.FontFamily);
        var size = new Size(810, 608);
        void Layout()
        {
            root.Measure(size);
            root.Arrange(new Rect(size));
            root.UpdateLayout();
        }
        Layout();
        Assert.Equal(6, picker.Items.Items.Count);
        picker.ActiveFilter = "Virtual";
        Layout();
        Assert.Equal(5, picker.Items.Items.Count);
        Assert.Equal("4 available   /   5 shown", picker.Counter.Text);
        Assert.Equal("Ceiling light", picker.Result?.Name);
        Assert.True(picker.Choose.IsEnabled);
        var busy = Assert.Single(picker.Items.Items.Cast<PickRow>(), r => !r.Enabled);
        var container = Assert.IsType<ListBoxItem>(picker.Items.ItemContainerGenerator.ContainerFromItem(busy));
        Assert.False(container.IsEnabled);
        picker.Items.SelectedItem = picker.Items.Items.Cast<PickRow>().Single(r => r.Name == "Desk lamp");
        Layout();
        Assert.Equal("v104", picker.Result?.Option?.Binding.DeviceId);
        Assert.True(picker.Choose.IsEnabled);
        if (Environment.GetEnvironmentVariable("LOXONESTUDIO_PICKER_PREVIEW") is { Length: > 0 } file)
        {
            var bitmap = new RenderTargetBitmap(1620, 1216, 192, 192, PixelFormats.Pbgra32);
            bitmap.Render(root);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Open(file, FileMode.Create, FileAccess.Write);
            encoder.Save(stream);
        }
        picker.Search.Text = "  DESK  ";
        Assert.Single(picker.Items.Items.Cast<PickRow>());
        picker.Search.Text = "no matches";
        Assert.Equal(Visibility.Visible, picker.Empty.Visibility);
        Assert.False(picker.Choose.IsEnabled);
        picker.Search.Text = "";
        picker.ActiveFilter = "On page";
        Assert.Equal("v103", picker.Result?.Option?.Channel.Id);
        picker.ActiveFilter = "Available";
        Assert.DoesNotContain(busy, picker.Items.Items.Cast<PickRow>());
        picker.ActiveFilter = "Non-virtual";
        Assert.Equal("Actor", Assert.Single(picker.Items.Items.Cast<PickRow>()).Kind);
        InstanceTests.RenderTable();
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
    public void ImportRecoversWiringAndOverridesWithoutChangingDefaultsOrUserEdits()
    {
        var source = NativeProject.Load(Environment.GetEnvironmentVariable("LOXONESTUDIO_SAMPLE")!);
        var program = SubgraphProgram.Load(Path.Combine(AppContext.BaseDirectory, "lighting.json"));
        var doc = new BlueprintDocument(program with { Instances = [] });
        var batch = new InstanceBatch(doc, source);
        batch.Add(["103", "202", "107"]);
        batch.Rows[0].Values["timeout"] = "480";
        var result = batch.MatchSelected(importSettings: true);
        Assert.Equal(1, result.Matched);
        Assert.Equal(2, result.Skipped);
        Assert.Contains("timeout", result.Reason);
        Assert.True(batch.Rows[0].Unbound);
        Assert.Equal("480", batch.Rows[0].Values["timeout"]);
        Assert.True(batch.Rows[2].Unbound);
        Assert.Empty(batch.Rows[2].Values);
        Assert.Equal("300", batch.Rows[1].Values["timeout"]);
        Assert.Equal("0.5", batch.Rows[1].Values["startDelay"]);
        Assert.Equal(2, batch.Rows[1].Values.Count);
        foreach (var row in batch.Rows) row.Selected = row.Call.Page == "107";
        batch.RemoveSelected();
        foreach (var row in batch.Rows) row.Selected = true;
        batch.SetSelected("timeout", "");
        var retry = batch.MatchSelected(importSettings: true);
        Assert.True(retry.Matched == 2, retry.Reason);
        Assert.Equal("600", Assert.Single(batch.Rows[0].Values).Value);
        Assert.Equal("300", batch.Rows[1].Values["timeout"]);
        Assert.Empty(doc.Program.Instances);
        doc.Change(() => doc.ReplaceInstances(batch.Prepare()));
        var expected = SubgraphCompiler.Compile(source, program).Project.ToBytes();
        var actual = SubgraphCompiler.Compile(source, doc.Program).Project.ToBytes();
        Assert.True(expected.AsSpan().SequenceEqual(actual));
        doc.History(false);
        Assert.Empty(doc.Program.Instances);
    }

    [SampleFact]
    public void EmptyRowsRecoverOnlyUnambiguousBindingsAndReproduceTheExampleExport()
    {
        var source = NativeProject.Load(Environment.GetEnvironmentVariable("LOXONESTUDIO_SAMPLE")!);
        var program = SubgraphProgram.Load(Path.Combine(AppContext.BaseDirectory, "lighting.json"));
        var doc = new BlueprintDocument(program with { Instances = [] });
        var batch = new InstanceBatch(doc, source);
        batch.Add(["103", "202", "107"]);
        var result = batch.MatchSelected();
        Assert.True(result.Matched == 2, result.Reason);
        Assert.Equal(1, result.Skipped);
        Assert.True(batch.Rows[2].Unbound);
        Assert.NotNull(batch.Rows[2].MatchIssue);
        Assert.Equal("Q", batch.Rows[1].Call.Inputs["motion"].Pin);
        foreach (var row in batch.Rows.Take(2))
        {
            Assert.Empty(row.Values);
            Assert.Equal("Required", batch.ParameterIssue(row, "timeout"));
            Assert.All(row.Call.Inputs.Values.Concat(row.Call.Outputs.Values), b => Assert.NotNull(b.Id));
        }
        Assert.Equal(3, batch.MatchSelected().Skipped);
        foreach (var row in batch.Rows) row.Selected = row.Call.Page == "107";
        batch.RemoveSelected();
        batch.Rows[0].Values["timeout"] = "600";
        batch.Rows[1].Values["timeout"] = "300";
        batch.Rows[1].Values["startDelay"] = "0.5";
        var expected = SubgraphCompiler.Compile(source, program).Project.ToBytes();
        var actual = SubgraphCompiler.Compile(source, batch.Prepare()).Project.ToBytes();
        Assert.True(expected.AsSpan().SequenceEqual(actual));
        Assert.Empty(doc.Program.Instances);
    }

    [SampleFact]
    public void MatchingRejectsChangedInternalWiresEvenWhenBoundaryPinsMatch()
    {
        var source = NativeProject.Load(Environment.GetEnvironmentVariable("LOXONESTUDIO_SAMPLE")!);
        var program = SubgraphProgram.Load(Path.Combine(AppContext.BaseDirectory, "lighting.json"));
        var room = program.Functions["RoomLight"];
        program.Functions["RoomLight"] = room with
        {
            Wires = room.Wires.Select(w => w.To == "timeout.in.Reset" ? w with { From = "pulse.out.Q" } : w).ToArray()
        };
        var error = Assert.Throws<InvalidDataException>(() =>
            WiringMatcher.Match(source, program, new PageCall("103", "RoomLight", [], [])));
        Assert.Contains("wiring", error.Message);
    }

    [SampleFact]
    public void BatchTimingChangesOnlyTheTwoNativeTimeoutsAndUndoRestoresTheExport()
    {
        var source = NativeProject.Load(Environment.GetEnvironmentVariable("LOXONESTUDIO_SAMPLE")!);
        var doc = new BlueprintDocument(SubgraphProgram.Load(Path.Combine(AppContext.BaseDirectory, "lighting.json")));
        var batch = new InstanceBatch(doc, source);
        var original = SubgraphCompiler.Compile(source, doc.Program).Project;
        Assert.All(batch.Rows, row =>
        {
            Assert.NotNull(batch.Current(row, "button", true));
            Assert.NotNull(batch.Current(row, "motion", true));
            Assert.NotNull(batch.Current(row, "lamp", false));
            row.Selected = true;
        });
        Assert.True(original.ToBytes().AsSpan().SequenceEqual(SubgraphCompiler.Compile(source, batch.Prepare()).Project.ToBytes()));
        batch.SetSelected("timeout", "480");
        doc.Change(() => doc.ReplaceInstances(batch.Prepare()));
        var result = SubgraphCompiler.Compile(source, doc.Program).Project;
        var changed = result.Index.Connectors.Values.Where(c => c != original.Index.Connectors[c.Id]).ToArray();
        Assert.Equal(new[] { "Off 103", "Off 202" }, changed.Select(c => result.Index.Objects[c.ObjectId].Title).Order());
        Assert.All(changed, c => Assert.Equal("480", c.DefaultValue));
        Assert.Equal(original.Index.Connections.Select(c => (c.Source.Id, c.Target.Id)),
            result.Index.Connections.Select(c => (c.Source.Id, c.Target.Id)));
        doc.History(false);
        Assert.True(original.ToBytes().AsSpan().SequenceEqual(SubgraphCompiler.Compile(source, doc.Program).Project.ToBytes()));
    }

    [SampleFact]
    public void PickerBindingsSurviveUndoAndReopenAndCompileToTheSelectedDevice()
    {
        var project = NativeProject.Load(Environment.GetEnvironmentVariable("LOXONESTUDIO_SAMPLE")!);
        var doc = new BlueprintDocument(SubgraphProgram.Load(Path.Combine(AppContext.BaseDirectory, "lighting.json")));
        PageCall Room(int n) => doc.Program.Instances[n];
        PickRow[] Options(int n, string key, bool input) =>
            HardwareSelection.Channels(project, doc.Program, Room(n), key, input);
        var before = SubgraphCompiler.Compile(project, doc.Program).Project;
        var lights = HardwareSelection.Filter(Options(0, "lamp", false), "Virtual", "VirtualOutCmd");
        var blocked = lights.First(r => !r.Enabled);
        Assert.Throws<InvalidDataException>(() =>
            HardwareSelection.Apply(project.Hardware, Room(0), "lamp", false, blocked.Option!));
        var selected = lights.First(r => r.Enabled).Option!;
        doc.Change(() => HardwareSelection.Apply(project.Hardware, Room(0), "lamp", false, selected));
        Assert.False(Options(1, "lamp", false).Single(r => r.Option!.Channel.Id == selected.Channel.Id).Enabled);
        doc.History(false);
        Assert.True(before.ToBytes().AsSpan().SequenceEqual(SubgraphCompiler.Compile(project, doc.Program).Project.ToBytes()));
        doc.History(true);
        var motion = HardwareSelection.Filter(Options(1, "motion", true), "Virtual", "VirtualIn")
            .First(r => r.Enabled && !r.Option!.Channel.Analog).Option!;
        doc.Change(() => HardwareSelection.Apply(project.Hardware, Room(1), "motion", true, motion));
        Assert.False(Options(1, "button", true).Single(r => r.Option!.Channel.Id == motion.Channel.Id).Enabled);
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.json");
        try
        {
            doc.Save(path);
            var reopened = SubgraphProgram.Load(path);
            var result = SubgraphCompiler.Compile(project, reopened).Project;
            Assert.Empty(result.Index.Problems);
            Assert.Equal(selected.Channel.Id, result.Index.Objects[selected.Binding.Id!].ReferenceId);
            Assert.Equal(motion.Channel.Id, result.Index.Objects[motion.Binding.Id!].ReferenceId);
            Assert.Equal(before.Index.Objects.Count, result.Index.Objects.Count);
            Assert.Equal(before.Index.Connectors.Count, result.Index.Connectors.Count);
            var current = HardwareSelection.Channels(project, reopened, reopened.Instances[0], "lamp", false);
            Assert.Equal(selected.Channel.Id, Assert.Single(current, c => c.Option!.Selected).Option!.Channel.Id);
        }
        finally { File.Delete(path); }
    }
}
