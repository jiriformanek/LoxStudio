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
    public void RendersVirtualRowsAndHonorsFilteringAndAvailability()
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

    private static void RenderExample()
    {
        var app = new App();
        app.InitializeComponent();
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
