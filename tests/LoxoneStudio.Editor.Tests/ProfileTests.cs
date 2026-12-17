using System.ComponentModel;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using Xunit;

namespace LoxoneStudio.Editor.Tests;

public class ProfileTests
{
    // This opt-in integration test writes one fictional local Windows credential.
    // Its random namespace cannot match any of the user's saved profiles.
    [Fact]
    public void WindowsCredentialRoundTrip()
    {
        if (Environment.GetEnvironmentVariable("LOXONESTUDIO_CREDENTIAL_TEST") != "1") return;
        var scope = Guid.NewGuid();
        var store = new WindowsProfiles(ConnectionKind.Miniserver, scope);
        var saved = new ConnectionProfile(Guid.NewGuid(), "Office", "office.test", 2121, "tester",
            new string('A', 64), "504F94112233", true, 8443, Gen1Port: 8080, Gen1Key: new string('F', 64));
        try
        {
            store.Save(saved, "Fictional-žluťoučký");
            var reopened = new WindowsProfiles(ConnectionKind.Miniserver, scope);
            Assert.Equal(saved, Assert.Single(reopened.List()));
            Assert.Empty(new WindowsProfiles(ConnectionKind.Ftp, scope).List());
            Assert.Equal("Fictional-žluťoučký", reopened.PasswordFor(saved));
            Assert.Throws<InvalidDataException>(() => reopened.PasswordFor(saved with { Host = "changed.test" }));
            Assert.Throws<InvalidDataException>(() => reopened.PasswordFor(saved with { HttpsPort = 443 }));
            Assert.Throws<InvalidDataException>(() => reopened.PasswordFor(saved with { Gen1Key = "" }));
            store.Save(saved, "changed");
            Assert.Equal("changed", reopened.PasswordFor(saved));
            Assert.Single(store.List());
        }
        finally { store.Forget(saved.Id); }
        Assert.Empty(store.List());
    }

    private sealed class MemoryStore : IConnectionProfiles
    {
        internal readonly Dictionary<Guid, (ConnectionProfile Profile, string Password)> Entries = [];
        internal bool Unavailable;
        public ConnectionProfile[] List() => Unavailable ? throw new Win32Exception(5) :
            Entries.Values.Select(v => v.Profile).ToArray();
        public string PasswordFor(ConnectionProfile selected) => Unavailable ? throw new Win32Exception(5) : Entries[selected.Id].Password;
        public void Save(ConnectionProfile profile, string password)
        {
            if (Unavailable) throw new Win32Exception(5);
            Entries[profile.Id] = (profile, password);
        }
        public void Forget(Guid id) => Entries.Remove(id);
    }

    [Fact]
    public void DialogRestoresOnlyMatchingProfileAndProtectsPassword() => OnSta(CheckProfiles);

