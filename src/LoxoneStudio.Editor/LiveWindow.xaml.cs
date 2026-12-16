using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Net.WebSockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LoxoneStudio.Loxone;
using static LoxoneStudio.Editor.Palette;

namespace LoxoneStudio.Editor;

public partial class LiveWindow : Window
{
    private sealed class Row(LiveState state) : INotifyPropertyChanged
    {
        public Guid Id => state.Id;
        public string Name => state.Name;
        public string Value { get; private set; } = "—";
        public string Tip => $"{Name}\n{state.Uuid}\n{Value}";
        public event PropertyChangedEventHandler? PropertyChanged;
        public void Set(LiveValue value)
        {
            Value = value.Display;
            PropertyChanged?.Invoke(this, new(nameof(Value)));
            PropertyChanged?.Invoke(this, new(nameof(Tip)));
        }
    }

    private readonly NativeProject project;
    private readonly BlueprintDocument view;
    private readonly IReadOnlyList<PageGraph> expanded;
    private readonly string serial;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly Dictionary<int, LiveBindings> pages = [];
    private readonly Dictionary<Guid, LiveValue> readings = [];
    private readonly ObservableCollection<Row> watched = [];
    private Dictionary<Guid, Row> rows = [];
    private HashSet<Guid> published = [];
    private ConcurrentDictionary<Guid, LiveValue> incoming = new();
    private CancellationTokenSource? session;
    private LiveBindings? bindings;
    private bool closed;

    internal LiveWindow(Window? owner, NativeProject source, SubgraphProgram program, int initial,
        string host, string port, string user)
    {
        serial = source.MiniserverSerial();
        project = source;
        expanded = SubgraphCompiler.Preview(program);
        view = new(program);
        InitializeComponent();
        Owner = owner;
        Host.Text = host;
        Port.Text = port;
        User.Text = user;
        Watch.ItemsSource = watched;
        Watch.SelectionChanged += (_, _) => Buttons();
        Surface.MonitorPin = SelectPin;
        Room.ItemsSource = program.Instances.Select(c => $"{c.DisplayName}    /    {c.Function}").ToList();
        Room.SelectedIndex = Math.Clamp(initial, 0, program.Instances.Count - 1);
        Surface.SizeChanged += (_, _) => Surface.Fit();
        timer.Tick += (_, _) => Drain();
        Say($"Offline    ·    Expected project serial {serial}");
        Loaded += (_, _) =>
        {
            if (Profiles.Attach(new WindowsProfiles(ConnectionKind.Live), serial, Host, Port, User, Password,
                Fingerprint, Code)) Toggle(Connect, new RoutedEventArgs());
        };
        Closed += (_, _) =>
        {
            closed = true;
            session?.Cancel();
            timer.Stop();
            Password.Clear();
            Code.Clear();
        };
    }

    private void Say(string text, string color = "A8B9CF")
    {
        Status.Text = text;
        Status.Foreground = Ink(color);
    }

    private async void Toggle(object sender, RoutedEventArgs e)
    {
        if (session != null)
        {
            Connect.IsEnabled = false;
            session.Cancel();
            ClearSession();
            Say("Disconnecting…");
            return;
        }

        string host = Host.Text.Trim(), user = User.Text;
        string fingerprint = Fingerprint.Text.Trim(), code = Code.Text.Trim();
        if (!int.TryParse(Port.Text, out int port)) { Say("Enter a numeric HTTPS port.", "FF929C"); return; }
        string password;
        try { password = Profiles.GetPassword(); }
        catch (InvalidDataException ex) { Say(ex.Message, "FF929C"); return; }
        using var lifetime = new CancellationTokenSource();
        session = lifetime;
        Profiles.IsEnabled = Login.IsEnabled = false;
        Password.Clear();
        Code.Clear();
        Connect.Content = "Disconnect";
        Say("Connecting securely and checking the project serial…");
        var queue = incoming = new();
        try
        {
            await Task.Run(() => LiveConnection.Run(host, port, fingerprint, user, password, code, serial,
                states => Dispatcher.Invoke(() =>
                {
                    if (closed || lifetime.IsCancellationRequested) return;
                    ShowCatalog(states);
                    Profiles.Connected(serial, port, password);
                    timer.Start();
                }),
                values => { foreach (var (id, value) in values) queue[id] = value; }, lifetime.Token));
        }
        catch (Exception ex)
        {
            if (!closed)
                Say(lifetime.IsCancellationRequested ? "Disconnected." : ex switch
                {
                    InvalidDataException => ex.Message,
                    OperationCanceledException => "Connection timed out. Live readings cleared.",
                    WebSocketException => "Secure connection failed or closed. Check the host, HTTPS port and certificate.",
                    _ => "The Miniserver closed the connection or sent an unsupported response."
                }, lifetime.IsCancellationRequested ? "A8B9CF" : "FF929C");
        }
        finally
        {
            session = null;
            if (!closed)
            {
                ClearSession();
                Profiles.IsEnabled = Login.IsEnabled = Connect.IsEnabled = true;
                Connect.Content = "Connect";
            }
        }
    }

