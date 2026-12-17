using System.Net;
using System.Text;
using FluentFTP;
using FluentFTP.Exceptions;

namespace LoxoneStudio.Loxone;

internal interface IProgramStore
{
    Task<string[]> List(string directory, CancellationToken token);
    Task<byte[]> Read(string path, CancellationToken token);
    Task Write(string path, byte[] bytes, CancellationToken token);
    Task Rename(string from, string to, CancellationToken token);
    Task Delete(string path, CancellationToken token);
}

// One connection per operation. Resolve the host once so a later DNS change
// cannot silently redirect the upload or a passive data connection.
internal sealed class MiniserverFtp : AsyncFtpClient, IProgramStore
{
    private MiniserverFtp(IPAddress address, int port, string user, string password)
        : base(address.ToString(), user, password, port, new FtpConfig
        {
            DataConnectionType = FtpDataConnectionType.PASVEX,
            ConnectTimeout = 8000, DataConnectionConnectTimeout = 8000,
            ReadTimeout = 20000, DataConnectionReadTimeout = 20000
        }) { }

    internal static async Task<IPAddress> Resolve(string host, int port, string user, string password,
        CancellationToken token)
    {
        if (Uri.CheckHostName(host) is not (UriHostNameType.Dns or UriHostNameType.IPv4) ||
            port is < 1 or > 65535)
            throw new InvalidDataException("Enter a host name or IPv4 address and an FTP port from 1 to 65535.");
        if (string.IsNullOrWhiteSpace(user) || password.Length == 0 || user.Any(char.IsControl) ||
            password.Any(char.IsControl))
            throw new InvalidDataException("Enter a user and password without control characters.");
        var addresses = await Dns.GetHostAddressesAsync(host, System.Net.Sockets.AddressFamily.InterNetwork, token);
        return addresses.FirstOrDefault() ?? throw new InvalidDataException("No IPv4 address found for this host.");
    }

    internal static async Task<MiniserverFtp> Open(IPAddress address, int port, string user, string password,
        CancellationToken token)
    {
        var ftp = new MiniserverFtp(address, port, user, password);
        try
        {
            await ftp.Connect(token);
            if (!(await ftp.Execute("TYPE I", token)).Success)
                throw new IOException("The Miniserver refused binary transfers.");
            return ftp;
        }
        catch
        {
            await ftp.DisposeAsync();
            throw;
        }
    }

    // GetNameListing treats several I/O and permission errors as an empty
    // directory. A failed check must never mean "no pending changes".
    private async Task<byte[]> Receive(string command, int limit, CancellationToken token)
    {
        await using var stream = await OpenDataStreamAsync(command, 0, token);
        using var buffer = new MemoryStream();
        var chunk = new byte[65536];
        int n;
        while ((n = await stream.ReadAsync(chunk, token)) > 0)
        {
            if (buffer.Length + n > limit) throw new InvalidDataException("Miniserver response exceeds the size limit.");
            buffer.Write(chunk, 0, n);
        }
        await stream.CloseAsync(token);
        return buffer.ToArray();
    }

    private async Task<string[]> Listing(string verb, string directory, CancellationToken token)
    {
        var bytes = await Receive(verb + " " + directory, 1024 * 1024, token);
        return Encoding.GetString(bytes).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(line =>
            {
                var entry = line.Trim().TrimEnd('/', '\\');
                // Program names and the "custom" directory have no spaces.
                // Keep arbitrary app edit names intact in /sys/custom.
                int separator = directory == "/sys/custom" ? entry.LastIndexOfAny(['/', '\\'])
                    : entry.LastIndexOfAny(['/', '\\', ' ', '\t']);
                return entry[(separator + 1)..];
            }).ToArray();
    }

    async Task<string[]> IProgramStore.List(string directory, CancellationToken token)
    {
        try
        {
            if (directory != "/prog") return await Listing("NLST", directory, token);

            string[] names;
            try { names = await Listing("NLST", directory, token); }
            catch (FtpCommandException e) when (e.CompletionCode is "500" or "501" or "502" or "504")
            {
                return await Listing("LIST", directory, token);
            }
            if (names.Any(name => MiniserverProgram.ProgramName.IsMatch(name))) return names;

            // Some Miniservers only enumerate the contents with LIST. Keep
            // pending uploads visible even if only one listing reports them.
            var details = await Listing("LIST", directory, token);
            return details.Concat(names.Except(details, StringComparer.OrdinalIgnoreCase)).ToArray();
        }
        catch (FtpCommandException e) when (directory == "/prog" && e.CompletionCode == "550")
        {
            throw new InvalidDataException("FTP could not list /prog. Check the directory and your account's FTP permissions.", e);
        }
        catch (FtpCommandException e) when (directory == "/sys/custom" && e.CompletionCode == "550")
        {
            // Some servers have no custom directory until the first app edit.
            var entries = await ((IProgramStore)this).List("/sys", token);
            if (entries.Length == 0 || entries.Contains("custom", StringComparer.OrdinalIgnoreCase)) throw;
            return [];
        }
    }

    Task<byte[]> IProgramStore.Read(string path, CancellationToken token) =>
        Receive("RETR " + path, ProgramArchive.MaxArchive, token);

    async Task IProgramStore.Write(string path, byte[] bytes, CancellationToken token)
    {
        await using var stream = await OpenDataStreamAsync("STOR " + path, 0, token);
        await stream.WriteAsync(bytes, token);
        await stream.CloseAsync(token);
    }

    Task IProgramStore.Delete(string path, CancellationToken token) => DeleteFile(path, token);
}
