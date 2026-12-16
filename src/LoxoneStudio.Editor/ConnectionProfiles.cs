using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LoxoneStudio.Editor;

internal enum ConnectionKind { Ftp, Live }

internal sealed record ConnectionProfile(Guid Id, string Name, string Host, int Port, string User,
    string Fingerprint, string Serial, bool Reconnect);

internal interface IConnectionProfiles
{
    // Most recently used first. No password is returned by List.
    ConnectionProfile[] List();
    string PasswordFor(ConnectionProfile selected);
    void Save(ConnectionProfile profile, string password);
    void Forget(Guid id);
}

// Each profile is one generic, local-machine credential for the current Windows user.
// The versioned blob contains UTF-8 metadata, a NUL delimiter, then UTF-8 password
// bytes. There is no separate settings file to redirect a stored password.
internal sealed class WindowsProfiles(ConnectionKind kind, Guid? isolatedScope = null) : IConnectionProfiles
{
    private readonly string prefix = isolatedScope.HasValue
        ? $"LoxoneStudio/Test/{isolatedScope:N}/{kind}/" : $"LoxoneStudio/v1/{kind}/";
    private const int Generic = 1, LocalMachine = 2, NotFound = 1168, MaxBlob = 2560;

    private string Target(Guid id) => prefix + id.ToString("N");

    public ConnectionProfile[] List()
    {
        if (!CredEnumerateW(prefix + "*", 0, out int count, out var buffer))
        {
            int error = Marshal.GetLastPInvokeError();
            if (error == NotFound) return [];
            throw new Win32Exception(error);
        }

        try
        {
            var profiles = new List<(long Timestamp, ConnectionProfile Item)>();
            for (int i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<Credential>(Marshal.ReadIntPtr(buffer, i * IntPtr.Size));
                if (item.Type != Generic) continue;
                try
                {
                    var profile = Decode(item, null, out _);
                    profiles.Add((item.LastWritten, profile));
                }
                catch (Exception ex) when (ex is InvalidDataException or JsonException)
                {
                    // A corrupt or manually replaced entry must never be auto-connected.
                }
            }
            return profiles.OrderByDescending(p => p.Timestamp).Select(p => p.Item).ToArray();
        }
        finally { CredFree(buffer); }
    }

    public string PasswordFor(ConnectionProfile selected)
    {
        if (!CredReadW(Target(selected.Id), Generic, 0, out var buffer))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        try
        {
            Decode(Marshal.PtrToStructure<Credential>(buffer), selected, out string password);
            return password;
        }
        catch (JsonException)
        {
            throw new InvalidDataException("This Windows credential changed. Enter a password to replace it.");
        }
        finally { CredFree(buffer); }
    }

    private ConnectionProfile Decode(Credential item, ConnectionProfile? expected, out string password)
    {
        password = "";
        if (item.BlobSize is <= 0 or > MaxBlob || item.Blob == IntPtr.Zero)
            throw new InvalidDataException("Invalid Windows credential.");
        var bytes = new byte[item.BlobSize];
        try
        {
            Marshal.Copy(item.Blob, bytes, 0, bytes.Length);
            int separator = Array.IndexOf(bytes, (byte)0);
            if (separator <= 0 || separator == bytes.Length - 1)
                throw new InvalidDataException("Invalid connection profile.");
            var profile = JsonSerializer.Deserialize<ConnectionProfile>(bytes.AsSpan(0, separator));
            if (profile == null || profile.Id == Guid.Empty || Target(profile.Id) != item.Target ||
                string.IsNullOrWhiteSpace(profile.Name) || string.IsNullOrWhiteSpace(profile.Host) ||
                string.IsNullOrWhiteSpace(profile.User) || string.IsNullOrWhiteSpace(profile.Serial) ||
                profile.Fingerprint == null || profile.Port is < 1 or > 65535)
                throw new InvalidDataException("Invalid connection profile.");
            if (expected != null)
            {
                if (expected != profile) throw new InvalidDataException("Saved profile changed. Reopen this dialog.");
                password = Encoding.UTF8.GetString(bytes.AsSpan(separator + 1));
            }
            return profile;
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public void Save(ConnectionProfile profile, string password)
    {
        var metadata = JsonSerializer.SerializeToUtf8Bytes(profile);
        int size = metadata.Length + 1 + Encoding.UTF8.GetByteCount(password);
        if (size > MaxBlob || password.Length == 0)
            throw new InvalidDataException("This connection cannot fit in a Windows credential.");
        var bytes = GC.AllocateArray<byte>(size, pinned: true);
        try
        {
            metadata.CopyTo(bytes, 0);
            Encoding.UTF8.GetBytes(password, bytes.AsSpan(metadata.Length + 1));
            var credential = new Credential
            {
                Type = Generic, Target = Target(profile.Id), UserName = profile.User,
                Comment = profile.Name, Persist = LocalMachine, BlobSize = size,
                Blob = Marshal.UnsafeAddrOfPinnedArrayElement(bytes, 0)
            };
            if (!CredWriteW(ref credential, 0)) throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public void Forget(Guid id)
    {
        if (CredDeleteW(Target(id), Generic, 0)) return;
        int error = Marshal.GetLastPInvokeError();
        if (error != NotFound) throw new Win32Exception(error);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        internal int Flags, Type;
        internal string? Target, Comment;
        internal long LastWritten;
        internal int BlobSize;
        internal IntPtr Blob;
        internal int Persist, AttributeCount;
        internal IntPtr Attributes, TargetAlias;
        internal string? UserName;
    }

    private const string Library = "advapi32.dll";
    [DllImport(Library, CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CredEnumerateW(string filter, int flags, out int count, out IntPtr entries);
    [DllImport(Library, CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CredReadW(string target, int type, int flags, out IntPtr entry);
    [DllImport(Library, CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CredWriteW(ref Credential entry, int flags);
    [DllImport(Library, CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CredDeleteW(string target, int type, int flags);
    [DllImport(Library)]
    private static extern void CredFree(IntPtr buffer);
}
