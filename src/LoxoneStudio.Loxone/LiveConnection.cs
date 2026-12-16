using System.Buffers.Binary;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LoxoneStudio.Loxone;

// Loxone "Communicating with the Miniserver" 17.3. The only outgoing
// commands are sign-in, structure, state subscription and keepalive.
internal static class LiveConnection
{
    private const int Limit = 16 * 1024 * 1024;
    private static readonly string ClientId = Guid.NewGuid().ToString("D").Remove(23, 1);

    internal static async Task Run(string host, int port, string fingerprint, string user, string password,
        string code, string serial, Action<LiveState[]> catalog, Action<Dictionary<Guid, LiveValue>> update,
        CancellationToken token)
    {
        if (Uri.CheckHostName(host) is not (UriHostNameType.Dns or UriHostNameType.IPv4) || port is < 1 or > 65535)
            throw new InvalidDataException("Enter a host name or IPv4 address and a valid HTTPS port.");
        if (string.IsNullOrWhiteSpace(user) || user.Any(char.IsControl) || password.Length == 0)
            throw new InvalidDataException("Enter a user and password.");
        if (code.Any(c => !char.IsAsciiDigit(c)))
            throw new InvalidDataException("The email code must contain only digits.");

        using var socket = new ClientWebSocket();
        socket.Options.AddSubProtocol("remotecontrol");
        if (fingerprint.Length > 0)
        {
            string pin = fingerprint.Replace(":", "").Replace(" ", "");
            if (pin.Length != 64 || !pin.All(Uri.IsHexDigit))
                throw new InvalidDataException("A certificate SHA-256 fingerprint has 64 hexadecimal digits.");
            socket.Options.RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                certificate != null && pin.Equals(certificate.GetCertHashString(HashAlgorithmName.SHA256),
                    StringComparison.OrdinalIgnoreCase);
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        await socket.ConnectAsync(new UriBuilder("wss", host, port, "ws/rfc6455").Uri, timeout.Token);
        await Monitor(socket, user, password, code, serial, catalog, update, token);
    }

    internal static async Task Monitor(WebSocket socket, string user, string password, string code, string serial,
        Action<LiveState[]> catalog, Action<Dictionary<Guid, LiveValue>> update, CancellationToken token)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        lifetime.CancelAfter(TimeSpan.FromSeconds(45));
        var ct = lifetime.Token;
        Task Send(string command) => socket.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(command)),
            WebSocketMessageType.Text, true, ct);

        async Task<byte[]> Request(string command)
        {
            await Send(command);
            var (kind, data) = await Receive(socket, ct);
            if (kind != 0) throw new InvalidDataException("Unexpected Miniserver reply.");
            return data;
        }

        string name = Uri.EscapeDataString(user);
        var challenge = Reply(await Request("jdev/sys/getkey2/" + name));
        string proof = Proof(challenge, user, password, code, out string otp);
        var auth = Reply(await Request($"jdev/sys/getjwt/{proof}/{name}/2/{ClientId}/LoxoneStudio{otp}"));
        if (!auth.TryGetProperty("token", out var jwt) || string.IsNullOrEmpty(jwt.GetString()))
            throw new InvalidDataException("The Miniserver did not grant a web session.");
        // Acquiring a web token authenticates this socket. No token is persisted.
        var structure = await Request("data/LoxAPP3.json");
        var states = LiveStates.Catalog(structure, serial);
        var allowed = states.Select(s => s.Id).ToHashSet();
        await Send("jdev/sps/enablebinstatusupdate");
        catalog(states);

        async Task Heartbeat()
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
            try
            {
                while (await timer.WaitForNextTickAsync(ct)) await Send("keepalive");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch { lifetime.Cancel(); throw; }
        }

        lifetime.CancelAfter(TimeSpan.FromSeconds(30));
        var heartbeat = Heartbeat();
        try
        {
            while (true)
            {
                var (kind, data) = await Receive(socket, ct);
                lifetime.CancelAfter(TimeSpan.FromSeconds(30));
                if (kind == 0) Reply(data);
                if (kind is not (2 or 3)) continue;
                var readings = LiveStates.Decode(kind, data);
                foreach (var id in readings.Keys)
                    if (!allowed.Contains(id)) readings.Remove(id);
                if (readings.Count > 0) update(readings);
            }
        }
        finally
        {
            lifetime.Cancel();
            await heartbeat;
        }
    }

    private static JsonElement Reply(byte[] data)
    {
        using var json = JsonDocument.Parse(data);
        var ll = json.RootElement.GetProperty("LL");
        var status = ll.TryGetProperty("Code", out var field) ? field : ll.GetProperty("code");
        if (!int.TryParse(status.ToString(), out int code) || code != 200)
            throw new InvalidDataException(code switch
            {
                460 => "Check your email. Enter the code and reconnect with your password.",
                463 or 464 or 465 or 466 => "The email code was refused. Check the code or its expiry.",
                401 or 403 => "Login refused. Check your password and web access in Config.",
                _ => $"The Miniserver refused the request (code {code})."
            });
        return ll.TryGetProperty("value", out var value) ? value.Clone() : default;
    }

    private static string Proof(JsonElement challenge, string user, string password, string code, out string otp)
    {
        byte[] key = Convert.FromHexString(challenge.GetProperty("key").GetString()!);
        string salt = challenge.GetProperty("salt").GetString()!;
        bool sha256 = challenge.GetProperty("hashAlg").GetString() switch
        {
            "SHA256" => true,
            "SHA1" => false,
            _ => throw new InvalidDataException("Unsupported Miniserver sign-in algorithm.")
        };
        var bytes = Encoding.UTF8.GetBytes(password + ":" + salt);
        var hash = sha256 ? SHA256.HashData(bytes) : SHA1.HashData(bytes);
        var message = Encoding.UTF8.GetBytes(user + ":" + Convert.ToHexString(hash));
        otp = code.Length == 0 ? "" : "?otp=" + Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.ASCII.GetBytes(code)));
        return Convert.ToHexStringLower(sha256 ? HMACSHA256.HashData(key, message) : HMACSHA1.HashData(key, message));
    }

    private static async Task<(int Kind, byte[] Data)> Receive(WebSocket socket, CancellationToken token)
    {
        async Task<byte[]> Message(int length, WebSocketMessageType expected)
        {
            var bytes = new byte[length];
            int offset = 0;
            while (true)
            {
                var part = await socket.ReceiveAsync(bytes.AsMemory(offset), token);
                if (part.MessageType == WebSocketMessageType.Close)
                    throw new IOException("Live connection closed.");
                if (part.MessageType != expected)
                    throw new InvalidDataException("Unexpected live message type.");
                offset += part.Count;
                if (part.EndOfMessage && offset == length) return bytes;
                if (part.EndOfMessage || offset == length)
                    throw new InvalidDataException("Unexpected live message length.");
            }
        }

        while (true)
        {
            var header = await Message(8, WebSocketMessageType.Binary);
            if (header[0] != 3) throw new InvalidDataException("Invalid Miniserver header.");
            if ((header[2] & 1) != 0) continue; // An estimate precedes the exact header.
            int kind = header[1];
            if (kind == 5) throw new InvalidDataException("Miniserver is out of service.");
            if (kind == 6) return (kind, []);
            int length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
            if (length is < 0 or > Limit) throw new InvalidDataException("Invalid live message size.");
            var data = length == 0 ? [] : await Message(length,
                kind == 0 ? WebSocketMessageType.Text : WebSocketMessageType.Binary);
            return (kind, data);
        }
    }
}
