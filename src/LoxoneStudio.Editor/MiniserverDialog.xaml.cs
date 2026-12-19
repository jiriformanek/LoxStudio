using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Windows;
using System.Windows.Controls;
using FluentFTP.Exceptions;
using LoxoneStudio.Loxone;
using Microsoft.Win32;
using static LoxoneStudio.Editor.Palette;

namespace LoxoneStudio.Editor;

internal enum ServerAction { Settings, Download, Upload, Live }

public partial class MiniserverDialog : UserControl
{
    private NativeProject? original;
    private Func<NativeProject> checkedSource = null!;
    private SubgraphProgram program = null!;
    private MiniserverProgram? snapshot;
    private IPAddress? address;
    private CancellationTokenSource? operation, live;
    private bool staging, attached, connected, restartIssued;
    private string? selectedSerial;
    private bool gen1;
    private ServerAction requested;
    internal Action<string, bool> Notification = (_, _) => { };
    internal Action<bool> Connecting = _ => { };
    internal bool BusyWriting => staging;
    internal string? DownloadPath { get; private set; }
    internal string? CompletionStatus { get; private set; }
    internal Action Dismissed = () => { };
    internal Action<LiveState[]> Started = _ => { };
    internal Action<Dictionary<Guid, LiveValue>> Update = _ => { };
    internal Func<LiveIoQuery[]> LiveIo = () => [];
    internal Action<string> Ended = _ => { };
    private Window Owner => Window.GetWindow(this);

    public MiniserverDialog()
    {
        InitializeComponent();
        Profiles.SavedPasswordChanged = available =>
        {
            SavedPassword.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
            Password.ToolTip = available ? "Using your saved password. Type to replace it." : null;
        };
        Profiles.SavePassword.Click += (_, _) =>
        {
            try { Profiles.SaveNow(snapshot?.Serial ?? selectedSerial, Ports().Ftp); }
            catch (InvalidDataException ex) { Say(ex.Message, "F6C98C"); }
        };
        Host.TextChanged += (_, _) => ResetConnection();
        Port.TextChanged += (_, _) => ResetConnection();
        Https.TextChanged += (_, _) => ResetConnection();
        Gen1Port.TextChanged += (_, _) => ResetConnection();
        User.TextChanged += (_, _) => ResetConnection();
        Fingerprint.TextChanged += (_, _) => ResetConnection();
        Password.PasswordChanged += (_, _) =>
        {
            if (!Profiles.Filling) ResetConnection();
        };
    }

    internal void SetGeneration(string? serial)
    {
        bool first = Gen1Commands.IsGen1(serial);
        if (first == gen1) return;
        gen1 = first;
        TlsPortFields.Visibility = Fingerprint.Visibility = first ? Visibility.Collapsed : Visibility.Visible;
        Gen1PortFields.Visibility = Gen1Key.Visibility = first ? Visibility.Visible : Visibility.Collapsed;
        TransportNotice.Text = first
            ? "Gen 1 · Live sign-in is encrypted. Live readings and FTP transfers are unencrypted. Use a trusted LAN or VPN."
            : "Live uses HTTPS. Downloads and uploads use unencrypted FTP. Only transfer on a trusted LAN or VPN.";
        Certificate.Header = first ? "Gen 1 public key" : "Live certificate";
        TrustHint.Text = first ? "Verified SHA-256 fingerprint of the Miniserver public key" :
            "Leave blank for Windows trust, or enter a verified certificate SHA-256 fingerprint.";
        Certificate.IsExpanded = false;
        Presented.Clear();
        Challenge.Visibility = Visibility.Collapsed;
    }

    internal void ShowStatus(ServerPanel panel, bool active)
    {
        string host = Host.Text.Trim();
        string name = Profiles.ProfileName.Text.Trim();
        string web = gen1 ? $"Gen 1 · HTTP {Gen1Port.Text}" : $"HTTPS {Https.Text}";
        panel.Present(name.Length == 0 ? host : name, connected, active,
            host.Length == 0 ? "No host selected." : $"{host}\n{web}   ·   FTP {Port.Text}");
    }