    private static void OnSta(Action check)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { check(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
    }

    private static void CheckProfiles()
    {
        var store = new MemoryStore();
        const string gen1 = "504F94112233";
        var old = new ConnectionProfile(Guid.NewGuid(), "Home", "home.test", 21, "reader", "", gen1,
            false, Legacy: ConnectionKind.Ftp);
        store.Entries.Add(old.Id, (old, "old-secret"));
        var dialog = new MiniserverDialog();
        dialog.Profiles.Attach(store, gen1, dialog.Host, dialog.Port, dialog.User, dialog.Password,
            dialog.Fingerprint, dialog.Code, dialog.ResetConnection, dialog.Https, dialog.Gen1Port, dialog.Gen1Key);
        Assert.False(dialog.Profiles.Remember.IsChecked);
        dialog.Profiles.SavePassword.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
        Assert.Contains("Enter a password", dialog.Status.Text);
        Assert.Single(store.List());
        dialog.Password.Password = "new-secret";
        dialog.Profiles.Automatic.IsChecked = true;
        dialog.Profiles.SavePassword.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
        Assert.True(dialog.Profiles.Remember.IsChecked);
        Assert.Contains("Password saved", dialog.Profiles.Hint.Text);
        var shared = Assert.Single(store.List(), p => p.Legacy == null);
        Assert.False(shared.Reconnect);
        Assert.Equal("old-secret", store.PasswordFor(old));
        Assert.Equal("new-secret", store.PasswordFor(shared));
        Assert.Empty(shared.Gen1Key);
        Assert.Empty(dialog.Password.Password);
        Assert.Equal(Visibility.Visible, dialog.SavedPassword.Visibility);
        Assert.Equal("new-secret", dialog.Profiles.GetPassword());
        dialog.Profiles.Connected(gen1, 21, dialog.Profiles.GetPassword());
        Assert.True(Assert.Single(store.List(), p => p.Legacy == null).Reconnect);
        // The user saved via FTP and approved the key, then Live failed before subscription.
        dialog.Password.Password = "unverified edit";
        dialog.Profiles.ConfirmFirstKey(new string('F', 64));
        Assert.Equal("unverified edit", dialog.Profiles.GetPassword());
        Assert.Equal(new string('F', 64), Assert.Single(store.List(), p => p.Legacy == null).Gen1Key);
        dialog.Shutdown();
        // The legacy entry comes first in this store. Prefer the matching shared entry.
        var restored = new MiniserverDialog();
        Assert.True(restored.Profiles.Attach(store, gen1, restored.Host, restored.Port, restored.User, restored.Password,
            restored.Fingerprint, restored.Code, restored.ResetConnection, restored.Https, restored.Gen1Port, restored.Gen1Key));
        Assert.Equal(Visibility.Visible, restored.SavedPassword.Visibility);
        Assert.Equal(new string('F', 64), restored.Gen1Key.Text);
        Assert.Empty(restored.Password.Password);
        Assert.Equal("new-secret", restored.Profiles.GetPassword());
        restored.Password.Password = "temporary";
        Assert.Equal(Visibility.Collapsed, restored.SavedPassword.Visibility);
        Assert.Equal("temporary", restored.Profiles.GetPassword());
        restored.DismissPanel();
        Assert.Equal(Visibility.Visible, restored.SavedPassword.Visibility);
        Assert.Equal("new-secret", restored.Profiles.GetPassword());
        store.Unavailable = true;
        Assert.Contains("could not restore", Assert.Throws<InvalidDataException>(() => restored.Profiles.GetPassword()).Message);
        Assert.Equal(Visibility.Collapsed, restored.SavedPassword.Visibility);
        store.Unavailable = false;
        store.Entries.Clear();
        var first = new MiniserverDialog();
        first.Profiles.Attach(store, null, first.Host, first.Port, first.User, first.Password,
            first.Fingerprint, first.Code, first.ResetConnection, first.Https, first.Gen1Port, first.Gen1Key);
        first.Host.Text = "studio.test";
        first.User.Text = "reader";
        first.Https.Text = "8443";
        first.Gen1Port.Text = "8080";
        first.Port.Text = "2121";
        first.Password.Password = "shared";
        first.Profiles.Remember.IsChecked = true;
        first.Profiles.ConfirmFirstKey(new string('F', 64));
        first.Profiles.Connected("504F94112233", 2121, first.Profiles.GetPassword());
        var reopened = new MiniserverDialog();
        reopened.Profiles.Attach(store, null, reopened.Host, reopened.Port, reopened.User, reopened.Password,
            reopened.Fingerprint, reopened.Code, reopened.ResetConnection, reopened.Https, reopened.Gen1Port, reopened.Gen1Key);
        Assert.Equal("2121", reopened.Port.Text);
        Assert.Equal("8443", reopened.Https.Text);
        Assert.Equal("8080", reopened.Gen1Port.Text);
        Assert.Equal(new string('F', 64), reopened.Gen1Key.Text);
        Assert.Equal("shared", reopened.Profiles.GetPassword());
        reopened.Gen1Port.Text = "80";
        Assert.Equal(Visibility.Collapsed, reopened.SavedPassword.Visibility);
        Assert.Empty(reopened.Gen1Key.Text);
        Assert.Throws<InvalidDataException>(() => reopened.Profiles.GetPassword());
        reopened.Profiles.SelectProject("504F94112233");
        Assert.Equal("shared", reopened.Profiles.GetPassword());
        reopened.Https.Text = "443";
        Assert.Throws<InvalidDataException>(() => reopened.Profiles.GetPassword());
        store.Entries.Clear();
        var bar = new ProfileBar();
        var host = new TextBox { Text = "office.test" };
        var port = new TextBox { Text = "8443" };
        var user = new TextBox { Text = "viewer" };
        var pin = new TextBox { Text = new string('A', 64) };
        var code = new TextBox { Text = "123456" };
        var password = new PasswordBox { Password = "private" };
        const string office = "123456789ABC";
        const string home = "23456789ABCD";
        bool Open(string serial)
        {
            bar = new ProfileBar();
            host = new TextBox();
            port = new TextBox();
            user = new TextBox();
            pin = new TextBox();
            code = new TextBox { Text = "123456" };
            password = new PasswordBox();
            return bar.Attach(store, serial, host, port, user, password, pin, code);
        }
        Assert.False(bar.Attach(store, office, host, port, user, password, pin, code));
        bar.Connected(office, 8443, bar.GetPassword());
        Assert.Empty(store.Entries);
        bar.ProfileName.Text = "Office";
        bar.Remember.IsChecked = bar.Automatic.IsChecked = true;
        Assert.Empty(store.Entries);
        bar.Connected(office, 8443, bar.GetPassword());
        var profile = Assert.Single(store.List());
        Assert.Equal("Office", profile.Name);
        Assert.Equal(pin.Text, profile.Fingerprint);
        Assert.False(Open(home));
        Assert.Empty(host.Text);
        Assert.Throws<InvalidDataException>(() => bar.GetPassword());
        host.Text = "home.test";
        user.Text = "tester";
        port.Text = "443";
        bar.Remember.IsChecked = true;
        bar.Connected(home, 443, "other");
        Assert.Equal(2, store.Entries.Count);
        Assert.False(Open(home));
        Assert.Equal("other", bar.GetPassword());
        Assert.True(Open(office));
        Assert.Equal("office.test", host.Text);
        Assert.Equal("viewer", user.Text);
        Assert.Equal("8443", port.Text);
        Assert.Equal(new string('A', 64), pin.Text);
        Assert.Empty(password.Password);
        Assert.Empty(code.Text);
        Assert.Equal("private", bar.GetPassword());
        password.Password = "replacement";
        bar.Connected(office, 8443, bar.GetPassword());
        Assert.Equal("replacement", store.PasswordFor(profile));
        Assert.Equal(2, store.Entries.Count);
        foreach (var field in new[] { "host", "port", "user", "pin" })
        {
            Assert.True(Open(office));
            password.Password = "typed";
            code.Text = "234567";
            var input = field switch { "host" => host, "port" => port, "user" => user, _ => pin };
            input.Text += "1";
            Assert.Empty(password.Password);
            Assert.Empty(code.Text);
            Assert.Throws<InvalidDataException>(() => bar.GetPassword());
        }
        bar.Saved.SelectedIndex = 1;
        Assert.Equal("other", bar.GetPassword());
        bar.ForgetSelected();
        Assert.Empty(host.Text);
        Assert.Equal(office, Assert.Single(store.List()).Serial);
        Assert.True(Open(office));
        store.Unavailable = true;
        bar.Connected(office, 8443, "new");
        Assert.Contains("could not save", bar.Hint.Text);
        Assert.False(Open(office));
        Assert.False(bar.Remember.IsEnabled);
        password.Password = "manual";
        Assert.Equal("manual", bar.GetPassword());
    }
}
