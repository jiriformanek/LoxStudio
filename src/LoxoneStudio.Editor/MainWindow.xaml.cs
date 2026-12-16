using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using LoxoneStudio.Core;
using LoxoneStudio.Loxone;
using static LoxoneStudio.Editor.Palette;

namespace LoxoneStudio.Editor;

public partial class MainWindow : Window
{
    private BlueprintDocument doc = BlueprintDocument.Blank();
    private string? file;
    private readonly Button undo, redo;
    private readonly Button projectButton;
    private NativeProject? original;
    private string? originalPath;
    private string serverHost = "", serverUser = "", serverPort = "21";
    private const string ProjectFilter = "Loxone project (*.Loxone)|*.Loxone";
    private string? selected;
    private Member? member;
    private int page = -1;
    private bool pending;
    private Action? apply;
    private const string Mint = "69E6C6", Gray = "9BAAC0", Red = "FF929C";
    private const string Help = "Drag pins to wire   ·   Drag background to pan   ·   Scroll to zoom   ·   Right-click to add";
    private const string JsonFilter = "Blueprint programs (*.json)|*.json";

    public MainWindow()
    {
        InitializeComponent();
        Button Tool(string name, string icon, Action click, string tip) =>
            Btn(Tools, name, click, icon: icon, tip: tip);
        Tool("New", "\uE710", New, "New program  Ctrl+N");
        Tool("Open", "\uE8E5", Open, "Open JSON  Ctrl+O");
        Tool("Save", "\uE74E", () => Save(), "Save  Ctrl+S");
        Tool("", "\uE792", () => Save(true), "Save as  Ctrl+Shift+S");
        Tools.Children.Add(new Border { Background = Ink("39404D"), Width = 1, Margin = new(8, 4, 8, 4) });
        undo = Tool("", "\uE7A7", () => History(false), "Undo  Ctrl+Z");
        redo = Tool("", "\uE7A6", () => History(true), "Redo  Ctrl+Y");
        projectButton = Btn(Actions, "Load project", () => LoadProject(), Mint, "25333D", "\uE968",
            "Load a Loxone Config project for hardware bindings");
        projectButton.Margin = new(0, 0, 10, 0);
        Btn(Actions, "Validate", Validate, icon: "\uE73E", tip: "Validate page instances  F5").Margin = new(0, 0, 12, 0);
        Btn(Actions, "Compile", Compile, "112D28", Mint, "\uE768", "Export a new Loxone project");
        Btn(Actions, "Miniserver", Connect, Mint, "25333D", "\uE898",
            "Download the current project or upload a compiled program").Margin = new(10, 0, 0, 0);
        Btn(Actions, "Live", MonitorLive, Mint, "25333D", "\uE9D9",
            "Monitor published Miniserver signals without sending control commands").Margin = new(8, 0, 0, 0);
        Btn(ViewTools, "−", () => Surface.Zoom(.84)).FontSize = 16;
        var zoom = Label("", "CCD6E3");
        zoom.Width = 55;
        zoom.TextAlignment = TextAlignment.Center;
        ViewTools.Children.Add(zoom);
        Surface.ZoomChanged = s => zoom.Text = s;
        Btn(ViewTools, "+", () => Surface.Zoom(1.19)).FontSize = 16;
        Btn(ViewTools, "Fit", Surface.Fit, icon: "\uE9A6", tip: "Fit graph  F");
        Surface.Commit = action => Safe(() => Edit(action));
        Surface.Select = id => Safe(() => Pick(id, wire: Surface.SelectedTarget));
        Surface.OpenCall = id => Safe(() => Switch(id));
        Surface.Hint = s => Say(s);
        Instances.Click += (_, _) => Safe(() =>
        {
            Flush();
            var batch = new InstanceBatch(doc, original);
            var dialog = new InstanceTable(this, batch);
            if (dialog.ShowDialog() != true) return;
            var draft = batch.Prepare();
            if (doc.Program.ToJson().AsSpan().SequenceEqual(draft.ToJson())) return;
            Edit(() => doc.ReplaceInstances(draft), true);
            Say($"Applied {batch.Rows.Count} instances of {doc.Active}. Ctrl+Z undoes the entire batch.", Mint);
        });
        Surface.PreviewMouseDown += (_, e) =>
        {
            // Resolve pending renames before the canvas looks up pin paths.
            if (!pending) return;
            Safe(Flush);
            e.Handled = pending;
        };
        Surface.Library = p => Safe(() => ShowLibrary(p, Surface.At(p)));
        AddNode.Click += (_, _) => Safe(() =>
        {
            if (Library.IsVisible) HideLibrary();
            else ShowLibrary(new(Surface.ActualWidth - 248, 8), Surface.Center);
        });
        PreviewMouseDown += (_, e) =>
        {
            if (!Library.IsMouseOver && !AddNode.IsMouseOver) HideLibrary();
        };
        NodeSearch.TextChanged += (_, _) => FilterLibrary();
        NodeSearch.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            var first = LibraryList.Children.OfType<Button>().FirstOrDefault(b => b.Visibility == Visibility.Visible);
            first?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            e.Handled = true;
        };
        PreviewKeyDown += Shortcuts;
        Closing += (_, e) => { e.Cancel = true; Safe(() => e.Cancel = !MayLeave()); };
        Loaded += (_, _) =>
        {
            var args = Environment.GetCommandLineArgs().Skip(1).ToArray();
            bool Native(string s) => s.EndsWith(".Loxone", StringComparison.OrdinalIgnoreCase);
            var path = args.FirstOrDefault(s => !Native(s));
            Safe(() => LoadFile(path ?? Path.Combine(AppContext.BaseDirectory, "lighting.json"), path == null));
            if (Browser.Children.Count == 0) Render(true);
            if (args.FirstOrDefault(Native) is string source) Safe(() => LoadProject(source));
        };
        SizeChanged += (_, _) => { if (IsLoaded) Surface.Fit(); };
    }

    private static TextBlock Label(string text, string color = Gray, double size = 13) =>
        new() { Text = text, Foreground = Ink(color), FontSize = size, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis };

    private Button Btn(Panel panel, string title, Action run, string fg = "DCE4EF", string bg = "00111111",
        string? icon = null, string? tip = null)
    {
        var b = new Button { Foreground = Ink(fg), Background = Ink(bg), ToolTip = tip };
        if (icon == null) b.Content = title;
        else
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock { FontFamily = new("Segoe MDL2 Assets"), FontSize = 14,
                Text = icon, VerticalAlignment = VerticalAlignment.Center });
            if (title.Length > 0) row.Children.Add(new TextBlock { Text = title, Margin = new(8, 0, 0, 0) });
            b.Content = row;
        }
        b.Click += (_, _) => Safe(run);
        panel.Children.Add(b);
        return b;
    }

    private void Safe(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or KeyNotFoundException or ArithmeticException or InvalidDataException or ArgumentException or
            InvalidOperationException or UnauthorizedAccessException or JsonException or System.Xml.XmlException or FormatException)
        { Say(ex.Message, Red); }
    }

    private void Say(string text, string color = Gray)
    {
        Status.Text = text;
        Status.ToolTip = text;
        Status.Foreground = Ink(color);
    }

    private void UpdateTitle()
    {
        string filename = file == null ? "Untitled" : Path.GetFileName(file);
        Title = $"{(doc.Dirty || pending ? "* " : "")}{filename}   —   LoxoneStudio";
        State.Text = pending ? "Editing properties" : doc.Dirty ? "Unsaved changes" : file == null ? "New document" : filename;
        undo.IsEnabled = doc.CanUndo || pending;
        redo.IsEnabled = doc.CanRedo && !pending;
    }

    private void LoadFile(string path, bool template = false)
    {
        doc = new(SubgraphProgram.Load(path));
        file = template ? null : Path.GetFullPath(path);
        Reset();
    }

    private void Reset()
    {
        selected = null; member = null; page = -1;
        pending = false;
        Surface.SelectedTarget = null;
        Render(true);
        Say(Help);
    }

    private bool MayLeave()
    {
        if (!pending && !doc.Dirty) return true;
        return MessageBox.Show(this, "Save changes to this program?", "LoxoneStudio",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question) switch
        { MessageBoxResult.Yes => Save(), MessageBoxResult.No => true, _ => false };
    }

    private void New()
    {
        if (!MayLeave()) return;
        doc = BlueprintDocument.Blank();
        file = null;
        Reset();
    }

    private void Open()
    {
        if (!MayLeave()) return;
        var dlg = new OpenFileDialog { Filter = JsonFilter };
        if (dlg.ShowDialog(this) == true) LoadFile(dlg.FileName);
    }

    private bool Save(bool saveAs = false)
    {
        Flush();
        string? target = file;
        if (saveAs || target == null)
        {
            var dlg = new SaveFileDialog { Filter = JsonFilter, DefaultExt = ".json",
                FileName = target == null ? "Blueprint.json" : Path.GetFileName(target) };
            if (dlg.ShowDialog(this) != true) return false;
            target = dlg.FileName;
        }
        if (target.EndsWith(".Loxone", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Save the blueprint as JSON. Use Compile to create a new Config project.");
        doc.Save(target);
        file = target;
        UpdateTitle();
        Say($"Saved {target}", Mint);
        return true;
    }

    private bool LoadProject(string? path = null)
    {
        Flush();
        if (path == null)
        {
            var dialog = new OpenFileDialog { Filter = ProjectFilter, Title = "Load original Config project" };
            if (dialog.ShowDialog(this) != true) return false;
            path = dialog.FileName;
        }
        var source = NativeProject.Load(path);
        if (source.Index.FormatVersion != "285" || source.Index.Problems.Count != 0)
            throw new InvalidDataException("Choose a valid format 285 project with no broken references.");
        SetSource(source, path);
        return true;
    }

    private void SetSource(NativeProject source, string path)
    {
        var channels = source.Hardware.Channels;
        original = source;
        originalPath = Path.GetFullPath(path);
        projectButton.Content = "✓  " + Path.GetFileNameWithoutExtension(path);
        projectButton.MaxWidth = 165;
        projectButton.ToolTip = originalPath + "\nClick to reload or switch projects";
        if (page < 0 && doc.Program.Instances.Any(p => p.Function == doc.Active))
            Pick(null, instance: doc.Program.Instances.ToList().FindIndex(p => p.Function == doc.Active));
        else Render();
        Say($"Loaded {source.Index.Pages.Count} pages   ·   {channels.Count(c => c.Input)} inputs   ·   {channels.Count(c => !c.Input)} outputs   ·   Select a port to bind hardware.", Mint);
    }

    private NativeProject CheckedSource()
    {
        if (!File.ReadAllBytes(originalPath!).AsSpan().SequenceEqual(original!.ToBytes()))
            throw new InvalidDataException("The Config project changed on disk. Reload it before compiling.");
        return original;
    }

    private NativeBuild BuildProject() => SubgraphCompiler.Compile(CheckedSource(), doc.Program);

    private string livePort = "443";
    private string? liveHost, liveUser;

    private void MonitorLive()
    {
        Flush();
        if (original == null && !LoadProject()) return;
        var source = CheckedSource();
        var dialog = new LiveWindow(this, source, doc.Program, page, liveHost ?? serverHost, livePort, liveUser ?? serverUser);
        dialog.ShowDialog();
        livePort = dialog.Port.Text;
        liveHost = dialog.Host.Text;
        liveUser = dialog.User.Text;
    }

    private void Connect()
    {
        Flush();
        var dialog = new MiniserverDialog(this, original, CheckedSource, doc.Program);
        dialog.Host.Text = serverHost;
        dialog.User.Text = serverUser;
        dialog.Port.Text = serverPort;
        dialog.ShowDialog();
        serverHost = dialog.Host.Text;
        serverUser = dialog.User.Text;
        serverPort = dialog.Port.Text;
        if (dialog.DownloadPath != null) LoadProject(dialog.DownloadPath);
        if (dialog.UploadStatus != null) Say(dialog.UploadStatus, Mint);
    }

    private void Validate()
    {
        Flush();
        var pages = original == null ? SubgraphCompiler.Preview(doc.Program) : BuildProject().Pages;
        string status = original == null ? "Graph valid · Hardware unchecked" : "Graph and bindings valid";
        Say($"{status}   ·   {pages.Count} page instances   ·   {pages.Sum(p => p.Blocks.Count)} native blocks   ·   {pages.Sum(p => p.Wires.Count)} wires", Mint);
    }

    private void Compile()
    {
        Flush();
        if (original == null && !LoadProject()) return;
        var result = BuildProject();
        if (!StudioDialog.Review(this, original!, result.Project, "Continue to export")) return;
        var target = new SaveFileDialog { Filter = ProjectFilter, DefaultExt = ".Loxone", FileName = "Compiled.Loxone",
            Title = "Choose a new file for the compiled project", OverwritePrompt = false };
        if (target.ShowDialog(this) != true) return;
        result.Project.ExportNew(target.FileName);
        Say($"Compiled {result.Pages.Count} instances   ·   {target.FileName}", Mint);
    }

    private void History(bool forward)
    {
        if (!pending) doc.History(forward);
        Reset();
    }

    private void Shortcuts(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            HideLibrary();
            Surface.Cancel();
            pending = false;
            Pick(null);
            return;
        }
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (Keyboard.FocusedElement is TextBox && !(ctrl && e.Key is Key.S or Key.O or Key.N) && e.Key != Key.F5) return;
        Action? action = (ctrl, e.Key) switch
        {
            (true, Key.S) => () => Save(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)),
            (true, Key.N) => New, (true, Key.O) => Open,
            (true, Key.C) => CopySelection, (true, Key.V) => PasteSelection,
            (true, Key.L) => ArrangeGraph, (true, Key.G) => GroupSelection,
            (true, Key.R) => InsertReroute, (true, Key.F) => References,
            (true, Key.B) => Bookmarks, (true, Key.T) => TestPanel,
            (true, Key.E) => CodePanel,
            (true, Key.Z) => () => History(false), (true, Key.Y) => () => History(true),
            (false, Key.F) => Surface.Fit, (false, Key.F5) => Validate,
            (false, Key.Delete) => DeleteSelection,
            (false, Key.Space) => () => ShowLibrary(new(16, 16), Surface.Center),
            _ => null
        };
        if (action == null) return;
        e.Handled = true;
        Safe(action);
    }

    private void DeleteSelection()
    {
        if (Surface.Selection.Count > 0)
        {
            var keys = Surface.Selection.ToArray();
            Edit(() => { foreach (var key in keys) doc.SetNode(key, null, null); }, true);
        }
        else if (Surface.SelectedTarget is string pin) Edit(() => doc.Disconnect(pin), true);
        else if (member != null) Edit(() => doc.SetMember(member.Value, selected, null), true);
        else if (page >= 0) Edit(() => doc.SetPage(page, null), true);
        else if (selected != null && doc.Graph.Nodes.ContainsKey(selected))
            Edit(() => doc.SetNode(selected, null, null), true);
    }

    private void Flush()
    {
        if (!pending) return;
        apply?.Invoke();
        pending = false;
        Render();
    }

    private void Edit(Action change, bool clear = false)
    {
        Flush();
        doc.Change(change);
        if (clear) { member = null; selected = null; page = -1; Surface.SelectedTarget = null; }
        Render();
        Say(Help);
    }

    private void Switch(string function)
    {
        bool same = function == doc.Active;
        Flush();
        if (!same) doc.Active = function;
        Reset();
    }

    private void Pick(string? id, Member? kind = null, int instance = -1, string? wire = null)
    {
        bool same = id != null && id == selected && kind == member;
        Flush();
        if (same) id = selected;
        selected = id; member = kind; page = instance;
        Surface.SelectedTarget = wire;
        Render();
        Say(Help);
    }

    private void Render(bool fit = false)
    {
        HideLibrary();
        if (Surface.SelectedTarget != null && !doc.Graph.Wires.Any(w => w.To == Surface.SelectedTarget))
            Surface.SelectedTarget = null;
        UpdateTitle();
        Trail.Text = "Blueprints    /    " + doc.Active;
        Counts.Text = $"{doc.Graph.Nodes.Count} blocks    ·    {doc.Graph.Wires.Count} wires";
        ScheduleTests();
        Surface.Selected = member == null ? selected : member == Member.Input ? "in" : member == Member.Output ? "out" : null;
        Surface.Refresh(doc);
        BuildBrowser();
        Details();
        if (fit) Surface.Fit();
    }

    private void HideLibrary() => Library.Visibility = Visibility.Collapsed;

    private void InsertBlock(string name, bool call, NodePosition position)
    {
        string key = name.Length == 0 ? "node" : char.ToLowerInvariant(name[0]) + name[1..];
        var id = BlueprintDocument.Unique(key, doc.Graph.Nodes.Keys.Append("in").Append("out"));
        var node = call ? new Node(Call: name) : new Node(Native: name);
        if (!call)
            foreach (var (arg, spec) in Primitive.Get(name).Parameters)
                node.Args[arg] = spec.Default.ValueKind == JsonValueKind.Undefined ?
                    JsonSerializer.SerializeToElement(1) : spec.Default;
        for (int attempt = 0; attempt < 30 && doc.Graph.Layout?.Values.Any(v =>
            Math.Abs(v.X - position.X) < 20 && Math.Abs(v.Y - position.Y) < 20) == true; attempt++)
            position = new(position.X + 32, position.Y + 40);
        Edit(() => { doc.Graph.Nodes.Add(id, node); doc.Move(id, position); });
        Pick(id);
    }

    private void ShowLibrary(Point p, NodePosition position)
    {
        Flush();
        LibraryList.Children.Clear();
        void Item(string name, bool call)
        {
            var item = Btn(LibraryList, name, () => InsertBlock(name, call, position),
                call ? "C6AAFF" : "D6E4F9", icon: call ? "\uE8F1" : "\uECAA");
            item.HorizontalContentAlignment = HorizontalAlignment.Left;
            item.Tag = name;
        }

        var others = doc.Program.Functions.Keys.Where(n => n != doc.Active).ToArray();
        if (others.Length > 0) Heading(LibraryList, "Call function");
        foreach (var name in others) Item(name, true);
        Heading(LibraryList, "Flow and variables");
        foreach (var name in Primitive.Names.Where(Primitive.IsStudio).Order()) Item(name, false);
        Heading(LibraryList, "Native blocks");
        foreach (var name in Primitive.Names.Where(n => !Primitive.IsStudio(n)).Order()) Item(name, false);
        Library.MaxHeight = Math.Min(450, Surface.ActualHeight);
        Library.Margin = new(Math.Clamp(p.X, 0, Math.Max(0, Surface.ActualWidth - 240)),
            Math.Clamp(p.Y, 0, Math.Max(0, Surface.ActualHeight - Library.MaxHeight)), 0, 0);
        Library.Visibility = Visibility.Visible;
        NodeSearch.Text = "";
        NodeScroll.ScrollToTop();
        NodeSearch.Focus();
    }
}