    internal void Open(NativeProject? source, Func<NativeProject> check, SubgraphProgram current, ServerAction action)
    {
        requested = action;
        Read.Content = action switch
        {
            ServerAction.Download => "Download copy…",
            ServerAction.Upload => "Compare for upload…",
            _ => "Read program"
        };
        original = source;
        checkedSource = check;
        program = current;
        DownloadPath = CompletionStatus = null;
        restartIssued = false;
        LoadCopy.Content = source == null ? "Load server copy…" : "Save server copy…";
        Read.IsEnabled = Credentials.IsEnabled = Profiles.IsEnabled = Start.IsEnabled = true;
        Restart.IsEnabled = source != null && live == null;
        string? serial = null;
        if (source != null)
        {
            try { serial = source.MiniserverSerial(); }
            catch (InvalidDataException) { serial = ""; }
        }
        bool auto = false;
        if (!attached)
        {
            attached = true;
            auto = Profiles.Attach(new SharedProfiles(), serial, Host, Port, User, Password,
                Fingerprint, Code, ResetConnection, Https, Gen1Port, Gen1Key);
        }
        else if (serial != null && !serial.Equals(selectedSerial, StringComparison.OrdinalIgnoreCase))
            auto = Profiles.SelectProject(serial);
        selectedSerial = serial;
        SetGeneration(serial ?? snapshot?.Serial);
        if (connected)
            Say("Connection ready. Read the current program or start Live.");
        if (snapshot != null)
        {
            LoadCopy.IsEnabled = true;
            Send.IsEnabled = snapshot.CanUploadFrom(original);
        }
        if (action == ServerAction.Live && (connected || auto))
        {
            Connecting(true);
            LiveClick(Start, new RoutedEventArgs());
        }
        else if (action == ServerAction.Live)
            Say("Use Start Live to show readings on the current project. No FTP download is needed.");
        else if (auto || (connected && action is ServerAction.Download or ServerAction.Upload))
            ReadClick(Read, new RoutedEventArgs());
        else if (action == ServerAction.Download)
            Say("Choose Download copy to read the current program and save a new project file.");
        else if (action == ServerAction.Upload)
            Say("Choose Compare for upload to check the current program. You will review changes before uploading.");
    }

    internal void StopLive() => live?.Cancel();

    internal void Shutdown()
    {
        operation?.Cancel();
        StopLive();
        Password.Clear();
        Code.Clear();
    }

    private (int Ftp, int Web) Ports()
    {
        if (!int.TryParse(Port.Text, out int ftp) || ftp is < 1 or > 65535 ||
            !int.TryParse(Https.Text, out int web) || web is < 1 or > 65535 ||
            !int.TryParse(Gen1Port.Text, out int http) || http is < 1 or > 65535)
            throw new InvalidDataException("Enter valid FTP and Live ports from 1 to 65535.");
        return (ftp, gen1 ? http : web);
    }

    private void VerifyClick(object sender, RoutedEventArgs e)
    {
        if (Presented.Text.Length != 64) return;
        if (gen1 && Gen1Key.Text.Length == 0)
        {
            Profiles.ConfirmFirstKey(Presented.Text);
            Challenge.Visibility = Visibility.Collapsed;
            Presented.Clear();
            Say("Verified Gen 1 key selected. Choose Start Live or Restart Miniserver to connect.");
            if (Start.IsEnabled) Start.Focus();
            else Restart.Focus();
            return;
        }
        if (gen1)
        {
            Gen1Key.Text = Presented.Text;
            ResetConnection();
        }
        else Fingerprint.Text = Presented.Text;
        Say("Verified fingerprint selected. Enter the password again and choose Start Live or Restart Miniserver.");
        Password.Focus();
    }

