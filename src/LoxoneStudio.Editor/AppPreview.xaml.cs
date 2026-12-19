using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LoxoneStudio.Loxone;
using static LoxoneStudio.Editor.Palette;

namespace LoxoneStudio.Editor;

public partial class MainWindow
{
    private void ShowAppPreview()
    {
        Flush();
        if (original == null && !LoadProject()) return;
        var view = new AppPreview(BuildProject().Project) { Owner = this };
        view.ShowDialog();
        if (view.Selected is not { Object.PageId: string page } tile) return;
        var room = Rooms.FirstOrDefault(r => r.Sections.ContainsKey(page));
        if (room != null) OpenRoom(room, page);
        else OpenPage(entries.First(e => e.Id == page));
        if (NativeSurface.PageEditable && Scene!.Owners.TryGetValue(tile.Object.Id, out var owner))
        {
            InspectPage(owner);
            NativeSurface.Reveal(owner);
            if (view.EditSchedule) ScheduleDialog(owner, tile.Object.Id).ShowDialog();
        }
    }
}

internal partial class AppPreview : Window
{
    private const string Green = "92FF70";
    private readonly NativeProject project;
    private readonly AppTile[] items;
    private string tab = "Favourites";
    private string? group;
    private AppTile? detail;
    internal AppTile? Selected { get; private set; }
    internal bool EditSchedule { get; private set; }

