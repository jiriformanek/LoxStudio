using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace LoxoneStudio.Editor;

public partial class ProfileBar : UserControl
{
    private IConnectionProfiles? store;
    private TextBox host = null!, port = null!, user = null!;
    private PasswordBox password = null!;
    private TextBox? fingerprint, code;
    private string defaultPort = "";
    private Action? invalidate;
    private bool filling, canReuse;
    private ConnectionProfile? Current => Saved.SelectedItem as ConnectionProfile;

    public ProfileBar() => InitializeComponent();

    // Called on first display only. Merely switching profiles must not connect.
    internal bool Attach(IConnectionProfiles profiles, string? serial, TextBox hostBox, TextBox portBox,
        TextBox userBox, PasswordBox passwordBox, TextBox? pin = null, TextBox? otp = null, Action? reset = null)
    {
        if (store != null) return false;
        store = profiles;
        host = hostBox;
        port = portBox;
        user = userBox;
        password = passwordBox;
        fingerprint = pin;
        code = otp;
        invalidate = reset;
        defaultPort = pin == null ? "21" : "443";
        host.TextChanged += EndpointChanged;
        port.TextChanged += EndpointChanged;
        user.TextChanged += EndpointChanged;
        if (pin != null) pin.TextChanged += EndpointChanged;
        password.PasswordChanged += (_, _) =>
        {
            if (!filling && IsEnabled) Describe();
        };
        try
        {
            var list = store.List();
            Saved.ItemsSource = list;
            var preferred = list.FirstOrDefault(p => serial == null ||
                string.Equals(p.Serial, serial, StringComparison.OrdinalIgnoreCase));
            if (preferred == null) return false;
            Saved.SelectedItem = preferred;
            return preferred.Reconnect;
        }
        catch (Win32Exception)
        {
            Remember.IsEnabled = false;
            EnabledHint("Windows Credential Manager is unavailable. You can still connect manually.", true);
            return false;
        }
    }

    private void EndpointChanged(object sender, TextChangedEventArgs e)
    {
        if (filling) return;
        // Never forward the selected profile's password to an edited endpoint.
        canReuse = false;
        if (sender == host || sender == port) fingerprint?.Clear();
        password.Clear();
        code?.Clear();
        if (Current != null) Describe();
    }

    private void EnabledHint(string text, bool error = false)
    {
        Hint.Text = text;
        Hint.Foreground = Palette.Ink(error ? "FF929C" : "9BAAC0");
    }

    private void Describe()
    {
        if (!Remember.IsEnabled) return;
        if (Current == null)
            EnabledHint(Remember.IsChecked == true ? "Saved to Windows Credential Manager after a successful connection."
                : "This connection will stay in memory only.");
        else if (Remember.IsChecked != true)
            EnabledHint("The saved profile will stay unchanged. Choose Forget to delete it.");
        else if (!canReuse)
            EnabledHint("Endpoint changed. Enter a password to update this profile on connection.");
        else
            EnabledHint("Windows has a saved password. Leave Password blank to use it.");
    }

    private void Selected(object sender, SelectionChangedEventArgs e)
    {
        if (filling || Current is not { } profile) return;
        Fill(profile);
    }

    private void Fill(ConnectionProfile? profile)
    {
        filling = true;
        try
        {
            Saved.SelectedItem = profile;
            ProfileName.Text = profile?.Name ?? "";
            Forget.IsEnabled = canReuse = profile != null;
            Remember.IsChecked = profile != null;
            Automatic.IsChecked = profile?.Reconnect == true;
            host.Text = profile?.Host ?? "";
            user.Text = profile?.User ?? "";
            port.Text = profile?.Port.ToString() ?? defaultPort;
            if (fingerprint != null) fingerprint.Text = profile?.Fingerprint ?? "";
            password.Clear();
            code?.Clear();
            invalidate?.Invoke();
        }
        finally { filling = false; }
        Describe();
    }

    private void NewClick(object sender, RoutedEventArgs e) => Fill(null);

    private void RememberClick(object sender, RoutedEventArgs e)
    {
        if (Remember.IsChecked != true) Automatic.IsChecked = false;
        Describe();
    }

    private string Label => string.IsNullOrWhiteSpace(ProfileName.Text) ? host.Text.Trim() : ProfileName.Text.Trim();

    internal string GetPassword()
    {
        if (Remember.IsChecked == true && Saved.Items.Cast<ConnectionProfile>().Any(p =>
                p.Id != Current?.Id && p.Name.Equals(Label, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("This profile name is in use. Select it or choose another name.");
        if (password.Password is { Length: > 0 } typed) return typed;
        if (!canReuse || Current is not { } saved || host.Text.Trim() != saved.Host ||
            port.Text != saved.Port.ToString() || user.Text != saved.User ||
            (fingerprint?.Text.Trim() ?? "") != saved.Fingerprint)
            throw new InvalidDataException("Enter a password.");
        try { return store!.PasswordFor(saved); }
        catch (Win32Exception)
        {
            throw new InvalidDataException("Could not read the Windows credential. Enter a password or reopen this dialog.");
        }
    }

    internal void Connected(string serial, int number, string secret)
    {
        if (Remember.IsChecked != true || store == null) return;
        var profile = new ConnectionProfile(Current?.Id ?? Guid.NewGuid(), Label, host.Text.Trim(), number,
            user.Text, fingerprint?.Text.Trim() ?? "", serial, Automatic.IsChecked == true);
        try
        {
            store.Save(profile, secret);
            // Do not repopulate the endpoint controls here. Doing so would
            // invalidate the FTP snapshot we just finished downloading.
            var others = Saved.Items.Cast<ConnectionProfile>().Where(p => p.Id != profile.Id).ToArray();
            filling = true;
            Saved.ItemsSource = others.Prepend(profile).ToArray();
            Saved.SelectedItem = profile;
            ProfileName.Text = profile.Name;
            Forget.IsEnabled = canReuse = true;
            EnabledHint("Profile saved in Windows Credential Manager.");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidDataException)
        {
            EnabledHint("Connected, but Windows could not save this profile. Check Credential Manager.", true);
        }
        finally { filling = false; }
    }

    private void ForgetClick(object sender, RoutedEventArgs e)
    {
        if (Current is { } profile &&
            MessageBox.Show(Window.GetWindow(this), $"Delete “{profile.Name}” and its saved password from Windows?",
                "Forget connection", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
            == MessageBoxResult.Yes) ForgetSelected();
    }

    internal void ForgetSelected()
    {
        if (Current is not { } profile) return;
        try
        {
            store!.Forget(profile.Id);
            Fill(null);
            Saved.ItemsSource = Saved.Items.Cast<ConnectionProfile>().Where(p => p.Id != profile.Id).ToArray();
            EnabledHint("Saved connection removed.");
        }
        catch (Win32Exception) { EnabledHint("Windows could not remove this profile.", true); }
    }
}
