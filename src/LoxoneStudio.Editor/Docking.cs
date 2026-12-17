using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static LoxoneStudio.Editor.Palette;

namespace LoxoneStudio.Editor;

public partial class MainWindow
{
    private sealed record Placement(Dock Side, int Order, double Weight);
    private sealed record LayoutSettings(Dictionary<string, Placement> Panels, Dictionary<Dock, double> Sizes);
    private sealed record Pane(string Title, FrameworkElement Content, DockPanel Frame, Placement Default)
    {
        public Placement Position { get; set; } = Default;
        public Window? Floating { get; set; }
        public string Key => Content.Name;
        public bool Active => Content.Visibility == Visibility.Visible;
    }

    private readonly List<Pane> panes = [];
    private readonly Dictionary<Dock, double> sizes = [];
    private readonly Dictionary<Dock, Grid> docks = [];
    private FrameworkElement? dockDrag;
    private static string LayoutFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LoxoneStudio", "panels.json");

    private void InitializeDocks()
    {
        docks[Dock.Left] = LeftDock;
        docks[Dock.Right] = RightDock;
        docks[Dock.Top] = TopDock;
        docks[Dock.Bottom] = BottomDock;
        AddPanel(ExplorerPane, "Explorer", Dock.Left, 0, 1);
        AddPanel(FunctionPane, "Function", Dock.Left, 1, 1.4);
        AddPanel(DetailsPane, "Details", Dock.Right, 0, 1);
        AddPanel(LivePane, "Live monitor", Dock.Right, 1, 2);
        ResetDocks();
        Workspace.SizeChanged += (_, _) => LimitDocks();
        ExplorerPane.SizeChanged += (_, _) =>
        {
            bool wide = ExplorerPane.ActualWidth >= 480 && ExplorerPane.ActualHeight < 450;
            DockPanel.SetDock(FilterScroll, wide ? Dock.Left : Dock.Top);
            FilterScroll.Width = wide ? 232 : double.NaN;
            FilterScroll.MaxHeight = wide ? double.PositiveInfinity : Math.Max(48, ExplorerPane.ActualHeight * .52);
        };
        Workspace.IsEnabledChanged += (_, _) =>
        {
            foreach (var pane in panes)
                if (pane.Floating != null) pane.Floating.IsEnabled = Workspace.IsEnabled;
        };
        Loaded += (_, _) =>
        {
            try { if (File.Exists(LayoutFile)) RestoreDocks(File.ReadAllText(LayoutFile)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            { ResetDocks(); }
            Closed += (_, _) =>
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(LayoutFile)!);
                    File.WriteAllText(LayoutFile, DockSettings());
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Say(ex.Message, Red); }
            };
        };
    }

    private void AddPanel(FrameworkElement content, string title, Dock side, int order, double weight)
    {
        Workspace.Children.Remove(content);
        var frame = new DockPanel { Background = Background, ClipToBounds = true };
        var pane = new Pane(title, content, frame, new(side, order, weight));
        panes.Add(pane);
        var bar = new DockPanel { Height = 32, Background = Ink("202833") };
        var menu = new ContextMenu { Background = Ink("222C39"), Foreground = Ink("ECF2FC") };
        void Option(string caption, Action run)
        {
            var item = new MenuItem { Header = caption, Padding = new Thickness(8, 5, 12, 5) };
            item.Click += (_, _) => run();
            menu.Items.Add(item);
        }
        foreach (var edge in docks.Keys) Option("Dock " + edge.ToString().ToLowerInvariant(), () => DockTo(content, edge));
        Option("Float", () => Float(pane));
        menu.Items.Add(new Separator());
        Option("Reset panel layout", ResetDocks);
        var button = new Button { Content = "⋯", FontSize = 17, Padding = new Thickness(8, 0, 8, 4),
            ToolTip = "Dock, float or reset panels", ContextMenu = menu };
        button.Click += (_, _) => { menu.PlacementTarget = button; menu.IsOpen = true; };
        DockPanel.SetDock(button, Dock.Right);
        bar.Children.Add(button);
        var grip = new Border { Background = Ink("00202833"), Cursor = Cursors.SizeAll, ContextMenu = menu,
            ToolTip = "Drag to a workspace edge to dock. Right-click for panel options.",
            Child = new TextBlock { Text = "⠿   " + title, FontSize = 13, FontWeight = FontWeights.SemiBold,
                Foreground = Ink("BCCDE3"), Margin = new(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center } };
        bar.Children.Add(grip);
        DockPanel.SetDock(bar, Dock.Top);
        frame.Children.Add(bar);
        frame.Children.Add(content);
        Point start = default;
        Dock? target = null;
        bool first = false;
        grip.MouseLeftButtonDown += (_, e) =>
        {
            start = e.GetPosition(grip);
            target = null;
            if (grip.CaptureMouse()) dockDrag = grip;
            e.Handled = true;
        };
        grip.MouseMove += (_, e) =>
        {
            if (grip != dockDrag || (target == null && (e.GetPosition(grip) - start).Length < 5)) return;
            var p = Workspace.PointFromScreen(grip.PointToScreen(e.GetPosition(grip)));
            (target, first) = PreviewDock(p, title);
        };
        grip.MouseLeftButtonUp += (_, _) =>
        {
            if (grip != dockDrag) return;
            grip.ReleaseMouseCapture();
            if (target is Dock edge) DockTo(content, edge, first);
        };
        grip.LostMouseCapture += (_, _) =>
        {
            dockDrag = null;
            DockPreview.Visibility = Visibility.Collapsed;
        };
    }

    private (Dock? Side, bool First) PreviewDock(Point p, string name)
    {
        double w = Workspace.ActualWidth, h = Workspace.ActualHeight;
        double left = Math.Max(LeftDock.ActualWidth, w * .17), right = Math.Max(RightDock.ActualWidth, w * .17);
        Dock? side = p.X < left ? Dock.Left : p.X > w - right ? Dock.Right :
            p.Y < Math.Max(TopDock.ActualHeight, h * .26) ? Dock.Top :
            p.Y > h - Math.Max(BottomDock.ActualHeight, h * .26) ? Dock.Bottom : null;
        if (side == null || !new Rect(Workspace.RenderSize).Contains(p))
        {
            DockPreview.Visibility = Visibility.Collapsed;
            return (null, false);
        }
        bool vertical = side is Dock.Left or Dock.Right;
        bool first = vertical ? p.Y < h / 2 : p.X < w / 2;
        double size = sizes[side.Value];
        var box = vertical ? new Rect(side == Dock.Left ? 0 : w - size, 0, size, h) :
            new Rect(LeftDock.ActualWidth, side == Dock.Top ? 0 : h - size, TopDock.ActualWidth, size);
        if (docks[side.Value].Children.Count > 0)
        {
            if (vertical) { box.Height /= 2; if (!first) box.Y += box.Height; }
            else { box.Width /= 2; if (!first) box.X += box.Width; }
        }
        DockCaption.Text = name + "  →  " + side;
        DockPreview.Width = box.Width;
        DockPreview.Height = box.Height;
        Canvas.SetLeft(DockPreview, box.X);
        Canvas.SetTop(DockPreview, box.Y);
        DockPreview.Visibility = Visibility.Visible;
        return (side, first);
    }

    private void Float(Pane pane)
    {
        if (pane.Floating != null || !IsLoaded) return;
        RememberSizes();
        var window = new Window
        {
            Title = pane.Title,
            Owner = this, ShowInTaskbar = false, WindowStyle = WindowStyle.ToolWindow,
            MinHeight = 210, MinWidth = 224, Width = Math.Clamp(pane.Frame.ActualWidth, 290, 560),
            Height = Math.Clamp(pane.Frame.ActualHeight, 420, 820),
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Background, Foreground = Foreground, FontFamily = FontFamily, FontSize = FontSize
        };
        pane.Floating = window;
        ((Grid)pane.Frame.Parent).Children.Remove(pane.Frame);
        window.Content = pane.Frame;
        window.PreviewKeyDown += Shortcuts;
        window.Closed += (_, _) =>
        {
            window.Content = null;
            if (pane.Floating != window) return;
            pane.Floating = null;
            RefreshDocks(true);
        };
        RefreshDocks(true);
    }

    private static void Redock(Pane pane)
    {
        if (pane.Floating is not { } window) return;
        pane.Floating = null;
        window.Content = null;
        window.Close();
    }

    internal void DockTo(FrameworkElement content, Dock side, bool first = false)
    {
        RememberSizes();
        var pane = panes.Single(p => p.Content == content);
        Redock(pane);
        pane.Position = pane.Position with { Side = side, Order = first ? -1 : panes.Count };
        int order = 0;
        foreach (var item in panes.Where(p => p.Position.Side == side).OrderBy(p => p.Position.Order))
            item.Position = item.Position with { Order = order++ };
        RefreshDocks(true);
    }

    private void RememberSizes()
    {
        foreach (var (side, host) in docks)
        {
            if (host.Children.Count == 0) continue;
            bool vertical = side is Dock.Left or Dock.Right;
            var size = vertical ? Workspace.ColumnDefinitions[Grid.GetColumn(host)].Width :
                Workspace.RowDefinitions[Grid.GetRow(host)].Height;
            if (size.IsAbsolute) sizes[side] = size.Value;
            if (host.Children.Count == 1) continue;
            foreach (var pane in panes.Where(p => p.Frame.Parent == host))
            {
                double weight = vertical ? host.RowDefinitions[Grid.GetRow(pane.Frame)].Height.Value :
                    host.ColumnDefinitions[Grid.GetColumn(pane.Frame)].Width.Value;
                pane.Position = pane.Position with { Weight = weight };
            }
        }
    }

    internal string DockSettings()
    {
        RememberSizes();
        return JsonSerializer.Serialize(new LayoutSettings(panes.ToDictionary(p => p.Key, p => p.Position), sizes));
    }

    internal void RestoreDocks(string json)
    {
        if (JsonSerializer.Deserialize<LayoutSettings>(json) is not { Panels: { } saved, Sizes: { } lengths }) return;
        foreach (var side in docks.Keys)
            if (lengths.TryGetValue(side, out double value)) sizes[side] = Math.Clamp(value, 120, 1200);
        foreach (var pane in panes)
            if (saved.GetValueOrDefault(pane.Key) is { } pos && docks.ContainsKey(pos.Side) && pos.Weight > 0)
                pane.Position = pos with { Weight = Math.Clamp(pos.Weight, .01, 10000) };
        RefreshDocks(true);
    }

    internal void ResetDocks()
    {
        sizes[Dock.Left] = 252;
        sizes[Dock.Right] = 282;
        sizes[Dock.Top] = sizes[Dock.Bottom] = 240;
        foreach (var pane in panes)
        {
            Redock(pane);
            pane.Position = pane.Default;
        }
        RefreshDocks(true);
    }

    private void RefreshDocks(bool force = false)
    {
        if (!force)
        {
            if (panes.All(p => p.Active == (p.Floating?.IsVisible ?? (p.Frame.Parent != null)))) return;
            RememberSizes();
        }
        foreach (var host in docks.Values)
        {
            host.Children.Clear();
            host.RowDefinitions.Clear();
            host.ColumnDefinitions.Clear();
        }
        foreach (var pane in panes.Where(p => p.Floating != null))
        {
            if (pane.Active) pane.Floating!.Show();
            else pane.Floating!.Hide();
        }
        foreach (var (edge, host) in docks)
        {
            bool vertical = edge is Dock.Left or Dock.Right;
            var stack = panes.Where(p => p.Active && p.Floating == null && p.Position.Side == edge)
                .OrderBy(p => p.Position.Order).ToArray();
            var grip = edge switch { Dock.Left => LeftGrip, Dock.Right => RightGrip, Dock.Top => TopGrip, _ => BottomGrip };
            grip.Visibility = stack.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            double size = stack.Length == 0 ? 0 : sizes[edge];
            if (vertical)
            {
                var col = Workspace.ColumnDefinitions[Grid.GetColumn(host)];
                col.MinWidth = size == 0 ? 0 : 210;
                col.Width = new GridLength(size);
            }
            else
            {
                var row = Workspace.RowDefinitions[Grid.GetRow(host)];
                row.MinHeight = size == 0 ? 0 : 140;
                row.Height = new GridLength(size);
            }
            void Insert(UIElement element, GridLength length, double min)
            {
                if (vertical)
                {
                    Grid.SetRow(element, host.RowDefinitions.Count);
                    Grid.SetColumn(element, 0);
                    host.RowDefinitions.Add(new RowDefinition { Height = length, MinHeight = min });
                }
                else
                {
                    Grid.SetColumn(element, host.ColumnDefinitions.Count);
                    Grid.SetRow(element, 0);
                    host.ColumnDefinitions.Add(new ColumnDefinition { Width = length, MinWidth = min });
                }
                host.Children.Add(element);
            }
            foreach (var pane in stack)
            {
                if (host.Children.Count != 0)
                    Insert(new GridSplitter
                    {
                        HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
                        ResizeDirection = vertical ? GridResizeDirection.Rows : GridResizeDirection.Columns,
                        ResizeBehavior = GridResizeBehavior.PreviousAndNext, Background = Ink("344151")
                    }, new GridLength(6), 6);
                Insert(pane.Frame, new GridLength(pane.Position.Weight, GridUnitType.Star), vertical ? 105 : 120);
            }
        }
        LimitDocks();
    }

    private void LimitDocks()
    {
        double width = Workspace.ActualWidth > 0 ? Workspace.ActualWidth : Width;
        double height = Workspace.ActualHeight > 0 ? Workspace.ActualHeight : Height - 130;
        int columns = Math.Max(1, (LeftGrip.Visibility == Visibility.Visible ? 1 : 0) + (RightGrip.Visibility == Visibility.Visible ? 1 : 0));
        int rows = Math.Max(1, (TopGrip.Visibility == Visibility.Visible ? 1 : 0) + (BottomGrip.Visibility == Visibility.Visible ? 1 : 0));
        foreach (int i in new[] { 0, 2 })
        {
            Workspace.ColumnDefinitions[i].MaxWidth = Math.Max(210, (width - 380) / columns);
            Workspace.RowDefinitions[i].MaxHeight = Math.Max(140, (height - 230) / rows);
        }
    }
}