    internal AppPreview(NativeProject file)
    {
        InitializeComponent();
        project = file;
        items = file.VisibleTiles();
        HomeName.Text = string.IsNullOrWhiteSpace(file.AppTitle) ? "My home" : file.AppTitle;
        if (!items.Any(t => t.Favourite)) tab = "Rooms";
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        Filter.TextChanged += (_, _) => { detail = null; Refresh(); };
        Clear.Click += (_, _) => Filter.Clear();
        Back.Click += (_, _) => Up();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { if (Back.IsVisible) Up(); else Close(); e.Handled = true; }
        };
        Tiles.SizeChanged += (_, e) => { if (e.WidthChanged) FitTiles(); };
        Refresh();
    }

    private void Up()
    {
        if (detail != null) detail = null;
        else if (Filter.Text.Length > 0) Filter.Clear();
        else group = null;
        Refresh();
    }

    private static TextBlock Label(string text, double size = 14, string color = "FFFFFF", bool bold = false) =>
        new() { Text = text, FontSize = size, Foreground = Ink(color), TextTrimming = TextTrimming.CharacterEllipsis,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center };

    private static TextBlock Glyph(string glyph, double size, string color = "E7ECE8")
    {
        var label = Label(glyph, size, color);
        label.FontFamily = new("Segoe MDL2 Assets");
        return label;
    }

    private Button Button(Panel parent, object content, Action click, string background = "1E1F1E")
    {
        var b = new Button { Style = (Style)FindResource("Tile"), Content = content, Background = Ink(background),
            Margin = new(6), Padding = new(12) };
        b.Click += (_, _) => click();
        parent.Children.Add(b);
        return b;
    }

    private void Refresh()
    {
        var query = Filter.Text.Trim();
        MenuBar.Children.Clear();
        foreach (var (name, icon) in new[] { ("Favourites", "\uE735"), ("Central", "\uE80F"), ("Rooms", "\uE8A9"),
            ("Categories", "\uECA5"), ("All", "\uE71D") })
        {
            bool active = tab == name && query == "";
            var content = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            var colour = active ? "10210D" : "BABFBB";
            content.Children.Add(Glyph(icon, 17, colour));
            var text = Label(name, 14, colour, active);
            text.Margin = new(10, 0, 0, 0);
            content.Children.Add(text);
            var button = Button(MenuBar, content, () =>
            {
                tab = name;
                group = null;
                detail = null;
                Filter.Clear();
                Refresh();
            }, active ? Green : "050605");
            button.Tag = name;
            button.Padding = new(25, 15, 25, 15);
            button.Margin = new(0);
        }
        Tiles.Children.Clear();
        Scroller.ScrollToTop();
        Back.Visibility = detail != null || group != null || query != "" ? Visibility.Visible : Visibility.Collapsed;
        Heading.Text = tab;
        Count.Text = "";
        if (detail != null)
        {
            ShowDetail(detail);
            FitTiles();
            return;
        }

        string Key(AppTile t) => tab == "Rooms" ? t.RoomId : t.CategoryId;
        string Name(AppTile t) => tab == "Rooms" ? t.Room : t.Category;
        if (query == "" && tab is "Rooms" or "Categories" && group == null)
        {
            var groups = items.GroupBy(Key).OrderBy(g => Name(g.First())).ToArray();
            foreach (var g in groups)
            {
                var body = new StackPanel();
                body.Children.Add(Glyph(tab == "Rooms" ? "\uE8A9" : "\uECA5", 21, Green));
                var label = Label(Name(g.First()), 16, bold: true);
                label.Margin = new(0, 11, 0, 3);
                body.Children.Add(label);
                body.Children.Add(Label(Quantity(g.Count()), 13, "BBBBBB"));
                var link = Button(Tiles, body, () => { group = g.Key; Refresh(); });
                link.ToolTip = Name(g.First());
            }
            Count.Text = $"{groups.Length}   ·   {Quantity(items.Length)}";
        }
        else
        {
            var visible = query != "" ? items.Where(t =>
                $"{t.Name} {t.Object.Title} {BlockNames.Display(t.Object.Type)} {t.Room} {t.Category}"
                    .Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToArray()
                : items.Where(t => tab switch
                {
                    "Favourites" => t.Favourite,
                    "Central" => t.Central,
                    "Rooms" or "Categories" => Key(t) == group,
                    _ => true
                }).ToArray();
            if (query != "") Heading.Text = "Search results";
            else if (group != null && visible.Length > 0) Heading.Text = tab + "   /   " + Name(visible[0]);
            foreach (var item in visible) AddTile(item);
            Count.Text = Quantity(visible.Length);
        }
        if (Tiles.Children.Count == 0)
            Tiles.Children.Add(Label(query != "" ? "No matching controls." :
                "No controls here yet. Check Show in app and the room or favourite settings in Details.", 14, "B6BCB8"));
        FitTiles();
    }

    private static string Quantity(int count) => count + (count == 1 ? " control" : " controls");

    private void FitTiles()
    {
        if (Tiles.ActualWidth <= 0) return;
        int columns = Math.Max(1, (int)(Tiles.ActualWidth / 235));
        var width = Math.Floor(Tiles.ActualWidth / columns);
        foreach (var card in Tiles.Children.OfType<Button>())
            card.Width = width * (card.Tag is AppTile { Object.Type: "MusicPlayer" } && columns > 1 ? 2 : 1) - 12;
        if (detail != null && Tiles.Children.Count == 1 && Tiles.Children[0] is StackPanel body)
            body.Width = Math.Clamp(Tiles.ActualWidth - 14, 0, 690);
    }

    private static (string Glyph, string State, string[] Actions) StyleFor(AppTile t) => t.Object.Type switch
    {
        "AutoJalousie" or "CentralShade" => ("\uE8A1", "Fully closed", ["\uE70D", "\uE70E"]),
        "LightController" or "LightController2" => ("\uEA80", "Manual", ["●", "Scenes  ⌄"]),
        "MusicPlayer" or "CentralMusic" => ("\uE8D6", "Line In", ["−     25     +", "▷"]),
        "Door" => ("\uE8A9", "Closed", ["›  ‹", "‹  ›"]),
        "Wallbox" => ("\uE804", "No vehicle", []),
        "EnergyManager2" or "EFM" => ("\uE945", "Energy", []),
        "IRoomcontrol" or "HeatIRoomController2" => ("\uE9CA",
            t.Target is { Length: > 0 } ? t.Target + " °C comfort" : "Schedule", ["−", "+"]),
        "HVACController" => ("\uE9CA", "Automatic", []),
        "AlarmClock" => ("\uE7F5", "Alarm", []),
        "DayTimer" or "PulseAt" => ("\uE787", "Timer", []),
        "PushButton" or "PushButton2" or "VirtualIn" or "PButtonT" => ("\uE7E8", "Off", ["○"]),
        _ => ("\uE9D9", t.Category, [])
    };

    private static FrameworkElement TileIcon(string type, string glyph)
    {
        string? path = type switch
        {
            "AutoJalousie" or "CentralShade" => "M3 2 H21 V22 H3 Z M6 6 H18 M6 10 H18 M6 14 H18 M6 18 H18",
            "Door" => "M2 3 V22 M22 3 V22 M3 5 H20 V19 H3 M17 11 V13",
            "MusicPlayer" or "CentralMusic" => "M2 9 H7 L12 4 V20 L7 15 H2 Z M16 9 Q19 12 16 15 M19 6 Q25 12 19 18",
            _ => null
        };
        if (path == null) return Glyph(glyph, 25, glyph == "\uEA80" ? "FFDD42" : "FFFFFF");
        return new System.Windows.Shapes.Path { Data = Geometry.Parse(path), Stroke = Ink("ECEFEC"),
            StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round, Width = 27, Height = 25, Stretch = Stretch.Uniform };
    }

    private void AddTile(AppTile t)
    {
        var (icon, state, actions) = StyleFor(t);
        var body = new DockPanel { Height = 142 };
        var top = new DockPanel { Height = 33 };
        DockPanel.SetDock(top, Dock.Top);
        body.Children.Add(top);
        top.Children.Add(TileIcon(t.Object.Type, icon));
        var room = Label(t.Room, 13, "CDD0CD", true);
        room.TextAlignment = TextAlignment.Right;
        room.Margin = new(8, 0, 0, 0);
        top.Children.Add(room);
        var info = new StackPanel { Margin = new(0, 9, 0, 0) };
        DockPanel.SetDock(info, Dock.Top);
        body.Children.Add(info);
        string caption = t.Room == t.Name ? t.Object.Type switch
        {
            "MusicPlayer" => "Audio",
            "LightController" or "LightController2" => "Lighting",
            "IRoomcontrol" or "HeatIRoomController2" => "Room temperature",
            _ => t.Object.Title
        } : t.Name;
        info.Children.Add(Label(caption, 14, "CCCFCC", true));
        info.Children.Add(Label(state, 17, bold: true));
        if (!t.StatusOnly && actions.Length > 0)
        {
            var controls = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, VerticalAlignment = VerticalAlignment.Bottom };
            body.Children.Add(controls);
            foreach (var action in actions)
            {
                var label = action is "\uE70D" or "\uE70E" ? Glyph(action, 18)
                    : Label(action, 16, action == "●" ? Green : "F4F4F4");
                label.HorizontalAlignment = HorizontalAlignment.Center;
                controls.Children.Add(new Border { Background = Ink("131413"), Height = 41,
                    Margin = new(2, 0, 2, 0), CornerRadius = new(8), Child = label });
            }
        }
        var card = Button(Tiles, body, () => { detail = t; Refresh(); });
        card.Tag = t;
        card.ToolTip = $"{t.Name}   ·   {t.Room}\n{BlockNames.Display(t.Object.Type)}   ·   View details";
    }

    private void ShowDetail(AppTile tile)
    {
        Heading.Text = tile.Room + "   /   " + (tile.Room == tile.Name ? tile.Category : tile.Name);
        var panel = new StackPanel { Margin = new(6, 8, 6, 0) };
        Tiles.Children.Add(panel);
        void Row(string key, string value)
        {
            var row = new DockPanel { Margin = new(4, 6, 4, 6) };
            var title = Label(key, 14, "B1BBB2");
            title.Width = 150;
            row.Children.Add(title);
            var text = Label(value, 15, bold: true);
            text.TextWrapping = TextWrapping.Wrap;
            row.Children.Add(text);
            panel.Children.Add(row);
        }
        Row("Control", tile.Object.Title);
        Row("Type", BlockNames.Display(tile.Object.Type));
        Row("Category", tile.Category);
        Row("Favourite", tile.Favourite ? "Yes" : "No");
        Row("Rating", tile.Rating.ToString());
        if (tile.Icon != null) Row("Project icon", project.AppIcons.GetValueOrDefault(tile.Icon) ?? tile.Icon);
        if (tile.Unit != null) Row("Value format", tile.Unit);
        if (tile.StatusOnly) Row("Display", "Status only");
        if (tile.Target != null) Row("Heating comfort", tile.Target + " °C");
        if (tile.Object.PageId is not string page) return;
        Row("Config page", project.Index.Objects[page].Title);
        var links = new WrapPanel();
        panel.Children.Add(links);
        void Open(bool schedule) { Selected = tile; EditSchedule = schedule; Close(); }
        Button(links, Label("Open Blueprint   →", 14, Green), () => Open(false));
        if (!tile.Scheduled) return;
        var node = project.CopyPage(page).Elements("C").FirstOrDefault(n => (string?)n.Attribute("U") == tile.Object.Id);
        if (node == null) return;
        try
        {
            var schedules = WeeklySchedule.Read(node);
            Button(links, Label("Edit schedule   →", 14, Green), () => Open(true));
            foreach (var s in schedules)
            {
                var heading = Label(s.Caption + "   ·   " + s.Label, 16, Green, true);
                heading.Margin = new(4, 18, 0, 8);
                panel.Children.Add(heading);
                for (int day = 0; day < 7; day++)
                    Row(WeeklySchedule.Days[day], s.Week[day].Length == 0 ? "—" :
                        string.Join("    ", s.Week[day].Select(p => p.Range + (s.Analog ? "  ×  " + p.Value : ""))));
            }
        }
        catch (System.IO.InvalidDataException ex) { Row("Schedule", ex.Message); }
    }
}