    private async void LiveClick(object sender, RoutedEventArgs e)
    {
        if (live != null || operation != null) return;
        if (original == null) { Say("Load a project or a server copy before starting Live.", "F6C98C"); return; }
        if (snapshot == null)
        {
            Target.Text = "Live connection";
            Details.Text = gen1 ? "Gen 1 · Encrypted sign-in over the HTTP port" : "Secure WebSocket · No FTP download required";
        }
        Busy(false);
        var lifetime = live = operation!;
        bool started = false;
        string message = "Live stopped.";
        try
        {
            string serial = checkedSource().MiniserverSerial();
            SetGeneration(serial);
            var ports = Ports();
            string host = Host.Text.Trim(), user = User.Text, fingerprint = gen1 ? Gen1Key.Text : Fingerprint.Text.Trim();
            string password = Profiles.GetPassword(), code = Code.Text.Trim();
            Code.Clear();
            Say(gen1 ? "Checking the Gen 1 public key…" : "Opening a secure connection and checking the project serial…");
            await Task.Run(() => LiveConnection.Run(host, ports.Web, fingerprint, user, password, code, serial,
                states => Dispatcher.Invoke(() =>
                {
                    if (lifetime.IsCancellationRequested) return;
                    lifetime.CancelAfter(Timeout.InfiniteTimeSpan);
                    connected = started = true;
                    Ready(keepAlive: true);
                    Connecting(false);
                    Dismissed();
                    Started(states);
                }), Update, lifetime.Token, projectVerified: () => Dispatcher.Invoke(() =>
                {
                    if (lifetime.IsCancellationRequested) return;
                    Profiles.Connected(serial, ports.Ftp, password);
                    selectedSerial = serial;
                }), ioQueries: LiveIo));
        }
        catch (Exception ex)
        {
            if (!lifetime.IsCancellationRequested)
            {
                message = ex switch
                {
                    LiveCertificateException or InvalidDataException => ex.Message,
                    OperationCanceledException => "Live timed out. Check the Live port and network.",
                    WebSocketException or IOException => "The Miniserver closed the Live connection.",
                    _ => "The Miniserver sent an unsupported response."
                };
                if (ex is LiveCertificateException certificate)
                {
                    Certificate.IsExpanded = true;
                    Presented.Text = certificate.Fingerprint;
                    Challenge.Visibility = Visibility.Visible;
                }
            }
        }
        finally
        {
            live = null;
            if (started)
            {
                lifetime.Dispose();
                Ended(message);
            }
            else
            {
                connected = false;
                Ready();
                Connecting(false);
                Say(message, "FF929C");
                Status.BringIntoView();
            }
        }
    }

    internal void ResetConnection()
    {
        connected = false;
        Presented.Clear();
        Challenge.Visibility = Visibility.Collapsed;
        address = null;
        snapshot = null;
        Target.Text = "Miniserver connection";
        Details.Text = "";
        LoadCopy.IsEnabled = Send.IsEnabled = false;
        Say("Read a server copy or start Live on the current project.");
    }

    private void Say(string text, string color = "9BAAC0")
    {
        Status.Text = text;
        Status.Foreground = Ink(color);
        if (color == "FF929C") Notification(text, true);
    }

    private void Busy(bool writing)
    {
        operation = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        staging = writing;
        Start.IsEnabled = Profiles.IsEnabled = Credentials.IsEnabled = Read.IsEnabled = LoadCopy.IsEnabled = Send.IsEnabled = Restart.IsEnabled = false;
        Dismiss.Content = writing ? "Close" : "Cancel";
        Dismiss.IsEnabled = !writing;
    }

    private void Ready(bool keepAlive = false)
    {
        if (!keepAlive) operation!.Dispose();
        operation = null;
        staging = false;
        Start.IsEnabled = Read.IsEnabled = CompletionStatus == null;
        Profiles.IsEnabled = Credentials.IsEnabled = !restartIssued;
        Restart.IsEnabled = original != null && live == null && !restartIssued;
        Dismiss.IsEnabled = true;
        Dismiss.Content = "Close";
        LoadCopy.IsEnabled = snapshot != null && CompletionStatus == null;
        Send.IsEnabled = LoadCopy.IsEnabled && snapshot!.CanUploadFrom(original);
    }

    internal void DismissPanel()
    {
        if (staging) return;
        if (operation != null) { operation.Cancel(); return; }
        Code.Clear();
        if (!connected) Password.Clear();
        Dismissed();
    }

    private void DismissClick(object sender, RoutedEventArgs e) => DismissPanel();

