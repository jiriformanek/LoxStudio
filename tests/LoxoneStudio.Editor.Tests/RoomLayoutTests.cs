using System.Windows;
using LoxoneStudio.Editor;
using LoxoneStudio.Loxone;
using Xunit;

namespace LoxoneStudio.Editor.Tests;

public class RoomLayoutTests
{
    [Fact]
    public void ParallelWiresAndFeedbackRouteAroundAnInterveningCard()
    {
        var obstacle = new Rect(290, 40, 270, 230);
        var outputs = Enumerable.Range(0, 5).Select(i => new Point(180, 90 + 28 * i)).ToArray();
        var inputs = outputs.Select(p => new Point(720, p.Y + 20)).ToArray();
        var router = new WireRouter([new(0, 0, 180, 255), obstacle, new(720, 30, 180, 280)],
            [.. outputs, .. inputs, new Point(900, 120), new Point(0, 90)]);
        var lanes = new HashSet<double>();
        foreach (var (a, b) in outputs.Zip(inputs).Append((new Point(900, 120), new Point(0, 90))))
        {
            var path = router.Route(a, b)!;
            Assert.NotNull(path);
            Assert.Equal(a, path.First());
            Assert.Equal(b, path.Last());
            foreach (var (from, to) in path.Zip(path.Skip(1)))
            {
                Assert.True(from.X == to.X || from.Y == to.Y);
                var segment = new Rect(from, to);
                Assert.False(segment.IntersectsWith(obstacle));
                if (segment.Left < 400 && segment.Right > 400) Assert.True(lanes.Add(from.Y));
            }
        }
        Assert.Equal(6, lanes.Count);
    }

    [Fact]
    public void LayoutPacksFeedbackLoopsTallControllersAndDisconnectedComponents()
    {
        var sizes = Enumerable.Range(0, 40).ToDictionary(i => i.ToString(),
            i => new Size(i % 2 == 0 ? 175 : 322, i % 4 == 0 ? 480 : 90));
        BlueprintLayout.Link[] links = [
            new("0", 63, "1", 63), new("1", 63, "2", 63), new("2", 63, "0", 245),
            new("3", 63, "4", 63), new("5", 63, "4", 320), new("4", 63, "6", 63)];
        var layout = BlueprintLayout.Arrange(sizes, links);
        Assert.Equal(sizes.Count, layout.Count);
        Assert.Equal(layout, BlueprintLayout.Arrange(sizes, links));
        Assert.True(layout["3"].X < layout["4"].X && layout["4"].X < layout["6"].X);
        Assert.True(layout["3"].Y < layout["5"].Y);
        var boxes = layout.Select(p => new Rect(new Point(p.Value.X, p.Value.Y), sizes[p.Key])).ToArray();
        for (int i = 0; i < boxes.Length; i++)
            for (int j = 0; j < i; j++) Assert.False(boxes[i].IntersectsWith(boxes[j]));
    }

    [Fact]
    public void StudioMappingAndCategoryRoundTripWithoutChangingNativeOwnership()
    {
        var suggested = MainWindow.SuggestedPages([new("101", "main", [], true), new("101 Music", "audio", [], true),
            new("101 stínění", "blinds", [], true), new("Shared", "other", [], true)]);
        Assert.Equal(2, suggested.Length);
        Assert.Equal("Shading", suggested[0].Sections["blinds"]);
        suggested[1].Sections.Add("audio", "Also here");
        suggested[0] = suggested[0] with { BlockSections = new() { ["lamp"] = "Lights" },
            RoomLayout = new() { ["lamp"] = new(115, 230) } };
        var doc = BlueprintDocument.Blank();
        doc.Change(() =>
        {
            doc.SetStudioPages(suggested);
            doc.Program.Functions[doc.Active] = doc.Graph with { Category = "Lighting" };
        });
        var saved = SubgraphProgram.Parse(doc.Program.ToJson());
        Assert.Equal(2, saved.StudioPages!.Count(page => page.Sections.ContainsKey("audio")));
        Assert.Equal("Lighting", saved.Functions[doc.Active].Category);
        Assert.True(saved.StudioPages![0].UsesRoomSections);
        Assert.False(saved.StudioPages[1].UsesRoomSections);
        Assert.Equal("Lights", saved.StudioPages[0].BlockSections!["lamp"]);
        Assert.Equal(230, saved.StudioPages[0].RoomLayout!["lamp"].Y);
        Assert.Null(saved.Pages);
        Assert.Empty(saved.Instances);
        doc.History(false);
        Assert.Null(doc.Graph.Category);
        Assert.Null(doc.Program.StudioPages);
    }
}
