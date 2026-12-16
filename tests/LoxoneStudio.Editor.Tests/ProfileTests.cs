using System.ComponentModel;
using System.IO;
using System.Runtime.ExceptionServices;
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
        var store = new WindowsProfiles(ConnectionKind.Live, scope);
        var saved = new ConnectionProfile(Guid.NewGuid(), "Office", "office.test", 443, "tester",
            new string('A', 64), "123456789ABC", true);
        try
        {
            store.Save(saved, "Fictional-žluťoučký");
            var reopened = new WindowsProfiles(ConnectionKind.Live, scope);
            Assert.Equal(saved, Assert.Single(reopened.List()));
            Assert.Empty(new WindowsProfiles(ConnectionKind.Ftp, scope).List());
            Assert.Equal("Fictional-žluťoučký", reopened.PasswordFor(saved));
            Assert.Throws<InvalidDataException>(() => reopened.PasswordFor(saved with { Host = "changed.test" }));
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
        public string PasswordFor(ConnectionProfile selected) => Entries[selected.Id].Password;
        public void Save(ConnectionProfile profile, string password)
        {
            if (Unavailable) throw new Win32Exception(5);
            Entries[profile.Id] = (profile, password);
        }
        public void Forget(Guid id) => Entries.Remove(id);
    }

    [Fact]
    public void DialogRestoresOnlyMatchingProfileAndProtectsPassword()
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { CheckProfiles(); }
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