    private async void ReadClick(object sender, RoutedEventArgs e)
    {
        ResetConnection();
        Busy(false);
        Say("Connecting and checking the latest program…");
        try
        {
            var token = operation!.Token;
            int port = Ports().Ftp;
            string user = User.Text, password = Profiles.GetPassword();
            address = await MiniserverFtp.Resolve(Host.Text.Trim(), port, user, password, token);
            var target = address;
            snapshot = await Task.Run(async () =>
            {
                await using var ftp = await MiniserverFtp.Open(target, port, user, password, token);
                return await MiniserverProgram.Download(ftp, token);
            }, token);
            token.ThrowIfCancellationRequested();
            connected = true;
            selectedSerial = snapshot.Serial;
            SetGeneration(snapshot.Serial);
            Profiles.Connected(snapshot.Serial, port, password);
            Notification($"Read {snapshot.Name} from the Miniserver. The project contains {snapshot.Project.Index.Pages.Count} pages.", false);
            Target.Text = $"{address}:{port}    ·    Project serial {snapshot.Serial}";
            Details.Text = $"{snapshot.Name}\nConfig {snapshot.Project.Index.ConfigVersion}    ·    {snapshot.Project.Index.Pages.Count} pages";
            if (!snapshot.HasArchive)
                Say("The latest program is a standalone .LoxCC file. You can save the server copy. Upload requires a current ZIP to preserve companion files.", "F6C98C");
            else if (snapshot.Matches(original))
                Say("The loaded project matches. Upload compiles the current blueprint and saves a backup before staging.", "69E6C6");
            else if (snapshot.CanUploadFrom(original))
                Say("The running program differs from the original workspace source. Upload compiles the workspace, applies its edited pages to the server copy and reviews the actual changes.", "69E6C6");
            else
                Say(original == null ? "Load the server copy to bind and validate your blueprint." :
                    "This server belongs to a different project. Check the selected Miniserver and workspace.", "F6C98C");
        }
        catch (Exception ex) { snapshot = null; Say(Explanation(ex), "FF929C"); }
        finally { Ready(); }
        if (snapshot == null) return;
        var action = requested;
        requested = ServerAction.Settings;
        Read.Content = "Read program";
        if (action == ServerAction.Download) LoadClick(LoadCopy, new RoutedEventArgs());
        if (action == ServerAction.Upload && Send.IsEnabled) SendClick(Send, new RoutedEventArgs());
    }

    private static string Explanation(Exception ex) => ex switch
    {
        OperationCanceledException => "Transfer canceled or timed out.",
        FtpAuthenticationException => "Login refused. Check your credentials and FTP access.",
        InvalidDataException => ex.Message,
        UnauthorizedAccessException => "Access denied. Choose a writable private folder.",
        _ => "Transfer failed. Check FTP access, the project format and the local backup location."
    };

