using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LoxoneStudio.Loxone;
using static LoxoneStudio.Editor.Palette;

namespace LoxoneStudio.Editor;

// Schematic geometry only. Room identity, equipment and navigation come from
// the workspace, independent of where the sample plan places the room.
internal static class HousePlan
{
    internal static string Level(StudioPage room)
    {
        if (room.Id.StartsWith("room/", StringComparison.Ordinal) && int.TryParse(room.Id[5..], out int number))
            return "Floor " + number / 100;
        return room.UsesRoomSections ? "Rooms" : "Other pages";
    }

    internal static FrameworkElement Draw(StudioPage[] rooms, string selected, Func<StudioPage, List<RoomItem>> items,
        Action<StudioPage> select, Action open, Func<StudioPage, PlanBindings>? hardware = null, bool compact = false)
    {
        const double width = 960, height = 632;
        const string Mint = "70E4C5";
        var plan = new Canvas { Width = width, Height = height, Background = Ink("111820") };
        void Place(UIElement visual, double x, double y)
        {
            Canvas.SetLeft(visual, x);
            Canvas.SetTop(visual, y);
            plan.Children.Add(visual);
        }
        var drawing = new DrawingGroup();
        Place(new Image { Source = new DrawingImage(drawing), Width = width, Height = height }, 0, 0);
        using var dc = drawing.Open();
        void Box(double x, double y, double w, double h, string color, double radius = 0) =>
            dc.DrawRoundedRectangle(Ink(color), null, new Rect(x, y, w, h), radius, radius);
        void Line(double x, double y, double a, double b, string color, double thickness = 1) =>
            dc.DrawLine(new Pen(Ink(color), thickness), new(x, y), new(a, b));
        Box(0, 0, width, height, "111820");
        for (int x = 12; x < width; x += 24)
            for (int y = 12; y < height; y += 24) Box(x, y, 1.6, 1.6, "30404F");
        Box(24, 31, 918, 588, "0A1016", 6);
        Box(19, 22, 922, 588, "9DACBD", 3);
        Box(28, 31, 904, 570, "222E3B");
        Box(28, 277, 904, 78, "273342");
        // Stairs and landing.
        Box(39, 285, 158, 62, "1A2633", 2);
        for (int n = 0; n < 14; n++) Line(46 + n * 11, 287, 46 + n * 11, 345, "667B92", 1.4);
        Line(54, 316, 179, 316, "ABC1D4", 2);
        Line(171, 309, 179, 316, "ABC1D4", 2);
        Line(171, 323, 179, 316, "ABC1D4", 2);
        Place(new TextBlock { Text = "H A L L", FontSize = 15, Foreground = Ink("94A9BF") }, 452, 305);
        void Furniture(double x, double y, int style)
        {
            const string rim = "506073", fill = "354353";
            if (style == 0)
            {
                Box(x, y, 106, 48, rim, 6);
                Box(x + 6, y + 8, 94, 34, fill, 3);
                Line(x + 53, y + 8, x + 53, y + 42, rim, 2);
                Box(x + 122, y, 37, 46, rim, 5);
                Box(x + 126, y + 4, 29, 38, fill, 3);
            }
            else if (style == 1)
            {
                Box(x, y, 120, 55, rim, 4);
                Box(x + 3, y + 3, 114, 49, fill, 3);
                Box(x + 7, y + 7, 23, 40, rim, 4);
                Line(x + 37, y + 3, x + 37, y + 52, rim, 2);
            }
            else
            {
                Box(x, y, 127, 34, rim, 3);
                Box(x + 3, y + 3, 121, 28, fill, 3);
                Box(x + 40, y + 8, 47, 5, rim, 2);
                Box(x + 46, y + 28, 35, 29, rim, 6);
                Box(x + 49, y + 30, 29, 22, fill, 4);
            }
        }
        int upper = (rooms.Length + 1) / 2;
        for (int i = 0; i < rooms.Length; i++)
        {
            var room = rooms[i];
            bool top = i < upper, active = room.Id == selected;
            int count = top ? upper : rooms.Length - upper, column = top ? i : i - upper;
            double Edge(int n) => 28 + 904.0 * n / count +
                (n == 0 || n == count ? 0 : (top ? 1 : -1) * (n % 2 == 0 ? -12 : 22));
            double x = Edge(column), y = top ? 31 : 362, w = Edge(column + 1) - x, h = 239;
            Box(x, y, w, h, active ? "1B494A" : "263444");
            for (int line = 1; line < 15; line++)
                Line(x, y + line * 16, x + w, y + line * 16, active ? "205051" : "2B394A");
            if (column > 0) Box(x - 4, y, 8, h, "91A4B7");
            double wall = top ? 270 : 355, door = x + w - 80;
            Box(x, wall, w, 7, "91A4B7");
            Box(door, wall, 54, 7, "273342");
            double hinge = top ? wall : wall + 7, swing = top ? -54 : 54;
            Line(door + 54, hinge, door + 54, hinge + swing, "A5B6C5", 3);
            var arc = new StreamGeometry();
            using (var ctx = arc.Open())
            {
                ctx.BeginFigure(new(door, hinge), false, false);
                ctx.ArcTo(new(door + 54, hinge + swing), new(54, 54), 0, false,
                    top ? SweepDirection.Clockwise : SweepDirection.Counterclockwise, true, false);
            }
            dc.DrawGeometry(null, new Pen(Ink("708499"), 1.3), arc);
            double win = top ? 22 : 601;
            Box(x + w * .26, win, w * .48, 9, "192E40");
            Box(x + w * .26, win + 3, w * .48, 3, "91C9F0");
            Box(x + w * .5, win, 3, 9, "B6D7EF");
            bool office = room.Name.Contains("pracovn", StringComparison.OrdinalIgnoreCase) || room.Name.Contains("office", StringComparison.OrdinalIgnoreCase);
            Furniture(x + 17, top ? y + 14 : y + 168, office ? 2 : i % 3);
            if (active) dc.DrawRectangle(null, new Pen(Ink(Mint), 3), new Rect(x + 5, y + 3, w - 10, h - 6));
            var content = new StackPanel();
            content.Children.Add(new TextBlock { Text = room.Name, FontSize = compact ? 25 : 21, FontWeight = FontWeights.SemiBold,
                Foreground = Ink(active ? Mint : "EDF4FC"), TextAlignment = TextAlignment.Center,
                MaxWidth = w - 16, TextTrimming = TextTrimming.CharacterEllipsis });
            var icons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 11, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center };
            foreach (var category in RoomSections.Names.Intersect(items(room).Select(item => item.Kind == "Windows" ? "Shades" : item.Kind)))
                icons.Children.Add(new Image { Source = SectionIcons.Icon(category), Width = 21, Height = 21, Margin = new(5, 0, 5, 0) });
            content.Children.Add(icons);
            var io = hardware?.Invoke(room);
            if (io != null)
                content.Children.Add(new TextBlock { Text = io.Summary, FontSize = compact ? 20 : 16, FontWeight = FontWeights.SemiBold,
                    Foreground = Ink(active ? "ABFFEC" : "AECDF3"), TextAlignment = TextAlignment.Center, Margin = new(0, 7, 0, 0) });
            var pick = new Button { Content = content, Tag = room, Width = w - 8, Height = h - 6, Padding = new(0),
                Background = Brushes.Transparent, ToolTip = room.Name + "   ·   Double-click to open Blueprint" +
                    (io?.Rows.Length > 0 ? "\n\n" + io.Hint : "") };
            System.Windows.Automation.AutomationProperties.SetName(pick, room.Name);
            pick.Click += (_, _) => select(room);
            pick.MouseDoubleClick += (_, e) => { e.Handled = true; select(room); open(); };
            Place(pick, x + 4, y + 3);
        }
        return new Viewbox { Child = plan, Stretch = Stretch.Uniform };
    }
}
