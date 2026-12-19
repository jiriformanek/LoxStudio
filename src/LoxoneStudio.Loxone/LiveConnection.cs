using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LoxoneStudio.Loxone;

internal sealed class LiveCertificateException(string message, string fingerprint) : IOException(message)
{
    internal string Fingerprint { get; } = fingerprint;
}

internal sealed class RestartUnconfirmedException(Exception cause) : IOException(
    "The Miniserver did not confirm the restart. Wait for it to return before trying again.", cause);

// Loxone "Communicating with the Miniserver" 17.3. Live is read-only.
// A restart uses a separate, authenticated connection and verifies the serial.
internal static class LiveConnection
{
    private const int Limit = 16 * 1024 * 1024;
    private const int WebPermission = 0x00000002;
    private const int SystemWebServicePermission = 0x00000100;
    private static readonly string ClientId = Guid.NewGuid().ToString("D").Remove(23, 1);

    // Loxone's CloudDNS certificate names the IP and serial. Use that name
    // for TLS and the HTTP Host field while connecting to the entered IP.
    // https://github.com/Loxone/lxcommunicator#establish-a-tls-connection-https-and-wss
    internal static string TlsName(string host, string serial)
    {
        if (Uri.CheckHostName(host) != UriHostNameType.IPv4) return host;
        if (serial.Length != 12 || !serial.All(Uri.IsHexDigit) || serial == "000000000000")
            throw new InvalidDataException("A valid project serial is required to identify the Miniserver.");
        return $"{IPAddress.Parse(host).ToString().Replace('.', '-')}.{serial.ToLowerInvariant()}.dyndns.loxonecloud.com";
    }

