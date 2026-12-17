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
    private TextBox? fingerprint, code, https, gen1Port, gen1Key;
    private string defaultPort = "";
    private Action? invalidate;
    private bool filling, canReuse;
    internal bool Filling => filling;
    internal Action<bool>? SavedPasswordChanged { get; set; }
    private ConnectionProfile? Current => Saved.SelectedItem as ConnectionProfile;

    public ProfileBar() => InitializeComponent();

    // Called on first display only. Merely switching profiles must not connect.
    internal bool Attach(IConnectionProfiles profiles, string? serial, TextBox hostBox, TextBox portBox,
        TextBox userBox, PasswordBox passwordBox, TextBox? pin = null, TextBox? otp = null, Action? reset = null,
        TextBox? httpsPort = null, TextBox? httpPort = null, TextBox? publicKey = null)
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
        https = httpsPort;
        gen1Port = httpPort;
        gen1Key = publicKey;
        if (gen1Port != null) gen1Port.TextChanged += EndpointChanged;
        if (gen1Key != null) gen1Key.TextChanged += EndpointChanged;
        defaultPort = pin == null || https != null ? "21" : "443";
        if (https != null) https.TextChanged += EndpointChanged;
        host.TextChanged += EndpointChanged;
        port.TextChanged += EndpointChanged;
        user.TextChanged += EndpointChanged;
        if (pin != null) pin.TextChanged += EndpointChanged;
        password.PasswordChanged += (_, _) =>
        {
            if (!filling) Describe();
        };
        try
        {
            var list = store.List();
            Saved.ItemsSource = list;
            var preferred = Preferred(serial);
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
        if (sender == host || sender == (https ?? port)) fingerprint?.Clear();
        if (sender == host || sender == gen1Port) gen1Key?.Clear();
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
        using var entry = password.SecurePassword;
        bool saved = entry.Length == 0 && ReusableProfile() != null;
        SavedPasswordChanged?.Invoke(saved);
        if (!Remember.IsEnabled) return;
        if (Current == null)
            EnabledHint(Remember.IsChecked == true ? "Windows will save the password after project verification. Save password stores it now."
                : "This connection will stay in memory only.");
        else if (Current.Legacy != null)
            EnabledHint("Older profile. Enter the password and choose Save password to create a shared FTP and Live profile.");
        else if (Remember.IsChecked != true)
            EnabledHint("The saved profile will stay unchanged. Choose Forget to delete it.");
        else if (!canReuse)
            EnabledHint("Endpoint changed. Enter a password to update this profile on connection.");
        else if (saved)
            EnabledHint("Using your saved Windows password. Type in the password box to replace it.");
        else if (entry.Length > 0)
            EnabledHint("Using the password you entered. Clear the box to use the saved password.");
        else
            EnabledHint("Enter the password for this connection.");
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
            Forget.IsEnabled = profile != null;
            Remember.IsChecked = canReuse = profile != null && profile.Legacy == null;
            Automatic.IsChecked = profile?.Reconnect == true;
            host.Text = profile?.Host ?? "";
            user.Text = profile?.User ?? "";
            port.Text = profile?.Port.ToString() ?? defaultPort;
            if (https != null) https.Text = profile?.HttpsPort.ToString() ?? "443";
            if (gen1Port != null) gen1Port.Text = profile?.Gen1Port.ToString() ?? "80";
            if (gen1Key != null) gen1Key.Text = profile?.Gen1Key ?? "";
            if (fingerprint != null) fingerprint.Text = profile?.Fingerprint ?? "";
            password.Clear();
            code?.Clear();
            invalidate?.Invoke();
        }
        finally { filling = false; }
        Describe();
    }

    private void NewClick(object sender, RoutedEventArgs e) => Fill(null);

    // An explicit first-use confirmation binds the existing endpoint to a key.
    // Replacing a key still invalidates the password via EndpointChanged.
    internal void ConfirmFirstKey(string hash)
    {
        if (gen1Key == null || gen1Key.Text.Length != 0 || hash.Length != 64 || !hash.All(Uri.IsHexDigit))
            throw new InvalidOperationException();
        filling = true;
        try
        {
            gen1Key.Text = hash;
            if (Remember.IsChecked != true || store == null ||
                ReusableProfile() is not { Gen1Key.Length: 0 } saved) return;
            // Only persist the explicitly verified key. A typed password or
            // other edits have not been verified by the Miniserver yet.
            var pinned = saved with { Gen1Key = hash };
            store.Save(pinned, store.PasswordFor(saved));
            SelectSaved(pinned);
            EnabledHint("Verified Gen 1 key saved with this Windows profile.");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidDataException)
        {
            EnabledHint("Windows could not save the key. It will be used for this session only.", true);
        }
        finally { filling = false; }
    }

    private void SelectSaved(ConnectionProfile profile)
    {
        var others = Saved.Items.Cast<ConnectionProfile>().Where(p => p.Id != profile.Id).ToArray();
        Saved.ItemsSource = others.Prepend(profile).ToArray();
        Saved.SelectedItem = profile;
    }

    private ConnectionProfile? Preferred(string? serial) =>
        Saved.Items.Cast<ConnectionProfile>()
            .Where(p => serial == null || p.Serial.Equals(serial, StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p.Legacy != null)
            .FirstOrDefault();

    internal bool SelectProject(string serial)
    {
        var match = Preferred(serial);
        Fill(match);
        return match?.Reconnect == true;
    }

    private void RememberClick(object sender, RoutedEventArgs e)
    {
        if (Remember.IsChecked != true) Automatic.IsChecked = false;
        Describe();
    }

    private string Label => string.IsNullOrWhiteSpace(ProfileName.Text) ? host.Text.Trim() : ProfileName.Text.Trim();

    private ConnectionProfile? ReusableProfile()
    {
        if (!canReuse || Current is not { } saved || host.Text.Trim() != saved.Host ||
            port.Text != saved.Port.ToString() || user.Text != saved.User ||
            (https != null && https.Text != saved.HttpsPort.ToString()) ||
            (gen1Port != null && gen1Port.Text != saved.Gen1Port.ToString()) ||
            (saved.Gen1Key.Length > 0 && gen1Key?.Text != saved.Gen1Key) ||
            (fingerprint?.Text.Trim() ?? "") != saved.Fingerprint)
            return null;
        return saved;
    }

    internal string GetPassword()
    {
        if (Remember.IsChecked == true && Saved.Items.Cast<ConnectionProfile>().Any(p =>
                p.Legacy == null && p.Id != Current?.Id && p.Name.Equals(Label, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("This profile name is in use. Select it or choose another name.");
        if (password.Password is { Length: > 0 } typed) return typed;
        var saved = ReusableProfile() ?? throw new InvalidDataException("Enter a password.");
        try { return store!.PasswordFor(saved); }
        catch (Exception ex) when (ex is Win32Exception or InvalidDataException)
        {
            canReuse = false;
            SavedPasswordChanged?.Invoke(false);
            const string message = "Windows could not restore this password. Enter it again and choose Save password.";
            EnabledHint(message, true);
            throw new InvalidDataException(message, ex);
        }
    }

    internal void SaveNow(string? serial, int number)
    {
        serial = string.IsNullOrWhiteSpace(serial) ? Current?.Serial : serial;
        if (string.IsNullOrWhiteSpace(serial))
            throw new InvalidDataException("Load a project or read a server copy to associate this password with a Miniserver.");
        if (Uri.CheckHostName(host.Text.Trim()) is not (UriHostNameType.Dns or UriHostNameType.IPv4) ||
            string.IsNullOrWhiteSpace(user.Text) || user.Text.Any(char.IsControl))
            throw new InvalidDataException("Enter the Miniserver host name or IPv4 address and user.");
        Remember.IsChecked = true;
        SaveProfile(serial, number, GetPassword(), manual: true);
    }

    internal void Connected(string serial, int number, string secret) =>
        SaveProfile(serial, number, secret, manual: false);

    private void SaveProfile(string serial, int number, string secret, bool manual)
    {
        if (Remember.IsChecked != true || store == null) return;
        var profile = new ConnectionProfile(Current is { Legacy: null } current ? current.Id : Guid.NewGuid(),
            Label, host.Text.Trim(), number, user.Text, fingerprint?.Text.Trim() ?? "", serial,
            !manual && Automatic.IsChecked == true, https == null ? 443 : int.Parse(https.Text),
            Gen1Port: gen1Port == null ? 80 : int.Parse(gen1Port.Text), Gen1Key: gen1Key?.Text ?? "");
        try
        {
            store.Save(profile, secret);
            // Do not repopulate the endpoint controls here. Doing so would
            // invalidate the FTP snapshot we just finished downloading.
            filling = true;
            SelectSaved(profile);
            ProfileName.Text = profile.Name;
            Forget.IsEnabled = canReuse = true;
            // From now on both transfers and Live use the stored credential.
            // Clearing the typed copy must not discard an active FTP snapshot.
            password.Clear();
            SavedPasswordChanged?.Invoke(ReusableProfile() != null);
            EnabledHint(manual && Automatic.IsChecked == true
                ? "Password saved. Connect on open will take effect after project verification."
                : "Password saved in Windows Credential Manager. Studio will use it automatically.");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidDataException)
        {
            EnabledHint("Windows could not save this profile. Check Credential Manager.", true);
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
            if (profile.Legacy != null && store is SharedProfiles shared) shared.ForgetLegacy(profile);
            else store!.Forget(profile.Id);
            Fill(null);
            Saved.ItemsSource = Saved.Items.Cast<ConnectionProfile>().Where(p => p.Id != profile.Id).ToArray();
            EnabledHint("Saved connection removed.");
        }
        catch (Win32Exception) { EnabledHint("Windows could not remove this profile.", true); }
    }
}
