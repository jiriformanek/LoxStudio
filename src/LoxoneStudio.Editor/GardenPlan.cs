using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using LoxoneStudio.Loxone;
using static LoxoneStudio.Editor.Palette;

namespace LoxoneStudio.Editor;

internal static class GardenPlan
{
    internal static bool Suggested(StudioPage page)
    {
        static bool Match(string text) => new[] { "zahrad", "zavlah", "závlah", "garden", "irrigation" }
            .Any(word => text.Contains(word, StringComparison.OrdinalIgnoreCase));
        return HousePlan.Level(page) == "Other pages" && (Match(page.Name) || page.Sections.Values.Any(Match));
    }

    internal static FrameworkElement Draw(StudioPage[] zones, string selected, Action<StudioPage> select,
        Action open, Func<StudioPage, PlanBindings>? hardware)
    {
        var beds = new UniformGrid { Columns = Math.Min(4, Math.Max(zones.Length, 1)), Margin = new(25, 30, 25, 26) };
        var garden = new Border { Background = Landscape(), CornerRadius = new(6), Child = beds, MinHeight = 155 };
        if (zones.Length == 0)
        {
            beds.Children.Add(new TextBlock { Text = "Choose a page in Other pages and enable Show in garden.",
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Foreground = Ink("DAEFE4"), TextWrapping = TextWrapping.Wrap });
        }
        foreach (var zone in zones)
        {
            bool active = zone.Id == selected;
            var io = hardware?.Invoke(zone);
            var label = new StackPanel();
            label.Children.Add(new TextBlock { Text = zone.Name.TrimStart('_').Replace('_', ' '),
                FontWeight = FontWeights.SemiBold, FontSize = 15, TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap, Foreground = Ink(active ? "85FFE1" : "E3F5E9") });
            if (io != null)
                label.Children.Add(new TextBlock { Text = io.Summary, TextAlignment = TextAlignment.Center,
                    Margin = new(0, 6, 0, 0), FontSize = 12, Foreground = Ink("AAD8CC") });
            var button = new Button { Content = label, Tag = zone, Margin = new(6, 4, 6, 4),
                Padding = new(6, 9, 6, 9), Background = Ink(active ? "21504B" : "E9183031"),
                ToolTip = zone.Name + (io?.Rows.Length > 0 ? "\n\n" + io.Hint : "") };
            System.Windows.Automation.AutomationProperties.SetName(button, zone.Name);
            button.Click += (_, _) => select(zone);
            button.MouseDoubleClick += (_, e) => { e.Handled = true; select(zone); open(); };
            beds.Children.Add(new Border { BorderBrush = Ink(active ? "70E4C5" : "608C76"), BorderThickness = new(active ? 2 : 1),
                CornerRadius = new(8), Margin = new(5), Background = Ink("66204334"), Child = button });
        }
        return garden;
    }

    private static DrawingBrush Landscape()
    {
        var art = new DrawingGroup();
        using (var dc = art.Open())
        {
            dc.DrawRectangle(Ink("203F36"), null, new Rect(0, 0, 1000, 185));
            for (int i = 0; i < 50; i++)
                dc.DrawRectangle(Ink("24473A"), null, new Rect(i * 20, 0, 10, 185));
            dc.DrawRoundedRectangle(Ink("172F2B"), new Pen(Ink("567363"), 1.5), new Rect(13, 14, 974, 157), 15, 15);
            for (int i = 0; i < 52; i++)
                dc.DrawRoundedRectangle(Ink("53675C"), null, new Rect(34 + i * 18, 19, 15, 8), 2, 2);
            for (int i = 0; i < 4; i++)
            {
                for (int j = 0; j < 5; j++)
                    dc.DrawRoundedRectangle(Ink("4F7351"), null, new Rect(69 + i * 239 + j * 32, 157, 28, 12), 4, 4);
            }
            void Tree(double x, double y, double r)
            {
                dc.DrawEllipse(Ink("162C28"), null, new(x + 3, y + 3), r, r);
                dc.DrawEllipse(Ink("315F49"), new Pen(Ink("659C6E"), 1.5), new(x, y), r, r);
                dc.DrawEllipse(Ink("447E58"), null, new(x - r * .2, y - r * .18), r * .62, r * .62);
            }
            foreach (int x in new[] { 22, 978 })
                for (int i = 0; i < 5; i++) Tree(x, 21 + i * 35, i % 2 == 0 ? 17 : 12);
            for (int i = 0; i < 4; i++) Tree(253 + i * 238, 164, 13);
        }
        art.Freeze();
        return new DrawingBrush(art) { Stretch = Stretch.Fill };
    }
}