    internal static async Task Run(string host, int port, string fingerprint, string user, string password,
        string code, string serial, Action<LiveState[]> catalog, Action<Dictionary<Guid, LiveValue>> update,
        CancellationToken token, Action? projectVerified = null, bool restart = false, Func<LiveIoQuery[]>? ioQueries = null)
    {
        if (Uri.CheckHostName(host) is not (UriHostNameType.Dns or UriHostNameType.IPv4) || port is < 1 or > 65535)
            throw new InvalidDataException("Enter a host name or IPv4 address and a valid Live port.");
        if (string.IsNullOrWhiteSpace(user) || user.Any(char.IsControl) || password.Length == 0)
            throw new InvalidDataException("Enter a user and password.");
        if (code.Any(c => !char.IsAsciiDigit(c)))
            throw new InvalidDataException("The email code must contain only digits.");

        using var socket = new ClientWebSocket();
        socket.Options.AddSubProtocol("remotecontrol");
        bool gen1 = Gen1Commands.IsGen1(serial);
        var tlsName = gen1 ? host : TlsName(host, serial);
        using var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false };
        if (tlsName != host)
        {
            var endpoint = new IPEndPoint(IPAddress.Parse(host), port);
            handler.ConnectCallback = async (_, ct) =>
            {
                var tcp = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await tcp.ConnectAsync(endpoint, ct);
                    return new NetworkStream(tcp, ownsSocket: true);
                }
                catch { tcp.Dispose(); throw; }
            };
        }
        string pin = fingerprint.Replace(":", "").Replace(" ", "");
        if (fingerprint.Length > 0 && (pin.Length != 64 || !pin.All(Uri.IsHexDigit)))
            throw new InvalidDataException("A SHA-256 fingerprint has 64 hexadecimal digits.");
        LiveCertificateException? rejected = null;
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
        {
            if (certificate == null) return false;
            string actual = certificate.GetCertHashString(HashAlgorithmName.SHA256);
            if (pin.Length == 0 ? errors == SslPolicyErrors.None :
                pin.Equals(actual, StringComparison.OrdinalIgnoreCase)) return true;
            rejected = new(pin.Length > 0 ? "The certificate changed. Check with the server administrator before updating the fingerprint." :
                errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch) ?
                "The certificate does not match this address. Use the certificate's host name or verify the fingerprint." :
                "Windows does not trust this certificate. Verify its fingerprint before connecting.", actual);
            return false;
        };
        socket.Options.CollectHttpResponseDetails = true;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var commands = gen1 ? await Gen1Commands.Open(handler, host, port, pin, timeout.Token) : null;
        using var http = new HttpMessageInvoker(handler, disposeHandler: false);
        try { await socket.ConnectAsync(new UriBuilder(gen1 ? "ws" : "wss", tlsName, port, "ws/rfc6455").Uri, http, timeout.Token); }
        catch (WebSocketException ex)
        {
            if (gen1)
                throw new InvalidDataException($"Gen 1 WebSocket connection failed on HTTP port {port}. Check web access in Config.", ex);
            if (rejected != null) throw rejected;
            throw new InvalidDataException(ex.GetBaseException() switch
            {
                SocketException { SocketErrorCode: SocketError.ConnectionRefused } =>
                    $"The server refused HTTPS on port {port}. Check the Miniserver HTTPS port in Config.",
                SocketException { SocketErrorCode: SocketError.HostNotFound } => "The Miniserver host name could not be resolved.",
                SocketException => $"Cannot reach the Miniserver on port {port}. Check the network and HTTPS port.",
                AuthenticationException => $"TLS failed before login on port {port}. Check the HTTPS port and certificate in Config. For a custom certificate, enter its host name.",
                _ when (int)socket.HttpStatusCode >= 200 =>
                    $"The HTTPS server refused the WebSocket request (HTTP {(int)socket.HttpStatusCode}). Check the Miniserver address.",
                _ => $"Could not open a secure WebSocket on port {port}. Check the Miniserver HTTPS settings."
            }, ex);
        }
        await Monitor(socket, user, password, code, serial, catalog, update, token, commands, projectVerified, restart, ioQueries);
    }

    internal static Task Restart(string host, int port, string fingerprint, string user, string password,
        string code, string serial, CancellationToken token, Action? projectVerified = null) =>
        Run(host, port, fingerprint, user, password, code, serial, _ => { }, _ => { }, token, projectVerified, restart: true);

    internal static async Task Monitor(WebSocket socket, string user, string password, string code, string serial,
        Action<LiveState[]> catalog, Action<Dictionary<Guid, LiveValue>> update, CancellationToken token,
        Gen1Commands? commands = null, Action? projectVerified = null, bool restart = false, Func<LiveIoQuery[]>? ioQueries = null)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        lifetime.CancelAfter(TimeSpan.FromSeconds(45));
        var ct = lifetime.Token;
        Task Send(string command) => socket.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(command)),
            WebSocketMessageType.Text, true, ct);

        async Task<byte[]> Request(string command, bool allowBinaryFile = false)
        {
            await Send(command);
            var (kind, data) = await Receive(socket, ct);
            if (kind != 0 && !(allowBinaryFile && kind == 1))
                throw new InvalidDataException($"Unexpected Miniserver reply type {kind}.");
            return data;
        }

        async Task<JsonElement> Login(string command)
        {
            if (commands == null) return Reply(await Request(command));
            var encrypted = await Request(commands.EncryptLogin(command));
            return Reply(commands.Decrypt(encrypted));
        }

        if (commands != null) Reply(await Request(commands.Exchange));
        string name = Uri.EscapeDataString(user);
        var challenge = await Login("jdev/sys/getkey2/" + name);
        string proof = Proof(challenge, user, password, code, out string otp);
        // The ordinary web session grants visualization access. Request the
        // additional system web-service right only for an explicit restart.
        int permission = WebPermission | (restart ? SystemWebServicePermission : 0);
        var auth = await Login($"jdev/sys/getjwt/{proof}/{name}/{permission}/{ClientId}/LoxoneStudio{otp}");
        if (!auth.TryGetProperty("token", out var jwt) || string.IsNullOrEmpty(jwt.GetString()))
            throw new InvalidDataException("The Miniserver did not grant a web session.");
        if (restart && auth.TryGetProperty("tokenRights", out var rights) &&
            (!long.TryParse(rights.ToString(), out long granted) || (granted & SystemWebServicePermission) == 0))
            throw new InvalidDataException("The Miniserver signed in but did not grant the requested system-level web-service permission. Check this user's permissions in Loxone Config.");
        // Acquiring a web token authenticates this socket. No token is persisted.
        // Like Loxone's lxcommunicator, request the file directly on the
        // authenticated socket. Gen 1 can return a command reply for an enc/ wrapper.
        var structure = await Request("data/LoxAPP3.json", allowBinaryFile: true);
        var states = LiveStates.Catalog(structure, serial);
        ct.ThrowIfCancellationRequested();
        projectVerified?.Invoke();
        if (restart)
        {
            // https://www.loxone.com/enen/kb/web-services/ (System Control)
            const string reboot = "jdev/sys/reboot";
            int result;
            try
            {
                var reply = await Request(commands == null ? reboot : commands.EncryptLogin(reboot));
                if (commands != null) reply = commands.Decrypt(reply);
                using var json = JsonDocument.Parse(reply);
                result = ResponseCode(json.RootElement.GetProperty("LL"));
            }
            catch (Exception ex) when (ex is IOException or WebSocketException or OperationCanceledException or
                InvalidDataException or JsonException or KeyNotFoundException)
            { throw new RestartUnconfirmedException(ex); }
            if (result != 200)
                throw new InvalidDataException(result is 401 or 403 ?
                    "Restart refused. Use an account with system-level web-service permission." :
                    $"The Miniserver refused the restart (code {result}).");
            return;
        }
        var allowed = states.Select(s => s.Id).ToHashSet();
        await Send("jdev/sps/enablebinstatusupdate");

        var pending = new ConcurrentDictionary<Guid, DateTime>();
        var refused = new ConcurrentDictionary<Guid, byte>();
        async Task Heartbeat()
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(ioQueries == null ? 10000 : 200));
            DateTime lastKeepalive = DateTime.UtcNow;
            int next = 0;
            try
            {
                while (await timer.WaitForNextTickAsync(ct))
                {
                    var now = DateTime.UtcNow;
                    if (now - lastKeepalive >= TimeSpan.FromSeconds(10))
                    {
                        await Send("keepalive");
                        lastKeepalive = now;
                    }
                    var queries = ioQueries?.Invoke() ?? [];
                    foreach (var (id, started) in pending)
                        if (now - started > TimeSpan.FromSeconds(3) && pending.TryRemove(id, out _))
                        {
                            refused.TryAdd(id, 0);
                            update(new() { [id] = new(null) });
                        }
                    if (queries.Length == 0 || !pending.IsEmpty) continue;
                    for (int n = 0; n < queries.Length; n++)
                    {
                        var query = queries[next % queries.Length];
                        next = (next + 1) % queries.Length;
                        if (refused.ContainsKey(query.Id) || !pending.TryAdd(query.Id, now)) continue;
                        await Send(query.Command);
                        break;
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch { lifetime.Cancel(); throw; }
        }

        lifetime.CancelAfter(TimeSpan.FromSeconds(30));
        var heartbeat = Heartbeat();
        bool subscribed = false;
        try
        {
            while (true)
            {
                var (kind, data) = await Receive(socket, ct);
                lifetime.CancelAfter(TimeSpan.FromSeconds(30));
                if (kind == 0)
                {
                    using var json = JsonDocument.Parse(data);
                    var ll = json.RootElement.GetProperty("LL");
                    if (LiveIoQuery.TryReply(ll, out var id, out var value, out bool accepted))
                    {
                        if (pending.TryRemove(id, out _))
                        {
                            if (!accepted) refused.TryAdd(id, 0);
                            update(new() { [id] = value });
                        }
                    }
                    else if (!subscribed || pending.IsEmpty) Reply(data);
                    // Some firmware returns a generic error without the I/O
                    // UUID. Let that individual query expire without ending Live.
                }
                if (!subscribed && kind is 0 or 2 or 3)
                {
                    catalog(states);
                    subscribed = true;
                }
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

    internal static int ResponseCode(JsonElement ll)
    {
        if (ll.ValueKind != JsonValueKind.Object ||
            !(ll.TryGetProperty("Code", out var field) || ll.TryGetProperty("code", out field)) ||
            !int.TryParse(field.ToString(), out int code))
            throw new InvalidDataException("The Miniserver returned an invalid response code.");
        return code;
    }

    internal static JsonElement Reply(byte[] data)
    {
        using var json = JsonDocument.Parse(data);
        var ll = json.RootElement.GetProperty("LL");
        int code = ResponseCode(ll);
        if (code != 200)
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
        async Task<(WebSocketMessageType Type, byte[] Payload)> Message(int initial, int maximum)
        {
            // EndOfMessage delimits a WebSocket message. Even a full buffer can
            // be followed by an empty final fragment, so allow a one-byte probe.
            var bytes = new byte[Math.Clamp(initial, 1, 64 * 1024)];
            int offset = 0;
            while (true)
            {
                if (offset == bytes.Length)
                    Array.Resize(ref bytes, Math.Min(bytes.Length * 2, maximum + 1));
                var part = await socket.ReceiveAsync(bytes.AsMemory(offset), token);
                if (part.MessageType == WebSocketMessageType.Close)
                    throw new IOException("Live connection closed.");
                offset += part.Count;
                if (offset > maximum)
                    throw new InvalidDataException($"Live message exceeds the {maximum}-byte limit.");
                if (!part.EndOfMessage) continue;
                Array.Resize(ref bytes, offset);
                return (part.MessageType, bytes);
            }
        }

        var packet = await Message(8, 8);
        while (true)
        {
            var header = packet.Payload;
            if (packet.Type != WebSocketMessageType.Binary || header.Length != 8 || header[0] != 3)
                throw new InvalidDataException("Invalid Miniserver header.");
            int kind = header[1];
            if (kind == 5) throw new InvalidDataException("Miniserver is out of service.");
            if (kind == 6) return (kind, []);
            int length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
            // Loxone's BinaryEvent.identifyHeader uses BitView.getBit(0),
            // which numbers bits from the most significant end of the byte.
            bool estimate = (header[2] & 0x80) != 0;
            if (!estimate && length is < 0 or > Limit)
                throw new InvalidDataException("Invalid live message size.");
            if (!estimate && length == 0) return (kind, []);

            // Loxone's WebSocketWrapper uses the complete text message and
            // checks byte counts for binary tables. An estimate normally has
            // another header after it, but some servers send the payload directly.
            // A file header (1) can introduce a text WebSocket message for
            // LoxAPP3.json. Only the structure request accepts a file reply.
            packet = await Message(estimate ? 8 : length, kind is 0 or 1 || estimate ? Limit : length);
            if (estimate && packet.Type == WebSocketMessageType.Binary && packet.Payload.Length == 8 &&
                packet.Payload[0] == 3) continue;
            bool text = packet.Type == WebSocketMessageType.Text;
            if (text ? kind is not (0 or 1) : kind == 0)
                throw new InvalidDataException($"Unexpected message type for Live packet {kind}.");
            if (!text && packet.Payload.Length != length)
                throw new InvalidDataException($"Live packet {kind} expected {length} bytes and received {packet.Payload.Length}.");
            return (kind, packet.Payload);
        }
    }
}
