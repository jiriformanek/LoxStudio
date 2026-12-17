using System.Windows;
using System.Windows.Controls;
using static LoxoneStudio.Editor.Palette;

namespace LoxoneStudio.Editor;

public partial class ServerPanel : UserControl
{
    private string message = "No Miniserver activity yet.";
    private string details = "Select the Miniserver name to set up a shared connection.";

    public ServerPanel() => InitializeComponent();

    internal void Present(string name, bool ready, bool active, string endpoint)
    {
        ServerName.Text = string.IsNullOrWhiteSpace(name) ? "Miniserver" : name;
        ServerName.ToolTip = ServerName.Text;
        ConnectionState.Text = active ? "Connected" : ready ? "Ready" : "Connect…";
        Badge.Background = Ink(active ? "8AFB77" : ready ? "69E6C6" : "303C4C");
        DeviceIcon.Stroke = Ink(active || ready ? "102620" : "B8CBDE");
        details = endpoint + (active ? "\nLive is connected." :
            ready ? "\nLogin verified. FTP reconnects for each transfer." : "\nOpen the Miniserver settings to connect.");
        Download.IsEnabled = Upload.IsEnabled = !active;
        Validate.IsEnabled = true;
        Settings.ToolTip = active ? "View connection details" : "Miniserver connection settings";
        LiveLabel.Text = active ? "STOP" : "LIVE";
        Live.Foreground = Ink(active ? "102620" : "9CFFE1");
        Live.Background = Ink(active ? "8AFB77" : "30414A");
        Live.ToolTip = active ? "Stop Live readings" : "Show readings on this page";
    }

    internal void Notify(string text, bool attention)
    {
        message = text;
        Unread.Visibility = attention ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowMessage(object sender, RoutedEventArgs e)
    {
        Unread.Visibility = Visibility.Collapsed;
        Show(Messages, "Latest Miniserver message", message);
    }

    private void ShowInfo(object sender, RoutedEventArgs e) => Show(Info, ServerName.Text, details);

    internal void ShowConnection() => Show(Settings, ServerName.Text, details);

    private void Show(Button target, string title, string body)
    {
        FlyoutTitle.Text = title;
        FlyoutBody.Text = body;
        Flyout.PlacementTarget = target;
        Flyout.IsOpen = true;
    }
}
