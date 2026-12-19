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
    private string? lastExport;
    private bool monitoring;
    private const string ProjectFilter = "Loxone project (*.Loxone)|*.Loxone";
    private string? selected;
    private Member? member;
    private int page = -1;
    private bool pending;
    private Action? apply;
    private const string Mint = "69E6C6", Gray = "9BAAC0", Red = "FF929C";
    private const string Help = "Shift-click or drag to select   ·   Middle-drag to pan   ·   Scroll to zoom   ·   Right-click to add";
    private const string JsonFilter = "Blueprint programs (*.json)|*.json";

    public MainWindow()
    {
        InitializeComponent();
        InitializeDocks();
        InitExplorer();
        foreach (var canvas in new[] { Surface, NativeSurface })
            canvas.MoveConnector = (wire, setting) => Safe(() => UpdateConnector(canvas, wire, setting));
        CreateFunction.Click += (_, _) => Safe(() => { CaptureEditorTab(); Edit(doc.NewFunction, true); Surface.Fit(); });
        FunctionProperties.Click += (_, _) => Safe(() => Pick(null));
        FunctionLayout.Click += (_, _) => Safe(ArrangeGraph);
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
        Btn(Actions, "Users & groups", ShowUsers, Mint, "25333D", "\uE716",
            "Manage users, groups and permissions").Margin = new(0, 0, 9, 0);
        Btn(Actions, "App preview", ShowAppPreview, Mint, "25333D", "\uE8EA",
            "Preview the app from this Blueprint without connecting to a Miniserver").Margin = new(0, 0, 9, 0);
        Btn(Actions, "Compile", Compile, "112D28", Mint, "\uE768", "Export a new Loxone project");
        ConnectionBar.Settings.Click += (_, _) => Safe(() =>
        {
            if (monitoring) ConnectionBar.ShowConnection();
            else OpenConnection(ServerAction.Settings);
        });
        ConnectionBar.Download.Click += (_, _) => Safe(() => OpenConnection(ServerAction.Download));
        ConnectionBar.Upload.Click += (_, _) => Safe(() => OpenConnection(ServerAction.Upload));
        ConnectionBar.Validate.Click += (_, _) => Safe(Validate);
        ConnectionBar.Live.Click += (_, _) => Safe(MonitorLive);
        Server.Notification = ConnectionBar.Notify;
        Server.Dismissed = () => Safe(CloseConnection);
        Server.Started = BeginLive;
        Server.Update = Monitor.Enqueue;
        Server.LiveIo = Monitor.IoQueries;
        Server.Ended = EndLive;
        FunctionLiveInstance.SelectionChanged += (_, _) =>
        {
            if (monitoring && !fillingLiveInstances) ShowFunctionLive(FunctionLiveInstance.SelectedItem as LiveFunctionInstance);
        };
        CancelLive.Click += (_, _) => Server.StopLive();
        Server.Connecting = connecting =>
        {
            LiveProgress.Visibility = connecting ? Visibility.Visible : Visibility.Collapsed;
            ConnectionForm.Visibility = connecting ? Visibility.Collapsed : Visibility.Visible;
            ConnectionLayer.Background = Ink(connecting ? "30080B10" : "AA080B10");
        };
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
        Surface.InspectFunctionGroup = Details;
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
            if (!Library.IsMouseOver && !AddNode.IsMouseOver && !NodeSource.IsDropDownOpen) HideLibrary();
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
        Closing += (_, e) => { e.Cancel = true; if (!Server.BusyWriting) Safe(() => e.Cancel = !MayLeave()); };
        Closed += (_, _) => { Server.Shutdown(); Monitor.ClearSession(); };
        Loaded += (_, _) =>
        {
            var args = Environment.GetCommandLineArgs().Skip(1).ToArray();
            var home = args.FirstOrDefault(a => a.EndsWith(".loxstudio", StringComparison.OrdinalIgnoreCase)) ??
                (args.Length == 0 ? Path.Combine(AppContext.BaseDirectory, "Home.loxstudio") : null);
            if (home != null && File.Exists(home))
            {
                Render();
                Safe(() => OpenHome(home));
                return;
            }
            bool Native(string s) => s.EndsWith(".Loxone", StringComparison.OrdinalIgnoreCase);
            var path = args.FirstOrDefault(s => !Native(s));
            if (path != null) Safe(() => LoadFile(path));
            else if (args.Length == 0) Safe(() => LoadProgram(LoadTemplate("lighting.json"), null));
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
        if (monitoring && text == Help)
            text = "Live  ·  Click a pin to inspect, drag to wire  ·  Edits stay local  ·  STOP ends Live";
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

    internal static SubgraphProgram LoadTemplate(string name)
    {
        using var resource = typeof(MainWindow).Assembly.GetManifestResourceStream("Templates." + name)
            ?? throw new InvalidDataException($"Missing bundled template {name}.");
        using var data = new MemoryStream();
        resource.CopyTo(data);
        return SubgraphProgram.Parse(data.ToArray());
    }

    internal void LoadFile(string path, bool template = false) =>
        LoadProgram(SubgraphProgram.Load(path), template ? null : Path.GetFullPath(path));

    private void LoadProgram(SubgraphProgram program, string? path)
    {
        ResetEditorTabs();
        doc = new(program);
        file = path;
        browsing = path != null && doc.Program.Instances.Count != 0;
        Reset();
        if (browsing) ShowCall(0);
    }

    private void Reset()
    {
        LeaveMap();
        focusedCall = -1;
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
        browsing = false;
        file = null;
        Reset();
    }

    private void Open()
    {
        if (!MayLeave()) return;
        var dlg = new OpenFileDialog { Filter = "Studio files (*.loxstudio, *.json, *.Loxone)|*.loxstudio;*.json;*.Loxone|" + JsonFilter };
        if (dlg.ShowDialog(this) != true) return;
        switch (Path.GetExtension(dlg.FileName).ToLowerInvariant())
        {
            case ".loxstudio": OpenHome(dlg.FileName); break;
            case ".loxone": LoadProject(dlg.FileName); break;
            default: LoadFile(dlg.FileName); break;
        }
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
        if (target.EndsWith(".Loxone", StringComparison.OrdinalIgnoreCase) ||
            target.EndsWith(".loxstudio", StringComparison.OrdinalIgnoreCase))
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

    internal void SetSource(NativeProject source, string path, bool openPage = true)
    {
        LeaveMap();
        browsing = true;
        var channels = source.Hardware.Channels;
        original = source;
        originalPath = Path.GetFullPath(path);
        lastExport = null;
        projectButton.Content = "✓  " + Path.GetFileNameWithoutExtension(path);
        projectButton.MaxWidth = 165;
        projectButton.ToolTip = originalPath + "\nClick to reload or switch projects";
        if (page < 0 && doc.Program.Instances.Any(p => p.Function == doc.Active))
            Pick(null, instance: doc.Program.Instances.ToList().FindIndex(p => p.Function == doc.Active));
        else Render();
        if (entries.Length > 0 && openPage) OpenWorkspace(entries.FirstOrDefault(e => e.Id != null && e.Calls.Contains(page)) ?? entries[0]);
        Say($"Loaded {source.Index.Pages.Count} pages   ·   {channels.Count(c => c.Input)} inputs   ·   {channels.Count(c => !c.Input)} outputs   ·   Select a port to bind hardware.", Mint);
    }

    private NativeProject CheckedSource()
    {
        if (!File.ReadAllBytes(originalPath!).AsSpan().SequenceEqual(original!.ToBytes()))
            throw new InvalidDataException("The Config project changed on disk. Reload it before compiling.");
        return original;
    }

    internal NativeBuild BuildProject() => SubgraphCompiler.Compile(CheckedSource(), doc.Program);

    private void MonitorLive()
    {
        if (monitoring) { Server.StopLive(); return; }
        Flush();
        if (original == null && !LoadProject()) return;
        OpenConnection(ServerAction.Live);
    }

    private void OpenConnection(ServerAction action)
    {
        Flush();
        if (action == ServerAction.Upload && original == null && !LoadProject()) return;
        HideLibrary();
        Toolbar.IsEnabled = Workspace.IsEnabled = false;
        ConnectionLayer.Visibility = Visibility.Visible;
        Server.Open(original, CheckedSource, doc.Program, action);
        if (Server.Host.IsVisible) Server.Host.Focus();
    }

    private void CloseConnection()
    {
        ConnectionLayer.Visibility = Visibility.Collapsed;
        Toolbar.IsEnabled = Workspace.IsEnabled = true;
        Server.ShowStatus(ConnectionBar, false);
        if (Server.DownloadPath != null) CompleteServerDownload(Server.DownloadPath);
        if (Server.CompletionStatus != null) Say(Server.CompletionStatus, Mint);
    }

    internal void CompleteServerDownload(string path)
    {
        if (original == null) LoadProject(path);
        else Say($"Saved server copy at {path}   ·   Current workspace is still open.", Mint);
    }

    private void SetLiveMode(bool enabled)
    {
        monitoring = enabled;
        Monitor.Visibility = LivePane.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        RefreshDocks();
        Server.ShowStatus(ConnectionBar, enabled);
    }

    internal void BeginLive(LiveState[] states)
    {
        SetLiveMode(true);
        ConnectionBar.Notify("Live connected. Readings are shown on the current page.", false);
        Monitor.ShowCatalog(states);
        // Keep the user's current editor, selection and viewport.
        RefreshExplorer();
        Say(Help);
    }

    private void RefreshLive()
    {
        Monitor.UseRevision(doc, original, doc.Revision);
        if (nativePage != null && NativeSurface.DisplayedScene is { } scene)
        {
            FunctionLiveInstance.Visibility = Visibility.Collapsed;
            Monitor.ShowPage(NativeSurface, $"page/{nativePage.Id}/{NativeSurface.PageEditable}/{roomKey}",
                published => LivePanel.OnPage(scene, published, doc.Program, Monitor.Catalog), doc.Program);
        }
        else RefreshFunctionLive();
    }

    internal void EndLive(string message)
    {
        Monitor.ClearSession();
        FunctionLiveInstance.Visibility = Visibility.Collapsed;
        SetLiveMode(false);
        ConnectionBar.Notify(message, message != "Live stopped.");
        RefreshExplorer();
        Say(message, message == "Live stopped." ? Gray : Red);
    }

    private void Validate()
    {
        Flush();
        if (original != null && doc.Program.Pages is { Count: > 0 } designs)
        {
            var result = BuildProject();
            Say($"Validated {designs.Count} edited pages   ·   {result.Project.Index.Pages.Count} pages total   ·   " +
                $"{original.CompareTo(result.Project).Count} native changes" +
                (result.OmittedBlocks == 0 ? "" : $"   ·   {result.OmittedBlocks} disconnected blocks omitted"), Mint);
            return;
        }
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
        var exportFolder = Path.Combine(Path.GetDirectoryName(originalPath!)!, "Exports");
        var target = new SaveFileDialog
        {
            Filter = ProjectFilter, DefaultExt = ".Loxone", Title = "Export compiled project",
            InitialDirectory = lastExport == null && Directory.Exists(exportFolder)
                ? exportFolder : Path.GetDirectoryName(lastExport ?? originalPath!),
            FileName = Path.GetFileName(lastExport) ?? "Compiled.Loxone", OverwritePrompt = true
        };
        if (target.ShowDialog(this) != true) return;
        result.Project.ExportCompiled(target.FileName, originalPath!);
        lastExport = target.FileName;
        Say($"Exported {lastExport}   ·   Close the project tab in Config before reopening the file.", Mint);
    }

    internal void History(bool forward)
    {
        var current = nativePage;
        if (!pending) doc.History(forward);
        if (current != null && PreviewFailure.Visibility == Visibility.Visible)
        {
            pending = false;
            ReturnToPage(current);
        }
        else if (current != null && NativeSurface.PageEditable)
        {
            pending = false;
            if (roomKey != null && CurrentRoom == null) roomKey = Rooms.FirstOrDefault(r => r.Sections.ContainsKey(current.Id!))?.Id;
            if (CurrentRoom is { } room && !room.Sections.ContainsKey(current.Id!)) OpenRoom(room);
            else ShowBlueprint(current, NativeSurface.Selected, false);
        }
        else if (monitoring && focusedCall >= 0 && focusedCall < doc.Program.Instances.Count &&
            doc.Program.Instances[focusedCall].Function == doc.Active)
        {
            pending = false;
            ShowCall(focusedCall);
        }
        else Reset();
    }

    private void Shortcuts(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && dockDrag != null)
        {
            dockDrag.ReleaseMouseCapture();
            e.Handled = true;
            return;
        }
        if (ConnectionLayer.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.Escape) { e.Handled = true; Server.DismissPanel(); }
            return;
        }
        if (e.Key == Key.P && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            e.Handled = true;
            Safe(() => BrowsePages(true));
            return;
        }
        if (Library.Visibility == Visibility.Visible && e.Key == Key.Escape)
        {
            HideLibrary();
            (nativePage != null ? NativeSurface : Surface).Focus();
            e.Handled = true;
            return;
        }
        if (nativePage != null)
        {
            if (e.Key == Key.F2 && NativeSurface.PageEditable && CurrentRoom != null)
            {
                e.Handled = true;
                Safe(FocusPageName);
                return;
            }
            if (e.Key == Key.Escape)
            {
                pending = false;
                NativeSurface.Cancel();
                if (NativeSurface.PageEditable) ShowBlueprint(nativePage, null, false);
                else if (PreviewFailure.Visibility != Visibility.Visible) Inspect(null);
                e.Handled = true;
                return;
            }
            if (NativeSurface.PageEditable && Keyboard.FocusedElement is not TextBox &&
                (e.Key == Key.L && Keyboard.Modifiers == ModifierKeys.Control ||
                 e.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None))
            {
                e.Handled = true;
                if (!e.IsRepeat) Safe(e.Key == Key.L ? ArrangePage : DeletePageSelection);
                return;
            }
            if (NativeSurface.PageEditable && Keyboard.FocusedElement is not TextBox &&
                Keyboard.Modifiers == ModifierKeys.None && e.Key is Key.Space or Key.F5)
            {
                e.Handled = true;
                Safe(() => { if (e.Key == Key.F5) Validate(); else AddAt(null); });
                return;
            }
            if (Keyboard.FocusedElement is TextBox &&
                !(Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key is Key.S or Key.O or Key.N)) return;
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.None)
            {
                NativeSurface.Fit();
                e.Handled = true;
            }
            if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || e.Key is not (Key.S or Key.O or Key.N or Key.Z or Key.Y)) return;
        }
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
        else if (member != null) Edit(() => doc.SetMember(member.Value, selected, null, index: original?.Index), true);
        else if (page >= 0) Edit(() => doc.SetPage(page, null), true);
        else if (selected != null && doc.Graph.Nodes.ContainsKey(selected))
            Edit(() => doc.SetNode(selected, null, null), true);
    }

    private void Flush()
    {
        if (!pending) return;
        apply?.Invoke();
        pending = false;
        if (nativePage != null && NativeSurface.PageEditable) ShowBlueprint(nativePage, NativeSurface.Selected, false);
        else Render();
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
        Flush();
        CaptureEditorTab();
        var origin = nativePage ?? returnPage ?? (browsing ? entries.FirstOrDefault(e => e.Id != null && e.Calls.Contains(focusedCall)) : null);
        doc.Active = function;
        browsing = false;
        Reset();
        returnPage = origin;
        RefreshExplorer();
    }

    private void Pick(string? id, Member? kind = null, int instance = -1, string? wire = null)
    {
        bool same = id != null && id == selected && kind == member;
        Flush();
        if (same) id = selected;
        Surface.Selection.Clear();
        selected = id; member = kind; page = instance;
        Surface.SelectedTarget = wire;
        Render();
        Say(Help);
    }

    private void Render(bool fit = false)
    {
        HideLibrary();
        if (Surface.SelectedTarget != null && !doc.DisplayWires.Any(w => w.To == Surface.SelectedTarget))
            Surface.SelectedTarget = null;
        UpdateTitle();
        Trail.Text = "Blueprints    /    " + doc.Active;
        Counts.Text = $"{doc.Graph.Nodes.Count} blocks    ·    {doc.DisplayWires.Count} wires";
        ScheduleTests();
        Surface.Selected = member == null ? selected : member == Member.Input ?
            selected != null && doc.Graph.PublishedInputs?.ContainsKey(selected) == true ? "$published" : "in" : member == Member.Output ? "out" : null;
        Surface.Refresh(doc);
        BuildBrowser();
        Details();
        RefreshExplorer();
        if (fit) Surface.Fit();
    }

    private void HideLibrary() => Library.Visibility = Visibility.Collapsed;

    private void InsertBlock(string name, bool call, NodePosition position)
    {
        string key = name.Length == 0 ? "node" : char.ToLowerInvariant(name[0]) + name[1..];
        var id = BlueprintDocument.Unique(key, doc.Graph.Nodes.Keys.Append("in").Append("out"));
        var node = (call ? new Node(Call: name) : new Node(Native: name)) with { ExposeConfiguration = false };
        if (!call)
            foreach (var (arg, spec) in Primitive.Get(name).Parameters.Where(p => p.Value.Inherit != true))
                node.Args[arg] = spec.Default.ValueKind == JsonValueKind.Undefined ?
                    JsonSerializer.SerializeToElement(1) : spec.Default;
        for (int attempt = 0; attempt < 30 && doc.Graph.Layout?.Values.Any(v =>
            Math.Abs(v.X - position.X) < 20 && Math.Abs(v.Y - position.Y) < 20) == true; attempt++)
            position = new(position.X + 32, position.Y + 40);
        Edit(() =>
        {
            if (name == MappingExpansion.NativeType && !call)
            {
                if (MappingExpansion.Find(doc.Graph, false) != null) throw new InvalidDataException("This function already has Expand Mapping.");
                var type = MappingExpansion.InputOf(doc.Graph)?.Type ?? MappingType.All(doc.Program).Keys.First();
                doc.Program.Functions[doc.Active] = MappingExpansion.AutoConfigure(doc.Program, doc.Graph, id, type);
            }
            else doc.Graph.Nodes.Add(id, node);
            doc.Move(id, position);
        });
        Pick(id);
    }

    private void ShowLibrary(Point p, NodePosition position, bool onPage = false)
    {
        Flush();
        var canvas = onPage ? NativeSurface : Surface;
        NodeDestination.Visibility = NodeSource.Visibility = Visibility.Collapsed;
        NodeSource.ItemsSource = null;
        if (onPage && Scene!.Room != null && Scene.Captions.Count != 0)
        {
            var sources = SectionSources(SectionId);
            NodeSource.ItemsSource = entries.Where(entry => sources.Contains(entry.Id)).ToList();
            NodeSource.SelectedItem = nativePage;
            NodeDestination.Text = Scene.Captions[SectionId] + (sources.Length > 1 ? "  ·  Choose Config page" : "  ·  " + nativePage!.Title);
            NodeDestination.Visibility = Visibility.Visible;
            if (sources.Length > 1) NodeSource.Visibility = Visibility.Visible;
        }

        void Insert(string name, bool call)
        {
            HideLibrary();
            if (!onPage) { InsertBlock(name, call, position); return; }
            if (!NativeSurface.PageEditable) return;
            if (NodeSource.SelectedItem is ExplorerPage { Id: { } source }) ActivateSource(source, SectionId);
            if (call) ConfigureCall(name, position, p);
            else Place(new(Native: name), position, []);
        }
        LibraryList.Children.Clear();
        if (onPage)
        {
            HardwareMenu(position);
            HouseIoMenu(position);
            PublishedMenu(position);
            RoomAssetMenu(position);
        }
        else if (doc.Program.PublishedSignals?.Count > 0) PublishedMenu(position, false);
        void Item(string name, bool call)
        {
            var item = Btn(LibraryList, call ? name : BlockNames.Display(name), () => Insert(name, call),
                call ? "C6AAFF" : "D6E4F9", icon: call ? "\uE8F1" : "\uECAA");
            item.HorizontalContentAlignment = HorizontalAlignment.Left;
            item.Tag = call ? name + " " + doc.Program.Functions[name].Category : BlockNames.Search(name);
            if (!call && Primitive.IsChoice(name)) item.ToolTip = name == "IfNumberEquals" ?
                "Choose a signal by comparing numeric parameters at compile time." : "Choose a signal with a Boolean parameter at compile time.";
            else if (!call && BlockNames.Display(name) != name) item.ToolTip = "Config · " + name;
        }

        foreach (var category in FunctionGroups(onPage ? null : doc.Active))
        {
            Heading(LibraryList, category.Key.Length == 0 ? "Call function" : "Call · " + category.Key);
            foreach (var name in category) Item(name, true);
        }
        if (onPage && RoomTemplates.Keys.Any(k => !doc.Program.Functions.ContainsKey(k)))
        {
            Heading(LibraryList, "Templates");
            foreach (var key in RoomTemplates.Keys.Except(doc.Program.Functions.Keys))
            {
                var template = Btn(LibraryList, key, () => Insert(key, true), "C6AAFF", icon: "\uE8F1", tip: RoomTemplates[key].Tip);
                template.HorizontalContentAlignment = HorizontalAlignment.Left;
                template.Tag = key + " " + RoomTemplates[key].Keywords;
            }
        }
        if (!onPage)
        {
            Heading(LibraryList, "Compile time");
            foreach (var name in Primitive.Names.Where(Primitive.IsChoice)) Item(name, false);
            Item(MappingExpansion.NativeType, false);
            Heading(LibraryList, "Flow and variables");
            foreach (var name in Primitive.Names.Where(n => Primitive.IsStudio(n) && !Primitive.IsChoice(n) && n != MappingExpansion.NativeType).Order()) Item(name, false);
        }
        Heading(LibraryList, "Native blocks");
        foreach (var name in Primitive.Names.Where(n => onPage ? PageCompiler.Creatable(n) : !Primitive.IsStudio(n)).OrderBy(BlockNames.Display))
            Item(name, false);
        Library.MaxHeight = Math.Min(450, canvas.ActualHeight);
        Library.Margin = new(Math.Clamp(p.X, 0, Math.Max(0, canvas.ActualWidth - 240)),
            canvas.Margin.Top + Math.Clamp(p.Y, 0, Math.Max(0, canvas.ActualHeight - Library.MaxHeight)), 0, 0);
        Library.Visibility = Visibility.Visible;
        NodeSearch.Text = "";
        FilterLibrary();
        NodeScroll.ScrollToTop();
        NodeSearch.Focus();
    }
}