    private void LoadClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Title = original == null ? "Save a new private copy to load in Studio" : "Save a private copy of the running program",
            FileName = Path.ChangeExtension(snapshot!.Name, ".Loxone"), Filter = "Loxone project (*.Loxone)|*.Loxone",
            OverwritePrompt = false };
        if (dialog.ShowDialog(Owner) != true) return;
        try
        {
            snapshot.Project.ExportNew(dialog.FileName);
            DownloadPath = dialog.FileName;
            DismissPanel();
        }
        catch (Exception ex) { Say(ex.Message, "FF929C"); }
    }

    private async void SendClick(object sender, RoutedEventArgs e)
    {
        var current = snapshot!;
        MiniserverProgram.Upload upload;
        try
        {
            upload = current.Prepare(checkedSource(), program);
            if (!StudioDialog.Review(Owner, current.Project, upload.Compiled, "Continue to backup and confirmation")) return;
        }
        catch (Exception ex) { Say(ex.Message, "FF929C"); return; }

        var dialog = new SaveFileDialog { Title = "Choose a new private ZIP for the original server backup",
            FileName = current.Name, Filter = "Miniserver backup (*.zip)|*.zip", OverwritePrompt = false };
        if (dialog.ShowDialog(Owner) != true) return;
        if (File.Exists(dialog.FileName)) { Say("Choose a new backup file.", "FF929C"); return; }
        var pages = string.Join(", ", current.Project.CompareTo(upload.Compiled).Select(c => c.Page).Distinct());
        if (MessageBox.Show(Owner,
            $"Stage the compiled program on {address}:{Port.Text} (serial {current.Serial})?\n\n" +
            $"Changed pages: {pages}\nBackup: {dialog.FileName}\n\n" +
            "This experimental upload replaces the entire program on the next restart. " +
            "Unsaved app or user changes may be lost. Finish other edits first. Restart Miniserver separately when ready.",
            "Confirm Miniserver upload", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
            != MessageBoxResult.Yes) return;

        Busy(true);
        Say("Checking for changes, saving the backup and verifying the upload…");
        try
        {
            var token = operation!.Token;
            var target = address!;
            int port = int.Parse(Port.Text);
            string user = User.Text, password = Profiles.GetPassword(), path = dialog.FileName;
            await Task.Run(async () =>
            {
                await using var ftp = await MiniserverFtp.Open(target, port, user, password, token);
                await upload.Stage(ftp, path, token);
            }, token);
            snapshot = null;
            CompletionStatus = $"Verified upload to {target}. Choose Restart Miniserver to activate the staged program. Backup at {path}";
            Notification(CompletionStatus, true);
            Say(CompletionStatus, "69E6C6");
        }
        catch (Exception ex)
        {
            snapshot = null;
            Say(Explanation(ex) + (upload.RenameAttempted
                ? " Upload unconfirmed. Check /prog/sps_new.zip before retrying or restarting."
                : " Studio did not stage a program."), "FF929C");
        }
        finally { Ready(); }
    }

    private async void RestartClick(object sender, RoutedEventArgs e)
    {
        if (operation != null || live != null || original == null || restartIssued) return;
        string host, user, password, code, serial, fingerprint;
        (int Ftp, int Web) ports;
        try
        {
            serial = checkedSource().MiniserverSerial();
            SetGeneration(serial);
            ports = Ports();
            host = Host.Text.Trim();
            user = User.Text;
            password = Profiles.GetPassword();
            code = Code.Text.Trim();
            fingerprint = gen1 ? Gen1Key.Text : Fingerprint.Text.Trim();
        }
        catch (Exception ex) { Say(ex.Message, "FF929C"); return; }
        if (MessageBox.Show(Owner,
                $"Restart Miniserver {host} (serial {serial})?\n\n" +
                "House automation will be temporarily interrupted. Any staged program will be activated during startup.",
                "Confirm Miniserver restart", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
            != MessageBoxResult.Yes) return;

        Code.Clear();
        Busy(true);
        Say("Signing in and verifying the Miniserver before restarting…");
        try
        {
            var token = operation!.Token;
            await Task.Run(() => LiveConnection.Restart(host, ports.Web, fingerprint, user, password, code, serial,
                token, projectVerified: () => Dispatcher.Invoke(() =>
                {
                    selectedSerial = serial;
                    Profiles.Connected(serial, ports.Ftp, password);
                })));
            restartIssued = true;
            connected = false;
            snapshot = null;
            CompletionStatus = "Restart request accepted. Wait for the Miniserver to start before reconnecting.";
            Notification(CompletionStatus, true);
            Say(CompletionStatus, "69E6C6");
        }
        catch (RestartUnconfirmedException ex)
        {
            restartIssued = true;
            connected = false;
            snapshot = null;
            CompletionStatus = ex.Message;
            Notification(CompletionStatus, true);
            Say(CompletionStatus, "F6C98C");
        }
        catch (Exception ex)
        {
            if (ex is LiveCertificateException certificate)
            {
                Certificate.IsExpanded = true;
                Presented.Text = certificate.Fingerprint;
                Challenge.Visibility = Visibility.Visible;
            }
            Say(ex is LiveCertificateException or InvalidDataException ? ex.Message :
                "Could not reach the Miniserver for restart. Check the connection settings.", "FF929C");
        }
        finally { Ready(); }
    }
}