    internal void ShowCatalog(LiveState[] states)
    {
        rows = states.ToDictionary(s => s.Id, s => new Row(s));
        published = rows.Keys.ToHashSet();
        RefreshList();
        ChangeInstance();
        Say($"Connected    ·    {serial}    ·    Waiting for published values", "69E6C6");
    }

    internal void ClearSession()
    {
        timer.Stop();
        bindings = null;
        readings.Clear();
        incoming.Clear();
        watched.Clear();
        rows.Clear();
        published.Clear();
        pages.Clear();
        RefreshList();
        ChangeInstance();
    }

    private void Drain()
    {
        if (incoming.IsEmpty) return;
        var batch = new Dictionary<Guid, LiveValue>();
        foreach (var id in incoming.Keys)
            if (incoming.TryRemove(id, out var value)) batch[id] = value;
        ApplyReadings(batch);
    }

    internal void ApplyReadings(Dictionary<Guid, LiveValue> batch)
    {
        foreach (var (id, value) in batch)
        {
            if (!rows.TryGetValue(id, out var row)) continue;
            readings[id] = value;
            row.Set(value);
        }
        Draw();
        Say($"Live    ·    {serial}    ·    {readings.Count} states received    ·    Last update {DateTime.Now:T}", "69E6C6");
    }

    private void Fit(object sender, RoutedEventArgs e) => Surface.Fit();
    private void RoomChanged(object sender, SelectionChangedEventArgs e) => ChangeInstance();

    private void ChangeInstance()
    {
        int index = Room.SelectedIndex;
        if (index < 0) return;
        var instance = view.Program.Instances[index];
        view.Active = instance.Function;
        bindings = null;
        if (published.Count > 0 && !pages.TryGetValue(index, out bindings))
            pages[index] = bindings = new LiveBindings(project, view.Program, expanded[index], published);
        Surface.MonitoredPin = null;
        Surface.Refresh(view);
        Surface.Fit();
        Draw();
        Buttons();
    }

    private void Draw()
    {
        Surface.Readings = bindings?.Overlay(readings) ?? new();
        Surface.InvalidateVisual();
        Notice.Text = "Read-only    ·    Local wiring, deployment unverified    ·    " +
            (bindings?.Warning ?? $"{Surface.Readings.Count} pins with readings. Manual links last until disconnect.");
    }

    private void SelectPin(string path)
    {
        Surface.MonitoredPin = path;
        if (bindings?.State(path) is Guid id && rows.TryGetValue(id, out var row))
        {
            Search.Clear();
            States.SelectedItem = row;
            States.ScrollIntoView(row);
        }
        Surface.InvalidateVisual();
        Buttons();
    }

    private void Buttons()
    {
        var row = States.SelectedItem as Row;
        string? path = Surface.MonitoredPin;
        Guid? id = path == null ? null : bindings?.State(path);
        string label = id.HasValue && rows.TryGetValue(id.Value, out var linked) ? linked.Name : "No link";
        bool manual = path != null && bindings?.IsManual(path) == true;
        Pin.Text = path == null ? "Choose a state to watch or click a pin on the canvas." :
            $"{path}    ·    {(manual ? "Manual" : id.HasValue ? "Matched" : "Unmapped")}\n{label}";
        Pin.ToolTip = Pin.Text;
        Add.IsEnabled = row != null && !watched.Contains(row);
        Remove.IsEnabled = Watch.SelectedItem is Row;
        Link.IsEnabled = row != null && path != null && bindings != null && id != row.Id;
        Unlink.IsEnabled = manual;
    }

    private void SelectedStateChanged(object sender, SelectionChangedEventArgs e) => Buttons();
    private void Filter(object sender, TextChangedEventArgs e) => RefreshList();

    private void RefreshList()
    {
        string term = Search.Text.Trim();
        var filtered = rows.Values.Where(r => r.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            r.Id.ToString("D").Remove(23, 1).Contains(term, StringComparison.OrdinalIgnoreCase)).ToList();
        States.ItemsSource = filtered;
        Count.Text = $"Published states    ·    {filtered.Count} / {rows.Count}";
    }

    private void WatchClick(object sender, RoutedEventArgs e)
    {
        if (States.SelectedItem is Row row && !watched.Contains(row)) watched.Add(row);
        Buttons();
    }

    private void RemoveClick(object sender, RoutedEventArgs e)
    {
        if (Watch.SelectedItem is Row row) watched.Remove(row);
        Buttons();
    }

    private void LinkClick(object sender, RoutedEventArgs e)
    {
        if (States.SelectedItem is Row row) SetLink(row.Id);
    }

    private void UnlinkClick(object sender, RoutedEventArgs e) => SetLink(null);

    private void SetLink(Guid? id)
    {
        if (Surface.MonitoredPin is string path) bindings?.Link(path, id);
        Draw();
        Buttons();
    }
}
