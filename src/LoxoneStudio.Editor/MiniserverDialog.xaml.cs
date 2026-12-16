using System.IO;
using System.Net;
using System.Windows;
using FluentFTP.Exceptions;
using LoxoneStudio.Loxone;
using Microsoft.Win32;
using static LoxoneStudio.Editor.Palette;

namespace LoxoneStudio.Editor;

public partial class MiniserverDialog : Window
{
    private readonly NativeProject? original;
    private readonly Func<NativeProject> checkedSource;
    private readonly SubgraphProgram program;
    private MiniserverProgram? snapshot;
    private IPAddress? address;
    private CancellationTokenSource? operation;
    private bool staging;
    internal string? DownloadPath { get; private set; }
    internal string? UploadStatus { get; private set; }

    internal MiniserverDialog(Window? owner, NativeProject? original, Func<NativeProject> checkedSource,
        SubgraphProgram program)
    {
        InitializeComponent();
        Owner = owner;
        this.original = original;
        this.checkedSource = checkedSource;
        this.program = program;
        Host.TextChanged += (_, _) => ResetConnection();
        Port.TextChanged += (_, _) => ResetConnection();
        User.TextChanged += (_, _) => ResetConnection();
        Password.PasswordChanged += (_, _) => ResetConnection();
        Loaded += (_, _) =>
        {
            string? serial = null;
            if (original != null)
            {
                try { serial = original.MiniserverSerial(); }
                catch (InvalidDataException) { serial = ""; } // No automatic selection for an ambiguous project.
            }
            if (Profiles.Attach(new WindowsProfiles(ConnectionKind.Ftp), serial, Host, Port, User, Password,
                reset: ResetConnection)) ReadClick(Read, new RoutedEventArgs());
        };
        Closing += (_, e) =>
        {
            if (operation == null) return;
            e.Cancel = true;
            if (!staging) operation.Cancel();
        };
        Closed += (_, _) => Password.Clear();
    }

    private void ResetConnection()
    {
        address = null;
        snapshot = null;
        Target.Text = "No program downloaded";
        Details.Text = "";
        LoadCopy.IsEnabled = Send.IsEnabled = false;
        Say("Connect to load a project or compare it with your local copy.");
    }

    private void Say(string text, string color = "9BAAC0")
    {
        Status.Text = text;
        Status.Foreground = Ink(color);
    }

    private void Busy(bool writing)
    {
        operation = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        staging = writing;
        Profiles.IsEnabled = Credentials.IsEnabled = Read.IsEnabled = LoadCopy.IsEnabled = Send.IsEnabled = false;
        Dismiss.Content = writing ? "Close" : "Cancel";
        Dismiss.IsEnabled = !writing;
    }

    private void Ready()
    {
        operation!.Dispose();
        operation = null;
        staging = false;
        Profiles.IsEnabled = Credentials.IsEnabled = Read.IsEnabled = UploadStatus == null;
        Dismiss.IsEnabled = true;
        Dismiss.Content = "Close";
        LoadCopy.IsEnabled = snapshot != null && UploadStatus == null;
        Send.IsEnabled = LoadCopy.IsEnabled && snapshot!.Matches(original);
    }

    private void DismissClick(object sender, RoutedEventArgs e) => Close();

    private async void ReadClick(object sender, RoutedEventArgs e)
    {
        ResetConnection();
        Busy(false);
        Say("Connecting and checking the latest program…");
        try
        {
            var token = operation!.Token;
            if (!int.TryParse(Port.Text, out int port)) throw new InvalidDataException("Enter a numeric FTP port.");
            string user = User.Text, password = Profiles.GetPassword();
            address = await MiniserverFtp.Resolve(Host.Text.Trim(), port, user, password, token);
            var target = address;
            snapshot = await Task.Run(async () =>
            {
                await using var ftp = await MiniserverFtp.Open(target, port, user, password, token);
                return await MiniserverProgram.Download(ftp, token);
            }, token);
            token.ThrowIfCancellationRequested();
            Profiles.Connected(snapshot.Serial, port, password);
            Target.Text = $"{address}:{port}    ·    Project serial {snapshot.Serial}";
            Details.Text = $"{snapshot.Name}\nConfig {snapshot.Project.Index.ConfigVersion}    ·    {snapshot.Project.Index.Pages.Count} pages";
            if (snapshot.Matches(original))
                Say("The loaded project matches. Upload compiles the current blueprint and saves a backup before staging.", "69E6C6");
            else
                Say(original == null ? "Load the server copy to bind and validate your blueprint." :
                    "The server copy differs. Load it and review your bindings before uploading.", "F6C98C");
        }
        catch (Exception ex) { snapshot = null; Say(Explanation(ex), "FF929C"); }
        finally { Ready(); }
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
        var dialog = new SaveFileDialog { Title = "Save a new private copy to load in Studio",
            FileName = Path.ChangeExtension(snapshot!.Name, ".Loxone"), Filter = "Loxone project (*.Loxone)|*.Loxone",
            OverwritePrompt = false };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            snapshot.Project.ExportNew(dialog.FileName);
            DownloadPath = dialog.FileName;
            DialogResult = true;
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
            if (!StudioDialog.Review(this, current.Project, upload.Compiled, "Continue to backup and confirmation")) return;
        }
        catch (Exception ex) { Say(ex.Message, "FF929C"); return; }

        var dialog = new SaveFileDialog { Title = "Choose a new private ZIP for the original server backup",
            FileName = current.Name, Filter = "Miniserver backup (*.zip)|*.zip", OverwritePrompt = false };
        if (dialog.ShowDialog(this) != true) return;
        if (File.Exists(dialog.FileName)) { Say("Choose a new backup file.", "FF929C"); return; }
        var pages = string.Join(", ", program.Instances.Select(i => i.Page).Distinct());
        if (MessageBox.Show(this,
            $"Stage the compiled program on {address}:{Port.Text} (serial {current.Serial})?\n\n" +
            $"Blueprint pages: {pages}\nBackup: {dialog.FileName}\n\n" +
            "This experimental upload replaces the entire program on the next restart. " +
            "Unsaved app or user changes may be lost. Finish other edits first. Studio will not restart the server.",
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
            UploadStatus = $"Verified upload to {target}. The program takes effect on the next restart. Backup at {path}";
            Say(UploadStatus, "69E6C6");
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
}
