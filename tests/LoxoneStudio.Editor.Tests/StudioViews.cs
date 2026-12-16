using System.IO;
using System.Windows;
using System.Windows.Controls;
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
        var program = SubgraphProgram.Load(Path.Combine(AppContext.BaseDirectory, "comfort.json"));
        var doc = new BlueprintDocument(program);
        var canvas = new BlueprintCanvas();
        canvas.Refresh(doc);
        var bounds = new Size(1320, 620);
        canvas.Measure(bounds);
        canvas.Arrange(new Rect(bounds));
        canvas.Fit();
        Save(canvas, bounds, "comfort");
        var floor = new BlueprintDocument(SubgraphProgram.Load(Path.Combine(AppContext.BaseDirectory, "floor.json")));
        var overview = new BlueprintCanvas();
        overview.Refresh(floor);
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
